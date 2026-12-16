#!/bin/bash
# .github/scripts/select-xcode.sh
#
# Purpose:
#   Points xcode-select at the newest Xcode installed on a GitHub macOS runner, so CI builds
#   with an SDK at least as new as the one used for development. Prints the chosen version.
#   Takes no arguments. Exits non-zero when no Xcode is installed under /Applications.
#
# Copyright (c) 2026 David Mercer
# SPDX-License-Identifier: MIT
set -euo pipefail

# Newest Xcode by version number (Xcode_27.2.app sorts after Xcode_26.4.app).
newest=$(ls -d /Applications/Xcode_*.app 2>/dev/null | sort -V | tail -1)
if [ -z "$newest" ]; then
    echo "::error::No Xcode found in /Applications" >&2
    exit 1
fi
sudo xcode-select -s "$newest"
xcodebuild -version
