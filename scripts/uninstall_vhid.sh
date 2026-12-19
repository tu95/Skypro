#!/bin/bash
# uninstall_vhid.sh — Complete one-click uninstaller for Skypro Kernel Virtual HID & UUID LaunchDaemons
# Usage: sudo ./scripts/uninstall_vhid.sh [--skip-deactivate]
set -euo pipefail

SKIP_DEACTIVATE=0
for arg in "$@"; do
  if [[ "$arg" == "--skip-deactivate" ]]; then
    SKIP_DEACTIVATE=1
  fi
done

if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run with sudo: sudo $0"
  exit 1
fi

KARABINER_MGR="/Applications/.Karabiner-VirtualHIDDevice-Manager.app/Contents/MacOS/Karabiner-VirtualHIDDevice-Manager"
MANIFEST_PLIST="/Library/Preferences/com.skypro.app.plist"

read_pref() {
  if [[ -f "$MANIFEST_PLIST" ]]; then
    /usr/libexec/PlistBuddy -c "Print :$1" "$MANIFEST_PLIST" 2>/dev/null || true
  fi
}

echo "=== [1/4] Deactivating Karabiner DriverKit system extension ==="
if [[ "$SKIP_DEACTIVATE" -eq 0 && -x "$KARABINER_MGR" ]]; then
  CONSOLE_USER="$(stat -f%Su /dev/console 2>/dev/null || true)"
  if [[ -n "$CONSOLE_USER" && "$CONSOLE_USER" != "root" && "$CONSOLE_USER" != "loginwindow" ]]; then
    CONSOLE_UID="$(id -u "$CONSOLE_USER" 2>/dev/null || true)"
    if [[ -n "$CONSOLE_UID" ]]; then
      launchctl asuser "$CONSOLE_UID" "$KARABINER_MGR" deactivate 2>/dev/null || "$KARABINER_MGR" deactivate || true
    else
      "$KARABINER_MGR" deactivate || true
    fi
  else
    "$KARABINER_MGR" deactivate || true
  fi
  sleep 1
fi

echo "=== [2/4] Stopping and removing UUID & legacy LaunchDaemons ==="
UUID_BPLIST="$(read_pref SDInstallBridgePlist)"
UUID_KPLIST="$(read_pref SDInstallKarabinerPlist)"
UUID_SUPPORT="$(read_pref SDInstallSupportDir)"
UUID_LOG="$(read_pref SDInstallLogDir)"
UUID_EP="$(read_pref SDInstallEndpointFile)"

for plist in \
  "$UUID_BPLIST" \
  "$UUID_KPLIST" \
  "/Library/LaunchDaemons/com.skypro.hidbridge.plist" \
  "/Library/LaunchDaemons/com.skypro.karabiner-vhid-daemon.plist" \
  "/Library/LaunchDaemons/com.skydriver.hidbridge.plist" \
  "/Library/LaunchDaemons/com.skydriver.karabiner-vhid-daemon.plist"; do
  if [[ -n "$plist" && -f "$plist" ]]; then
    launchctl bootout system "$plist" 2>/dev/null || true
    rm -f "$plist"
  fi
done
pkill -x SkyproHIDBridge 2>/dev/null || true
pkill -x SkyProHIDBridge 2>/dev/null || true
pkill -x SkyDriverHIDBridge 2>/dev/null || true
pkill -x Karabiner-VirtualHIDDevice-Daemon 2>/dev/null || true

echo "=== [3/4] Removing UUID support directories, randomized sockets, and logs ==="
for ep in \
  "$UUID_EP" \
  "/Library/Application Support/SkyPro/.vhid_endpoint" \
  "/Library/Application Support/SkyDriver/.vhid_endpoint"; do
  if [[ -n "$ep" && -f "$ep" ]]; then
    SOCK_PATH="$(tr -d '\r\n' < "$ep" 2>/dev/null || true)"
    if [[ "$SOCK_PATH" == /tmp/.*.sock ]]; then
      rm -f "$SOCK_PATH"
    fi
  fi
done

if [[ -n "$UUID_SUPPORT" && "$UUID_SUPPORT" == "/Library/Application Support/"* && "$UUID_SUPPORT" != "/Library/Application Support/" ]]; then
  pkill -f "$UUID_SUPPORT" 2>/dev/null || true
  rm -rf "$UUID_SUPPORT"
fi
if [[ -n "$UUID_LOG" && "$UUID_LOG" == "/Library/Logs/"* && "$UUID_LOG" != "/Library/Logs/" ]]; then
  rm -rf "$UUID_LOG"
fi
rm -f "$MANIFEST_PLIST"
rm -f /tmp/skydriver_vhid.sock /tmp/skydriver_hidbridge*.log /tmp/karabiner_vhid_daemon*.log
rm -rf "/Library/Application Support/SkyPro" "/Library/Logs/SkyPro"
rm -rf "/Library/Application Support/SkyDriver" "/Library/Logs/SkyDriver"

echo "=== [4/4] Removing Karabiner-DriverKit-VirtualHIDDevice files & receipt ==="
KARABINER_UNINSTALL="/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice/scripts/uninstall/remove_files.sh"
cleanup_failed=0
if [[ -x "$KARABINER_UNINSTALL" ]] && ! "$KARABINER_UNINSTALL"; then
  echo "Karabiner file removal failed; continuing cleanup." >&2
  cleanup_failed=1
fi
rm -rf "/Applications/.Karabiner-VirtualHIDDevice-Manager.app"
rm -rf "/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice"

# The vendor uninstaller may already have removed the receipt.
receipt="org.pqrs.Karabiner-DriverKit-VirtualHIDDevice"
if ! receipts="$(pkgutil --pkgs)"; then
  echo "Could not check installed package receipts." >&2
  cleanup_failed=1
elif grep -Fxq "$receipt" <<< "$receipts" && ! pkgutil --forget "$receipt"; then
  echo "Could not forget package receipt: $receipt" >&2
  cleanup_failed=1
fi

if [[ "$cleanup_failed" -ne 0 ]]; then
  exit 1
fi

echo "=== Kernel Virtual HID & all UUID runtime files completely uninstalled ==="
