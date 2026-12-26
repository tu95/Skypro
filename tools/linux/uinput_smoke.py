#!/usr/bin/env python3
"""Linux uinput virtual HID smoke test.

Creates a virtual keyboard+mouse via /dev/uinput, reads the events back
through evdev, verifies an anti-stuck-key watchdog release, then destroys
the device and verifies it is gone.

Design rule (same as the macOS side): never swallow input. If /dev/uinput
is not writable, exit with an error before creating anything.
"""
import fcntl
import json
import os
import struct
import sys
import threading
import time

UI_SET_EVBIT = 0x40045564
UI_SET_KEYBIT = 0x40045565
UI_SET_RELBIT = 0x40045566
UI_DEV_CREATE = 0x5501
UI_DEV_DESTROY = 0x5502
EV_SYN, EV_KEY, EV_REL = 0, 1, 2
KEY_A, KEY_B, BTN_LEFT = 30, 48, 0x110
REL_X, REL_Y = 0, 1
DEVICE_NAME = b"skypro-smoke-vhid"
WATCHDOG_S = 1.5


def emit(fd, etype, code, value):
    os.write(fd, struct.pack("qqHHi", 0, 0, etype, code, value))


def find_event_node():
    with open("/proc/bus/input/devices") as f:
        for block in f.read().split("\n\n"):
            if DEVICE_NAME.decode() in block:
                for line in block.splitlines():
                    if line.startswith("H: Handlers="):
                        for h in line.split("=", 1)[1].split():
                            if h.startswith("event"):
                                return "/dev/input/" + h
    return None


def main():
    results = {}
    try:
        fd = os.open("/dev/uinput", os.O_WRONLY | os.O_NONBLOCK)
    except (PermissionError, FileNotFoundError) as e:
        print(f"error: cannot open /dev/uinput ({e.strerror}). "
              "See docs/LINUX-UINPUT.md (udev rule + input group).",
              file=sys.stderr)
        return 2

    try:
        for ev in (EV_KEY, EV_REL):
            fcntl.ioctl(fd, UI_SET_EVBIT, ev)
        for k in (KEY_A, KEY_B, BTN_LEFT):
            fcntl.ioctl(fd, UI_SET_KEYBIT, k)
        for r in (REL_X, REL_Y):
            fcntl.ioctl(fd, UI_SET_RELBIT, r)
        udev = struct.pack("80sHHHHI", DEVICE_NAME, 0x03, 0x1234, 0x5678, 1, 0)
        udev += b"\x00" * (64 * 4 * 4)
        os.write(fd, udev)
        fcntl.ioctl(fd, UI_DEV_CREATE)
        time.sleep(0.5)

        node = find_event_node()
        results["device_node"] = node
        if not node:
            print("error: virtual device not in /proc/bus/input/devices",
                  file=sys.stderr)
            return 1

        events = []
        stop = threading.Event()

        def reader():
            rfd = os.open(node, os.O_RDONLY)
            try:
                while not stop.is_set():
                    try:
                        data = os.read(rfd, 24 * 64)
                    except BlockingIOError:
                        time.sleep(0.05)
                        continue
                    for i in range(0, len(data) - 23, 24):
                        _, _, etype, code, value = struct.unpack(
                            "qqHHi", data[i:i + 24])
                        events.append((round(time.time(), 3), etype, code, value))
            finally:
                os.close(rfd)

        threading.Thread(target=reader, daemon=True).start()
        time.sleep(0.3)

        # 1) Key press/release + mouse move + click, read back via evdev.
        emit(fd, EV_KEY, KEY_A, 1); emit(fd, EV_SYN, 0, 0)
        time.sleep(0.1)
        emit(fd, EV_KEY, KEY_A, 0); emit(fd, EV_SYN, 0, 0)
        emit(fd, EV_REL, REL_X, 15); emit(fd, EV_REL, REL_Y, -7)
        emit(fd, EV_SYN, 0, 0)
        emit(fd, EV_KEY, BTN_LEFT, 1); emit(fd, EV_SYN, 0, 0)
        time.sleep(0.1)
        emit(fd, EV_KEY, BTN_LEFT, 0); emit(fd, EV_SYN, 0, 0)
        time.sleep(0.5)
        results["basic_ok"] = (
            any(e[1] == EV_KEY and e[2] == KEY_A and e[3] == 1 for e in events)
            and any(e[1] == EV_KEY and e[2] == BTN_LEFT and e[3] == 1 for e in events)
            and any(e[1] == EV_REL and e[2] == REL_X and e[3] == 15 for e in events))

        # 2) Anti-stuck-key watchdog: a held key auto-releases after 1.5 s.
        events.clear()
        emit(fd, EV_KEY, KEY_B, 1); emit(fd, EV_SYN, 0, 0)
        press_t = time.time()

        def watchdog():
            time.sleep(WATCHDOG_S)
            emit(fd, EV_KEY, KEY_B, 0); emit(fd, EV_SYN, 0, 0)

        threading.Thread(target=watchdog, daemon=True).start()
        time.sleep(WATCHDOG_S + 0.7)
        rel = [e for e in events if e[1] == EV_KEY and e[2] == KEY_B and e[3] == 0]
        results["watchdog_release_seen"] = bool(rel)
        results["watchdog_hold_s"] = round(rel[0][0] - press_t, 2) if rel else None

        # 3) Detection surface: input_event carries no injected/source flag.
        results["input_event_struct"] = (
            "timeval+type+code+value (24B), no injected/source flag field")
        stop.set()
    finally:
        try:
            fcntl.ioctl(fd, UI_DEV_DESTROY)
        except OSError:
            pass
        os.close(fd)

    time.sleep(0.5)
    with open("/proc/bus/input/devices") as f:
        results["device_gone_after_destroy"] = DEVICE_NAME.decode() not in f.read()
    print(json.dumps(results, indent=1))
    ok = (results.get("basic_ok") and results.get("watchdog_release_seen")
          and results.get("device_gone_after_destroy"))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
