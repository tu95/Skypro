// sd_event_tap.m — Real-time active CGEventTap (Kernel Virtual HID mode only)
//
// Coordinates HID + Session + AnnotatedSession taps to consume synthetic events early
// and re-emit genuine HID reports via Karabiner DriverKit VirtualHIDDevice v9.0.0.
// Strictly gated on gPrerequisitesReady (Screen Recording + Accessibility + Kernel VHID).

#import "sd_event_tap.h"
#import "sd_hid_keymap.h"
#import "sd_hid_relay.h"
#import "sd_mirror.h"
#import "sd_state.h"
#import "sd_vhid_client.h"

#import <ApplicationServices/ApplicationServices.h>
#include <math.h>
#include <pthread.h>
#include <unistd.h>

static pthread_mutex_t gTapStateLock    = PTHREAD_MUTEX_INITIALIZER;
static CFMachPortRef   gTapHID          = NULL;
static CFMachPortRef   gTapSession      = NULL;
static CFMachPortRef   gTapAnnotated    = NULL;
static CFRunLoopRef    gTapRunLoop      = NULL;
static _Atomic int     gHasAnnotatedTap = 0;
// Set by invalidateTapsLocked so eventTapThread cannot enter/remain stuck in a
// runloop after invalidation (CFRunLoopStop before CFRunLoopRun starts is lost).
static _Atomic int     gTapInvalidated  = 0;

static int gLastUnicodeKeyCode = -1; // EventTap thread only

static void syncTapEnableLocked(int mode) {
    BOOL shouldEnable = (atomic_load(&gPrerequisitesReady) != 0 && mode == SDInputModeKarabinerVHID);
    if (shouldEnable) {
        if (gTapHID)       CGEventTapEnable(gTapHID, true);
        if (gTapSession)   CGEventTapEnable(gTapSession, true);
        if (gTapAnnotated) CGEventTapEnable(gTapAnnotated, true);
    } else {
        if (gTapHID)       CGEventTapEnable(gTapHID, false);
        if (gTapSession)   CGEventTapEnable(gTapSession, false);
        if (gTapAnnotated) CGEventTapEnable(gTapAnnotated, false);
    }
}

void sdSyncTapEnableForMode(int mode) {
    pthread_mutex_lock(&gTapStateLock);
    syncTapEnableLocked(mode);
    pthread_mutex_unlock(&gTapStateLock);
}

void sdSyncPrerequisitesState(BOOL allReady) {
    int next = allReady ? 1 : 0;
    pthread_mutex_lock(&gTapStateLock);
    int prev = atomic_exchange(&gPrerequisitesReady, next);
    if (prev != next) {
        if (!next) {
            sdRelayEnqueueResetAll();
        }
        syncTapEnableLocked(atomic_load(&gInputMode));
        sdLog("prerequisites state changed: %d -> %d", prev, next);
    }
    pthread_mutex_unlock(&gTapStateLock);
}

BOOL sdEventTapSetMoveTunnelEnabled(BOOL enabled) {
    // kCGEventMouseMoved is now handled natively by gTapHID / gTapSession / gTapAnnotated
    // so synthetic MouseMoved events never leak and VHID nudges are automatically f42-tunneled.
    (void)enabled;
    return atomic_load(&gTapReady) ? YES : NO;
}

// Requires gTapStateLock held. Clears published readiness and asks the event-tap
// runloop to exit; eventTapThread then releases the Mach ports/sources and retries
// the full three-tap creation loop.
static void invalidateTapsLocked(void) {
    atomic_store_explicit(&gTapInvalidated, 1, memory_order_release);
    atomic_store(&gTapReady, 0);
    atomic_store(&gTapLevel, 0);
    atomic_store(&gHasAnnotatedTap, 0);
    gTapHID = NULL;
    gTapSession = NULL;
    gTapAnnotated = NULL;
    if (gTapRunLoop) {
        CFRunLoopStop(gTapRunLoop);
    }
}

// Re-enable all three taps after a disable notification and verify they are actually
// enabled again. If any tap refuses to re-enable, invalidate and rebuild from scratch.
static void handleTapDisabled(int tapId, const char *reason) {
    pthread_mutex_lock(&gTapStateLock);
    int mode = atomic_load_explicit(&gInputMode, memory_order_relaxed);
    BOOL shouldEnable = (atomic_load_explicit(&gPrerequisitesReady, memory_order_relaxed) != 0 &&
                         mode == SDInputModeKarabinerVHID);
    if (!(gTapHID && gTapSession && gTapAnnotated)) {
        // Already invalidated / rebuilding.
        pthread_mutex_unlock(&gTapStateLock);
        return;
    }
    if (!shouldEnable) {
        // Taps are intentionally disabled while prerequisites/mode are off.
        pthread_mutex_unlock(&gTapStateLock);
        return;
    }
    CGEventTapEnable(gTapHID, true);
    CGEventTapEnable(gTapSession, true);
    CGEventTapEnable(gTapAnnotated, true);
    BOOL ok = CGEventTapIsEnabled(gTapHID) &&
              CGEventTapIsEnabled(gTapSession) &&
              CGEventTapIsEnabled(gTapAnnotated);
    if (!ok) {
        sdLog("eventtap %s re-enable failed (tapId=%d hid=%d ses=%d ann=%d) -> invalidate & rebuild",
              reason, tapId,
              CGEventTapIsEnabled(gTapHID) ? 1 : 0,
              CGEventTapIsEnabled(gTapSession) ? 1 : 0,
              CGEventTapIsEnabled(gTapAnnotated) ? 1 : 0);
        invalidateTapsLocked();
    }
    pthread_mutex_unlock(&gTapStateLock);
}

