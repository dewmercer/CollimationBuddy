#!/bin/bash
# Tools/testflight.sh
#
# Purpose:
#   Archives the apps and uploads them to App Store Connect, where they appear in TestFlight
#   after Apple's processing (usually 10-30 minutes).
#
#     Tools/testflight.sh          # iOS app (iPhone and iPad)
#     Tools/testflight.sh mac      # macOS app
#     Tools/testflight.sh all      # both
#
#   Needs: the App Store Connect app record for org.davemercer.CollimationBuddy with both the iOS
#   and macOS platforms (the apps share the bundle ID), and Xcode signed in (Settings > Accounts) with an
#   account that can upload for team 439DFSB44F.
#
#   The build number is the date and time (e.g. 20261130.1905), so every upload is newer than the
#   last. Set BUILD_NUMBER to override it, and MARKETING_VERSION in project.yml for the version.
#   Set ARCHIVE_ONLY=1 to archive (and check signing) without uploading.
#
# Copyright (c) 2026 David Mercer
# SPDX-License-Identifier: MIT
set -euo pipefail
cd "$(dirname "$0")/.."

# The platforms to archive: ios, mac or both.
case "${1:-ios}" in
    ios) platforms=(ios) ;;
    mac) platforms=(mac) ;;
    all) platforms=(ios mac) ;;
    *) echo "usage: $0 [ios|mac|all]"; exit 2 ;;
esac

# The build number: numbers separated by dots, higher than that of the last upload.
BUILD="${BUILD_NUMBER:-$(date +%Y%m%d.%H%M)}"
# Folder for the archives and exports, emptied first.
OUT=build/testflight
rm -rf "$OUT"
mkdir -p "$OUT"
xcodegen generate --quiet

for platform in "${platforms[@]}"; do
    if [ "$platform" = ios ]; then
        scheme=CollimationBuddy; destination='generic/platform=iOS'
    else
        scheme=CollimationBuddyMac; destination='generic/platform=macOS'
    fi
    archive="$OUT/${scheme}.xcarchive"

    echo "Archiving ${scheme} build ${BUILD}…"
    xcodebuild archive \
        -scheme "$scheme" \
        -configuration Release \
        -destination "$destination" \
        -archivePath "$archive" \
        -allowProvisioningUpdates \
        CURRENT_PROJECT_VERSION="$BUILD" \
        | grep -E "error:|warning: |\*\* ARCHIVE" || true
    test -d "$archive" || { echo "Archive of ${scheme} failed"; exit 1; }

    if [ -n "${ARCHIVE_ONLY:-}" ]; then
        echo "Archived ${archive} (not uploaded)."
        continue
    fi
    echo "Uploading ${scheme} to App Store Connect…"
    xcodebuild -exportArchive \
        -archivePath "$archive" \
        -exportOptionsPlist Tools/ExportOptions-TestFlight.plist \
        -exportPath "$OUT/export-${platform}" \
        -allowProvisioningUpdates
    echo "Uploaded ${scheme} build ${BUILD}. It shows in TestFlight once App Store Connect has processed it."
done
