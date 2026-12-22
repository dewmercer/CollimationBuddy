// Packages/CollimationKit/Tests/CollimationKitTests/UVCTests.swift
//
// Purpose:
//   Tests for UVC.swift: finding the camera terminal and processing unit in a configuration
//   descriptor, request encoding, exposure and gain conversions, and the zoom crop.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct UVCDescriptorTests {
    /// The configuration descriptor header; its total length is patched in by `config`.
    private static let configHeader: [UInt8] = [9, 0x02, 0, 0, 2, 1, 0, 0x80, 250]
    /// Interface association for the video function.
    private static let association: [UInt8] = [8, 0x0B, 0, 2, 0x0E, 0x03, 0, 0]

    /// A standard interface descriptor.
    /// - Parameters:
    ///   - number: The interface's number.
    ///   - subclass: Its subclass.
    ///   - cls: Its class; video by default.
    /// - Returns: The descriptor.
    private static func interface(_ number: UInt8, subclass: UInt8, cls: UInt8 = 0x0E) -> [UInt8] {
        [9, 0x04, number, 0, 1, cls, subclass, 0, 0]
    }

    /// The video-control header (UVC 1.0, one streaming interface).
    private static let vcHeader: [UInt8] = [13, 0x24, 0x01, 0x00, 0x01, 0x4D, 0, 0x00, 0x6C, 0xDC, 0x02, 1, 1]

    /// A camera input terminal with a 3-byte bmControls.
    /// - Parameters:
    ///   - id: The unit's ID. Valid range: 1 to 255.
    ///   - controls: The bitmap of what it supports, lowest byte first.
    /// - Returns: The descriptor.
    private static func cameraTerminal(id: UInt8, controls: [UInt8]) -> [UInt8] {
        [UInt8(15 + controls.count), 0x24, 0x02, id, 0x01, 0x02, 0, 0, 0, 0, 0, 0, 0, 0, UInt8(controls.count)] + controls
    }

    /// A processing unit (UVC 1.0 layout) with a 2-byte bmControls.
    /// - Parameters:
    ///   - id: The unit's ID. Valid range: 1 to 255.
    ///   - controls: The bitmap of what it supports, lowest byte first.
    /// - Returns: The descriptor.
    private static func processingUnit(id: UInt8, controls: [UInt8]) -> [UInt8] {
        [UInt8(9 + controls.count), 0x24, 0x05, id, 1, 0, 0, UInt8(controls.count)] + controls + [0]
    }

    /// An output terminal (USB streaming).
    private static let outputTerminal: [UInt8] = [9, 0x24, 0x03, 3, 0x01, 0x01, 0, 2, 0]

    /// Joins descriptors under a configuration header with the right total length.
    /// - Parameter parts: The descriptors.
    /// - Returns: The bytes a camera would send.
    private static func config(_ parts: [[UInt8]]) -> [UInt8] {
        var bytes = configHeader + parts.flatMap { $0 }
        bytes[2] = UInt8(bytes.count & 0xFF)
        bytes[3] = UInt8(bytes.count >> 8)
        return bytes
    }

    /// The units of a camera and what they support are found.
    @Test func findsCameraTerminalAndProcessingUnit() throws {
        let bytes = Self.config([
            Self.association,
            Self.interface(0, subclass: 0x01),
            Self.vcHeader,
            Self.cameraTerminal(id: 1, controls: [0x0E, 0x00, 0x00]), // AE mode, AE priority, exposure abs
            Self.processingUnit(id: 2, controls: [0x5B, 0x02]),         // ... and D9 gain
            Self.outputTerminal,
            Self.interface(1, subclass: 0x02),
        ])
        let units = try #require(UVCControlUnits.parse(configuration: bytes))
        #expect(units == UVCControlUnits(interfaceNumber: 0, cameraTerminalID: 1, processingUnitID: 2,
                                         supportsManualExposure: true, supportsExposurePriority: true,
                                         supportsGain: true))
    }

    /// Manual exposure needs both the mode and the time control.
    @Test func manualExposureNeedsBothModeAndAbsoluteTime() throws {
        // Exposure time (D3) without the auto-exposure mode control (D1).
        let bytes = Self.config([
            Self.interface(0, subclass: 0x01),
            Self.cameraTerminal(id: 1, controls: [0x08, 0x00, 0x00]),
            Self.processingUnit(id: 2, controls: [0x01, 0x00]),
        ])
        let units = try #require(UVCControlUnits.parse(configuration: bytes))
        #expect(!units.supportsManualExposure)
        #expect(!units.supportsExposurePriority)
        #expect(!units.supportsGain)
        #expect(units.cameraTerminalID == 1)
    }

    /// The number of the video-control interface is used, also when it isn't the first.
    @Test func usesTheVideoControlInterfaceNumber() throws {
        // An audio interface comes first; the video-control interface is number 2.
        let bytes = Self.config([
            Self.interface(0, subclass: 0x01, cls: 0x01),
            Self.interface(2, subclass: 0x01),
            Self.cameraTerminal(id: 4, controls: [0x0A, 0, 0]),
        ])
        let units = try #require(UVCControlUnits.parse(configuration: bytes))
        #expect(units.interfaceNumber == 2)
        #expect(units.cameraTerminalID == 4)
        #expect(units.supportsManualExposure)
    }

    /// Descriptors of other interfaces are ignored.
    @Test func ignoresDescriptorsAfterTheNextInterface() throws {
        // A streaming interface's descriptors must not be read as video-control units.
        let bytes = Self.config([
            Self.interface(0, subclass: 0x01),
            Self.interface(1, subclass: 0x02),
            Self.cameraTerminal(id: 9, controls: [0x0E, 0, 0]),
        ])
        let units = try #require(UVCControlUnits.parse(configuration: bytes))
        #expect(units.cameraTerminalID == nil)
        #expect(!units.supportsManualExposure)
    }

    /// Without a video-control interface there are no units.
    @Test func noVideoControlInterfaceGivesNil() {
        #expect(UVCControlUnits.parse(configuration: Self.config([Self.interface(0, subclass: 0x01, cls: 0x03)])) == nil)
        #expect(UVCControlUnits.parse(configuration: []) == nil)
    }

    /// Descriptors cut off anywhere are handled.
    @Test func truncatedDescriptorsDoNotCrash() {
        let full = Self.config([
            Self.interface(0, subclass: 0x01),
            Self.cameraTerminal(id: 1, controls: [0x0E, 0, 0]),
        ])
        for n in 0..<full.count {
            _ = UVCControlUnits.parse(configuration: Array(full.prefix(n)))
        }
        // A zero length would loop forever if not rejected.
        _ = UVCControlUnits.parse(configuration: [0, 0x04, 0, 0])
    }

    /// Control and unit numbers go in the right places of a request.
    @Test func requestFieldsEncodeSelectorAndUnit() {
        #expect(UVC.value(selector: UVC.CameraControl.exposureTimeAbsolute.rawValue) == 0x0400)
        #expect(UVC.index(unitID: 2, interfaceNumber: 0) == 0x0200)
        #expect(UVC.index(unitID: 3, interfaceNumber: 1) == 0x0301)
    }
}

