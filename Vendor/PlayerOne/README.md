# Player One Astronomy Camera SDK

- Version: 3.11.0 (`PlayerOne_Camera_SDK_MacOS_V3.11.0.tar.gz`)
- Source: https://player-one-astronomy.com/service/software/ ("Camera SDK", macOS),
  https://player-one-astronomy.com/download/softwares/PlayerOne_Camera_SDK_MacOS_V3.11.0.tar.gz
  (sha256 of the archive as downloaded on 2026-12-16:
  `094b756559d28a7a8fff82c9159e83550873753079bce3579c816e16e11fe587`)
- Licence: Copyright (C) Player One Astronomy Co., Ltd. The SDK may be used to develop products
  for their cameras "without any restrictions", provided the copyright and permission notice are
  included (see `LICENSE-PlayerOne.txt`).

## Contents

- `include/PlayerOneCamera.h`: the SDK header, unchanged.
- `lib/libPlayerOneCamera.dylib`: the SDK's universal (arm64 + x86_64) dylib, unchanged except
  for its install name, now `@rpath/libPlayerOneCamera.dylib`. It loads
  `@rpath/libusb-1.0.0.dylib`, which the app embeds from `Vendor/libusb`.

The Mac app embeds and signs the dylib (Contents/Frameworks). To rebuild it:

    Tools/vendor-playerone-sdk.sh <PlayerOne_Camera_SDK_MacOS_V*.tar.gz>
