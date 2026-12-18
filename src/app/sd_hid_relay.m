// sd_hid_relay.m — Asynchronous HID relay queue, closed-loop drag convergence, and watchdog

#import "sd_hid_relay.h"
#import "sd_event_tap.h"
#import "sd_hid_keymap.h"
#import "sd_state.h"
#import "sd_vhid_client.h"
#import "sd_vhid_proto.h"

#include <errno.h>
#include <math.h>
#include <pthread.h>
#include <string.h>
#include <sys/time.h>
#include <unistd.h>

#define SD_RELAY_QUEUE_CAP 256

static pthread_mutex_t gRelayLock  = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t  gRelayCond  = PTHREAD_COND_INITIALIZER;
static SDRelayItem     gRelayQueue[SD_RELAY_QUEUE_CAP];
static int             gRelayHead  = 0;
static int             gRelayTail  = 0;
static int             gRelayCount = 0;

// ResetAll/overflow epoch. Incremented under gRelayLock whenever a ResetAll barrier is
// enqueued. Every queued item is tagged with the epoch at enqueue time; the worker
// discards any popped item whose tag is stale. Atomic so convergence loops can poll
// it lock-free while they run outside gRelayLock.
static _Atomic uint64_t gRelayEpoch = 1;

// Synchronous queued modifier/key prediction (protected by gRelayLock)
// Eliminates cross-thread race where a rapid FlagsChanged release could be misclassified as a no-op.
static uint8_t gQueuedExplicitModMask = 0;
static uint8_t gQueuedModMask         = 0;
static uint8_t gQueuedKeys6[6]        = {0};

// Worker-local HID state (accessed exclusively by hidRelayThread)
static uint32_t gRelayButtonsMask     = 0;
static uint8_t  gRelayExplicitModMask = 0;
static uint8_t  gRelayModMask         = 0;
static uint8_t  gRelayKeys6[6]        = {0};
static double   gLastRelayClickX      = -1e9;
static double   gLastRelayClickY      = -1e9;
static uint64_t gLastRelayMouseUsec   = 0;
static uint64_t gLastRelayKbdUsec     = 0;
static uint64_t gLastRelayClickUsec   = 0;

_Atomic uint32_t gActiveVHIDButtons    = 0;
_Atomic int      gActiveVHIDKbdHeld    = 0;
_Atomic uint64_t gLastVHIDPointingUsec = 0;
_Atomic uint64_t gLastVHIDKbdUsec      = 0;
_Atomic int      gAbortConverge        = 0;

_Atomic int64_t  gCarryF42             = 0;
_Atomic uint64_t gCarryF42ExpireUsec   = 0;

int8_t sdClampInt8(double v, int maxAbs) {
    if (v > (double)maxAbs) return (int8_t)maxAbs;
    if (v < -(double)maxAbs) return (int8_t)(-maxAbs);
    return (int8_t)lround(v);
}

static int keys6HasAny(const uint8_t keys6[6]) {
    for (int i = 0; i < 6; i++) {
        if (keys6[i] != 0) return 1;
    }
    return 0;
}

static void keys6Insert(uint8_t keys6[6], uint8_t usage) {
    if (usage == 0) return;
    for (int i = 0; i < 6; i++) {
        if (keys6[i] == usage) return;
    }
    for (int i = 0; i < 6; i++) {
        if (keys6[i] == 0) {
            keys6[i] = usage;
            return;
        }
    }
    memmove(&keys6[0], &keys6[1], 5);
    keys6[5] = usage;
}

static void keys6Erase(uint8_t keys6[6], uint8_t usage) {
    if (usage == 0) return;
    for (int i = 0; i < 6; i++) {
        if (keys6[i] == usage) keys6[i] = 0;
    }
}

static void applyKbdEventToState(const SDRelayItem *it,
                                 uint8_t *explicitMods,
                                 uint8_t *effectiveMods,
                                 uint8_t keys6[6]) {
    uint8_t modBit = sdCGKeyCodeToModifierBit(it->keyCode);
    uint8_t usage  = sdCGKeyCodeToHIDUsage(it->keyCode);
    if (it->kind == SDRelayFlags) {
        *explicitMods  = sdModifierMaskFromCGFlags((CGEventFlags)it->cgFlags);
        *effectiveMods = *explicitMods;
    } else if (it->kind == SDRelayKeyDown) {
        uint8_t evMods = sdModifierMaskFromCGFlags((CGEventFlags)it->cgFlags);
        if (modBit) {
            *explicitMods |= modBit;
            *effectiveMods = *explicitMods | evMods;
        } else {
            *effectiveMods = *explicitMods | evMods;
            if (usage) keys6Insert(keys6, usage);
        }
    } else if (it->kind == SDRelayKeyUp) {
        if (modBit) {
            *explicitMods &= (uint8_t)(~modBit);
            *effectiveMods = *explicitMods;
        } else {
            if (usage) keys6Erase(keys6, usage);
            if (!keys6HasAny(keys6)) {
                *effectiveMods = *explicitMods;
            } else {
                *effectiveMods = *explicitMods | sdModifierMaskFromCGFlags((CGEventFlags)it->cgFlags);
            }
        }
    }
}

