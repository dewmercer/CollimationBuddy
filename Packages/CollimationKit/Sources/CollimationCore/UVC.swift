// Packages/CollimationKit/Sources/CollimationCore/UVC.swift
//
// Purpose:
//   USB Video Class (UVC 1.1/1.5) knowledge for driving an ordinary USB camera on the Mac:
//   finding the camera terminal and processing unit in the configuration descriptor, the
//   control requests for manual exposure and gain, and the conversions between UVC units and
//   the app's camera settings. Pure logic, so it is tested without a camera; the Mac app sends
//   the requests (CollimationBuddyMac/Camera/UVCDevice.c).
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// UVC request and control codes (USB Device Class Definition for Video Devices, appendix A).
public enum UVC {
    /// bmRequestType for a class request to an interface, host to device.
    public static let requestTypeSet: UInt8 = 0x21
    /// bmRequestType for a class request to an interface, device to host.
    public static let requestTypeGet: UInt8 = 0xA1

    /// bRequest codes.
    public enum Request: UInt8, Sendable {
        case setCur = 0x01
        case getCur = 0x81
        case getMin = 0x82
        case getMax = 0x83
        case getDef = 0x87
    }

    /// Camera terminal control selectors.
    public enum CameraControl: UInt8, Sendable {
        /// 1 byte, a bitmap: 1 manual, 2 auto, 4 shutter priority, 8 aperture priority.
        case autoExposureMode = 0x02
        /// 1 byte: 0 keeps the frame rate constant, 1 lets it drop to fit long exposures.
        case autoExposurePriority = 0x03
        /// 4 bytes, unsigned, in 100 µs units.
        case exposureTimeAbsolute = 0x04
    }

    /// Processing unit control selectors.
    public enum ProcessingControl: UInt8, Sendable {
        /// 2 bytes, unsigned, in the camera's own units.
        case gain = 0x04
    }

    /// The auto-exposure mode value for fully manual exposure.
    public static let autoExposureManual: UInt8 = 0x01

    /// wValue for a control selector (the selector goes in the high byte).
    public static func value(selector: UInt8) -> UInt16 { UInt16(selector) << 8 }

    /// wIndex for a unit or terminal on the video-control interface.
    /// - Parameters:
    ///   - unitID: The terminal or unit ID, 1–255.
    ///   - interfaceNumber: The video-control interface number, 0–255.
    public static func index(unitID: Int, interfaceNumber: Int) -> UInt16 {
        UInt16(unitID & 0xFF) << 8 | UInt16(interfaceNumber & 0xFF)
    }
}

/// Where a UVC camera's exposure and gain controls live, from its configuration descriptor.
public struct UVCControlUnits: Equatable, Sendable {
    /// The video-control interface number (wIndex low byte).
    public var interfaceNumber: Int
    /// The camera terminal's ID, if the camera has one.
    public var cameraTerminalID: Int?
    /// The processing unit's ID, if the camera has one.
    public var processingUnitID: Int?
    /// The camera terminal offers both the auto-exposure mode and absolute exposure time.
    public var supportsManualExposure: Bool
    /// The camera terminal lets the frame rate drop for long exposures.
    public var supportsExposurePriority: Bool
    /// The processing unit offers gain.
    public var supportsGain: Bool

    public init(interfaceNumber: Int, cameraTerminalID: Int?, processingUnitID: Int?,
                supportsManualExposure: Bool, supportsExposurePriority: Bool, supportsGain: Bool) {
        self.interfaceNumber = interfaceNumber
        self.cameraTerminalID = cameraTerminalID
        self.processingUnitID = processingUnitID
        self.supportsManualExposure = supportsManualExposure
        self.supportsExposurePriority = supportsExposurePriority
        self.supportsGain = supportsGain
    }

    // Descriptor constants (UVC appendix A and USB 2.0 chapter 9).
    private static let interfaceDescriptor: UInt8 = 0x04
    private static let classSpecificInterface: UInt8 = 0x24
    private static let videoClass: UInt8 = 0x0E
    private static let videoControlSubclass: UInt8 = 0x01
    private static let inputTerminalSubtype: UInt8 = 0x02
    private static let processingUnitSubtype: UInt8 = 0x05
    private static let cameraTerminalType: UInt16 = 0x0201

    /// Finds the first video-control interface in a full configuration descriptor (as returned
    /// by GET_DESCRIPTOR(CONFIGURATION) with its total length) and the units on it.
    /// - Parameter configuration: The configuration descriptor and everything after it.
    /// - Returns: The units, or nil when there is no video-control interface or the
    ///   descriptors are malformed before one is found.
    public static func parse(configuration bytes: [UInt8]) -> UVCControlUnits? {
        var units: UVCControlUnits?
        var offset = 0
        while offset + 2 <= bytes.count {
            let length = Int(bytes[offset])
            guard length >= 2, offset + length <= bytes.count else { break }
            let d = bytes[offset..<(offset + length)]
            let type = d[d.startIndex + 1]
            if type == interfaceDescriptor, length >= 9 {
                // A second interface ends the first video-control interface's descriptors.
                if units != nil { break }
                let number = Int(d[d.startIndex + 2])
                if d[d.startIndex + 5] == videoClass, d[d.startIndex + 6] == videoControlSubclass {
                    units = UVCControlUnits(interfaceNumber: number, cameraTerminalID: nil, processingUnitID: nil,
                                            supportsManualExposure: false, supportsExposurePriority: false,
                                            supportsGain: false)
                }
            } else if type == classSpecificInterface, length >= 3, units != nil {
                parseClassSpecific(Array(d), into: &units!)
            }
            offset += length
        }
        return units
    }

