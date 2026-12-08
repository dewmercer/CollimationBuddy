#!/bin/bash
# Renders the app icons and installs them into the iOS and macOS asset catalogs.
set -euo pipefail
cd "$(dirname "$0")/.."
tmp=$(mktemp -d)
swift -O Tools/RenderAppIcon.swift "$tmp"
ios=CollimationBuddy/Assets.xcassets/AppIcon.appiconset
mac=CollimationBuddyMac/Assets.xcassets/AppIcon.appiconset
cp "$tmp/icon-ios.png" "$ios/AppIcon.png"
cp "$tmp/icon-ios-dark.png" "$ios/AppIcon-Dark.png"
cp "$tmp/icon-ios-tinted.png" "$ios/AppIcon-Tinted.png"
cp "$tmp/icon-mac-512.png" "$mac/AppIcon-512.png"
cp "$tmp/icon-mac-1024.png" "$mac/AppIcon-512@2x.png"
# The Mac App Store wants every size of the icon; scale the smaller ones from the 1024 render.
for size in 16 32 128 256; do
    sips -z $size $size "$tmp/icon-mac-1024.png" --out "$mac/AppIcon-$size.png" >/dev/null
    sips -z $((size * 2)) $((size * 2)) "$tmp/icon-mac-1024.png" --out "$mac/AppIcon-$size@2x.png" >/dev/null
done
rm -rf "$tmp"
echo "Icons updated."
