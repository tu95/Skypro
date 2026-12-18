# Skypro · Kernel Virtual HID Architecture

Skypro uses a **DriverKit virtual HID pipeline** on Apple Silicon macOS. Karabiner-DriverKit-VirtualHIDDevice is a **DriverKit system extension (dext, a user-space extension — not a kext and not kernel code)**. Skypro runs **three active user-space `CGEventTap`s** (including `MouseMoved`) and performs user-space field normalization on passthrough paths, while HID-representable synthetic events are relayed to that DriverKit extension and surfaced by macOS `IOHID`.

---

## Why a DriverKit Virtual HID Path?

Target applications on macOS inspect delivered `CGEvent` metadata (`f41` source PID, `f87` IOHID device ID, `f42` userData, `f45` stateID) at the application layer. Pure user-space `CGEvent` field spoofing is fragile and leaves event-layer artifacts and timing mismatches.

Skypro therefore routes HID-representable synthetic input through a virtual HID device, while being explicit about what still happens in user space:

1. **Intercept / Pass Through at User Space**: Three active `CGEventTap`s (HID head-insert, Session head-insert, AnnotatedSession tail-append) subscribe to mouse/keyboard/scroll/`SystemDefined` events, **including `kCGEventMouseMoved`**. The event-tap thread requests `QOS_CLASS_USER_INTERACTIVE` and `THREAD_TIME_CONSTRAINT_POLICY` as scheduling hints (not a hard real-time or core-pinning guarantee). HID-relayable synthetic events are dropped and queued for relay; physical events take an early fast path; Unicode/IME, `NX_SYSDEFINED`, and background-targeted keyboard events pass through after user-space field normalization.
2. **UUID-Isolated Root Bridge (`SkyproHIDBridge`)**: Installed under UUID-randomized `/Library/Application Support/<uuid>/<uuid>` and `/Library/LaunchDaemons/com.local.<uuid>.plist`, listening on an install-time randomized Unix socket (`/tmp/.<uuidv4>.sock`) with mode `0600`. The socket and the endpoint file are owned by the allowed console/login user (`--allow-uid`; otherwise non-root uses euid, root falls back to the `/dev/console` owner; when run as root with a non-zero allowed UID the bridge chowns both to that user). The endpoint file is created owner-only via an `O_EXCL` temp file + `rename`, and the bridge daemon log file is created `0600`. After `accept`, the bridge verifies the peer UID with `getpeereid` and rejects/logs any mismatch (even root unless the allowed UID is 0). Note that the install manifest remains at the fixed path `/Library/Preferences/com.skypro.app.plist` (`0644`), and per-user defaults / tester logs also use fixed locations.
3. **DriverKit Virtual HID Emission**: `SkyproHIDBridge` delivers HID reports to the Apple-notarized open-source **Karabiner-DriverKit-VirtualHIDDevice v9.0.0** DriverKit system extension (dext, a user-space extension — not a kext/kernel-resident driver). macOS `IOHID` then exposes the virtual device to applications and dispatches synthetic reports as hardware-like HID events.

---

## Behind-Window Mirroring & macOS 15+ Capture Compatibility

Skypro captures `sharingType = none` windows through the private SkyLight entry point `SLSCaptureWindowsContentsToRectWithOptions(cid, &windowID, 1, options, &image, bounds)` and renders the returned pixels in a `readOnly` mirror window directly below the protected window (`src/app/sd_skylight.m`, `src/app/sd_mirror.m`).

- **macOS 15+ (verified on macOS 15.8)**: passing `options = 0x4` returns an empty/transparent image (only faint window edges) for every window — normal or `sharingType = none` — so the mirror stayed blank and `screencapture` still could not see the protected window. Skypro now passes `options = 0x5` (`0x1 | 0x4`) on macOS 15+, which returns the real window pixels, including for `sharingType = none` targets.
- **macOS 13 / 14**: the implementation keeps the original `options = 0x4` path.
- **End-to-end check**: with an ordinary AppKit `sharingType = none` window on screen, enabling Skypro mirroring made both legacy `screencapture` and ScreenCaptureKit display capture show the mirrored window content; with mirroring disabled, the window was absent from those captures.

