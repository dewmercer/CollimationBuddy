// CollimationBuddyMac/Camera/Camera-Bridging-Header.h
//
// Purpose:
//   C APIs the Mac app's camera code calls from Swift: ZWO's ASI camera SDK (Vendor/ZWO),
//   used by ASICameraDriver; Player One's camera SDK (Vendor/PlayerOne), used by
//   PlayerOneCameraDriver; and the IOKit UVC control helper, used by UVCCameraControl.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

#include "ASICamera2.h"
#include "PlayerOneCamera.h"
#include "UVCDevice.h"
