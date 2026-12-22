# ZWO ASI Camera SDK

- Version: 1.42 (`ASI_linux_mac_SDK_V1.42.tar.bz2`, inside `ASI_Camera_SDK.zip`)
- Source: ZWO's developer downloads, https://www.zwoastro.com/layouts/download-others/ ("ASI Camera SDK"),
  served from https://api.zwoastro.com/dlcenter/v1/software?app=DeveloperCameraSdk&platform=windows86&region=Overseas
  (the same all-platform zip for every `platform`; sha256 of the zip as downloaded on 2026-12-12:
  `2293e356266d3d65e53af220080dc38e0c0c200d8697109c8460361f3fb111e7`)
- Licence: MIT-style, "Copyright (c) 2015, ZWO Company" (see `LICENSE.txt`). Use, copying,
  modification and redistribution are allowed, provided the copyright and permission notice
  are included.

## Contents

- `include/ASICamera2.h`: the SDK header, unchanged.
- `lib/libASICamera2.dylib`: universal (arm64 + x86_64). It merges the SDK's `lib/mac_arm64`
  dylib with the x86_64 slice of `lib/mac` (i386 dropped). Its install name is
  `@rpath/libASICamera2.dylib`, and its libusb dependency now points at
  `@rpath/libusb-1.0.0.dylib`. ZWO's builds expected a Homebrew libusb or one next to the library;
  ours comes from `Vendor/libusb`.
- `win-x64/ASICamera2.dll`: the 64-bit Windows library, unchanged, from `ASI_Windows_SDK_V1.42.zip`
  (`ASI SDK/lib/x64`) inside the same zip; sha256
  `7cca322c572b4712473168af7d4dbd1456bd975813dfa238e54b58eecc191218`. ZWO does not sign it. It needs
  only Windows' own libraries, and the user must have installed ZWO's camera driver. The Windows app
  ships it next to its exe, with `LICENSE.txt` as `Licenses/ZWO.txt`. To update it, copy the new one here.

The Mac app embeds and signs both dylibs (Contents/Frameworks). To rebuild them:

    Tools/vendor-zwo-sdk.sh <ASI_linux_mac_SDK_V*.tar.bz2> <libusb-1.0.*.tar.bz2>
