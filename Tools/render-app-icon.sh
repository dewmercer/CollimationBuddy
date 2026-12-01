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
rm -rf "$tmp"
echo "Icons updated."