---

## Mandatory 3-Prerequisite Gate

Skypro refuses to unlock window mirroring or input protection until **all 3 prerequisites** are active:

1. **Screen Recording** — required for `SkyLight` behind-window pixel mirroring.
2. **Accessibility** — required for active `CGEventTap` interception/relay.
3. **Virtual HID Driver** — Karabiner DriverKit v9.0.0 installed, activated, and reporting both `kbd_ready = 1` and `pointing_ready = 1`.

If any prerequisite is revoked or the driver is uninstalled, Skypro immediately disables taps, clears all mirrors, and returns to the setup gate. After an uninstall, the gate stays force-locked until the VHID driver is observed unavailable and later ready again (reinstall/activation).

---

## Install & Uninstall

### Install
Click **One-Click Install** inside Skypro's onboarding gate, or run:
```bash
sudo ./scripts/install_vhid.sh
```
Then approve the extension in **System Settings → General → Login Items & Extensions → Driver Extensions**. **Disabling SIP is never required.**

The Karabiner pkg is accepted only after a pinned `SHA-256` check (`KARABINER_PKG_SHA256`) and `pkgutil --check-signature` verification for a **Developer ID Installer** signature from team **`G43BCU2T37`**; any mismatch or verification failure aborts the install. Release builds bundle the verified pkg inside `Skypro.app/Contents/Resources/` (fetched and verified at build time by CI); source builds fetch and verify it during `./build.sh` when no local pkg exists, and if no existing Karabiner installation is found and the installer has no bundled/local pkg, the installer downloads and verifies the pkg before installing. The source repository itself does not track `*.pkg`.

### Uninstall Skypro Components
Click **`⋯` → Uninstall Kernel Driver…** in the menu bar, or run:
```bash
sudo ./scripts/uninstall_vhid.sh
```
This reads the install-time UUID manifest and removes Skypro's UUID and legacy LaunchDaemons, UUID support/log directories, sockets, and bridge. It best-effort cleans per-user app logs and the `com.skypro.app` defaults domain. The shared **Karabiner-DriverKit-VirtualHIDDevice** driver is deactivated and its files/receipt removed **only if** the manifest's `SDInstallKarabinerPkgInstalled` is true (i.e., Skypro installed it); an existing standalone Karabiner installation, its files, and receipt are preserved, and the shared Karabiner daemon is not killed by process name. TCC Screen Recording/Accessibility authorization records are not cleared by the uninstaller (the app no longer calls `tccutil reset`), and the tester log directory `~/Library/Logs/SkyproTester/` is not removed by the uninstaller.

---

## Safety & Behavior Details

- **Physical Input Fast Path**: `kCGEventMouseMoved` is in the tap mask, so physical mouse moves do enter the callback; they take an early-return path with a few field reads/atomic loads (the code comments ~20ns, not a benchmark result). No "zero overhead" or per-event latency guarantee is claimed.
- **Instant Human Takeover**: Any real physical mouse click or pressing physical `Esc` triggers a virtual HID reset of buttons and keys.
- **Anti-Stick Watchdog**: Automatically releases held virtual mouse buttons after 1.5s idle and held virtual keys/modifiers after 3.0s idle.
- **Unicode / IME & `NX_SYSDEFINED`**: Multi-byte Unicode strings (Chinese/Emoji), `CGEventType 14` (`NX_SYSDEFINED`), and background-targeted (`PostToPid`) keyboard events cannot be represented as a single USB HID usage; they pass through after user-space field normalization (clearing `f41`/`f42`, setting `f45 = 1`, filling `f87` with a learned device ID, and setting mouse field `7 = 3`) so IME input is not broken.
- **Fail-Closed Relay**: When the VHID backend reports not ready, HID-relayable synthetic events are dropped instead of falling back to user-space event delivery; there is no Mode 1 fallback.