    /// Reads a camera terminal or processing unit descriptor on the video-control interface.
    private static func parseClassSpecific(_ d: [UInt8], into u: inout UVCControlUnits) {
        switch d[2] {
        case inputTerminalSubtype where d.count >= 15:
            let terminalType = UInt16(d[4]) | UInt16(d[5]) << 8
            guard terminalType == cameraTerminalType, u.cameraTerminalID == nil else { return }
            let controls = bitmap(d, sizeAt: 14)
            u.cameraTerminalID = Int(d[3])
            // D1 auto-exposure mode, D2 auto-exposure priority, D3 exposure time (absolute).
            u.supportsManualExposure = controls & 0b1010 == 0b1010
            u.supportsExposurePriority = controls & 0b100 != 0
        case processingUnitSubtype where d.count >= 8:
            guard u.processingUnitID == nil else { return }
            let controls = bitmap(d, sizeAt: 7)
            u.processingUnitID = Int(d[3])
            u.supportsGain = controls & (1 << 9) != 0 // D9 gain
        default:
            break
        }
    }

    /// A little-endian bmControls bitmap whose byte count is at `sizeAt`; bytes missing from a
    /// short descriptor read as zero.
    private static func bitmap(_ d: [UInt8], sizeAt index: Int) -> UInt64 {
        let size = Int(d[index])
        var value: UInt64 = 0
        for i in 0..<min(size, 8) where index + 1 + i < d.count {
            value |= UInt64(d[index + 1 + i]) << (8 * i)
        }
        return value
    }
}

/// Conversions between UVC control values and the app's camera settings.
public enum UVCConversions {
    /// Seconds per UVC exposure unit (100 µs).
    public static let exposureUnit = 0.0001

    /// Exposure in UVC units for a duration in seconds, at least 1.
    /// - Parameter seconds: Any duration; non-finite or non-positive gives 1.
    public static func exposureUnits(seconds: Double) -> UInt32 {
        guard seconds.isFinite, seconds > 0 else { return 1 }
        return UInt32(min(max((seconds / exposureUnit).rounded(), 1), Double(UInt32.max)))
    }

    /// Seconds for a UVC exposure value.
    public static func seconds(exposureUnits units: UInt32) -> Double {
        Double(units) * exposureUnit
    }

    /// The ISO-equivalent of a UVC gain. UVC gain has no defined unit, so it is treated like
    /// ZWO gain (0.1 dB steps) counted from the camera's minimum: the minimum is ISO 100.
    /// - Parameters:
    ///   - gain: A gain within `range`.
    ///   - range: The camera's gain range (GET_MIN...GET_MAX).
    public static func isoEquivalent(gain: Int, range: ClosedRange<Int>) -> Double {
        ZWOGain.isoEquivalent(gain: gain.clamped(to: range) - range.lowerBound)
    }

    /// The UVC gain for an ISO-equivalent, clamped to the camera's range.
    /// - Parameters:
    ///   - iso: An ISO-equivalent; non-positive or non-finite gives the minimum gain.
    ///   - range: The camera's gain range.
    public static func gain(isoEquivalent iso: Double, range: ClosedRange<Int>) -> Int {
        (ZWOGain.gain(isoEquivalent: iso) + range.lowerBound).clamped(to: range)
    }

    /// How macOS says that a device is attached by USB: the four characters "usb ".
    private static let usbTransport: Int32 = 0x7573_6220

    /// Whether the Mac may use a video device as its scope camera: only one attached by USB, never
    /// the Mac's own camera, a virtual one or an iPhone.
    /// - Parameters:
    ///   - transportType: The device's `transportType` (a four-character code).
    ///   - isContinuityCamera: Whether it is an iPhone or iPad; one on a cable is attached by USB too.
    /// - Returns: True for a USB camera.
    public static func isUSBCamera(transportType: Int32, isContinuityCamera: Bool) -> Bool {
        transportType == usbTransport && !isContinuityCamera
    }

    /// The part of a video frame to analyse for a zoom, and the downscale to apply to it.
    /// At 1× the whole frame is box-downscaled to about 960 pixels wide; at 2× its centre half
    /// is downscaled half as much, so the star's scale doubles exactly. Cameras narrower than
    /// about 1440 pixels cannot do that and only offer 1×.
    /// - Parameters:
    ///   - width: Frame width in pixels, at least 1.
    ///   - height: Frame height in pixels, at least 1.
    ///   - zoom: Requested zoom; snapped to 1 or 2 when 2 is offered, otherwise 1.
    /// - Returns: The crop (origin even) and its downscale (1 or more).
    public static func crop(width: Int, height: Int, zoom: Double) -> ZWORegion {
        let base = baseDownscale(width: width)
        let z = base >= 2 ? Int(ZWORegion.snappedZoom(zoom)) : 1
        let w = max(1, width / z), h = max(1, height / z)
        let x = (width - w) / 2 / 2 * 2, y = (height - h) / 2 / 2 * 2
        return ZWORegion(x: x, y: y, width: w, height: h, downscale: max(1, base / z))
    }

    /// The zooms `crop` offers for a frame width: 1...2, or 1...1 for narrow frames.
    /// - Parameter width: Frame width in pixels.
    public static func zoomRange(width: Int) -> ClosedRange<Double> {
        baseDownscale(width: width) >= 2 ? ZWORegion.zoomRange : 1...1
    }

    /// The 1× downscale that brings a frame to about 960 pixels wide: 1, or an even number.
    private static func baseDownscale(width: Int) -> Int {
        let b = max(1, Int((Double(width) / 960).rounded()))
        return b >= 2 ? b / 2 * 2 : 1
    }
}