int sdRelayIsNoopFlagsChanged(uint8_t newMod) {
    pthread_mutex_lock(&gRelayLock);
    int noop = (newMod == gQueuedModMask && gQueuedExplicitModMask == newMod);
    pthread_mutex_unlock(&gRelayLock);
    return noop;
}

static BOOL relayEpochIsCurrent(uint64_t generation) {
    return atomic_load_explicit(&gRelayEpoch, memory_order_acquire) == generation;
}

// Remove the item at logical offset (0 = oldest) from the ring, preserving order.
static void relayRemoveAtLocked(int logicalIdx) {
    if (logicalIdx <= 0) {
        gRelayHead = (gRelayHead + 1) % SD_RELAY_QUEUE_CAP;
        gRelayCount--;
        return;
    }
    for (int i = logicalIdx; i < gRelayCount - 1; i++) {
        int dst = (gRelayHead + i) % SD_RELAY_QUEUE_CAP;
        int src = (gRelayHead + i + 1) % SD_RELAY_QUEUE_CAP;
        gRelayQueue[dst] = gRelayQueue[src];
    }
    gRelayTail = (gRelayTail + SD_RELAY_QUEUE_CAP - 1) % SD_RELAY_QUEUE_CAP;
    gRelayCount--;
}

// Overflow step 1: MouseMove items are absolute-position updates, so the oldest one is
// the only queued item that can be evicted without losing a state transition.
static BOOL relayEvictOldestMouseMoveLocked(void) {
    for (int i = 0; i < gRelayCount; i++) {
        int idx = (gRelayHead + i) % SD_RELAY_QUEUE_CAP;
        if (gRelayQueue[idx].kind == SDRelayMouseMove) {
            relayRemoveAtLocked(i);
            return YES;
        }
    }
    return NO;
}

// Authoritative ResetAll barrier (caller must hold gRelayLock).
// Invariants:
//   * The epoch is incremented before the queue is replaced, so any item the worker
//     already popped is stale and is discarded without touching the reset flag.
//   * gAbortConverge is asserted here and cleared ONLY by the worker when it processes
//     the ResetAll item belonging to the current epoch. Non-Reset item paths never
//     clear it.
//   * Queued prediction state is zeroed to match the reset.
static uint64_t relayEnqueueResetLocked(void) {
    atomic_store_explicit(&gAbortConverge, 1, memory_order_release);
    uint64_t epoch = atomic_fetch_add_explicit(&gRelayEpoch, 1, memory_order_acq_rel) + 1;

    gQueuedExplicitModMask = 0;
    gQueuedModMask         = 0;
    memset(gQueuedKeys6, 0, sizeof(gQueuedKeys6));

    SDRelayItem it;
    memset(&it, 0, sizeof(it));
    it.kind       = SDRelayResetAll;
    it.generation = epoch;
    gRelayHead    = 0;
    gRelayTail    = 1;
    gRelayCount   = 1;
    gRelayQueue[0] = it;
    return epoch;
}

