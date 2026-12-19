// test_hid_protocols.c — Automated unit + live loopback integration test suite
// Verifies:
//   1) macOS CGKeyCode -> USB HID Usage Page 0x07 mapping
//   2) SkyproHIDBridge <-> Mock Karabiner v9.0.0 unix_domain_stream live socket loopback
//      (explicit socket: status, pointing, keyboard, reset, invalid magic, half-close handling)
//   3) SkyproHIDBridge randomized per-launch socket generation + endpoint discovery + clean shutdown

#include "sd_hid_keymap.h"
#include "sd_input_filter.h"
#include "sd_vhid_proto.h"

#include <assert.h>
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>

static int writeAll(int fd, const void *buf, size_t len) {
    const uint8_t *p = (const uint8_t *)buf;
    size_t s = 0;
    while (s < len) {
        ssize_t n = write(fd, p + s, len - s);
        if (n <= 0) { if (n < 0 && errno == EINTR) continue; return -1; }
        s += (size_t)n;
    }
    return 0;
}

static int readExact(int fd, void *buf, size_t len) {
    uint8_t *p = (uint8_t *)buf;
    size_t g = 0;
    while (g < len) {
        ssize_t n = read(fd, p + g, len - g);
        if (n <= 0) { if (n < 0 && errno == EINTR) continue; return -1; }
        g += (size_t)n;
    }
    return 0;
}

static uint32_t decBE32(const uint8_t b[4]) {
    return ((uint32_t)b[0] << 24) | ((uint32_t)b[1] << 16) | ((uint32_t)b[2] << 8) | b[3];
}
static void encBE32(uint8_t b[4], uint32_t v) {
    b[0] = (v >> 24) & 0xFF; b[1] = (v >> 16) & 0xFF; b[2] = (v >> 8) & 0xFF; b[3] = v & 0xFF;
}
static uint64_t decBE64(const uint8_t b[8]) {
    return ((uint64_t)b[0] << 56) | ((uint64_t)b[1] << 48) | ((uint64_t)b[2] << 40) | ((uint64_t)b[3] << 32) |
           ((uint64_t)b[4] << 24) | ((uint64_t)b[5] << 16) | ((uint64_t)b[6] << 8)  | b[7];
}
static void encBE64(uint8_t b[8], uint64_t v) {
    b[0] = (v >> 56) & 0xFF; b[1] = (v >> 48) & 0xFF; b[2] = (v >> 40) & 0xFF; b[3] = (v >> 32) & 0xFF;
    b[4] = (v >> 24) & 0xFF; b[5] = (v >> 16) & 0xFF; b[6] = (v >> 8)  & 0xFF; b[7] = v & 0xFF;
}

// ---------------- Test 1: Keymap ----------------
static void test_keymap(void) {
    assert(sdCGKeyCodeToHIDUsage(0x00) == 0x04); // A
    assert(sdCGKeyCodeToHIDUsage(0x08) == 0x06); // C
    assert(sdCGKeyCodeToHIDUsage(0x04) == 0x0B); // H
    assert(sdCGKeyCodeToHIDUsage(0x09) == 0x19); // V
    assert(sdCGKeyCodeToHIDUsage(0x06) == 0x1D); // Z
    assert(sdCGKeyCodeToHIDUsage(0x12) == 0x1E); // 1
    assert(sdCGKeyCodeToHIDUsage(0x1D) == 0x27); // 0
    assert(sdCGKeyCodeToHIDUsage(0x24) == 0x28); // Return
    assert(sdCGKeyCodeToHIDUsage(0x35) == 0x29); // Esc
    assert(sdCGKeyCodeToHIDUsage(0x33) == 0x2A); // Backspace
    assert(sdCGKeyCodeToHIDUsage(0x30) == 0x2B); // Tab
    assert(sdCGKeyCodeToHIDUsage(0x31) == 0x2C); // Space
    assert(sdCGKeyCodeToHIDUsage(0x7A) == 0x3A); // F1
    assert(sdCGKeyCodeToHIDUsage(0x6F) == 0x45); // F12
    assert(sdCGKeyCodeToHIDUsage(0x7B) == 0x50); // Left
    assert(sdCGKeyCodeToHIDUsage(0x7C) == 0x4F); // Right
    assert(sdCGKeyCodeToHIDUsage(0x7D) == 0x51); // Down
    assert(sdCGKeyCodeToHIDUsage(0x7E) == 0x52); // Up
    assert(sdCGKeyCodeToModifierBit(0x37) == SD_HID_MOD_LGUI);
    assert(sdCGKeyCodeToModifierBit(0x38) == SD_HID_MOD_LSHIFT);
    assert(sdModifierMaskFromCGFlags(kCGEventFlagMaskCommand | kCGEventFlagMaskShift) ==
           (SD_HID_MOD_LGUI | SD_HID_MOD_LSHIFT));
    printf("[PASS] Test 1: macOS CGKeyCode -> USB HID keymap\n");
}