struct UVCConversionTests {
    /// Exposure is counted in steps of 100 microseconds.
    @Test func exposureUnitsAreHundredMicroseconds() {
        #expect(UVCConversions.exposureUnits(seconds: 0.01) == 100)
        #expect(UVCConversions.exposureUnits(seconds: 1) == 10_000)
        #expect(UVCConversions.seconds(exposureUnits: 333) == 0.0333)
    }

    /// The exposure is never less than one step.
    @Test func exposureUnitsAreAtLeastOne() {
        #expect(UVCConversions.exposureUnits(seconds: 0) == 1)
        #expect(UVCConversions.exposureUnits(seconds: -1) == 1)
        #expect(UVCConversions.exposureUnits(seconds: .nan) == 1)
        #expect(UVCConversions.exposureUnits(seconds: 0.00001) == 1)
        #expect(UVCConversions.exposureUnits(seconds: .infinity) == 1)
    }

    /// The camera's lowest gain counts as ISO 100.
    @Test func gainCountsFromTheCameraMinimum() {
        let range = 16...255
        #expect(UVCConversions.isoEquivalent(gain: 16, range: range) == 100)
        for g in [16, 40, 128, 255] {
            #expect(UVCConversions.gain(isoEquivalent: UVCConversions.isoEquivalent(gain: g, range: range), range: range) == g)
        }
    }

