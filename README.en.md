<div align="center">

<img src="docs/assets/logo.png" width="92" height="92" alt="Skypro Logo" />

# Skypro

**Prevent target apps from detecting AI Computer Use clicks & input on macOS — no dylib hooks, no process injection.**<br/>
*No dylib hooks · No process injection · SIP stays enabled · DriverKit virtual HID · Apple Silicon (`arm64`)*

[![macOS](https://img.shields.io/badge/macOS-13%20Ventura%20%7C%2014%20Sonoma%20%7C%2015%20Sequoia%2B-000000?logo=apple&logoColor=white)](#supported-macos--requirements)
[![Arch](https://img.shields.io/badge/Arch-Apple%20Silicon%20(arm64)-2563EB)](#supported-macos--requirements)
[![Input](https://img.shields.io/badge/Input-DriverKit%20Virtual%20HID-0D9488)](#architecture)
[![License](https://img.shields.io/badge/License-MIT-4F46E5)](LICENSE)

[简体中文](README.md) | **English**

</div>

---

## Architecture

![Skypro Architecture — Behind-Window Mirroring & DriverKit Virtual HID](docs/assets/architecture-exploded.webp)

- **Window Mirroring (Left)** — The background mirror thread requests `QOS_CLASS_UTILITY` QoS (a scheduling hint, not core pinning), scans `sharingType = none` windows, captures pixels via `SkyLight` (capture option `0x5` on macOS 15+, `0x4` on macOS 13/14; see [docs/KERNEL_VHID.md](docs/KERNEL_VHID.md)), and renders a click-through `readOnly` mirror directly underneath (`NSWindowBelow`). Hides instantly during drags; throttles in the background.
- **DriverKit Virtual HID (Right)** — Three active `CGEventTap`s (HID / Session / AnnotatedSession; the event mask **includes `MouseMoved`**; the thread uses `USER_INTERACTIVE` QoS plus a `thread_time_constraint_policy` scheduling hint, not a hard real-time or core-pinning guarantee) intercept synthetic mouse/keyboard events that can be represented as standard USB HID and relay them through `SkyproHIDBridge` to `Karabiner-DriverKit-VirtualHIDDevice v9.0.0`, a **DriverKit system extension (dext, a user-space extension — not a kext or kernel code)**, which macOS `IOHID` then surfaces as virtual hardware events. Physical hardware input takes an early fast path (code comment mentions ~20ns; no benchmark is claimed). Unicode/IME, `NX_SYSDEFINED`, and background-targeted keyboard events pass through and have fields normalized in user space.

---

## Key Features

- **Undetectable AI Computer Use (no dylib hooks / no process injection)** — Does not modify target apps, inject dylibs, or disable SIP; installs three active `CGEventTap`s (including `MouseMoved`) that intercept or pass through events, performing user-space field normalization on passthrough, Unicode/IME, `NX_SYSDEFINED`, and background-targeted paths. Synthetic input that maps to standard HID is relayed to the DriverKit virtual HID system extension (dext, user-space extension) and exposed by `IOHID`; protected windows are mirrored underneath via `SkyLight`.
- **DriverKit Virtual HID input** — Synthetic events are relayed by `SkyproHIDBridge` to the Karabiner DriverKit system extension and re-reported as virtual HID events visible to the system; this is not a kext. Events that cannot be expressed as standard HID (Unicode/IME, background-targeted keyboard events, etc.) still pass through with user-space field normalization.
- **Strict 3-Gate Lock** — Actively requests **Screen Recording**, **Accessibility**, and **Kernel Virtual HID** readiness on launch; stays locked until all three pass.
- **Key Runtime Path Randomization (not zero fixed paths)** — Runtime paths are randomized at install/first launch; the following fixed paths still exist: `/Library/Preferences/com.skypro.app.plist` (install manifest, `0644`), fixed Karabiner paths (e.g. `/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice`, `/Applications/.Karabiner-VirtualHIDDevice-Manager.app`), per-user `com.skypro.app` defaults, and `~/Library/Logs/SkyproTester/tester_events.log` (tester log).
  - Control socket: `$TMPDIR/<uuid>.sock` (`0600`, UUID generated once on first launch and persisted in user defaults; falls back to `/tmp/.<uuid>.sock` if `$TMPDIR` is too long)
  - Bridge socket: `/tmp/.<uuidv4>.sock` (`0600`, UUID randomized at install time); endpoint file `/Library/Application Support/<uuid>/.<uuid>` is also `0600`, created safely via an `O_EXCL` temp file + `rename`; both are owned by the allowed console/login user (the allowed UID comes from `--allow-uid`, otherwise euid for non-root or the `/dev/console` owner for root; when run as root with a non-zero allowed UID the bridge chowns to that user). After `accept`, the bridge verifies the peer UID with `getpeereid` and rejects/logs mismatches (root is also rejected unless the allowed UID is 0).
  - App logs: `~/Library/Logs/<uuid>/<uuid>.log` (`0700` / `0600`)
  - System support dir, LaunchDaemons & daemon logs: UUID-randomized at install time (support dir `755`, log dir `0700`; bridge log file created `0600`)
  - Tester log: `~/Library/Logs/SkyproTester/tester_events.log` (dir `0700` / file `0600`, `O_NOFOLLOW`, overridable via `SKYPRO_E2E_TARGET_LOG`; typed characters, input text, and mock messages are redacted in the log as `[REDACTED len=N]`)
- **Architecture**: **Swift (SwiftUI) + Objective-C/C Hybrid** — Native macOS SwiftUI frontend with System Settings docked drag-to-grant permission helper, paired with an `-O3` Objective-C/C engine optimized for real-time paths.
- **Verified Driver pkg & Component Uninstall** — Release builds bundle a verified pkg into `Skypro.app/Contents/Resources/` at build time; the repository does not track a `.pkg` (`.gitignore` ignores `*.pkg`). Build, CI, and install scripts all enforce `KARABINER_PKG_SHA256` plus `pkgutil --check-signature` (must contain a Developer ID Installer signature for team `G43BCU2T37`) before packaging or installing, aborting on failure; if no bundled/local pkg exists, build/install scripts download from GitHub and verify before use. Uninstall removes only Skypro's own UUID/legacy components and best-effort user residue (user log dir and `com.skypro.app` defaults); the shared Karabiner DriverKit driver is deactivated/removed only when the install manifest `SDInstallKarabinerPkgInstalled` is true (i.e., installed by Skypro), so an existing standalone Karabiner installation is preserved; TCC authorization records are not cleared by the uninstaller.
- **Built-In Test Panel** — Click **Test** in the Skypro popover to launch the embedded independent test window (single download, zero extra permissions): defaults to `sharingType = none` anti-screenshot and captures the exact clicking software name/PID + `f41 / f87 / f42 / f45` for instant before/after comparison; its log is stored at the private path above and redacts typed characters, input text, and mock messages.
- **Triple Anti-Stick Safety** — Physical click or `Esc` resets virtual HID immediately; idle watchdog auto-releases stuck buttons (1.5s) & keys (3.0s); clean reset on exit.

---

## Supported macOS & Requirements

| Item | Requirement |
|---|---|
| **macOS** | **macOS 13 Ventura, macOS 14 Sonoma, macOS 15 Sequoia+** |
| **Architecture** | **Apple Silicon (`arm64`)** — M1 / M2 / M3 / M4 |
| **SIP** | **Stays Enabled** (no SIP disable required) |
| **Permissions** | Screen Recording + Accessibility |
| **Driver extension** | [Karabiner-DriverKit-VirtualHIDDevice](https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice) v9.0.0 DriverKit system extension (dext, user-space extension; built-in one-click install & uninstall) |

---

## Quick Start

1. Download **`Skypro-v0.0.3-macOS-arm64.zip`** from [Releases](https://github.com/tu95/Skypro/releases), unzip, and drag to `/Applications`.
2. Launch `Skypro.app`, grant **Screen Recording** & **Accessibility**, and click **One-Click Install** for the DriverKit virtual HID driver extension.
3. Approve the driver in **System Settings → General → Login Items & Extensions → Driver Extensions**, then click **Test** in the panel to verify anti-screenshot and virtual HID before/after yourself.

Open-source builds default to ad-hoc signing (not notarized by Apple, not a Developer ID signature). If Gatekeeper warns:

```bash
xattr -cr /Applications/Skypro.app
```

### Uninstall Skypro Components

Open the Skypro panel and choose **`⋯` → Uninstall Kernel Driver…**, or run:

```bash
sudo /Applications/Skypro.app/Contents/Resources/uninstall_vhid.sh
```

Uninstall stops/removes Skypro's UUID and legacy LaunchDaemons, bridge binary, sockets, logs, and support directories, and best-effort cleans per-user log directories and `com.skypro.app` defaults. The shared Karabiner DriverKit driver is deactivated and removed only when the install manifest `SDInstallKarabinerPkgInstalled` is true (installed by Skypro); an existing standalone Karabiner installation and receipt are preserved. TCC Screen Recording/Accessibility authorization records are not cleared by the uninstaller (the app no longer calls `tccutil reset` either), and the tester log directory `~/Library/Logs/SkyproTester/` is also outside the uninstaller's cleanup scope.

---

## Build & Test

```bash
./build.sh        # Build all-in-one Skypro.app (with built-in test panel) & SkyproHIDBridge (downloads and verifies pkg if not bundled)
make test         # Keymap, Karabiner v9 loopback, randomized socket, 0600 permissions/--allow-uid checks, tester log privacy & classifier unit tests
make e2e          # 32-case live E2E suite (click "Test" in Skypro first; reads ~/Library/Logs/SkyproTester/tester_events.log unless SKYPRO_E2E_TARGET_LOG overrides it)
```

---

## Roadmap

- [x] **SwiftUI + ObjC/C Hybrid Architecture** — Native SwiftUI frontend + `-O3` C/Objective-C core engine.
- [x] **Build-Time Verified Driver Bundling** — Build/install enforce SHA-256 and Developer ID Installer verification; Release artifacts bundle the verified notarized pkg, and download+verify it when no bundled pkg is present.
- [ ] **First-Party DriverKit `.dext`** — Independent self-signed Skypro DriverKit system extension once Apple `com.apple.developer.driverkit.family.hid.virtual.device` entitlement is approved.

---

## Acknowledgments

Skypro's virtual HID pipeline bundles and builds upon **[Karabiner-DriverKit-VirtualHIDDevice](https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice)** (`v9.0.0`), an Apple-notarized open-source DriverKit virtual HID system extension (dext, user-space extension) created by **Fumihiko Takayama ([pqrs-org](https://github.com/pqrs-org))** and generously released into the public domain. Deep gratitude to the Karabiner-Elements project for making SIP-safe DriverKit virtual HID devices possible on modern macOS.

---

## Docs & License

- [Kernel Virtual HID Guide](docs/KERNEL_VHID.md) · [Control Socket RPC](docs/CONTROL_API.md)
- Offline by default: update checks are disabled unless you check manually or opt in to auto-check, which queries the GitHub Releases API; no telemetry or uploads. Source builds or an installer without a bundled driver package download and verify the pkg. Licensed under [MIT](LICENSE).
