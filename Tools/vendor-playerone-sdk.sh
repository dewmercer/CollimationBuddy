#!/bin/bash
# Tools/vendor-playerone-sdk.sh
#
# Purpose:
#   Rebuilds Vendor/PlayerOne from Player One Astronomy's macOS camera SDK archive:
#
#     Tools/vendor-playerone-sdk.sh <PlayerOne_Camera_SDK_MacOS_V*.tar.gz>
#
#   The archive is "Camera SDK" for macOS from https://player-one-astronomy.com/service/software/.
#   Its dylib is already universal (arm64 + x86_64) and loads @rpath/libusb-1.0.0.dylib, which
#   the app embeds from Vendor/libusb. Only the install name changes, to
#   @rpath/libPlayerOneCamera.dylib, so the app finds it in Contents/Frameworks.
#   Exits 64 on wrong usage and non-zero if a step fails.
#
# Copyright (c) 2026 David Mercer
# SPDX-License-Identifier: MIT
set -euo pipefail

if [ $# -ne 1 ]; then
    echo "usage: $0 <PlayerOne_Camera_SDK_MacOS_V*.tar.gz>" >&2
    exit 64
fi
# Absolute paths of the archive, the repository and the folder to fill.
archive=$(cd "$(dirname "$1")" && pwd)/$(basename "$1")
repo=$(cd "$(dirname "$0")/.." && pwd)
dest="$repo/Vendor/PlayerOne"
# Temporary folder, removed on exit.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

tar xzf "$archive" -C "$work"
# The folder inside the archive.
sdk=$(find "$work" -maxdepth 1 -type d -name 'PlayerOne_Camera_SDK_MacOS_*' | head -1)
[ -n "$sdk" ] || { echo "no PlayerOne_Camera_SDK_MacOS_* folder in $archive" >&2; exit 1; }

mkdir -p "$dest/include" "$dest/lib"
cp "$sdk/include/PlayerOneCamera.h" "$dest/include/"
cp "$sdk/license.txt" "$dest/LICENSE-PlayerOne.txt"
chmod 644 "$dest/LICENSE-PlayerOne.txt"
cp "$sdk/lib/libPlayerOneCamera.dylib" "$dest/lib/libPlayerOneCamera.dylib"
chmod u+w "$dest/lib/libPlayerOneCamera.dylib"
install_name_tool -id @rpath/libPlayerOneCamera.dylib "$dest/lib/libPlayerOneCamera.dylib" 2>/dev/null
# install_name_tool invalidates the vendor's signature; Xcode re-signs it when embedding.
codesign --remove-signature "$dest/lib/libPlayerOneCamera.dylib" 2>/dev/null || true

lipo -info "$dest/lib/libPlayerOneCamera.dylib"
otool -L "$dest/lib/libPlayerOneCamera.dylib"
echo "sha256 of the archive: $(shasum -a 256 "$archive" | cut -d' ' -f1)"