void sdEventTapHealthCheck(void) {
    if (!atomic_load(&gTapReady) || !atomic_load(&gPrerequisitesReady) ||
        atomic_load(&gInputMode) != SDInputModeKarabinerVHID) {
        return;
    }

    pthread_mutex_lock(&gTapStateLock);
    int mode = atomic_load(&gInputMode);
    BOOL shouldEnable = (atomic_load(&gPrerequisitesReady) != 0 && mode == SDInputModeKarabinerVHID);
    if (shouldEnable &&
        ((gTapAnnotated && !CGEventTapIsEnabled(gTapAnnotated)) ||
         (gTapHID && !CGEventTapIsEnabled(gTapHID)) ||
         (gTapSession && !CGEventTapIsEnabled(gTapSession)))) {
        sdLog("health-guard: VHID event tap found disabled, re-enabling");
        syncTapEnableLocked(mode);
        if (!(gTapHID && gTapSession && gTapAnnotated &&
              CGEventTapIsEnabled(gTapHID) &&
              CGEventTapIsEnabled(gTapSession) &&
              CGEventTapIsEnabled(gTapAnnotated))) {
            sdLog("health-guard: re-enable failed -> invalidate & rebuild");
            invalidateTapsLocked();
        }
    }
    pthread_mutex_unlock(&gTapStateLock);
}

void sdSetInputMode(int newMode) {
    if (newMode != SDInputModeOff && newMode != SDInputModeKarabinerVHID) return;
    pthread_mutex_lock(&gTapStateLock);
    int oldMode = atomic_load(&gInputMode);
    if (oldMode == newMode) {
        pthread_mutex_unlock(&gTapStateLock);
        return;
    }
    if (oldMode == SDInputModeKarabinerVHID) {
        sdRelayEnqueueResetAll();
    }
    atomic_store(&gInputMode, newMode);
    syncTapEnableLocked(newMode);
    pthread_mutex_unlock(&gTapStateLock);

    sdSavePrefs();
    sdLog("input mode changed: %s -> %s", sdInputModeKey(oldMode), sdInputModeKey(newMode));
}

static int isKeyboardEventType(CGEventType t) {
    switch (t) {
        case kCGEventKeyDown:
        case kCGEventKeyUp:
        case kCGEventFlagsChanged:
            return 1;
        default:
            return 0;
    }
}

static int isKeyboardOrSystemEventType(CGEventType t) {
    return isKeyboardEventType(t) || t == kCGEventSystemDefined;
}

static int isMouseButtonOrMoveType(CGEventType t) {
    switch (t) {
        case kCGEventMouseMoved:
        case kCGEventLeftMouseDown:
        case kCGEventLeftMouseUp:
        case kCGEventRightMouseDown:
        case kCGEventRightMouseUp:
        case kCGEventOtherMouseDown:
        case kCGEventOtherMouseUp:
        case kCGEventLeftMouseDragged:
        case kCGEventRightMouseDragged:
        case kCGEventOtherMouseDragged:
            return 1;
        default:
            return 0;
    }
}

static int isPureUnicodeInjectionKey(CGEventRef ev, CGEventType type, uint16_t kc) {
    if (type != kCGEventKeyDown && type != kCGEventKeyUp) return 0;
    UniChar ubuf[16];
    UniCharCount ulen = 0;
    CGEventKeyboardGetUnicodeString(ev, 16, &ulen, ubuf);
    if (ulen == 0) return 0;
    CGEventFlags flags = CGEventGetFlags(ev);
    if (flags & (kCGEventFlagMaskCommand | kCGEventFlagMaskControl)) return 0;
    if (ulen > 1) return 1;
    UniChar c = ubuf[0];
    if (c >= 0x80 && !(flags & kCGEventFlagMaskAlternate)) return 1;
    if (kc == 0 && c != 'a' && c != 'A' && c != 0x01) return 1;
    return 0;
}

static void sdSetF42(CGEventRef ev, int64_t val) {
    int64_t f101 = CGEventGetIntegerValueField(ev, 101);
    if (f101 & 0x02LL) {
        CGEventSetIntegerValueField(ev, 101, f101 & ~0x02LL);
    }
    CGEventSetIntegerValueField(ev, 42, val);
}

static void sdClearOnlyF42(CGEventRef ev) {
    sdSetF42(ev, 0);
}

