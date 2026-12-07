#!/bin/bash
# Archives the iOS app and uploads it to App Store Connect, where it appears in TestFlight
# after Apple's processing (usually 10-30 minutes).
#
# Needs: an App Store Connect app record for org.davemercer.CollimationBuddy, and Xcode signed in
# (Settings > Accounts) with an account that can upload for team 439DFSB44F.
#
# The build number is the date and time (e.g. 20261130.1905), so every upload is newer than the
# last. Set BUILD_NUMBER to override it, and MARKETING_VERSION in project.yml for the version.
set -euo pipefail
cd "$(dirname "$0")/.."

BUILD="${BUILD_NUMBER:-$(date +%Y%m%d.%H%M)}"
OUT=build/testflight
rm -rf "$OUT"
mkdir -p "$OUT"

xcodegen generate --quiet
echo "Archiving build $BUILD…"
xcodebuild archive \
    -scheme CollimationBuddy \
    -destination 'generic/platform=iOS' \
    -archivePath "$OUT/CollimationBuddy.xcarchive" \
    -allowProvisioningUpdates \
    CURRENT_PROJECT_VERSION="$BUILD" \
    | grep -E "error:|warning: |\*\* ARCHIVE" || true
test -d "$OUT/CollimationBuddy.xcarchive" || { echo "Archive failed"; exit 1; }

echo "Uploading to App Store Connect…"
xcodebuild -exportArchive \
    -archivePath "$OUT/CollimationBuddy.xcarchive" \
    -exportOptionsPlist Tools/ExportOptions-TestFlight.plist \
    -exportPath "$OUT/export" \
    -allowProvisioningUpdates
echo "Uploaded build $BUILD. It shows in TestFlight once App Store Connect has processed it."