// ---------------- Mock Karabiner v9 Server ----------------
typedef struct {
    int listenFd;
    volatile int sawKbdInit;
    volatile int sawPtrInit;
    volatile int sawStatusAck;
    volatile int sawPointingReport;
    volatile int sawKeyboardReport;
    volatile int sawKbdReset;
    volatile int sawPtrReset;
    volatile int stop;
} MockKarabinerState;

static void *mockKarabinerServerThread(void *arg) {
    MockKarabinerState *st = (MockKarabinerState *)arg;
    struct pollfd lpfd = { st->listenFd, POLLIN, 0 };
    if (poll(&lpfd, 1, 3000) <= 0) return NULL;
    int cfd = accept(st->listenFd, NULL, NULL);
    if (cfd < 0) return NULL;

    uint8_t statusPairs[8] = {
        SD_KARABINER_RESP_DRIVER_ACTIVATED, 1,
        SD_KARABINER_RESP_DRIVER_CONNECTED, 1,
        SD_KARABINER_RESP_VIRTUAL_HID_KBD_READY, 1,
        SD_KARABINER_RESP_VIRTUAL_HID_POINTING_READY, 1,
    };
    uint8_t pushFrame[4 + 1 + 8 + 8];
    encBE32(pushFrame, 1 + 8 + 8);
    pushFrame[4] = SD_UDS_MSG_REQUEST;
    encBE64(pushFrame + 5, 999ULL);
    memcpy(pushFrame + 13, statusPairs, 8);
    (void)writeAll(cfd, pushFrame, sizeof(pushFrame));

    while (!st->stop) {
        struct pollfd pfd = { cfd, POLLIN, 0 };
        if (poll(&pfd, 1, 50) <= 0) continue;
        uint8_t hdr[4];
        if (readExact(cfd, hdr, 4) != 0) break;
        uint32_t bsz = decBE32(hdr);
        assert(bsz >= 1 && bsz <= 2048);
        uint8_t body[2048];
        if (readExact(cfd, body, bsz) != 0) break;

        uint8_t mtype = body[0];
        if (mtype == SD_UDS_MSG_RESPONSE) {
            uint64_t rid = decBE64(body + 1);
            if (rid == 999ULL) st->sawStatusAck = 1;
        } else if (mtype == SD_UDS_MSG_REQUEST) {
            assert(bsz >= 12);
            uint64_t rid = decBE64(body + 1);
            uint16_t pver = 0;
            memcpy(&pver, body + 9, 2);
            assert(pver == SD_KARABINER_CLIENT_PROTOCOL_VERSION);
            uint8_t reqType = body[11];
            const uint8_t *payload = body + 12;
            size_t plen = bsz - 12;

            if (reqType == SD_KARABINER_REQ_KBD_INITIALIZE) {
                assert(plen == sizeof(SDKarabinerKbdParams));
                SDKarabinerKbdParams kp;
                memcpy(&kp, payload, sizeof(kp));
                assert(kp.vendor_id == 0x16c0ULL && kp.product_id == 0x27dbULL && kp.country_code == 33ULL);
                st->sawKbdInit = 1;
            } else if (reqType == SD_KARABINER_REQ_POINTING_INITIALIZE) {
                assert(plen == 0);
                st->sawPtrInit = 1;
            } else if (reqType == SD_KARABINER_REQ_POST_POINTING_REPORT) {
                assert(plen == sizeof(SDKarabinerPointingInput));
                SDKarabinerPointingInput pi;
                memcpy(&pi, payload, sizeof(pi));
                assert(pi.buttons == 1 && pi.x == 15 && pi.y == -20 && pi.vertical_wheel == 3 && pi.horizontal_wheel == 0);
                st->sawPointingReport = 1;
            } else if (reqType == SD_KARABINER_REQ_POST_KEYBOARD_REPORT) {
                assert(plen == sizeof(SDKarabinerKeyboardInput));
                SDKarabinerKeyboardInput ki;
                memcpy(&ki, payload, sizeof(ki));
                assert(ki.report_id == 1 && ki.modifiers == SD_HID_MOD_LGUI && ki.reserved == 0 && ki.keys[0] == 0x06);
                st->sawKeyboardReport = 1;
            } else if (reqType == SD_KARABINER_REQ_KBD_RESET) {
                assert(plen == 0);
                st->sawKbdReset = 1;
            } else if (reqType == SD_KARABINER_REQ_POINTING_RESET) {
                assert(plen == 0);
                st->sawPtrReset = 1;
            }

            uint8_t ack[13];
            encBE32(ack, 9);
            ack[4] = SD_UDS_MSG_RESPONSE;
            encBE64(ack + 5, rid);
            (void)writeAll(cfd, ack, sizeof(ack));
        }
    }
    close(cfd);
    return NULL;
}