int sdRelayEnqueue(const SDRelayItem *it) {
    pthread_mutex_lock(&gRelayLock);

    if (it->kind == SDRelayResetAll) {
        (void)relayEnqueueResetLocked();
        pthread_cond_signal(&gRelayCond);
        pthread_mutex_unlock(&gRelayLock);
        return 0;
    }

    // Coalesce consecutive MouseMove items to avoid cursor lag.
    if (it->kind == SDRelayMouseMove && gRelayCount > 0) {
        int lastIdx = (gRelayTail + SD_RELAY_QUEUE_CAP - 1) % SD_RELAY_QUEUE_CAP;
        if (gRelayQueue[lastIdx].kind == SDRelayMouseMove) {
            SDRelayItem queued = *it;
            queued.generation = atomic_load_explicit(&gRelayEpoch, memory_order_relaxed);
            gRelayQueue[lastIdx] = queued;
            pthread_mutex_unlock(&gRelayLock);
            return 0;
        }
    }

    if (gRelayCount >= SD_RELAY_QUEUE_CAP) {
        // Queue-full invariant: never silently drop KeyUp/MouseUp/FlagsChanged/ResetAll
        // or other state transitions.
        //   1) Evict the oldest MouseMove (droppable absolute-position update).
        //   2) If the incoming item is a MouseMove too and no older move exists, drop
        //      this new move; the next move corrects the cursor position and no state
        //      transition is lost.
        //   3) Otherwise replace the backlog with a fresh-epoch ResetAll barrier and
        //      append the incoming item. ResetAll releases every queued key/button/
        //      modifier, so superseded backlog resets are still honored state-wise and
        //      the incoming event is never lost.
        if (!relayEvictOldestMouseMoveLocked()) {
            if (it->kind == SDRelayMouseMove) {
                pthread_mutex_unlock(&gRelayLock);
                return 0;
            }
            sdLog("relay queue overflow (cap=%d): replacing backlog with ResetAll barrier before kind=%d",
                  SD_RELAY_QUEUE_CAP, it->kind);
            (void)relayEnqueueResetLocked();
        }
    }

    if (it->kind == SDRelayKeyDown || it->kind == SDRelayKeyUp || it->kind == SDRelayFlags) {
        applyKbdEventToState(it, &gQueuedExplicitModMask, &gQueuedModMask, gQueuedKeys6);
    }

    SDRelayItem queued = *it;
    queued.generation = atomic_load_explicit(&gRelayEpoch, memory_order_relaxed);
    gRelayQueue[gRelayTail] = queued;
    gRelayTail = (gRelayTail + 1) % SD_RELAY_QUEUE_CAP;
    gRelayCount++;
    pthread_cond_signal(&gRelayCond);
    pthread_mutex_unlock(&gRelayLock);
    return 0;
}

void sdRelayEnqueueResetAll(void) {
    // Abort an in-flight convergence immediately, before contending on the lock.
    atomic_store_explicit(&gAbortConverge, 1, memory_order_release);
    pthread_mutex_lock(&gRelayLock);
    (void)relayEnqueueResetLocked();
    pthread_cond_signal(&gRelayCond);
    pthread_mutex_unlock(&gRelayLock);
}

static CGPoint sdReadCursorPos(void) {
    CGEventRef e = CGEventCreate(NULL);
    CGPoint pt = e ? CGEventGetLocation(e) : CGPointZero;
    if (e) CFRelease(e);
    return pt;
}

static int vhidPostPointing(uint32_t buttons, int8_t dx, int8_t dy, int8_t vy, int8_t hx) {
    SDBridgeRequest req;
    memset(&req, 0, sizeof(req));
    req.magic = SD_BRIDGE_MAGIC;
    req.op    = SD_BRIDGE_OP_POINTING;
    req.payload.pointing.buttons          = buttons;
    req.payload.pointing.x                = dx;
    req.payload.pointing.y                = dy;
    req.payload.pointing.vertical_wheel   = vy;
    req.payload.pointing.horizontal_wheel = hx;
    atomic_store(&gLastVHIDPointingUsec, sdNowUsec());
    return sdVHIDRelayRequest(&req);
}

static int vhidPostKeyboard(uint8_t modifiers, const uint8_t keys6[6]) {
    SDBridgeRequest req;
    memset(&req, 0, sizeof(req));
    req.magic = SD_BRIDGE_MAGIC;
    req.op    = SD_BRIDGE_OP_KEYBOARD;
    req.payload.keyboard.report_id = 1;
    req.payload.keyboard.modifiers = modifiers;
    req.payload.keyboard.reserved  = 0;
    for (int i = 0; i < 6; i++) {
        req.payload.keyboard.keys[i] = keys6[i];
    }
    atomic_store(&gLastVHIDKbdUsec, sdNowUsec());
    return sdVHIDRelayRequest(&req);
}

static BOOL relayItemAborted(const SDRelayItem *it) {
    return atomic_load_explicit(&gAbortConverge, memory_order_acquire) != 0 ||
           !relayEpochIsCurrent(it->generation);
}

