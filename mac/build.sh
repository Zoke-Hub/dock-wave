#!/bin/bash
# Builds Dock Wave.app into ./build (Command Line Tools are enough; no Xcode needed).
# Stops on any error, so a failed build never leaves an old app running unnoticed.
#   UNIVERSAL=1   for Apple silicon and Intel (make-dmg.sh uses it); without it, this Mac's own kind only
#   VERSION=x.y.z overrides the version in Resources/Info.plist (for testing an update)
#   SIGN=<name or SHA-1 of a certificate>; without it, or when it isn't on this Mac, the app is signed ad-hoc
set -euo pipefail
cd "$(dirname "$0")"
APP="build/Dock Wave.app"; OUT="build/new.app"

compile() { # <log> <options...>
  local log=$1; shift
  if ! swift build -c release "$@" > "$log" 2>&1; then
    sed 's/\x1b\[[0-9;]*m//g' "$log" | grep -E "error:" | grep -v "SwiftCompile normal" | head -20
    echo "BUILD FAILED"; return 1
  fi
}
rm -rf "$OUT"; mkdir -p "$OUT/Contents/MacOS" "$OUT/Contents/Resources"
if [ "${UNIVERSAL:-}" = 1 ]; then
  ARM=(--triple arm64-apple-macosx14.2 --scratch-path .build/arm); X86=(--triple x86_64-apple-macosx14.2 --scratch-path .build/intel)
  mkdir -p .build
  compile .build/arm.log "${ARM[@]}" & A=$!
  compile .build/intel.log "${X86[@]}" & B=$!
  wait $A; wait $B
  lipo -create "$(swift build -c release "${ARM[@]}" --show-bin-path)/DockPulse" "$(swift build -c release "${X86[@]}" --show-bin-path)/DockPulse" -output "$OUT/Contents/MacOS/DockPulse"
else
  compile .build-log.txt
  cp "$(swift build -c release --show-bin-path)/DockPulse" "$OUT/Contents/MacOS/DockPulse"
fi
cp Resources/Info.plist "$OUT/Contents/Info.plist"
cp Resources/AppIcon.icns Resources/MenuIcon.png Resources/MenuIcon@2x.png "$OUT/Contents/Resources/"
if [ -n "${VERSION:-}" ]; then
  IFS=. read -r a b c <<< "$VERSION"
  plutil -replace CFBundleShortVersionString -string "$VERSION" "$OUT/Contents/Info.plist"
  plutil -replace CFBundleVersion -string "$((a * 10000 + b * 100 + c))" "$OUT/Contents/Info.plist"
fi
# the same certificate every time: macOS then keeps the app's permissions, and updates can check who made them
CERT="${SIGN:-D063D6BBED3875084C445FAE2159CD4B04749EBB}"
# (the whole list is read first: piped into grep -q, the check failed at random and the app came out ad-hoc)
CERTS=$(security find-certificate -a -Z 2>/dev/null || true)
if [[ "$CERTS" != *"$CERT"* ]]; then
  CERT=-; echo "note: signing certificate not on this Mac, so signed ad-hoc (updates will refuse this copy)"
fi
codesign --force --sign "$CERT" --identifier com.zoke.dockpulse "$OUT" 2>/dev/null || { echo "SIGNING FAILED"; exit 1; }
codesign --verify --strict "$OUT"
rm -rf "$APP"; mv "$OUT" "$APP"
echo "built: $PWD/$APP"
