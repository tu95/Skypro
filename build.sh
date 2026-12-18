#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"

# Pinned integrity + signing identity for the Karabiner-DriverKit-VirtualHIDDevice v9.0.0 package
# bundled offline. The GitHub raw URL is mutable; this SHA-256 and the Developer ID Installer team
# check in verify_karabiner_pkg() are the security boundary. When upgrading PKG_NAME, update BOTH
# constants together after verifying the new notarized package with shasum + pkgutil --check-signature.
KARABINER_PKG_SHA256="854caad5ccd5bbcd06614bb7421b2202f328816cc3a14cb0a7fbb80c680fcc24"
KARABINER_TEAM_ID="G43BCU2T37"

verify_karabiner_pkg() {
  local pkg="$1"
  if [[ ! -f "$pkg" ]]; then
    echo "ERROR: Karabiner driver package not found." >&2
    return 1
  fi
  local actual=""
  if ! actual="$(shasum -a 256 "$pkg" | awk '{print $1}')"; then
    echo "ERROR: failed to compute SHA-256 of Karabiner driver package." >&2
    return 1
  fi
  if [[ "$actual" != "$KARABINER_PKG_SHA256" ]]; then
    echo "ERROR: Karabiner driver package SHA-256 mismatch (expected ${KARABINER_PKG_SHA256}, got ${actual})." >&2
    return 1
  fi
  local sig=""
  if ! sig="$(pkgutil --check-signature "$pkg" 2>&1)"; then
    echo "ERROR: pkgutil --check-signature failed for Karabiner driver package." >&2
    printf '%s\n' "$sig" | grep -E 'Status:|Notarization:|Developer ID|TeamIdentifier' >&2 || true
    return 1
  fi
  if [[ "$sig" != *"Developer ID Installer"* || "$sig" != *"$KARABINER_TEAM_ID"* ]]; then
    echo "ERROR: Karabiner driver package is not signed by the expected Developer ID Installer (team ${KARABINER_TEAM_ID})." >&2
    printf '%s\n' "$sig" | grep -E 'Status:|Notarization:|Developer ID|TeamIdentifier' >&2 || true
    return 1
  fi
  return 0
}

APP="Skypro.app"
HELPER_TESTER="$APP/Contents/Helpers/SkyproTester.app"
OBJ_DIR=".build/obj"
MOD_DIR=".build/modcache"
rm -rf "$APP" SkyproTester.app SkyPro.app SkyproHIDBridge SkyProHIDBridge
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$APP/Contents/Helpers" \
         "$HELPER_TESTER/Contents/MacOS" "$HELPER_TESTER/Contents/Resources" \
         "$OBJ_DIR" "$MOD_DIR"
cp resources/Info.plist "$APP/Contents/Info.plist"
cp tester/resources/Info.plist "$HELPER_TESTER/Contents/Info.plist"

echo "[1/6] Compiling Objective-C/C real-time core engine (ARM64 -O3)..."
CORE_SRCS=(
  src/app/SkyProCoreBridge.m
  src/app/sd_state.m
  src/app/sd_skylight.m
  src/app/sd_mirror.m
  src/app/sd_vhid_client.m
  src/app/sd_hid_relay.m
  src/app/sd_event_tap.m
  src/app/sd_control_socket.m
  tests/sd_e2e_test.m
)

CORE_OBJS=()
for src in "${CORE_SRCS[@]}"; do
  base="$(basename "$src" .m)"
  obj="$OBJ_DIR/${base}.o"
  /usr/bin/clang -arch arm64 -fno-objc-arc -fblocks -O3 -mcpu=apple-m1 -mmacosx-version-min=13.0 \
    -Wall -Wextra -Wno-unused-function -Wno-deprecated-declarations \
    -Isrc/common -Isrc/app \
    -c "$src" -o "$obj"
  CORE_OBJS+=("$obj")
done

echo "[2/6] Compiling SwiftUI frontend & linking Skypro.app..."
swiftc -O -whole-module-optimization -swift-version 5 \
  -target arm64-apple-macos13.0 \
  -module-cache-path "$MOD_DIR" \
  -import-objc-header src/app/SkyProCoreBridge.h \
  -framework Cocoa \
  -framework SwiftUI \
  -framework QuartzCore \
  -framework ApplicationServices \
  -framework CoreGraphics \
  -framework IOKit \
  src/ui/Localization.swift \
  src/ui/PermissionDockHelper.swift \
  src/ui/SkyProViewModel.swift \
  src/ui/SkyProViews.swift \
  src/ui/SkyProAppDelegate.swift \
  src/ui/main.swift \
  "${CORE_OBJS[@]}" \
  -o "$APP/Contents/MacOS/Skypro"

echo "[3/6] Compiling SkyproHIDBridge (ARM64 -O3 Karabiner v9 root bridge)..."
/usr/bin/clang -arch arm64 -O3 -mcpu=apple-m1 -mmacosx-version-min=13.0 \
  -Wall -Wextra \
  -Isrc/common \
  -o SkyproHIDBridge src/bridge/SkyProHIDBridge.c
cp SkyproHIDBridge "$APP/Contents/MacOS/SkyproHIDBridge"
chmod +x SkyproHIDBridge "$APP/Contents/MacOS/SkyproHIDBridge"