// Closed-loop adaptive virtual HID cursor convergence (used during drags).
// Polls the reset-in-progress flag and epoch each step so a ResetAll stops old reports
// as soon as possible, even if the worker already popped this item.
static int vhidConvergeCursor(double tx, double ty, uint32_t buttons,
                              uint64_t maxBudgetUsec, uint64_t epoch) {
    uint64_t startUsec = sdNowUsec();
    int stallCount = 0;
    for (int step = 0; step < 12; step++) {
        if (atomic_load_explicit(&gAbortConverge, memory_order_acquire) ||
            !relayEpochIsCurrent(epoch)) return 0;
        if (sdNowUsec() - startUsec >= maxBudgetUsec) break;

        CGPoint cur = sdReadCursorPos();
        double ex = tx - cur.x;
        double ey = ty - cur.y;
        if (fabs(ex) <= 1.5 && fabs(ey) <= 1.5) return 0;

        double dist = hypot(ex, ey);
        double gain;
        int maxStep;
        if (dist > 250.0) {
            gain = 0.25; maxStep = 45;
        } else if (dist > 80.0) {
            gain = 0.35; maxStep = 26;
        } else if (dist > 20.0) {
            gain = 0.55; maxStep = 14;
        } else {
            gain = 0.85; maxStep = 8;
        }

        int8_t dx = sdClampInt8(ex * gain, maxStep);
        int8_t dy = sdClampInt8(ey * gain, maxStep);
        if (dx == 0 && fabs(ex) > 1.2) dx = (ex > 0) ? 1 : -1;
        if (dy == 0 && fabs(ey) > 1.2) dy = (ey > 0) ? 1 : -1;

        if (atomic_load_explicit(&gAbortConverge, memory_order_acquire) ||
            !relayEpochIsCurrent(epoch)) return 0;
        if (vhidPostPointing(buttons, dx, dy, 0, 0) != 0) return -1;

        uint64_t t0 = sdNowUsec();
        BOOL moved = NO;
        while (sdNowUsec() - t0 < 8000ULL) {
            if (atomic_load_explicit(&gAbortConverge, memory_order_acquire) ||
                !relayEpochIsCurrent(epoch)) return 0;
            usleep(250);
            CGPoint np = sdReadCursorPos();
            if (fabs(np.x - cur.x) > 0.25 || fabs(np.y - cur.y) > 0.25) {
                moved = YES;
                break;
            }
        }
        if (!moved) {
            if (++stallCount >= 2) break;
        } else {
            stallCount = 0;
        }
    }
    return 0;
}

static void sdClearLocalEventSuppression(void) {
    CGSetLocalEventsSuppressionInterval(0.0);
    CGSetLocalEventsFilterDuringSuppressionState(
        kCGEventFilterMaskPermitAllEvents,
        kCGEventSuppressionStateSuppressionInterval);
    CGSetLocalEventsFilterDuringSuppressionState(
        kCGEventFilterMaskPermitAllEvents,
        kCGEventSuppressionStateRemoteMouseDrag);
}

static void sdWarpCursorInstant(double tx, double ty, BOOL resetClickChain) {
    if (resetClickChain) {
        uint64_t expire = atomic_load_explicit(&gCarryF42ExpireUsec, memory_order_acquire);
        int64_t  carry  = atomic_load_explicit(&gCarryF42, memory_order_acquire);
        BOOL needMoveTunnel = (carry != 0 && sdNowUsec() < expire);
        if (needMoveTunnel) {
            needMoveTunnel = sdEventTapSetMoveTunnelEnabled(YES);
        }
        CGPoint before = sdReadCursorPos();
        int8_t nudgeX = (before.x > 100.0) ? -8 : 8;
        if (vhidPostPointing(0, nudgeX, 0, 0, 0) == 0) {
            uint64_t t0 = sdNowUsec();
            while (sdNowUsec() - t0 < 8000ULL) {
                usleep(250);
                CGPoint np = sdReadCursorPos();
                if (fabs(np.x - before.x) > 0.25 || fabs(np.y - before.y) > 0.25) break;
            }
            if (needMoveTunnel) usleep(1200);
        }
        if (needMoveTunnel) {
            (void)sdEventTapSetMoveTunnelEnabled(NO);
        }
    }
    CGWarpMouseCursorPosition(CGPointMake(tx, ty));
    CGAssociateMouseAndMouseCursorPosition(true);
}