// Used solely for non-HID-representable events (Unicode/IME strings, NX_SYSDEFINED, background PostToPid keys)
static void sdNormalizePassthroughEvent(CGEventRef ev, CGEventType type) {
    sdClearOnlyF42(ev);
    int64_t dev = isKeyboardOrSystemEventType(type)
        ? atomic_load_explicit(&gLearnedKeyboardDevID, memory_order_relaxed)
        : atomic_load_explicit(&gLearnedMouseDevID, memory_order_relaxed);
    CGEventSetIntegerValueField(ev, 41, 0);
    CGEventSetIntegerValueField(ev, 45, 1);
    CGEventSetIntegerValueField(ev, 87, dev);
    if (isMouseButtonOrMoveType(type)) {
        CGEventSetIntegerValueField(ev, 7, 3);
    }
}

static void sdSetCarryF42(int64_t f42) {
    atomic_store_explicit(&gCarryF42, f42, memory_order_release);
    atomic_store_explicit(&gCarryF42ExpireUsec, sdNowUsec() + 450000ULL, memory_order_release);
}

static int buildRelayItemFromCGEvent(CGEventType type, CGEventRef ev, SDRelayItem *out) {
    memset(out, 0, sizeof(*out));

    switch (type) {
        case kCGEventMouseMoved:
        case kCGEventLeftMouseDragged:
        case kCGEventRightMouseDragged:
        case kCGEventOtherMouseDragged: {
            CGPoint pt = CGEventGetLocation(ev);
            out->kind = SDRelayMouseMove;
            out->x = pt.x;
            out->y = pt.y;
            return 1;
        }
        case kCGEventLeftMouseDown:
        case kCGEventRightMouseDown:
        case kCGEventOtherMouseDown: {
            CGPoint pt = CGEventGetLocation(ev);
            out->kind = SDRelayMouseDown;
            out->x = pt.x;
            out->y = pt.y;
            if (type == kCGEventLeftMouseDown) out->buttonBit = SD_HID_BTN_LEFT;
            else if (type == kCGEventRightMouseDown) out->buttonBit = SD_HID_BTN_RIGHT;
            else out->buttonBit = SD_HID_BTN_MIDDLE;
            return 1;
        }
        case kCGEventLeftMouseUp:
        case kCGEventRightMouseUp:
        case kCGEventOtherMouseUp: {
            CGPoint pt = CGEventGetLocation(ev);
            out->kind = SDRelayMouseUp;
            out->x = pt.x;
            out->y = pt.y;
            if (type == kCGEventLeftMouseUp) out->buttonBit = SD_HID_BTN_LEFT;
            else if (type == kCGEventRightMouseUp) out->buttonBit = SD_HID_BTN_RIGHT;
            else out->buttonBit = SD_HID_BTN_MIDDLE;
            return 1;
        }
        case kCGEventScrollWheel: {
            int64_t dy = CGEventGetIntegerValueField(ev, kCGScrollWheelEventDeltaAxis1);
            int64_t dx = CGEventGetIntegerValueField(ev, kCGScrollWheelEventDeltaAxis2);
            if (dy == 0 && dx == 0) {
                double pdy = CGEventGetDoubleValueField(ev, kCGScrollWheelEventPointDeltaAxis1);
                double pdx = CGEventGetDoubleValueField(ev, kCGScrollWheelEventPointDeltaAxis2);
                if (fabs(pdy) >= 1.0) dy = (pdy > 0) ? 1 : -1;
                if (fabs(pdx) >= 1.0) dx = (pdx > 0) ? 1 : -1;
            }
            if (dy == 0 && dx == 0) return 0;
            CGPoint pt = CGEventGetLocation(ev);
            out->kind = SDRelayScroll;
            out->x = pt.x;
            out->y = pt.y;
            out->wheelY = sdClampInt8((double)dy, 20);
            out->wheelX = sdClampInt8((double)dx, 20);
            return 1;
        }
        case kCGEventKeyDown:
        case kCGEventKeyUp: {
            uint16_t kc = (uint16_t)CGEventGetIntegerValueField(ev, kCGKeyboardEventKeycode);
            if (isPureUnicodeInjectionKey(ev, type, kc)) {
                if (type == kCGEventKeyDown) gLastUnicodeKeyCode = (int)kc;
                else if ((int)kc == gLastUnicodeKeyCode) gLastUnicodeKeyCode = -1;
                return -1;
            }
            if (type == kCGEventKeyUp && (int)kc == gLastUnicodeKeyCode) {
                gLastUnicodeKeyCode = -1;
                return -1;
            }
            if (type == kCGEventKeyDown && (int)kc == gLastUnicodeKeyCode) {
                gLastUnicodeKeyCode = -1;
            }
            if (sdCGKeyCodeToHIDUsage(kc) == 0 && sdCGKeyCodeToModifierBit(kc) == 0) {
                return -1;
            }
            out->kind = (type == kCGEventKeyDown) ? SDRelayKeyDown : SDRelayKeyUp;
            out->keyCode = kc;
            out->cgFlags = (uint64_t)CGEventGetFlags(ev);
            return 1;
        }
        case kCGEventFlagsChanged: {
            uint16_t kc = (uint16_t)CGEventGetIntegerValueField(ev, kCGKeyboardEventKeycode);
            uint64_t fl = (uint64_t)CGEventGetFlags(ev);
            uint8_t newMod = sdModifierMaskFromCGFlags((CGEventFlags)fl);
            if (sdRelayIsNoopFlagsChanged(newMod)) {
                return 0;
            }
            out->kind = SDRelayFlags;
            out->keyCode = kc;
            out->cgFlags = fl;
            return 1;
        }
        default:
            return 0;
    }
}

