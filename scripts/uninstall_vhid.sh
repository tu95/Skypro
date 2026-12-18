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

is_truthy() {
  case "${1:-}" in
    true|TRUE|1|YES|yes) return 0 ;;
    *) return 1 ;;
  esac
}

# Strictly validate endpoint file content: only "/tmp/.<uuidv4>.sock" is accepted.
# The endpoint file is writable by the allowed non-root uid, so its content is
# untrusted; a loose /tmp/.*.sock glob could also match paths containing "/" or "..".
is_valid_bridge_sock_path() {
  local p="${1:-}"
  [[ ${#p} -eq 47 && "$p" == /tmp/.* && "$p" == *.sock ]] || return 1
  local re='^/tmp/\.[0123456789abcdef]{8}-[0123456789abcdef]{4}-4[0123456789abcdef]{3}-[89ab][0123456789abcdef]{3}-[0123456789abcdef]{12}\.sock$'
  [[ "$p" =~ $re ]]
}

# Read the install manifest once, before any manifest/plist/module cleanup removes it.
UUID_BPLIST="$(read_pref SDInstallBridgePlist)"
UUID_KPLIST="$(read_pref SDInstallKarabinerPlist)"
UUID_SUPPORT="$(read_pref SDInstallSupportDir)"
UUID_LOG="$(read_pref SDInstallLogDir)"
UUID_EP="$(read_pref SDInstallEndpointFile)"
UUID_KARABINER_PKG_INSTALLED="$(read_pref SDInstallKarabinerPkgInstalled)"

echo "=== [1/5] Deactivating Karabiner DriverKit system extension ==="
if ! is_truthy "$UUID_KARABINER_PKG_INSTALLED"; then
  echo "Karabiner driver package was not installed by Skypro; leaving any existing extension untouched."
elif [[ "$SKIP_DEACTIVATE" -eq 0 && -x "$KARABINER_MGR" ]]; then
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

echo "=== [2/5] Stopping and removing UUID & legacy LaunchDaemons ==="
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
# Do NOT kill the shared Karabiner daemon by name here: an unrelated Karabiner installation may
# own that process. Skypro's own UUID LaunchDaemon was already stopped via launchctl bootout above.

echo "=== [3/5] Removing UUID support directories, randomized sockets, and logs ==="
for ep in \
  "$UUID_EP" \
  "/Library/Application Support/SkyPro/.vhid_endpoint" \
  "/Library/Application Support/SkyDriver/.vhid_endpoint"; do
  if [[ -n "$ep" && -f "$ep" ]]; then
    SOCK_PATH="$(tr -d '[:space:]' < "$ep" 2>/dev/null || true)"
    if is_valid_bridge_sock_path "$SOCK_PATH"; then
      rm -f -- "$SOCK_PATH" 2>/dev/null || true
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

# Clean per-user app residue (log dir keyed by SDLogDirUUID in ~/Library/Preferences/com.skypro.app.plist
# plus the com.skypro.app defaults domain). Best-effort only: never abort the uninstall on failure.
cleanup_user_residue() {
  local user="$1"
  [[ -n "$user" && "$user" != "root" && "$user" != "loginwindow" ]] || return 0
  id "$user" >/dev/null 2>&1 || return 0

  local home=""
  home="$(dscl . -read "/Users/${user}" NFSHomeDirectory 2>/dev/null | awk '{print $2}' || true)"
  if [[ -z "$home" || "$home" != /* ]]; then
    home="/Users/${user}"
  fi
  home="${home%/}"
  [[ -n "$home" && "$home" != "/" ]] || return 0

  local log_uuid=""
  log_uuid="$(sudo -u "$user" /usr/bin/defaults read com.skypro.app SDLogDirUUID 2>/dev/null || true)"
  log_uuid="$(printf '%s' "$log_uuid" | tr -d '[:space:]"')"
  if [[ -z "$log_uuid" && -f "${home}/Library/Preferences/com.skypro.app.plist" ]]; then
    log_uuid="$(/usr/libexec/PlistBuddy -c 'Print :SDLogDirUUID' "${home}/Library/Preferences/com.skypro.app.plist" 2>/dev/null || true)"
    log_uuid="$(printf '%s' "$log_uuid" | tr -d '[:space:]"')"
  fi
  # Only accept a safe UUID-shaped directory component (no slashes / traversal).
  if [[ "$log_uuid" =~ ^[A-Za-z0-9-]{16,64}$ ]]; then
    local log_dir="${home}/Library/Logs/${log_uuid}"
    if [[ -d "$log_dir" ]]; then
      rm -rf "$log_dir" 2>/dev/null || true
      echo "Removed per-user app log directory for ${user}."
    fi
  fi

  # Keys used in this domain: SDLogDirUUID, SDLogFileUUID, SDControlSocketUUID, SDControlSocketPath,
  # SDMirrorEnabled, SDInputMode, SDAutoCheckUpdates, SDLanguageSetting.
  if sudo -u "$user" /usr/bin/defaults delete com.skypro.app >/dev/null 2>&1; then
    echo "Removed per-user com.skypro.app preferences for ${user}."
  elif [[ -f "${home}/Library/Preferences/com.skypro.app.plist" ]]; then
    rm -f "${home}/Library/Preferences/com.skypro.app.plist" 2>/dev/null || true
  fi
}

echo "=== [4/5] Removing per-user app logs & preferences ==="
CLEANED_USERS=" "
for candidate_user in \
  "${SUDO_USER:-}" \
  "$(stat -f%Su /dev/console 2>/dev/null || true)"; do
  [[ -n "$candidate_user" && "$candidate_user" != "root" && "$candidate_user" != "loginwindow" ]] || continue
  case "$CLEANED_USERS" in
    *" ${candidate_user} "*) continue ;;
  esac
  CLEANED_USERS="${CLEANED_USERS}${candidate_user} "
  cleanup_user_residue "$candidate_user"
done

echo "=== [5/5] Removing Karabiner-DriverKit-VirtualHIDDevice files & receipt ==="
if is_truthy "$UUID_KARABINER_PKG_INSTALLED"; then
  KARABINER_UNINSTALL="/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice/scripts/uninstall/remove_files.sh"
  if [[ -x "$KARABINER_UNINSTALL" ]]; then
    "$KARABINER_UNINSTALL" || true
  fi
  rm -rf "/Applications/.Karabiner-VirtualHIDDevice-Manager.app"
  rm -rf "/Library/Application Support/org.pqrs/Karabiner-DriverKit-VirtualHIDDevice"
  pkgutil --forget org.pqrs.Karabiner-DriverKit-VirtualHIDDevice 2>/dev/null || true
  echo "Removed Karabiner-DriverKit-VirtualHIDDevice installed by Skypro."
else
  echo "Karabiner-DriverKit-VirtualHIDDevice was not installed by Skypro; leaving existing installation and receipt intact."
fi

echo "=== Kernel Virtual HID & all UUID runtime files completely uninstalled ==="
