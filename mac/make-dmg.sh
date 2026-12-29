#!/bin/bash
# Builds the setup file: build/Dock-Wave-<version>-mac.dmg, holding the app and an Applications shortcut to drag it to.
# Works for Apple silicon and Intel. VERSION and SIGN work as in build.sh. Prints the file's SHA-256.
set -euo pipefail
cd "$(dirname "$0")"
UNIVERSAL=1 ./build.sh
# a setup file signed ad-hoc loses the app's permissions and is refused as an update, so it is only made when asked for
if [ "${SIGN:-}" != - ] && codesign -dv "build/Dock Wave.app" 2>&1 | grep "Signature=adhoc" >/dev/null; then
  echo "STOPPED: the app is not signed with the certificate (SIGN=- makes an ad-hoc setup file for testing)"; exit 1
fi
V=$(plutil -extract CFBundleShortVersionString raw "build/Dock Wave.app/Contents/Info.plist")
DMG="build/Dock-Wave-$V-mac.dmg"
T=$(mktemp -d); trap 'hdiutil detach "$T/disk" -quiet 2>/dev/null || true; rm -rf "$T"' EXIT
mkdir "$T/files" "$T/disk"
ditto "build/Dock Wave.app" "$T/files/Dock Wave.app"
ln -s /Applications "$T/files/Applications"
cp Resources/AppIcon.icns "$T/files/.VolumeIcon.icns"
hdiutil create -quiet -volname "Dock Wave $V" -srcfolder "$T/files" -fs HFS+ -format UDRW "$T/draft.dmg"
hdiutil attach -quiet -nobrowse -noautoopen -mountpoint "$T/disk" "$T/draft.dmg"
if xcrun -f SetFile >/dev/null 2>&1; then xcrun SetFile -a C "$T/disk"; fi     # shows the logo as the disk's icon
hdiutil detach -quiet "$T/disk"
rm -f "$DMG"
hdiutil convert -quiet "$T/draft.dmg" -format UDZO -imagekey zlib-level=9 -o "$DMG"
hdiutil verify -quiet "$DMG"
echo "setup file: $PWD/$DMG"
shasum -a 256 "$DMG" | cut -d' ' -f1