static void sdHandleMirrorChromeDrag(CGEventType type, CGEventRef event) {
    if (type == kCGEventLeftMouseDown) {
        CGPoint pt = CGEventGetLocation(event);
        atomic_store(&gMouseDownInProtectedChrome, sdMirrorPointInProtectedChrome(pt));
    } else if (type == kCGEventLeftMouseDragged) {
        if (atomic_load(&gMouseDownInProtectedChrome)) {
            int wasActive = atomic_exchange(&gActiveChromeDrag, 1);
            atomic_store(&gLastChromeDragUsec, sdNowUsec());
            if (!wasActive) {
                dispatch_async(dispatch_get_main_queue(), ^{
                    sdMirrorHideAllImmediatelyOnMain();
                });
            }
        }
    } else if (type == kCGEventLeftMouseUp) {
        if (atomic_load(&gActiveChromeDrag)) {
            atomic_store(&gLastChromeDragUsec, sdNowUsec());
        }
        atomic_store(&gMouseDownInProtectedChrome, 0);
        atomic_store(&gActiveChromeDrag, 0);
    }
}

static void sdLearnHardwareDevID(CGEventType type, int64_t f87) {
    if (isKeyboardOrSystemEventType(type)) {
        atomic_store_explicit(&gLearnedKeyboardDevID, f87, memory_order_relaxed);
        atomic_store_explicit(&gLearnedKeyboardOk, 1, memory_order_relaxed);
    } else if (isMouseButtonOrMoveType(type) || type == kCGEventScrollWheel) {
        atomic_store_explicit(&gLearnedMouseDevID, f87, memory_order_relaxed);
        atomic_store_explicit(&gLearnedMouseOk, 1, memory_order_relaxed);
    }
    if (atomic_load_explicit(&gLearnedKeyboardOk, memory_order_relaxed) &&
        atomic_load_explicit(&gLearnedMouseOk, memory_order_relaxed)) {
        atomic_store_explicit(&gLearnedBothOk, 1, memory_order_relaxed);
    }
}

static _Atomic unsigned long long gVHIDUnreadyDropCount = 0;

// Fail-closed drop: reset virtual HID state if a dropped mouse-button release
// still has VHID buttons held, OR if any dropped event finds VHID keyboard state
// still held (gActiveVHIDKbdHeld covers modifiers and held keys), so a
// not-ready VHID keyboard backend cannot leave keys/modifiers stuck until the
// 3s watchdog. Only called from fail-closed drop branches, never from physical
// passthrough events.
static void sdResetVHIDIfHeldStateOnDrop(CGEventType type) {
    int mouseReleaseHeld =
        (type == kCGEventLeftMouseUp || type == kCGEventRightMouseUp || type == kCGEventOtherMouseUp) &&
        atomic_load_explicit(&gActiveVHIDButtons, memory_order_relaxed) != 0;
    int kbdHeld = atomic_load_explicit(&gActiveVHIDKbdHeld, memory_order_relaxed) != 0;
    if (mouseReleaseHeld || kbdHeld) {
        sdRelayEnqueueResetAll();
    }
}

static void sdNoteVHIDUnreadyDrop(CGEventType type) {
    unsigned long long c = atomic_fetch_add_explicit(&gVHIDUnreadyDropCount, 1, memory_order_relaxed) + 1;
    if (c <= 10 || (c % 500) == 0) {
        sdLog("fail-closed: dropped synthetic event type=%d (VHID backend not ready) #%llu",
              (int)type, c);
    }
}

