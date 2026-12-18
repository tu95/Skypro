// SkyProCoreBridge.m — Thin C bridge wrapping SkyPro's real-time C/Objective-C core engine for SwiftUI

#import "SkyProCoreBridge.h"
#import "sd_control_socket.h"
#import "sd_event_tap.h"
#import "sd_hid_relay.h"
#import "sd_mirror.h"
#import "sd_skylight.h"
#import "sd_state.h"
#import "sd_vhid_client.h"

#import <ApplicationServices/ApplicationServices.h>
#import <Cocoa/Cocoa.h>
#include <pthread.h>
#include <signal.h>
#include <string.h>
#include <unistd.h>

// Serializes fresh probe + observation pairs. The uninstall/install flows share a serial
// action queue, but keeping probe+observe atomic here guarantees that if another caller ever
// probes concurrently an older ready reading cannot be applied after a newer offline reading.
static pthread_mutex_t gForceLockProbeLock = PTHREAD_MUTEX_INITIALIZER;

void sdCoreBootstrap(void) {
    signal(SIGPIPE, SIG_IGN);
    sdLoadPrefs();
    sdMirrorInitMain();
    gAsyncActionQueue = dispatch_queue_create("com.skypro.actions", DISPATCH_QUEUE_SERIAL);

    NSRunningApplication *front = [[NSWorkspace sharedWorkspace] frontmostApplication];
    if (front) {
        atomic_store(&gFrontmostPid, front.processIdentifier);
    }

    int sr = CGPreflightScreenCaptureAccess() ? 1 : 0;
    int ax = AXIsProcessTrusted() ? 1 : 0;
    atomic_store(&gAXTrusted, ax);

    sdVHIDProbeStatus();
    sdVHIDRefreshRegistryIDs();
    int vhidReady = sdVHIDIsReady();
    // Bootstrap read is not a post-offline reinstall probe; mark it non-fresh.
    int forceLocked = sdForceLockObserveVHIDReadyEx(vhidReady, 0);
    BOOL allReady = (!forceLocked && sr && ax && vhidReady);
    sdSyncPrerequisitesState(allReady);

    sdLog("Skypro v0.0.3 (SwiftUI + ObjC/C Hybrid · Pure Kernel VHID) launched (pid=%d, screenRec=%d, AX=%d, vhidReady=%d)",
          (int)getpid(), sr, ax, vhidReady);

    sdInitSkyLight();
    sdMirrorStartCaptureThread();
    sdRelayStartThread();
    sdVHIDStartStatusThread();
    sdEventTapStartThread();
    sdStartControlSocketThread();
}

void sdCoreShutdown(void) {
    sdLog("Skypro v0.0.3 terminating");
    sdMirrorClearAllOnMain();
    sdVHIDSendReset();
    sdCleanupControlSocket();
}

void sdCorePollSnapshot(SkyProStatusSnapshot *outSnap) {
    if (!outSnap) return;
    memset(outSnap, 0, sizeof(*outSnap));

    int sr = CGPreflightScreenCaptureAccess() ? 1 : 0;
    int ax = AXIsProcessTrusted() ? 1 : 0;
    atomic_store(&gAXTrusted, ax);

    SDBridgeReply v;
    int vOn = 0;
    sdVHIDGetStatusSnapshot(&v, &vOn);
    int vhidReady = (vOn && v.connected && !v.version_mismatch && v.kbd_ready && v.pointing_ready) ? 1 : 0;
    // Force lock (set by uninstall) keeps the effective gate closed even while stale
    // permissions/VHID status still read ready. Raw fields below stay truthful.
    // This is a CACHED snapshot observation (fresh=0): it may advance ARMED -> OFFLINE when
    // unavailable, but can never unlock OFFLINE -> NONE — an out-of-order stale ready read
    // (sampled before the offline observation) must not release the lock early. Unlocking
    // after reinstall/activation is driven by the fresh probe in sdCoreProbeVHIDNow().
    int forceLocked = sdForceLockObserveVHIDReadyEx(vhidReady, 0);
    BOOL allReady = (!forceLocked && sr && ax && vhidReady);

    int prevReady = atomic_load(&gPrerequisitesReady);
    sdSyncPrerequisitesState(allReady);
    if (!allReady && prevReady) {
        sdMirrorClearAllOnMain();
    } else if (allReady && !prevReady) {
        sdMirrorWakeCaptureThread();
    }

    outSnap->screenRecordingGranted = sr;
    outSnap->accessibilityGranted   = ax;
    outSnap->vhidBridgeOnline       = vOn;
    outSnap->vhidKarabinerConnected = v.connected;
    outSnap->vhidDriverActivated    = v.driver_activated;
    outSnap->vhidDriverConnected    = v.driver_connected;
    outSnap->vhidVersionMismatch    = v.version_mismatch;
    outSnap->vhidKbdReady           = v.kbd_ready;
    outSnap->vhidPointingReady      = v.pointing_ready;
    outSnap->vhidReady              = vhidReady;
    outSnap->allPrerequisitesReady  = allReady ? 1 : 0;

    outSnap->mirrorEnabled          = atomic_load(&gMirrorEnabled);
    outSnap->vhidInputEnabled       = (atomic_load(&gInputMode) == SDInputModeKarabinerVHID) ? 1 : 0;
    outSnap->tapReady               = atomic_load(&gTapReady);
    outSnap->mirrorWindows          = atomic_load(&gMirrorWindows);
    outSnap->protectedWindows       = sdMirrorTrackedProtectedCount();
    outSnap->capturedFrames         = (uint64_t)atomic_load(&gCapturedFrames);
    outSnap->vhidRelayCount         = (uint64_t)atomic_load(&gMode2ARelayCount);
}

