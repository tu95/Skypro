// sd_state.h — Global atomic state, logging, preferences, and RT scheduling helpers

#ifndef SD_STATE_H
#define SD_STATE_H

#import <Foundation/Foundation.h>
#import <CoreGraphics/CoreGraphics.h>
#include <stdatomic.h>
#include <stdint.h>
#include <sys/types.h>

#ifndef kCGEventSystemDefined
#define kCGEventSystemDefined ((CGEventType)14)
#endif

#define SD_HID_BTN_LEFT   0x01u
#define SD_HID_BTN_RIGHT  0x02u
#define SD_HID_BTN_MIDDLE 0x04u

typedef enum {
    SDInputModeOff           = 0,
    SDInputModeKarabinerVHID = 2, // Kernel Virtual HID (Karabiner DriverKit v9.0.0)
} SDInputMode;

const char *sdInputModeKey(int mode);
const char *sdInputModeLabel(int mode);

// Time (monotonic Apple Silicon counter) & UUID-isolated private log (~/Library/Logs/<uuid>/<uuid>.log)
uint64_t    sdNowUsec(void);
const char *sdLogFilePath(void);
void        sdLog(const char *fmt, ...) __attribute__((format(printf, 1, 2)));

// Apple Silicon P-Core Mach real-time thread elevation
void sdElevateRealtimeThread(double periodMs, double compMs, double constraintMs);

// Thread-safe preferences persistence (NSUserDefaults)
void sdLoadPrefs(void);
void sdSavePrefs(void);

// Shared atomic runtime flags
extern _Atomic int   gPrerequisitesReady; // 1 only when Screen Recording + AX + Kernel VHID are ALL active
extern _Atomic int   gMirrorEnabled;
extern _Atomic int   gInputMode;
extern _Atomic pid_t gFrontmostPid;
extern _Atomic int   gSLSOk;
extern _Atomic int   gTapReady;
extern _Atomic int   gTapLevel; // 0=none, 1=session, 3=annotated-single, 4=adaptive-rt
extern _Atomic int   gAXTrusted;
extern _Atomic int   gMirrorWindows;

// Force-lock state machine, engaged when the user uninstalls the Kernel Virtual HID driver.
// While active the prerequisite gate must remain closed even if Screen Recording/AX/VHID
// still report ready from cached pre-uninstall state. Transitions:
//   NONE -> ARMED      sdForceLockEngage() at uninstall click (stale cached ready is ignored)
//   ARMED -> OFFLINE   VHID unavailable observed (fresh probe or snapshot poll; only when !ready)
//   OFFLINE -> NONE    ONLY a fresh on-demand probe (sdCoreProbeVHIDNow -> Observe...Ex(..., 1))
//                      sees VHID ready again (reinstall/activation). Cached snapshot poll
//                      observations never unlock, so an out-of-order snapshot read sampled
//                      before the offline observation cannot release the lock early.
//   any -> NONE        sdForceLockRelease() explicit rollback for canceled/failed uninstall.
// Atomic process-lifetime state (survives every snapshot refresh); after an app relaunch a
// genuinely uninstalled driver reports unavailable, which keeps the gate closed as well.
#define SD_FORCE_LOCK_NONE    0 // unlocked, normal operation
#define SD_FORCE_LOCK_ARMED   1 // locked; waiting to observe VHID unavailable (stale ready ignored)
#define SD_FORCE_LOCK_OFFLINE 2 // locked; VHID observed unavailable; waiting for a fresh ready probe
extern _Atomic int gForceLockState;

void sdForceLockEngage(void);
// Explicit rollback (uninstall script canceled/failed). Unconditionally returns to NONE and
// logs; the caller must re-probe/refresh so the gate is recomputed from live prerequisites.
void sdForceLockRelease(void);
// Feed the latest raw VHID readiness observation into the force-lock state machine.
// fresh != 0 only for an on-demand probe (sdCoreProbeVHIDNow); cached snapshot polls pass 0 and
// may only advance ARMED -> OFFLINE, never unlock OFFLINE -> NONE.
// Returns 1 while the force lock remains active, 0 when unlocked (or never engaged).
int  sdForceLockObserveVHIDReadyEx(int vhidReady, int fresh);
// Backwards-compatible wrapper for cached (non-fresh) observations.
int  sdForceLockObserveVHIDReady(int vhidReady);
int  sdForceLockIsActive(void);

// Telemetry counters
extern _Atomic unsigned long long gCapturedFrames;
extern _Atomic unsigned long long gCaptureFails;
extern _Atomic unsigned long long gCaptureCalls;
extern _Atomic unsigned long long gMode2ARelayCount;
extern _Atomic unsigned long long gDroppedUnicode;
extern _Atomic unsigned long long gPassthroughNormCount;
extern _Atomic unsigned long long gExitFixCount;

// Learned local physical hardware device IDs (used only for non-HID Unicode/SystemDefined passthrough)
extern _Atomic int64_t gLearnedMouseDevID;
extern _Atomic int64_t gLearnedKeyboardDevID;
extern _Atomic int     gLearnedMouseOk;
extern _Atomic int     gLearnedKeyboardOk;
extern _Atomic int     gLearnedBothOk;

// Chrome-drag suppression & input activity signals (shared between EventTap and Capture thread)
extern _Atomic int      gMouseDownInProtectedChrome;
extern _Atomic int      gActiveChromeDrag;
extern _Atomic uint64_t gLastChromeDragUsec;
extern _Atomic uint64_t gLastInputActivityUsec;

// Serial background queue for UI-triggered async tasks (install/uninstall/screenshot)
extern dispatch_queue_t gAsyncActionQueue;

#endif // SD_STATE_H