static CGEventRef tapCallbackInner(CGEventTapProxy proxy, CGEventType type, CGEventRef event, void *refcon, int *outCleanFastPath) {
    (void)proxy;
    *outCleanFastPath = 0;
    intptr_t tapId = (intptr_t)refcon; // 1=HID, 2=Session, 3=Annotated
    int mode = atomic_load_explicit(&gInputMode, memory_order_relaxed);

    if (__builtin_expect(type == kCGEventTapDisabledByTimeout, 0)) {
        sdLog("eventtap timeout disabled: tapId=%ld mode=%s -> re-enabling",
              (long)tapId, sdInputModeKey(mode));
        handleTapDisabled((int)tapId, "timeout");
        return event;
    }
    if (__builtin_expect(type == kCGEventTapDisabledByUserInput, 0)) {
        handleTapDisabled((int)tapId, "user-input");
        return event;
    }

    if (__builtin_expect(!atomic_load_explicit(&gPrerequisitesReady, memory_order_relaxed) ||
                         !atomic_load_explicit(&gTapReady, memory_order_relaxed) ||
                         mode != SDInputModeKarabinerVHID, 0)) {
        return event;
    }

    int hasAnn = atomic_load_explicit(&gHasAnnotatedTap, memory_order_relaxed);

    // Ultra-fast hot path (~20ns): real physical hardware & VHID kernel events
    int64_t f41 = CGEventGetIntegerValueField(event, 41);
    if (__builtin_expect(f41 == 0, 1)) {
        int64_t f87 = CGEventGetIntegerValueField(event, 87);
        int64_t f42 = CGEventGetIntegerValueField(event, 42);
        int64_t f45 = CGEventGetIntegerValueField(event, 45);
        if (__builtin_expect(f87 != 0 && f42 == 0 && f45 == 1, 1)) {
            // Dedicated 200Hz-1000Hz physical MouseMoved shortcut: 1 relaxed atomic load, zero locks/timestamps!
            if (__builtin_expect(type == kCGEventMouseMoved, 1)) {
                if (__builtin_expect(!atomic_load_explicit(&gLearnedMouseOk, memory_order_relaxed), 0)) {
                    sdLearnHardwareDevID(type, f87);
                }
                int64_t carry = atomic_load_explicit(&gCarryF42, memory_order_acquire);
                if (__builtin_expect(carry != 0, 0)) {
                    if (tapId == 1 || tapId == 2) {
                        int64_t vhidMouse = atomic_load_explicit(&gVHIDMouseDevID, memory_order_relaxed);
                        uint64_t expire   = atomic_load_explicit(&gCarryF42ExpireUsec, memory_order_acquire);
                        if (vhidMouse != 0 && f87 == vhidMouse && sdNowUsec() < expire) {
                            sdSetF42(event, carry);
                        }
                    }
                }
                *outCleanFastPath = 1;
                return event;
            }

            // Signal mirror adaptive FPS only when protected windows are actually present
            if (__builtin_expect(tapId == 3 && atomic_load_explicit(&gMirrorWindows, memory_order_relaxed) > 0, 0)) {
                uint64_t nowAct = sdNowUsec();
                uint64_t prevAct = atomic_exchange_explicit(&gLastInputActivityUsec, nowAct, memory_order_relaxed);
                if (prevAct == 0 || (nowAct > prevAct && (nowAct - prevAct) > 200000ULL)) {
                    sdMirrorWakeCaptureThread();
                }
            }
            if (__builtin_expect(tapId == 3 && atomic_load_explicit(&gMirrorEnabled, memory_order_relaxed) &&
                (type == kCGEventLeftMouseDown ||
                 (atomic_load_explicit(&gMouseDownInProtectedChrome, memory_order_relaxed) &&
                  (type == kCGEventLeftMouseDragged || type == kCGEventLeftMouseUp))), 0)) {
                sdHandleMirrorChromeDrag(type, event);
            }
            if (__builtin_expect(!atomic_load_explicit(&gLearnedBothOk, memory_order_relaxed), 0)) {
                sdLearnHardwareDevID(type, f87);
            }
            uint32_t actBtns = atomic_load_explicit(&gActiveVHIDButtons, memory_order_relaxed);
            int      actKbd  = atomic_load_explicit(&gActiveVHIDKbdHeld, memory_order_relaxed);
            int64_t  carry   = atomic_load_explicit(&gCarryF42, memory_order_acquire);
            if (__builtin_expect(carry != 0 || actBtns != 0 || actKbd != 0, 0)) {
                uint64_t expire = atomic_load_explicit(&gCarryF42ExpireUsec, memory_order_acquire);
                uint64_t now = (carry != 0) ? sdNowUsec() : 0;
                BOOL isKbdEv = isKeyboardEventType(type);
                int64_t vhidKbd   = atomic_load_explicit(&gVHIDKbdDevID, memory_order_relaxed);
                int64_t vhidMouse = atomic_load_explicit(&gVHIDMouseDevID, memory_order_relaxed);
                BOOL isVHIDOrigin = isKbdEv
                    ? (vhidKbd != 0 && f87 == vhidKbd)
                    : (vhidMouse != 0 && f87 == vhidMouse);

                if ((tapId == 1 || tapId == 2) && isVHIDOrigin && carry != 0 && now < expire) {
                    sdSetF42(event, carry);
                }

                // Human physical input takeover immediately resets virtual HID state
                if (!isVHIDOrigin && (actBtns != 0 || actKbd != 0)) {
                    if (!isKbdEv && actBtns != 0 &&
                        (type == kCGEventLeftMouseDown || type == kCGEventLeftMouseUp ||
                         type == kCGEventRightMouseDown || type == kCGEventRightMouseUp ||
                         type == kCGEventOtherMouseDown || type == kCGEventOtherMouseUp)) {
                        sdRelayEnqueueResetAll();
                    } else if (type == kCGEventKeyDown) {
                        uint16_t kc = (uint16_t)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
                        if (kc == 53) {
                            sdRelayEnqueueResetAll();
                        }
                    }
                }
            }
            *outCleanFastPath = 1;
            return event;
        }

        // f42 tunnel exit: preserve through HID/Session, strip cleanly at AnnotatedSession tail
        int64_t carry = atomic_load_explicit(&gCarryF42, memory_order_acquire);
        if (carry != 0 && f42 == carry && f87 != 0 && f45 == 1) {
            if (tapId != 3) return event;
            sdClearOnlyF42(event);
            *outCleanFastPath = 1;
            return event;
        }

        // Pre-spoofed f41==0 with missing f87: relay via Kernel Virtual HID.
        // No Mode 1 fallback: fail closed for HID-relayable synthetic events when the
        // VHID backend is offline so they cannot leak to applications.
        if (f87 == 0 && type != kCGEventSystemDefined) {
            int isKbdT = isKeyboardEventType(type);
            BOOL skipRelayForBgPid = NO;
            if (isKbdT) {
                int64_t targetPid = CGEventGetIntegerValueField(event, 40);
                pid_t fp = atomic_load_explicit(&gFrontmostPid, memory_order_relaxed);
                if (targetPid > 0 && fp > 0 && targetPid != (int64_t)fp) {
                    skipRelayForBgPid = YES;
                }
            }
            if (!skipRelayForBgPid) {
                SDRelayItem item;
                int brc = buildRelayItemFromCGEvent(type, event, &item);
                if (brc == 1) {
                    int ready = isKbdT
                        ? atomic_load_explicit(&gVHIDKbdReady, memory_order_relaxed)
                        : atomic_load_explicit(&gVHIDMouseReady, memory_order_relaxed);
                    if (!ready) {
                        sdResetVHIDIfHeldStateOnDrop(type);
                        sdNoteVHIDUnreadyDrop(type);
                        return NULL;
                    }
                    if (f42 != 0) sdSetCarryF42(f42);
                    sdRelayEnqueue(&item);
                    return NULL;
                }
                // brc == -1 (Unicode/IME) or 0 (no-op helper): existing passthrough below.
            }
        }

        if (tapId != 3 && hasAnn) return event;
        if (__builtin_expect(atomic_load_explicit(&gActiveVHIDButtons, memory_order_relaxed) != 0 &&
            (type == kCGEventLeftMouseUp || type == kCGEventRightMouseUp || type == kCGEventOtherMouseUp), 0)) {
            sdRelayEnqueueResetAll();
        }
        sdNormalizePassthroughEvent(event, type);
        atomic_fetch_add_explicit(&gPassthroughNormCount, 1, memory_order_relaxed);
        return event;
    }

    // f41 != 0: software synthetic event -> route strictly through Kernel Virtual HID
    // Non-HID-expressible SystemDefined (type 14) stays on its passthrough branch even
    // when a VHID backend is offline.
    if (type == kCGEventSystemDefined) {
        if (tapId != 3 && hasAnn) return event;
        sdNormalizePassthroughEvent(event, type);
        atomic_fetch_add_explicit(&gPassthroughNormCount, 1, memory_order_relaxed);
        return event;
    }

    int isKbd = isKeyboardEventType(type);

    // Background-targeted PostToPid keyboard events cannot be sent to global VHID keyboard
    if (isKbd) {
        int64_t targetPid = CGEventGetIntegerValueField(event, 40);
        pid_t fp = atomic_load_explicit(&gFrontmostPid, memory_order_relaxed);
        if (targetPid > 0 && fp > 0 && targetPid != (int64_t)fp) {
            if (tapId != 3 && hasAnn) return event;
            sdNormalizePassthroughEvent(event, type);
            atomic_fetch_add_explicit(&gPassthroughNormCount, 1, memory_order_relaxed);
            return event;
        }
    }

    SDRelayItem item;
    int buildRc = buildRelayItemFromCGEvent(type, event, &item);
    if (buildRc == -1) {
        // Pure Unicode / Chinese / Emoji injection (no single USB HID usage code)
        if (tapId != 3 && hasAnn) return event;
        sdNormalizePassthroughEvent(event, type);
        atomic_fetch_add_explicit(&gDroppedUnicode, 1, memory_order_relaxed);
        return event;
    }
    if (buildRc != 1) {
        // No-op helper events (zero-delta scroll tick, unchanged FlagsChanged)
        if (tapId != 3 && hasAnn) return event;
        sdNormalizePassthroughEvent(event, type);
        atomic_fetch_add_explicit(&gPassthroughNormCount, 1, memory_order_relaxed);
        return event;
    }

    // HID-relayable synthetic event: fail closed if its VHID backend is offline.
    // Strict Mode 2 enforcement: never fall back to Mode 1.
    int backendReady = isKbd
        ? atomic_load_explicit(&gVHIDKbdReady, memory_order_relaxed)
        : atomic_load_explicit(&gVHIDMouseReady, memory_order_relaxed);
    if (!backendReady) {
        sdResetVHIDIfHeldStateOnDrop(type);
        sdNoteVHIDUnreadyDrop(type);
        return NULL;
    }

    static int64_t lastLoggedSenderPid = -1;
    if (f41 != lastLoggedSenderPid) {
        lastLoggedSenderPid = f41;
        sdLog("vhid relay sender pid=%lld type=%d f42=0x%llx",
              (long long)f41, (int)type, (unsigned long long)CGEventGetIntegerValueField(event, 42));
    }
    int64_t srcF42 = CGEventGetIntegerValueField(event, 42);
    if (srcF42 != 0) sdSetCarryF42(srcF42);
    sdRelayEnqueue(&item);
    return NULL; // Drop synthetic event; emitted natively via kernel IOHID
}

