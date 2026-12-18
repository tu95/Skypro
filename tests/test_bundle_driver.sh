#!/bin/bash
# Exercise the packaging step without building the app or fetching a driver.
set -euo pipefail
script="$(cd "$(dirname "$0")/.." && pwd)/scripts/bundle_driver.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
mkdir resources output
name=Karabiner-DriverKit-VirtualHIDDevice-9.0.0.pkg
export SKIP_BUNDLE_PKG=1
bash "$script" output
[[ ! -e "output/$name" ]]

# Use the real macOS verifier for the original regression.
touch "resources/$name"
if bash "$script" output; then exit 1; fi
[[ ! -e "output/$name" ]]
rm "resources/$name"

# Simulate interrupted transfers and signature failures deterministically.
curl() {
  touch requested
  printf '%s' "$payload" > "${!#}"
  [[ "$payload" != partial ]]
}
pkgutil() {
  [[ "$1" == --check-signature && "$(<"$2")" == signed ]]
}
export -f curl pkgutil
export SKIP_BUNDLE_PKG=0 payload
for payload in partial invalid; do
  if bash "$script" output; then exit 1; fi
  [[ -f requested && ! -e "resources/$name" && ! -e "output/$name" ]]
  ! compgen -G 'resources/.driver.*' || exit 1
  rm requested
done
payload=signed
bash "$script" output
cmp "resources/$name" "output/$name"
rm requested "output/$name"
bash "$script" output
[[ ! -e requested ]]
mv "resources/$name" .
rm "output/$name"
bash "$script" output
cmp "$name" "output/$name"
[[ ! -e requested ]]
echo 'Driver packaging tests passed.'
