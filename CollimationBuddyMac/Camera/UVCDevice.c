// CollimationBuddyMac/Camera/UVCDevice.c
//
// Purpose:
//   IOKit implementation of UVCDevice.h: finds a USB device by vendor and product ID and
//   sends control requests on its default pipe with IOUSBDeviceInterface::DeviceRequestTO.
//   Control requests on the default pipe do not need the device to be opened, so macOS's UVC
//   driver keeps streaming video while the app changes exposure and gain.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

#include "UVCDevice.h"

#include <stdlib.h>
#include <CoreFoundation/CoreFoundation.h>
#include <IOKit/IOKitLib.h>
#include <IOKit/IOCFPlugIn.h>
#include <IOKit/usb/IOUSBLib.h>

// The device interface version used; 650 exists on every supported macOS (15 and later).
typedef IOUSBDeviceInterface650 DeviceInterface;
// The ID that asks IOKit for that version; must match DeviceInterface.
#define DEVICE_INTERFACE_ID kIOUSBDeviceInterfaceID650

// Milliseconds to wait for a control request to complete, and for data to start moving.
static const UInt32 kRequestTimeoutMs = 1000;

// A connection to a camera; see UVCDevice.h.
struct UVCDevice {
    // IOKit's interface to the device; never NULL, released by UVCDeviceClose.
    DeviceInterface **interface;
};

/// Reads an integer property of an IOKit service.
/// @param service The service.
/// @param key The property's name.
/// @param out Receives the value; must not be NULL. Unspecified when false is returned.
/// @return true and the value in `out` when the property exists and is a number.
static bool readNumber(io_service_t service, CFStringRef key, int64_t *out) {
    CFTypeRef value = IORegistryEntryCreateCFProperty(service, key, kCFAllocatorDefault, 0);
    if (value == NULL) return false;
    bool ok = CFGetTypeID(value) == CFNumberGetTypeID()
        && CFNumberGetValue((CFNumberRef)value, kCFNumberSInt64Type, out);
    CFRelease(value);
    return ok;
}

/// Creates the device interface for a matched service.
/// @param service The service; the caller still releases it.
/// @return The interface, or NULL when IOKit refuses.
static DeviceInterface **createInterface(io_service_t service) {
    IOCFPlugInInterface **plugin = NULL;
    SInt32 score = 0;
    kern_return_t kr = IOCreatePlugInInterfaceForService(service, kIOUSBDeviceUserClientTypeID,
                                                         kIOCFPlugInInterfaceID, &plugin, &score);
    if (kr != KERN_SUCCESS || plugin == NULL) return NULL;
    DeviceInterface **device = NULL;
    HRESULT result = (*plugin)->QueryInterface(plugin, CFUUIDGetUUIDBytes(DEVICE_INTERFACE_ID),
                                               (LPVOID *)&device);
    IODestroyPlugInInterface(plugin);
    return (result == S_OK) ? device : NULL;
}

// Documented in UVCDevice.h.
UVCDevice *UVCDeviceOpen(uint16_t vendorID, uint16_t productID, uint32_t locationID) {
    CFMutableDictionaryRef matching = IOServiceMatching("IOUSBHostDevice");
    if (matching == NULL) return NULL;
    int32_t vid = vendorID, pid = productID;
    CFNumberRef vidRef = CFNumberCreate(kCFAllocatorDefault, kCFNumberSInt32Type, &vid);
    CFNumberRef pidRef = CFNumberCreate(kCFAllocatorDefault, kCFNumberSInt32Type, &pid);
    CFDictionarySetValue(matching, CFSTR("idVendor"), vidRef);
    CFDictionarySetValue(matching, CFSTR("idProduct"), pidRef);
    CFRelease(vidRef);
    CFRelease(pidRef);

    io_iterator_t iterator = IO_OBJECT_NULL;
    // IOServiceGetMatchingServices consumes the matching dictionary.
    if (IOServiceGetMatchingServices(kIOMainPortDefault, matching, &iterator) != KERN_SUCCESS) return NULL;

    DeviceInterface **found = NULL;
    io_service_t service;
    while (found == NULL && (service = IOIteratorNext(iterator)) != IO_OBJECT_NULL) {
        int64_t location = 0;
        bool wanted = locationID == 0
            || (readNumber(service, CFSTR("locationID"), &location) && (uint32_t)location == locationID);
        if (wanted) found = createInterface(service);
        IOObjectRelease(service);
    }
    IOObjectRelease(iterator);
    if (found == NULL) return NULL;

    UVCDevice *device = malloc(sizeof(UVCDevice));
    if (device == NULL) {
        (*found)->Release(found);
        return NULL;
    }
    device->interface = found;
    return device;
}

// Documented in UVCDevice.h.
int32_t UVCDeviceRequest(UVCDevice *device, uint8_t requestType, uint8_t request, uint16_t value,
                         uint16_t index, void *data, uint16_t length, uint32_t *transferred) {
    IOUSBDevRequestTO req = {
        .bmRequestType = requestType,
        .bRequest = request,
        .wValue = value,
        .wIndex = index,
        .wLength = length,
        .pData = data,
        .wLenDone = 0,
        .noDataTimeout = kRequestTimeoutMs,
        .completionTimeout = kRequestTimeoutMs,
    };
    IOReturn result = (*device->interface)->DeviceRequestTO(device->interface, &req);
    if (transferred != NULL) *transferred = req.wLenDone;
    return result;
}

// Documented in UVCDevice.h.
void UVCDeviceClose(UVCDevice *device) {
    if (device == NULL) return;
    (*device->interface)->Release(device->interface);
    free(device);
}