static CGEventRef tapCallback(CGEventTapProxy proxy, CGEventType type, CGEventRef event, void *refcon) {
    int cleanFastPath = 0;
    CGEventRef out = tapCallbackInner(proxy, type, event, refcon, &cleanFastPath);
    if (__builtin_expect(!cleanFastPath && out != NULL && (intptr_t)refcon == 3 &&
                         atomic_load_explicit(&gPrerequisitesReady, memory_order_relaxed) &&
                         atomic_load_explicit(&gInputMode, memory_order_relaxed) == SDInputModeKarabinerVHID &&
                         type != kCGEventTapDisabledByTimeout &&
                         type != kCGEventTapDisabledByUserInput, 0)) {
        int ready = isKeyboardEventType(type)
            ? atomic_load_explicit(&gVHIDKbdReady, memory_order_relaxed)
            : atomic_load_explicit(&gVHIDMouseReady, memory_order_relaxed);
        if (!ready) return out;

        int64_t f41 = CGEventGetIntegerValueField(out, 41);
        int64_t f87 = CGEventGetIntegerValueField(out, 87);
        int64_t f42 = CGEventGetIntegerValueField(out, 42);
        int64_t f45 = CGEventGetIntegerValueField(out, 45);
        if (__builtin_expect(f41 != 0 || f87 == 0 || f42 != 0 || f45 != 1, 0)) {
            int64_t oldF41 = f41, oldF87 = f87, oldF42 = f42, oldF45 = f45;
            sdNormalizePassthroughEvent(out, type);
            unsigned long long c = atomic_fetch_add_explicit(&gExitFixCount, 1, memory_order_relaxed) + 1;
            if (c <= 20 || (c % 500) == 0) {
                sdLog("EXIT_ASSERT fixed #%llu type=%d f41:%lld->0 f87:0x%llx->0x%llx f42:0x%llx->0 f45:%lld->1",
                      c, (int)type, (long long)oldF41,
                      (unsigned long long)oldF87,
                      (unsigned long long)CGEventGetIntegerValueField(out, 87),
                      (unsigned long long)oldF42, (long long)oldF45);
            }
        }
    }
    return out;
}

