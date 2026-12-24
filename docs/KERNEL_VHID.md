# Skypro · Kernel Virtual HID Architecture

Skypro uses **pure Kernel Virtual HID** on Apple Silicon macOS so synthetic input is generated natively inside the kernel rather than via fragile user-space `CGEvent` spoofing.

---

## Why Kernel Virtual HID Only?

Target applications on macOS inspect delivered `CGEvent` metadata (`f41` source PID, `f87` IOHID device ID, `f42` userData, `f45` stateID) at the application layer. Rewriting fields in user-space event taps still leaves event-layer artifacts and timing mismatches.

Skypro goes **one full architectural layer deeper**:

1. **Intercept & Drop Early**: A P-Core Mach real-time `CGEventTap` pipeline intercepts synthetic mouse/keyboard events before WindowServer commits them.
2. **UUID-Isolated Root Bridge (`SkyproHIDBridge`)**: Installed under UUID-randomized `/Library/Application Support/<uuid>/<uuid>` and `/Library/LaunchDaemons/com.local.<uuid>.plist`, listening on an install-time randomized Unix socket (`/tmp/.<uuidv4>.sock`).
3. **Kernel IOHID Emission**: `SkyproHIDBridge` delivers the reports to the Apple-notarized open-source **Karabiner-DriverKit-VirtualHIDDevice v9.0.0** DriverKit system extension. macOS `IOHID` natively synthesizes genuine hardware events from the kernel layer upward.

---

## Mandatory 3-Prerequisite Gate

Skypro refuses to unlock window mirroring or input protection until **all 3 prerequisites** are active:

1. **Screen Recording** — required for `SkyLight` behind-window pixel mirroring.
2. **Accessibility** — required for P-Core real-time `CGEventTap` interception.
3. **Kernel Virtual HID Driver** — Karabiner DriverKit v9.0.0 installed, activated, and reporting both `kbd_ready = 1` and `pointing_ready = 1`.

If any prerequisite is revoked or the driver is uninstalled, Skypro immediately disables taps, clears all mirrors, and returns to the setup gate.

---

## One-Click Install & Complete Uninstall

### Install
Click **One-Click Install** inside Skypro's onboarding gate, or run:
```bash
sudo ./scripts/install_vhid.sh
```
Then approve the extension in **System Settings → General → Login Items & Extensions → Driver Extensions**. **Disabling SIP is never required.**

### Complete Uninstall
Click **One-Click Uninstall Kernel Virtual HID Driver…** in the menu bar or `···` menu, or run:
```bash
sudo ./scripts/uninstall_vhid.sh
```
This cleanly deactivates the DriverKit system extension, reads the install-time UUID manifest, unloads and deletes all UUID LaunchDaemons, removes the UUID support & log directories and Karabiner DriverKit files, and forgets the installer receipt.

---

## Safety Mechanisms

- **Zero 200Hz+ Pointer Overhead**: Physical `kCGEventMouseMoved` events are not intercepted during normal operation.
- **Instant Human Takeover**: Any real physical mouse click or pressing physical `Esc` immediately resets virtual HID buttons and keys.
- **Anti-Stick Watchdog**: Automatically releases held virtual mouse buttons after 1.5s idle and held virtual keys/modifiers after 3.0s idle.
- **Unicode / IME & `NX_SYSDEFINED`**: Pure multi-byte Unicode strings (Chinese/Emoji) and `CGEventType 14` events that cannot be expressed as a single USB HID usage code pass through cleanly without breaking IME input.

---

## Windows Dual-Backend Kernel Virtual HID

Windows mirrors the exact same architectural layering in [`windows/src/Skypro.Core/Vhid/`](../windows/src/Skypro.Core/Vhid/) without requiring `testsigning` or disabling Secure Boot:

1. **Intercept & Relay (`InputRelayEngine.cs`)**: Dedicated high-priority thread installing **both** `WH_MOUSE_LL` and `WH_KEYBOARD_LL` (atomic rollback if either fails). Physical events take the immediate `CallNextHookEx` fast path; system media/volume/brightness keys and `VK_PACKET` Unicode IME events always pass through untouched.
2. **UUID-Isolated Local Bridge (`SkyproHIDBridge.exe` / `VhidBridgeServer.cs`)**: Listens on `\\.\pipe\skypro-vhid-<uuid>` with a kernel SDDL DACL (`LocalSystem` + current user SID only) and `PIPE_REJECT_REMOTE_CLIENTS`. Uses the exact wire ABI from `sd_vhid_proto.h` (`VhidBridgeRequest` = 76 bytes, `VhidBridgeReply` = 32 bytes).
3. **Dual Kernel Backends (`IVhidBackend`)**:
   - **Default (Signed)**: **Interception** kernel filter driver (`keyboard.sys` / `mouse.sys`) loaded dynamically from `interception.dll` — runs on Secure Boot systems with zero test signing.
   - **Future Native Roadmap**: Microsoft **Virtual HID Framework (`vhf.sys`)** KMDF reference driver scaffold in [`windows/driver/`](../windows/driver/) (`\\.\SkyproVhid`), auto-preferred by `VhidBridgeServer.CreateDefaultBackend` once EV/WHQL-signed and installed.
4. **Triple Anti-Stick & No-False-Kills Safety**:
   - Any real physical mouse click or `Esc` triggers instant reset of held virtual buttons/keys.
   - Idle watchdog auto-releases held mouse buttons after **1.5s** and held keys/modifiers after **3.0s**.
   - Unready/offline driver never swallows events; `ForceLockStateMachine` keeps protection locked until a fresh probe confirms readiness.
   - Manifest-aware [`install_vhid.ps1`](../windows/scripts/install_vhid.ps1) / [`uninstall_vhid.ps1`](../windows/scripts/uninstall_vhid.ps1) enforce SHA-256 verification and never remove a user's pre-existing standalone Interception installation.