static int connectUnixWithRetry(const char *path) {
    for (int i = 0; i < 40; i++) {
        int fd = socket(AF_UNIX, SOCK_STREAM, 0);
        if (fd < 0) return -1;
        struct sockaddr_un addr;
        memset(&addr, 0, sizeof(addr));
        addr.sun_family = AF_UNIX;
        strncpy(addr.sun_path, path, sizeof(addr.sun_path) - 1);
        if (connect(fd, (struct sockaddr *)&addr, sizeof(addr)) == 0) return fd;
        close(fd);
        usleep(50000);
    }
    return -1;
}

// ---------------- Test 2: Explicit Bridge Socket Loopback ----------------
static void test_karabiner_bridge_loopback(const char *bridgeBin) {
    char ksock[100], bsock[100], epfile[100], blog[100];
    snprintf(ksock,  sizeof(ksock),  "/tmp/sp_mock_karabiner_%d.sock", (int)getpid());
    snprintf(bsock,  sizeof(bsock),  "/tmp/sp_mock_bridge_%d.sock", (int)getpid());
    snprintf(epfile, sizeof(epfile), "/tmp/sp_mock_ep_%d.txt", (int)getpid());
    snprintf(blog,   sizeof(blog),   "/tmp/sp_mock_bridge_%d.log", (int)getpid());
    unlink(ksock); unlink(bsock); unlink(epfile); unlink(blog);

    int lfd = socket(AF_UNIX, SOCK_STREAM, 0);
    assert(lfd >= 0);
    struct sockaddr_un addr;
    memset(&addr, 0, sizeof(addr));
    addr.sun_family = AF_UNIX;
    strncpy(addr.sun_path, ksock, sizeof(addr.sun_path) - 1);
    assert(bind(lfd, (struct sockaddr *)&addr, sizeof(addr)) == 0);
    assert(listen(lfd, 4) == 0);

    MockKarabinerState mst;
    memset(&mst, 0, sizeof(mst));
    mst.listenFd = lfd;
    pthread_t sth;
    assert(pthread_create(&sth, NULL, mockKarabinerServerThread, &mst) == 0);

    pid_t cpid = fork();
    assert(cpid >= 0);
    if (cpid == 0) {
        execl(bridgeBin, bridgeBin,
              "--karabiner-sock", ksock,
              "--bridge-sock", bsock,
              "--endpoint-file", epfile,
              "--log", blog,
              (char *)NULL);
        _exit(127);
    }

    int bfd = connectUnixWithRetry(bsock);
    assert(bfd >= 0);

    SDBridgeReply rep;
    memset(&rep, 0, sizeof(rep));
    for (int i = 0; i < 40; i++) {
        SDBridgeRequest req;
        memset(&req, 0, sizeof(req));
        req.magic = SD_BRIDGE_MAGIC;
        req.op = SD_BRIDGE_OP_STATUS;
        assert(writeAll(bfd, &req, sizeof(req)) == 0);
        assert(readExact(bfd, &rep, sizeof(rep)) == 0);
        if (rep.connected && rep.kbd_ready && rep.pointing_ready) break;
        usleep(50000);
    }
    assert(rep.ok == 1 && rep.connected == 1 && rep.driver_activated == 1 &&
           rep.driver_connected == 1 && rep.kbd_ready == 1 && rep.pointing_ready == 1);

    // Pointing report
    SDBridgeRequest preq;
    memset(&preq, 0, sizeof(preq));
    preq.magic = SD_BRIDGE_MAGIC;
    preq.op = SD_BRIDGE_OP_POINTING;
    preq.payload.pointing.buttons = 1;
    preq.payload.pointing.x = 15;
    preq.payload.pointing.y = -20;
    preq.payload.pointing.vertical_wheel = 3;
    assert(writeAll(bfd, &preq, sizeof(preq)) == 0);
    assert(readExact(bfd, &rep, sizeof(rep)) == 0);
    assert(rep.ok == 1);

    // Keyboard report
    SDBridgeRequest kreq;
    memset(&kreq, 0, sizeof(kreq));
    kreq.magic = SD_BRIDGE_MAGIC;
    kreq.op = SD_BRIDGE_OP_KEYBOARD;
    kreq.payload.keyboard.report_id = 1;
    kreq.payload.keyboard.modifiers = SD_HID_MOD_LGUI;
    kreq.payload.keyboard.keys[0] = 0x06;
    assert(writeAll(bfd, &kreq, sizeof(kreq)) == 0);
    assert(readExact(bfd, &rep, sizeof(rep)) == 0);
    assert(rep.ok == 1 && rep.reports_sent >= 2);

    // Invalid magic rejected without disconnecting
    SDBridgeRequest badReq;
    memset(&badReq, 0, sizeof(badReq));
    badReq.magic = 0xDEADBEEFu;
    badReq.op = SD_BRIDGE_OP_STATUS;
    assert(writeAll(bfd, &badReq, sizeof(badReq)) == 0);
    assert(readExact(bfd, &rep, sizeof(rep)) == 0);
    assert(rep.magic == SD_BRIDGE_MAGIC && rep.ok == 0);

    // Half-closed client RESET test
    int hfd = connectUnixWithRetry(bsock);
    assert(hfd >= 0);
    SDBridgeRequest rreq;
    memset(&rreq, 0, sizeof(rreq));
    rreq.magic = SD_BRIDGE_MAGIC;
    rreq.op = SD_BRIDGE_OP_RESET;
    assert(writeAll(hfd, &rreq, sizeof(rreq)) == 0);
    shutdown(hfd, SHUT_WR);
    assert(readExact(hfd, &rep, sizeof(rep)) == 0);
    assert(rep.magic == SD_BRIDGE_MAGIC && rep.ok == 1);
    close(hfd);

    for (int i = 0; i < 40 && !(mst.sawPointingReport && mst.sawKeyboardReport &&
                                mst.sawStatusAck && mst.sawKbdReset && mst.sawPtrReset); i++) {
        usleep(10000);
    }
    assert(mst.sawKbdInit && mst.sawPtrInit && mst.sawStatusAck &&
           mst.sawPointingReport && mst.sawKeyboardReport &&
           mst.sawKbdReset && mst.sawPtrReset);

    close(bfd);
    kill(cpid, SIGTERM);
    int wstatus = 0;
    waitpid(cpid, &wstatus, 0);
    mst.stop = 1;
    pthread_join(sth, NULL);
    close(lfd);
    unlink(ksock); unlink(bsock); unlink(epfile); unlink(blog);
    printf("[PASS] Test 2: SkyproHIDBridge <-> Mock Karabiner v9.0.0 live socket loopback\n");
}