static void processRelayItem(const SDRelayItem *it) {
    if (it->kind == SDRelayResetAll) {
        // Only the ResetAll belonging to the current epoch is authoritative. A stale
        // ResetAll (already superseded by a newer barrier) must not clear the flag.
        if (!relayEpochIsCurrent(it->generation)) return;
        gRelayButtonsMask     = 0;
        atomic_store(&gActiveVHIDButtons, 0);
        gRelayExplicitModMask = 0;
        gRelayModMask         = 0;
        atomic_store(&gActiveVHIDKbdHeld, 0);
        atomic_store_explicit(&gCarryF42ExpireUsec, 0, memory_order_release);
        atomic_store_explicit(&gCarryF42,           0, memory_order_release);
        memset(gRelayKeys6, 0, sizeof(gRelayKeys6));

        SDBridgeRequest req;
        memset(&req, 0, sizeof(req));
        req.magic = SD_BRIDGE_MAGIC;
        req.op    = SD_BRIDGE_OP_RESET;
        (void)sdVHIDRelayRequest(&req);

        // Only processing the authoritative ResetAll clears "reset in progress".
        if (relayEpochIsCurrent(it->generation)) {
            atomic_store_explicit(&gAbortConverge, 0, memory_order_release);
        }
        return;
    }

    // Stale item from before a ResetAll/overflow barrier, or a reset is in progress:
    // discard without mutating state and without clearing gAbortConverge.
    if (relayItemAborted(it)) return;

    int isKbd = (it->kind == SDRelayKeyDown || it->kind == SDRelayKeyUp || it->kind == SDRelayFlags);
    if (isKbd) {
        applyKbdEventToState(it, &gRelayExplicitModMask, &gRelayModMask, gRelayKeys6);
        atomic_store(&gActiveVHIDKbdHeld, (gRelayModMask != 0 || keys6HasAny(gRelayKeys6)) ? 1 : 0);
        gLastRelayKbdUsec = sdNowUsec();
        if (!relayItemAborted(it) && vhidPostKeyboard(gRelayModMask, gRelayKeys6) == 0) {
            atomic_fetch_add(&gMode2ARelayCount, 1);
        }
        return;
    }

    gLastRelayMouseUsec = sdNowUsec();
    if (it->kind == SDRelayMouseMove) {
        if (gRelayButtonsMask != 0) {
            if (vhidConvergeCursor(it->x, it->y, gRelayButtonsMask, 45000ULL, it->generation) == 0 &&
                !relayItemAborted(it)) {
                atomic_fetch_add(&gMode2ARelayCount, 1);
            }
            if (relayItemAborted(it)) return;
        } else {
            sdWarpCursorInstant(it->x, it->y, NO);
            if (relayItemAborted(it)) return;
            atomic_fetch_add(&gMode2ARelayCount, 1);
        }
    } else if (it->kind == SDRelayMouseDown) {
        uint64_t nowClick = sdNowUsec();
        if (gRelayButtonsMask == 0) {
            BOOL movedTarget = (gLastRelayClickX > -1e8) &&
                               (hypot(it->x - gLastRelayClickX, it->y - gLastRelayClickY) > 4.0) &&
                               (gLastRelayClickUsec != 0 && nowClick >= gLastRelayClickUsec &&
                                (nowClick - gLastRelayClickUsec) < 600000ULL);
            sdWarpCursorInstant(it->x, it->y, movedTarget);
        } else {
            (void)vhidConvergeCursor(it->x, it->y, gRelayButtonsMask, 25000ULL, it->generation);
        }
        if (relayItemAborted(it)) return;
        gLastRelayClickX    = it->x;
        gLastRelayClickY    = it->y;
        gLastRelayClickUsec = nowClick;
        gRelayButtonsMask  |= (uint32_t)it->buttonBit;
        atomic_store(&gActiveVHIDButtons, gRelayButtonsMask);
        if (vhidPostPointing(gRelayButtonsMask, 0, 0, 0, 0) == 0) {
            atomic_fetch_add(&gMode2ARelayCount, 1);
        }
    } else if (it->kind == SDRelayMouseUp) {
        if (gRelayButtonsMask != 0 && !relayItemAborted(it)) {
            CGPoint cur = sdReadCursorPos();
            double d = hypot(it->x - cur.x, it->y - cur.y);
            if (d > 2.0 && d <= 300.0) {
                (void)vhidConvergeCursor(it->x, it->y, gRelayButtonsMask, 20000ULL, it->generation);
            }
        }
        if (relayItemAborted(it)) return;
        gRelayButtonsMask &= ~(uint32_t)it->buttonBit;
        atomic_store(&gActiveVHIDButtons, gRelayButtonsMask);
        if (vhidPostPointing(gRelayButtonsMask, 0, 0, 0, 0) == 0) {
            atomic_fetch_add(&gMode2ARelayCount, 1);
        }
    } else if (it->kind == SDRelayScroll) {
        if (gRelayButtonsMask == 0) {
            sdWarpCursorInstant(it->x, it->y, NO);
        }
        if (relayItemAborted(it)) return;
        if (vhidPostPointing(gRelayButtonsMask, 0, 0, it->wheelY, it->wheelX) == 0) {
            atomic_fetch_add(&gMode2ARelayCount, 1);
        }
    }
}

