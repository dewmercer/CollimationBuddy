#!/bin/bash
# Tools/vendor-zwo-sdk.sh
#
# Purpose:
#   Rebuilds Vendor/ZWO and Vendor/libusb from the two downloaded archives:
#
#     Tools/vendor-zwo-sdk.sh <ASI_linux_mac_SDK_V*.tar.bz2> <libusb-1.0.*.tar.bz2>
#
#   The ZWO archive is inside ASI_Camera_SDK.zip from ZWO's developer downloads; libusb is the
#   release tarball from github.com/libusb/libusb/releases (it ships a ready `configure`).
#   libusb is built universal (arm64 + x86_64) for the app's deployment target. ZWO's arm64
#   and x86_64 dylibs are pointed at @rpath/libusb-1.0.0.dylib and merged into one universal
#   dylib. See Vendor/ZWO/README.md and Vendor/libusb/README.md.
#   Exits 64 on wrong usage and non-zero if a step fails.
#
# Copyright (c) 2026 David Mercer
# SPDX-License-Identifier: MIT
set -euo pipefail

if [ $# -ne 2 ]; then
    echo "usage: $0 <ASI_linux_mac_SDK_V*.tar.bz2> <libusb-1.0.*.tar.bz2>" >&2
    exit 64
fi
# Absolute paths of the two archives and the repository.
zwo_archive=$(cd "$(dirname "$1")" && pwd)/$(basename "$1")
libusb_archive=$(cd "$(dirname "$2")" && pwd)/$(basename "$2")
repo=$(cd "$(dirname "$0")/.." && pwd)
# Oldest macOS the libraries must run on; keep it equal to the deployment target in project.yml.
min_macos=15.0
# Temporary folder, removed on exit.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# libusb, universal. pipe2 is in the SDK but only exists from macOS 27: keep the
# pipe + FD_CLOEXEC fallback so the library loads on the deployment target.
mkdir "$work/libusb-src"
tar -xjf "$libusb_archive" -C "$work/libusb-src" --strip-components 1
for arch in arm64 x86_64; do
    mkdir "$work/build-$arch"
    (
        cd "$work/build-$arch"
        "$work/libusb-src/configure" --quiet --host="$arch-apple-darwin" --disable-static \
            --prefix="$work/install-$arch" \
            ac_cv_func_pipe2=no \
            CC="$(xcrun -f clang)" \
            CFLAGS="-arch $arch -mmacosx-version-min=$min_macos -isysroot $(xcrun --sdk macosx --show-sdk-path) -O2 -Werror=unguarded-availability-new" \
            LDFLAGS="-arch $arch -mmacosx-version-min=$min_macos"
        make --quiet -j"$(sysctl -n hw.ncpu)" install >/dev/null
    )
done
mkdir -p "$repo/Vendor/libusb"
lipo -create "$work/install-arm64/lib/libusb-1.0.0.dylib" "$work/install-x86_64/lib/libusb-1.0.0.dylib" \
    -output "$repo/Vendor/libusb/libusb-1.0.0.dylib"
install_name_tool -id @rpath/libusb-1.0.0.dylib "$repo/Vendor/libusb/libusb-1.0.0.dylib"
cp "$work/libusb-src/COPYING" "$repo/Vendor/libusb/COPYING"

# ZWO ASI SDK
mkdir "$work/zwo"
tar -xjf "$zwo_archive" -C "$work/zwo" --strip-components 1
mkdir -p "$repo/Vendor/ZWO/include" "$repo/Vendor/ZWO/lib"
cp "$work/zwo/include/ASICamera2.h" "$repo/Vendor/ZWO/include/"
cp "$work/zwo/license.txt" "$repo/Vendor/ZWO/LICENSE.txt"
cp -L "$work/zwo/lib/mac_arm64/libASICamera2.dylib" "$work/asi-arm64.dylib"
lipo -thin x86_64 "$(readlink -f "$work/zwo/lib/mac/libASICamera2.dylib")" -output "$work/asi-x86_64.dylib"
for slice in "$work/asi-arm64.dylib" "$work/asi-x86_64.dylib"; do
    old=$(otool -L "$slice" | awk '/libusb-1.0/ { print $1 }')
    install_name_tool -change "$old" @rpath/libusb-1.0.0.dylib -id @rpath/libASICamera2.dylib "$slice" 2>/dev/null
done
lipo -create "$work/asi-arm64.dylib" "$work/asi-x86_64.dylib" -output "$repo/Vendor/ZWO/lib/libASICamera2.dylib"
# install_name_tool invalidates the vendor signature; Xcode re-signs both when embedding.
codesign --remove-signature "$repo/Vendor/ZWO/lib/libASICamera2.dylib" 2>/dev/null || true
codesign --remove-signature "$repo/Vendor/libusb/libusb-1.0.0.dylib" 2>/dev/null || true

for f in "$repo/Vendor/libusb/libusb-1.0.0.dylib" "$repo/Vendor/ZWO/lib/libASICamera2.dylib"; do
    lipo -info "$f"
    otool -L "$f"
done
