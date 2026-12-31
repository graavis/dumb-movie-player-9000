#!/bin/bash
# Builds the app and packs it into a .dmg with a shortcut to Applications, in dist/.
set -euo pipefail
cd "$(dirname "$0")"
./build.sh
VERSION=$(plutil -extract CFBundleShortVersionString raw App/Info.plist)
DMG="dist/Dumb-Movie-Player-9000-$VERSION-mac-$(uname -m).dmg"
STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
chmod 755 "$STAGE"
ditto "Dumb Movie Player 9000.app" "$STAGE/Dumb Movie Player 9000.app"
ln -s /Applications "$STAGE/Applications"
mkdir -p dist; rm -f "$DMG"
hdiutil create -quiet -volname "Dumb Movie Player 9000" -srcfolder "$STAGE" -format UDZO "$DMG"
echo "Made $DMG"