static void *hidRelayThread(void *arg) {
    (void)arg;
    (void)pthread_set_qos_class_self_np(QOS_CLASS_USER_INTERACTIVE, 0);
    sdClearLocalEventSuppression();

    while (1) {
        SDRelayItem it;
        BOOL hasItem = NO;
        pthread_mutex_lock(&gRelayLock);
        while (gRelayCount == 0) {
            BOOL anyHeld = (gRelayButtonsMask != 0 || gRelayModMask != 0 || keys6HasAny(gRelayKeys6));
            if (!anyHeld) {
                pthread_cond_wait(&gRelayCond, &gRelayLock);
            } else {
                struct timeval tv;
                gettimeofday(&tv, NULL);
                struct timespec ts;
                ts.tv_sec  = tv.tv_sec;
                ts.tv_nsec = (tv.tv_usec + 300000L) * 1000L;
                if (ts.tv_nsec >= 1000000000L) {
                    ts.tv_sec += 1;
                    ts.tv_nsec -= 1000000000L;
                }
                int rc = pthread_cond_timedwait(&gRelayCond, &gRelayLock, &ts);
                if (rc == ETIMEDOUT && gRelayCount == 0) {
                    break;
                }
            }
        }
        if (gRelayCount > 0) {
            it = gRelayQueue[gRelayHead];
            gRelayHead = (gRelayHead + 1) % SD_RELAY_QUEUE_CAP;
            gRelayCount--;
            while (it.kind == SDRelayMouseMove && gRelayCount > 0 &&
                   gRelayQueue[gRelayHead].kind == SDRelayMouseMove &&
                   gRelayQueue[gRelayHead].generation == it.generation) {
                it = gRelayQueue[gRelayHead];
                gRelayHead = (gRelayHead + 1) % SD_RELAY_QUEUE_CAP;
                gRelayCount--;
            }
            hasItem = YES;
        }
        pthread_mutex_unlock(&gRelayLock);

        if (hasItem) {
            if (!relayEpochIsCurrent(it.generation)) {
                // Popped before a newer ResetAll/overflow barrier superseded it.
                // Discard without touching gAbortConverge; the ResetAll item remains
                // queued (or was already superseded by an even newer one).
                continue;
            }
            processRelayItem(&it);
        } else {
            uint64_t now = sdNowUsec();
            if (gRelayButtonsMask != 0 && now >= gLastRelayMouseUsec &&
                (now - gLastRelayMouseUsec) > 1500000ULL) {
                sdLog("watchdog: auto-releasing stuck virtual mouse buttons=0x%x after 1.5s idle",
                      gRelayButtonsMask);
                gRelayButtonsMask = 0;
                atomic_store(&gActiveVHIDButtons, 0);
                (void)vhidPostPointing(0, 0, 0, 0, 0);
            }
            if ((gRelayModMask != 0 || keys6HasAny(gRelayKeys6)) &&
                now >= gLastRelayKbdUsec && (now - gLastRelayKbdUsec) > 3000000ULL) {
                sdLog("watchdog: auto-releasing stuck virtual keyboard mod=0x%x after 3.0s idle",
                      gRelayModMask);
                gRelayExplicitModMask = 0;
                gRelayModMask         = 0;
                atomic_store(&gActiveVHIDKbdHeld, 0);
                memset(gRelayKeys6, 0, sizeof(gRelayKeys6));
                pthread_mutex_lock(&gRelayLock);
                if (gRelayCount == 0) {
                    gQueuedExplicitModMask = 0;
                    gQueuedModMask         = 0;
                    memset(gQueuedKeys6, 0, sizeof(gQueuedKeys6));
                }
                pthread_mutex_unlock(&gRelayLock);
                (void)vhidPostKeyboard(0, gRelayKeys6);
            }
        }
    }
    return NULL;
}

void sdRelayStartThread(void) {
    pthread_t th;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setdetachstate(&attr, PTHREAD_CREATE_DETACHED);
    (void)pthread_create(&th, &attr, hidRelayThread, NULL);
    pthread_attr_destroy(&attr);
}
