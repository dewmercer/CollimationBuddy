#!/bin/bash
# .github/scripts/explain-build-failure.sh
#
# Purpose:
#   Prints why an xcodebuild run failed when its log has no "error:" line, as when the Swift
#   compiler crashes. The workflow shows only the lines with "error:", which hides a crash.
#   Argument 1: the path of xcodebuild's complete log. Always exits 1, so the step fails.
#
# Copyright (c) 2026 David Mercer
# SPDX-License-Identifier: MIT
set -uo pipefail

# The complete log of the build.
log=$1

if ! grep -q "error:" "$log"; then
    echo "No error: line in the log. The compiler's crash report, or else the log's end:"
    # The numbered lines of a crash report say what was being compiled; the arguments are very long.
    if ! grep -E -A 12 "^Stack dump|Please submit a bug report|^[0-9]+\.[[:space:]]" "$log" | cut -c 1-400 | head -n 80; then
        tail -n 60 "$log" | cut -c 1-400
    fi
fi
exit 1