void sdCoreSetFrontmostPid(pid_t pid) {
    atomic_store_explicit(&gFrontmostPid, pid, memory_order_relaxed);
    if (atomic_load_explicit(&gMirrorWindows, memory_order_relaxed) > 0) {
        sdMirrorWakeCaptureThread();
    }
}

void sdCoreSetMirrorEnabled(bool enabled) {
    // Both guards reject changes while force-locked (gPrerequisitesReady stays 0 during lock).
    if (sdForceLockIsActive() || !atomic_load(&gPrerequisitesReady)) return;
    int on = enabled ? 1 : 0;
    atomic_store(&gMirrorEnabled, on);
    sdSavePrefs();
    sdLog("ui: mirror=%d", on);
    if (!on) {
        sdMirrorClearAllOnMain();
    } else {
        sdMirrorWakeCaptureThread();
    }
}

void sdCoreSetVHIDInputEnabled(bool enabled) {
    if (sdForceLockIsActive() || !atomic_load(&gPrerequisitesReady)) return;
    sdSetInputMode(enabled ? SDInputModeKarabinerVHID : SDInputModeOff);
}

void sdCoreForceLockAndClearMirrors(void) {
    // Latch the force lock BEFORE clearing state: the 0.6s snapshot poll must not recompute
    // allReady=true from still-ready Screen Recording/AX/VHID readings during driver teardown.
    // Lock lifecycle:
    //   1. Uninstall confirmation calls this -> ARMED. Cached VHID "ready" readings are ignored.
    //      gMirrorEnabled/gInputMode preferences are preserved (only live mirrors/taps are cleared)
    //      so protection resumes on unlock.
    //   2. Once VHID is observed unavailable (fresh probe or cached poll !ready) -> OFFLINE.
    //   3. Reinstall/activate later calls sdCoreProbeVHIDNow() while OFFLINE -> fresh ready
    //      observation unlocks (NONE); the next poll opens the gate and wakes capture.
    //   4. If the uninstall script is canceled (admin auth -128) or fails (rc != 0), Swift calls
    //      sdCoreReleaseForceLock() + sdCoreProbeVHIDNow() to roll back the latch and re-evaluate
    //      live prerequisites (a partially removed driver still reports !ready and stays closed).
    // Probing right after a successful uninstall cannot unlock because it never saw offline->ready.
    sdForceLockEngage();
    sdSyncPrerequisitesState(NO);
    sdMirrorClearAllOnMain();
}

void sdCoreReleaseForceLock(void) {
    // Explicit rollback for an uninstall that was canceled or failed (rc != 0). Clear the latch
    // only; never open the gate here. The caller follows with sdCoreProbeVHIDNow()/refreshNow(),
    // which recomputes allReady from the live status (driver partially removed => still !ready).
    sdForceLockRelease();
}

void sdCoreProbeVHIDNow(void) {
    // Serialize probe+observe so fresh observations are ordered relative to each other.
    pthread_mutex_lock(&gForceLockProbeLock);
    sdVHIDProbeStatus();
    sdVHIDRefreshRegistryIDs();
    int vhidReady = sdVHIDIsReady();
    // fresh=1: this is the ONLY observation class allowed to unlock OFFLINE -> NONE.
    // Uninstall after rc==0: if the driver still reports ready (simulated success) the lock
    // stays ARMED because no offline observation happened yet; offline is picked up by a later
    // fresh probe or cached poll (!ready => OFFLINE). Install/activate after offline: the fresh
    // ready probe clears OFFLINE -> NONE so refreshNow()/poll can reopen the gate.
    int forceLocked = sdForceLockObserveVHIDReadyEx(vhidReady, 1);
    pthread_mutex_unlock(&gForceLockProbeLock);
    if (forceLocked) {
        // Defensive: keep the prerequisite gate closed while force-locked.
        sdSyncPrerequisitesState(NO);
    }
}

void sdCoreRequestScreenRecordingPermission(void) {
    if (!CGPreflightScreenCaptureAccess()) {
        (void)CGRequestScreenCaptureAccess();
    }
}

void sdCoreRequestAccessibilityPermission(void) {
    NSDictionary *opts = @{(__bridge NSString *)kAXTrustedCheckOptionPrompt: @YES};
    (void)AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)opts);
}

const char *sdCoreLogFilePath(void) {
    return sdLogFilePath();
}

const char *sdCoreControlSocketPath(void) {
    return sdControlSocketPath();
}

void sdCoreLogMessage(const char *msg) {
    if (!msg) return;
    sdLog("%s", msg);
}
