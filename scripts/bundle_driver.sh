#!/bin/bash
# Run from the repository root, before signing the app.
set -euo pipefail

destination=${1:?Missing app resources directory}
name=Karabiner-DriverKit-VirtualHIDDevice-9.0.0.pkg
cache="resources/$name"

verify() {
  if ! pkgutil --check-signature "$1"; then
    echo "Driver signature check failed: $1. Remove or replace the invalid package and retry." >&2
    exit 1
  fi
}

source_pkg="$cache"
if [[ -f "$cache" ]]; then
  verify "$cache"
elif [[ -f "$name" ]]; then
  source_pkg="$name"
  verify "$source_pkg"
elif [[ "${SKIP_BUNDLE_PKG:-0}" == 1 ]]; then
  exit 0
else
  # Keep incomplete downloads out of the cache, including on interruption.
  tmp=$(mktemp -d resources/.driver.XXXXXX)
  trap 'rm -rf "$tmp"' EXIT
  curl -fL --retry 3 "https://github.com/pqrs-org/Karabiner-DriverKit-VirtualHIDDevice/raw/main/dist/$name" -o "$tmp/$name"
  verify "$tmp/$name"
  mv "$tmp/$name" "$cache"
fi

cp "$source_pkg" "$destination/$name"
echo "Bundled offline driver: $destination/$name"