// ---------------- Test 3: Randomized Per-Launch Bridge Socket & Endpoint Discovery ----------------
static void test_randomized_bridge_socket(const char *bridgeBin) {
    char ksock[100], epfile[100], blog[100];
    snprintf(ksock,  sizeof(ksock),  "/tmp/sp_rand_k_%d.sock", (int)getpid());
    snprintf(epfile, sizeof(epfile), "/tmp/sp_rand_ep_%d.txt", (int)getpid());
    snprintf(blog,   sizeof(blog),   "/tmp/sp_rand_b_%d.log", (int)getpid());
    unlink(ksock); unlink(epfile); unlink(blog);

    char sockPath1[128] = {0}, sockPath2[128] = {0};
    for (int run = 0; run < 2; run++) {
        pid_t cpid = fork();
        assert(cpid >= 0);
        if (cpid == 0) {
            execl(bridgeBin, bridgeBin,
                  "--karabiner-sock", ksock,
                  "--endpoint-file", epfile,
                  "--log", blog,
                  (char *)NULL);
            _exit(127);
        }

        // Wait for endpoint file to appear
        char discovered[128] = {0};
        for (int i = 0; i < 40; i++) {
            int fd = open(epfile, O_RDONLY);
            if (fd >= 0) {
                ssize_t n = read(fd, discovered, sizeof(discovered) - 1);
                close(fd);
                if (n > 0) {
                    discovered[n] = '\0';
                    while (n > 0 && (discovered[n - 1] == '\n' || discovered[n - 1] == '\r')) discovered[--n] = '\0';
                    if (discovered[0] == '/') break;
                }
            }
            usleep(50000);
        }
        // Verify strict UUIDv4 hidden socket path: /tmp/.xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx.sock (47 chars)
        assert(strncmp(discovered, "/tmp/.", 6) == 0);
        assert(strlen(discovered) == 47);
        assert(strcmp(discovered + 42, ".sock") == 0);
        assert(strstr(discovered, "sky") == NULL && strstr(discovered, "Sky") == NULL && strstr(discovered, "hid") == NULL);

        // Verify live STATUS request works on discovered randomized socket
        int bfd = connectUnixWithRetry(discovered);
        assert(bfd >= 0);
        SDBridgeRequest req;
        SDBridgeReply rep;
        memset(&req, 0, sizeof(req));
        req.magic = SD_BRIDGE_MAGIC;
        req.op = SD_BRIDGE_OP_STATUS;
        assert(writeAll(bfd, &req, sizeof(req)) == 0);
        assert(readExact(bfd, &rep, sizeof(rep)) == 0);
        assert(rep.magic == SD_BRIDGE_MAGIC && rep.ok == 1);
        close(bfd);

        if (run == 0) snprintf(sockPath1, sizeof(sockPath1), "%s", discovered);
        else          snprintf(sockPath2, sizeof(sockPath2), "%s", discovered);

        kill(cpid, SIGTERM);
        int ws = 0;
        waitpid(cpid, &ws, 0);

        // Verify both randomized socket and endpoint file were cleaned up on exit
        struct stat st;
        assert(stat(discovered, &st) != 0);
        assert(stat(epfile, &st) != 0);
    }

    // Two launches MUST produce distinct randomized socket paths
    assert(strcmp(sockPath1, sockPath2) != 0);
    unlink(blog);
    printf("[PASS] Test 3: Randomized per-launch bridge socket (%s != %s) & clean teardown\n",
           sockPath1, sockPath2);
}

