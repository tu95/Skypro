# Skypro Native Windows VHF Driver (Reference Scaffold)

This directory contains the KMDF + Microsoft **Virtual HID Framework (`vhf.sys`)** reference driver for Skypro on Windows, mirroring the macOS roadmap of migrating to a standalone self-authored DriverKit `.dext`.

## Status
- **Default Runtime Backend**: Signed **Interception** kernel filter driver (no test signing, Secure Boot stays ON).
- **Future Native Backend**: `skypro_vhid.sys` (source provided here; `NativeVhfBackend.cs` automatically activates `\\.\SkyproVhid` once installed).

## Building (Requires Windows Driver Kit)
1. Install Visual Studio 2022 + **WDK for Windows 11**.
2. Create a KMDF Empty Driver project targeting `x64`, link `vhfkm.lib`, and add `skypro_vhid.c`, `skypro_vhid_ioctl.h`, and `skypro_vhid.inf`.
3. Sign with an **EV Code Signing certificate** and submit through Microsoft Hardware Dev Center for **Attestation / WHQL** signing so Secure Boot systems load it without `testsigning`.

## IOCTL Contract
`skypro_vhid_ioctl.h` matches `windows/src/Skypro.Core/Vhid/NativeVhfBackend.cs`:
- `IOCTL_SKYPRO_VHID_STATUS` (`0x00222000`)
- `IOCTL_SKYPRO_VHID_SUBMIT_POINTING` (`0x00222004`)
- `IOCTL_SKYPRO_VHID_SUBMIT_KEYBOARD` (`0x00222008`)
- `IOCTL_SKYPRO_VHID_RESET` (`0x0022200C`)