echo "[4/6] Compiling embedded SkyproTester.app (built-in HID & anti-screenshot test panel)..."
swiftc -O -whole-module-optimization -swift-version 5 -warnings-as-errors \
  -target arm64-apple-macos13.0 \
  -module-cache-path "$MOD_DIR" \
  -framework Cocoa \
  -framework CoreGraphics \
  tester/src/ProcessResolver.swift \
  tester/src/EventModels.swift \
  tester/src/EventLogWriter.swift \
  tester/src/ClickTargetView.swift \
  tester/src/MainWindowController.swift \
  tester/src/main.swift \
  -o "$HELPER_TESTER/Contents/MacOS/SkyproTester"
chmod +x "$HELPER_TESTER/Contents/MacOS/SkyproTester"

echo "[5/6] Bundling resources & offline Karabiner VirtualHIDDevice pkg..."
if [[ -f "scripts/generate_icons.swift" ]]; then
  if [[ ! -f "resources/AppIcon.icns" || "${REGEN_ICON:-0}" == "1" ]]; then
    swift scripts/generate_icons.swift resources
    iconutil -c icns resources/AppIcon.iconset -o resources/AppIcon.icns
    rm -rf resources/AppIcon.iconset resources/preview_appicon.png resources/preview_menubar.png
  fi
fi
if [[ -f "resources/AppIcon.icns" ]]; then
  cp resources/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
  cp resources/AppIcon.icns "$HELPER_TESTER/Contents/Resources/AppIcon.icns"
fi
cp scripts/install_vhid.sh "$APP/Contents/Resources/install_vhid.sh"
cp scripts/uninstall_vhid.sh "$APP/Contents/Resources/uninstall_vhid.sh"
chmod +x "$APP/Contents/Resources/install_vhid.sh" "$APP/Contents/Resources/uninstall_vhid.sh"

PKG_NAME="Karabiner-DriverKit-VirtualHIDDevice-9.0.0.pkg"
PKG_SRC=""
PKG_DOWNLOAD_TMP=""
cleanup_pkg_tmp() {
  if [[ -n "${PKG_DOWNLOAD_TMP:-}" && -f "${PKG_DOWNLOAD_TMP:-}" ]]; then
    rm -f "$PKG_DOWNLOAD_TMP"
  fi
}
trap cleanup_pkg_tmp EXIT
if [[ -f "resources/$PKG_NAME" ]]; then
  PKG_SRC="resources/$PKG_NAME"
elif [[ -f "$PKG_NAME" ]]; then
  PKG_SRC="$PKG_NAME"
elif [[ "${SKIP_BUNDLE_PKG:-0}" != "1" ]]; then
  echo "Downloading notarized Karabiner driver package for offline bundling..."
  PKG_DOWNLOAD_TMP="$(mktemp "${TMPDIR:-/tmp}/skypro_karabiner_pkg.XXXXXX")"
  curl -fsSL --retry 3 "https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice/raw/main/dist/$PKG_NAME" -o "$PKG_DOWNLOAD_TMP"
  PKG_SRC="$PKG_DOWNLOAD_TMP"
fi
if [[ -n "$PKG_SRC" && -f "$PKG_SRC" ]]; then
  if ! verify_karabiner_pkg "$PKG_SRC"; then
    if [[ -n "$PKG_DOWNLOAD_TMP" ]]; then
      rm -f "$PKG_DOWNLOAD_TMP"
      PKG_DOWNLOAD_TMP=""
    fi
    echo "ERROR: refusing to bundle unverified Karabiner driver package." >&2
    exit 1
  fi
  if [[ -n "$PKG_DOWNLOAD_TMP" ]]; then
    mv "$PKG_DOWNLOAD_TMP" "resources/$PKG_NAME"
    PKG_DOWNLOAD_TMP=""
    PKG_SRC="resources/$PKG_NAME"
  fi
  cp "$PKG_SRC" "$APP/Contents/Resources/$PKG_NAME"
  echo "Bundled verified offline Karabiner driver package into app resources."
fi

echo "[6/6] Signing..."
# Open-source builds default to anonymous ad-hoc signing (-) so ZERO personal
# certificate/name/TeamID metadata is embedded. Pass CODESIGN_ID="..." explicitly to sign with Developer ID.
CODESIGN_ID="${CODESIGN_ID:-}"
if [[ -n "$CODESIGN_ID" && "$CODESIGN_ID" != "-" ]] && security find-identity -v -p codesigning 2>/dev/null | grep -qF "$CODESIGN_ID"; then
  echo "Signing with explicit identity: $CODESIGN_ID"
  codesign -f -s "$CODESIGN_ID" --options runtime SkyproHIDBridge
  codesign -f -s "$CODESIGN_ID" --options runtime "$APP/Contents/MacOS/SkyproHIDBridge"
  codesign -f -s "$CODESIGN_ID" --options runtime "$HELPER_TESTER"
  codesign -f -s "$CODESIGN_ID" --options runtime "$APP"
  codesign --verify --deep --strict --verbose=2 "$APP"
else
  echo "Using anonymous ad-hoc codesign (-)"
  codesign -f -s - SkyproHIDBridge
  codesign -f -s - "$APP/Contents/MacOS/SkyproHIDBridge"
  codesign -f -s - "$HELPER_TESTER"
  codesign -f -s - "$APP"
fi

echo "Built: $(pwd)/$APP (with built-in test panel) and $(pwd)/SkyproHIDBridge"