    /// The gain stays within the camera's range.
    @Test func gainIsClampedToTheRange() {
        let range = 0...100
        #expect(UVCConversions.gain(isoEquivalent: 1e12, range: range) == 100)
        #expect(UVCConversions.gain(isoEquivalent: 0, range: range) == 0)
        #expect(UVCConversions.isoEquivalent(gain: 500, range: range) == UVCConversions.isoEquivalent(gain: 100, range: range))
    }

    /// A Full HD frame becomes about 960 pixels wide.
    @Test func fullHDCropsToAbout960Wide() {
        let one = UVCConversions.crop(width: 1920, height: 1080, zoom: 1)
        #expect(one == ZWORegion(x: 0, y: 0, width: 1920, height: 1080, downscale: 2))
        let two = UVCConversions.crop(width: 1920, height: 1080, zoom: 2)
        #expect(two == ZWORegion(x: 480, y: 270, width: 960, height: 540, downscale: 1))
        #expect(UVCConversions.zoomRange(width: 1920) == 1...2)
    }

    /// 2× zoom makes the star exactly twice as large.
    @Test func zoomDoublesTheStarScaleExactly() {
        for (w, h) in [(1920, 1080), (3840, 2160), (2592, 1944), (1600, 1200)] {
            let one = UVCConversions.crop(width: w, height: h, zoom: 1)
            let two = UVCConversions.crop(width: w, height: h, zoom: 2)
            #expect(one.downscale == 2 * two.downscale, "\(w)×\(h)")
        }
    }

    /// Cameras with narrow frames offer no zoom.
    @Test func narrowCamerasOnlyOfferOneTimes() {
        #expect(UVCConversions.zoomRange(width: 1280) == 1...1)
        #expect(UVCConversions.zoomRange(width: 640) == 1...1)
        let crop = UVCConversions.crop(width: 640, height: 480, zoom: 2)
        #expect(crop == ZWORegion(x: 0, y: 0, width: 640, height: 480, downscale: 1))
    }

    /// The Mac's own camera and an iPhone (Continuity Camera) must never be used. An iPhone is
    /// listed as an external camera, by cable as well as wirelessly.
    /// Only cameras attached by USB are used; never the Mac's own or an iPhone.
    /// - Parameters:
    ///   - transport: How it is attached, as four letters.
    ///   - continuity: Whether macOS says it is an iPhone.
    ///   - model: The camera, for the message.
    ///   - expected: Whether it may be used.
    @Test(arguments: [
        ("usb ", false, "UVC Camera VendorID_1133 ProductID_2093", true), // a webcam
        ("othr", true, "iPhone13,3", false), // as macOS 27 lists an iPhone
        ("usb ", true, "iPhone13,3", false), // an iPhone on a cable
        ("othr", false, "iPhone13,3", false), // its Desk View
        ("bltn", false, "MacBook Pro Camera", false),
        ("virt", false, "OBS Virtual Camera", false),
        ("", false, "", false)
    ])
    func onlyUSBCamerasAreUsed(transport: String, continuity: Bool, model: String, expected: Bool) {
        let code = transport.utf8.reduce(Int32(0)) { $0 << 8 | Int32($1) }
        #expect(UVCConversions.isUSBCamera(transportType: code, isContinuityCamera: continuity) == expected, "\(model)")
    }

    /// Capabilities from an earlier version, without manual exposure, can be read.
    @Test func capabilitiesDecodeWithoutManualExposure() throws {
        let caps = CameraCapabilities(lenses: [.wide], exposureRange: 0.001...1, isoRange: 100...1000,
                                      zoomRange: 1...1, supportsFocusLock: false, sensitivity: .gain,
                                      manualExposure: false)
        let data = try JSONEncoder().encode(caps)
        #expect(try JSONDecoder().decode(CameraCapabilities.self, from: data).manualExposure == false)
        var obj = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any])
        obj.removeValue(forKey: "manualExposure")
        let stripped = try JSONSerialization.data(withJSONObject: obj)
        #expect(try JSONDecoder().decode(CameraCapabilities.self, from: stripped).manualExposure == true)
    }
}
