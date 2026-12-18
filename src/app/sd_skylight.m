// sd_skylight.m — Thread-safe SkyLight private API dynamic loader

#import "sd_skylight.h"
#import "sd_state.h"

#include <dlfcn.h>
#include <pthread.h>

typedef void (*SLSCaptureToRectFn)(uint32_t, uint64_t *, bool, uint32_t, CGImageRef *, CGRect);
typedef uint32_t (*SLSMainConnFn)(void);
typedef int32_t (*SLSOrderWindowFn)(uint32_t cid, uint32_t wid, int32_t mode, uint32_t relativeToWid);
typedef int32_t (*SLSGetSharingStateFn)(uint32_t cid, uint32_t wid, int32_t *outState);

static pthread_mutex_t      gSLSLock            = PTHREAD_MUTEX_INITIALIZER;
static SLSCaptureToRectFn   gSLSCapture         = NULL;
static SLSMainConnFn        gSLSMainConn        = NULL;
static SLSOrderWindowFn     gSLSOrderWindow     = NULL;
static SLSGetSharingStateFn gSLSGetSharingState = NULL;
static uint32_t             gSLSCid             = 0;

int sdInitSkyLight(void) {
    if (atomic_load_explicit(&gSLSOk, memory_order_acquire)) return 1;

    pthread_mutex_lock(&gSLSLock);
    if (atomic_load_explicit(&gSLSOk, memory_order_relaxed)) {
        pthread_mutex_unlock(&gSLSLock);
        return 1;
    }

    void *h = dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/SkyLight", RTLD_NOW);
    if (!h) h = dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/Versions/A/SkyLight", RTLD_NOW);
    if (!h) {
        sdLog("SkyLight dlopen FAILED: %s", dlerror());
        pthread_mutex_unlock(&gSLSLock);
        return 0;
    }

    SLSCaptureToRectFn   capFn   = (SLSCaptureToRectFn)dlsym(h, "SLSCaptureWindowsContentsToRectWithOptions");
    SLSMainConnFn        connFn  = (SLSMainConnFn)dlsym(h, "SLSMainConnectionID");
    SLSOrderWindowFn     ordFn   = (SLSOrderWindowFn)dlsym(h, "SLSOrderWindow");
    SLSGetSharingStateFn shareFn = (SLSGetSharingStateFn)dlsym(h, "SLSGetWindowSharingState");
    if (!capFn || !connFn) {
        sdLog("SkyLight symbols missing capture=%p mainConn=%p order=%p", capFn, connFn, ordFn);
        pthread_mutex_unlock(&gSLSLock);
        return 0;
    }

    gSLSCapture         = capFn;
    gSLSMainConn        = connFn;
    gSLSOrderWindow     = ordFn;
    gSLSGetSharingState = shareFn;
    gSLSCid             = connFn();
    atomic_store_explicit(&gSLSOk, 1, memory_order_release);

    sdLog("SkyLight ready cid=%u orderFn=%p sharingFn=%p", gSLSCid, gSLSOrderWindow, gSLSGetSharingState);
    pthread_mutex_unlock(&gSLSLock);
    return 1;
}

CGImageRef sdSLSCaptureWindow(CGWindowID wid, CGRect bounds) {
    if (!atomic_load_explicit(&gSLSOk, memory_order_acquire)) {
        if (!sdInitSkyLight()) return NULL;
    }
    uint64_t w = wid;
    CGImageRef img = NULL;
    if (gSLSCapture && gSLSCid) {
        // macOS 15+ (verified on 15.8): option 0x4 alone makes SLSCaptureWindowsContentsToRectWithOptions
        // return an empty/transparent image (only faint window edges) for every window, including
        // sharingType = none targets. Adding bit 0 (0x5) returns the real window pixels and captures
        // anti-screenshot windows. macOS 13/14 keep the original 0x4 option value.
        uint32_t opts = 0x4;
        if (@available(macOS 15.0, *)) opts = 0x5;
        gSLSCapture(gSLSCid, &w, true, opts, &img, bounds);
    }
    return img;
}

void sdSLSOrderWindow(uint32_t wid, int32_t mode, uint32_t relativeToWid) {
    if (!atomic_load_explicit(&gSLSOk, memory_order_acquire)) return;
    if (gSLSOrderWindow && gSLSCid && wid > 0) {
        gSLSOrderWindow(gSLSCid, wid, mode, relativeToWid);
    }
}

int32_t sdSLSGetWindowSharingState(uint32_t wid, int32_t *outState) {
    if (!atomic_load_explicit(&gSLSOk, memory_order_acquire)) return -1;
    if (!gSLSGetSharingState || !gSLSCid || !outState) return -1;
    return gSLSGetSharingState(gSLSCid, wid, outState);
}
