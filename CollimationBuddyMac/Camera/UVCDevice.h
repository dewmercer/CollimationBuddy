// CollimationBuddyMac/Camera/UVCDevice.h
//
// Purpose:
//   A minimal IOKit wrapper for sending USB control requests to a UVC camera's default
//   control pipe, so the app can set exposure and gain, which AVFoundation cannot do on
//   macOS. The camera stays in use by macOS's own UVC driver for video; only control requests
//   go through here, and the device is never opened for exclusive access.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

// Include guard.
#ifndef UVCDevice_h
#define UVCDevice_h

#include <stdint.h>

/// An open connection to one USB device's default control pipe. Opaque.
typedef struct UVCDevice UVCDevice;

/// Finds a USB device and connects to its control pipe.
/// @param vendorID USB vendor ID (idVendor).
/// @param productID USB product ID (idProduct).
/// @param locationID IOKit location ID to pick one of several identical devices, or 0 for the
///        first device with these IDs.
/// @return The device, to be released with UVCDeviceClose, or NULL when no such device was
///         found or IOKit refused the connection.
UVCDevice *UVCDeviceOpen(uint16_t vendorID, uint16_t productID, uint32_t locationID);

/// Sends one control request on the default pipe and waits up to one second for it.
/// @param device A device from UVCDeviceOpen; must not be NULL.
/// @param requestType bmRequestType (direction, type and recipient).
/// @param request bRequest.
/// @param value wValue.
/// @param index wIndex.
/// @param data Buffer of `length` bytes: sent for host-to-device requests, filled for
///        device-to-host requests. May be NULL when `length` is 0.
/// @param length wLength, 0 to 4096.
/// @param transferred Receives the bytes actually transferred; may be NULL.
/// @return 0 (kIOReturnSuccess) on success, otherwise the IOKit error code.
int32_t UVCDeviceRequest(UVCDevice *device, uint8_t requestType, uint8_t request, uint16_t value,
                         uint16_t index, void *data, uint16_t length, uint32_t *transferred);

/// Releases a device from UVCDeviceOpen.
/// @param device The device, not to be used afterwards; NULL does nothing.
void UVCDeviceClose(UVCDevice *device);

#endif /* UVCDevice_h */