// ---------------- Test 4: Input Method Path Filter ----------------
static void test_input_method_filter(void) {
    // Positive IME bundle paths
    assert(sdIsInputMethodPath("/Library/Input Methods/WeType.app/Contents/MacOS/WeType") == 1);
    assert(sdIsInputMethodPath("/System/Library/Input Methods/SCIM.app/Contents/MacOS/SCIM") == 1);
    assert(sdIsInputMethodPath("/Users/alice/Library/Input Methods/Squirrel.app/Contents/MacOS/Squirrel") == 1);

    // Counterexamples: non-IME executables & spoofed subdirectories
    assert(sdIsInputMethodPath(NULL) == 0);
    assert(sdIsInputMethodPath("") == 0);
    assert(sdIsInputMethodPath("/Library/Input MethodsEvil/WeType.app/Contents/MacOS/WeType") == 0);
    assert(sdIsInputMethodPath("/Users/alice/evil/Library/Input Methods/Fake.app/Contents/MacOS/Fake") == 0);
    assert(sdIsInputMethodPath("/Applications/Example Computer Use.app/Contents/MacOS/Helper") == 0);
    assert(sdIsInputMethodPath("/Applications/ChatGPT.app/Contents/MacOS/ChatGPT") == 0);
    printf("[PASS] Test 4: Input-method path filter\n");
}

int main(int argc, char **argv) {
    const char *bridgeBin = (argc > 1) ? argv[1] : "./SkyproHIDBridge";
    test_keymap();
    test_karabiner_bridge_loopback(bridgeBin);
    test_randomized_bridge_socket(bridgeBin);
    test_input_method_filter();
    printf("ALL SKYPRO HID PROTOCOL & RANDOMIZED SOCKET TESTS PASSED!\n");
    return 0;
}