static void *eventTapThread(void *arg) {
    (void)arg;
    sdElevateRealtimeThread(5.0, 0.25, 1.0);

    const CGEventMask mask =
        CGEventMaskBit(kCGEventMouseMoved)         |
        CGEventMaskBit(kCGEventLeftMouseDown)      |
        CGEventMaskBit(kCGEventLeftMouseUp)        |
        CGEventMaskBit(kCGEventRightMouseDown)     |
        CGEventMaskBit(kCGEventRightMouseUp)       |
        CGEventMaskBit(kCGEventOtherMouseDown)     |
        CGEventMaskBit(kCGEventOtherMouseUp)       |
        CGEventMaskBit(kCGEventLeftMouseDragged)   |
        CGEventMaskBit(kCGEventRightMouseDragged)  |
        CGEventMaskBit(kCGEventOtherMouseDragged)  |
        CGEventMaskBit(kCGEventScrollWheel)        |
        CGEventMaskBit(kCGEventKeyDown)            |
        CGEventMaskBit(kCGEventKeyUp)              |
        CGEventMaskBit(kCGEventFlagsChanged)       |
        CGEventMaskBit(kCGEventSystemDefined);

    while (1) {
        // Fresh rebuild epoch: clear any stale invalidation before creating new taps.
        atomic_store_explicit(&gTapInvalidated, 0, memory_order_release);
        CFMachPortRef tHID = CGEventTapCreate(kCGHIDEventTap,
                                              kCGHeadInsertEventTap,
                                              kCGEventTapOptionDefault,
                                              mask, tapCallback, (void *)1);
        CFMachPortRef tSes = CGEventTapCreate(kCGSessionEventTap,
                                              kCGHeadInsertEventTap,
                                              kCGEventTapOptionDefault,
                                              mask, tapCallback, (void *)2);
        CFMachPortRef tAnn = CGEventTapCreate(kCGAnnotatedSessionEventTap,
                                              kCGTailAppendEventTap,
                                              kCGEventTapOptionDefault,
                                              mask, tapCallback, (void *)3);

        // Ready invariant: all three taps must be created as a complete set. A partial
        // set would leave events unprotected at another tap level, so release whatever
        // was created and retry the whole set after a short backoff.
        if (!(tHID && tSes && tAnn)) {
            static int failLogs = 0;
            if (failLogs++ < 5 || (failLogs % 30) == 0) {
                sdLog("eventtap create incomplete (hid=%d session=%d annotated=%d, AXTrusted=%d): releasing partial taps, retry in 1s",
                      tHID ? 1 : 0, tSes ? 1 : 0, tAnn ? 1 : 0,
                      AXIsProcessTrusted() ? 1 : 0);
            }
            if (tHID) CFRelease(tHID);
            if (tSes) CFRelease(tSes);
            if (tAnn) CFRelease(tAnn);
            pthread_mutex_lock(&gTapStateLock);
            atomic_store(&gTapReady, 0);
            atomic_store(&gTapLevel, 0);
            atomic_store(&gHasAnnotatedTap, 0);
            gTapHID = gTapSession = gTapAnnotated = NULL;
            gTapRunLoop = NULL;
            pthread_mutex_unlock(&gTapStateLock);
            sleep(1);
            continue;
        }

        CFRunLoopRef rl = CFRunLoopGetCurrent();
        CFRunLoopSourceRef sHID = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tHID, 0);
        CFRunLoopSourceRef sSes = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tSes, 0);
        CFRunLoopSourceRef sAnn = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tAnn, 0);
        if (!(sHID && sSes && sAnn)) {
            static int srcFailLogs = 0;
            if (srcFailLogs++ < 5 || (srcFailLogs % 30) == 0) {
                sdLog("eventtap runloop source create incomplete (hid=%d session=%d annotated=%d): releasing, retry in 1s",
                      sHID ? 1 : 0, sSes ? 1 : 0, sAnn ? 1 : 0);
            }
            if (sHID) CFRelease(sHID);
            if (sSes) CFRelease(sSes);
            if (sAnn) CFRelease(sAnn);
            CFRelease(tHID);
            CFRelease(tSes);
            CFRelease(tAnn);
            pthread_mutex_lock(&gTapStateLock);
            atomic_store(&gTapReady, 0);
            atomic_store(&gTapLevel, 0);
            atomic_store(&gHasAnnotatedTap, 0);
            gTapHID = gTapSession = gTapAnnotated = NULL;
            gTapRunLoop = NULL;
            pthread_mutex_unlock(&gTapStateLock);
            sleep(1);
            continue;
        }

        pthread_mutex_lock(&gTapStateLock);
        if (atomic_load_explicit(&gTapInvalidated, memory_order_acquire)) {
            // Invalidation raced with tap creation; discard this set and rebuild from the
            // top instead of publishing taps that are already stale.
            pthread_mutex_unlock(&gTapStateLock);
            sdLog("eventtap invalidated during rebuild; discarding and retrying");
            CFRelease(sHID);
            CFRelease(sSes);
            CFRelease(sAnn);
            CFRelease(tHID);
            CFRelease(tSes);
            CFRelease(tAnn);
            continue;
        }
        gTapHID        = tHID;
        gTapSession    = tSes;
        gTapAnnotated  = tAnn;
        gTapRunLoop    = rl;
        atomic_store(&gHasAnnotatedTap, 1);
        atomic_store(&gTapLevel, 4);
        CFRunLoopAddSource(rl, sHID, kCFRunLoopCommonModes);
        CFRunLoopAddSource(rl, sSes, kCFRunLoopCommonModes);
        CFRunLoopAddSource(rl, sAnn, kCFRunLoopCommonModes);

        int curMode = atomic_load(&gInputMode);
        syncTapEnableLocked(curMode);
        atomic_store(&gTapReady, 1);
        pthread_mutex_unlock(&gTapStateLock);

        sdLog("eventtap READY (vhid-rt hid=1 session=1 annotated=1, mode=%s, prereq=%d), AXTrusted=%d",
              sdInputModeKey(curMode), atomic_load(&gPrerequisitesReady), AXIsProcessTrusted() ? 1 : 0);

        // Run in bounded slices and re-check gTapInvalidated after each slice: an
        // invalidate that races with runloop startup (CFRunLoopStop before CFRunLoopRun
        // begins is a no-op) is observed here instead of blocking forever with gTapReady=0.
        while (!atomic_load_explicit(&gTapInvalidated, memory_order_acquire)) {
            (void)CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.5, false);
        }
        sdLog("eventtap runloop exited, retrying");

        pthread_mutex_lock(&gTapStateLock);
        atomic_store(&gTapReady, 0);
        atomic_store(&gTapLevel, 0);
        atomic_store(&gHasAnnotatedTap, 0);
        gTapHID = gTapSession = gTapAnnotated = NULL;
        gTapRunLoop = NULL;
        pthread_mutex_unlock(&gTapStateLock);

        CFRunLoopRemoveSource(rl, sHID, kCFRunLoopCommonModes);
        CFRunLoopRemoveSource(rl, sSes, kCFRunLoopCommonModes);
        CFRunLoopRemoveSource(rl, sAnn, kCFRunLoopCommonModes);
        CFRelease(sHID);
        CFRelease(sSes);
        CFRelease(sAnn);
        CFRelease(tHID);
        CFRelease(tSes);
        CFRelease(tAnn);
    }
    return NULL;
}

void sdEventTapStartThread(void) {
    pthread_t th;
    pthread_attr_t attr;
    pthread_attr_init(&attr);
    pthread_attr_setdetachstate(&attr, PTHREAD_CREATE_DETACHED);
    (void)pthread_create(&th, &attr, eventTapThread, NULL);
    pthread_attr_destroy(&attr);
}
