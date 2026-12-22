// CollimationBuddyMac/Camera/UVCCameraControl.swift
//
// Purpose:
//   Manual exposure and gain for an ordinary USB (UVC) camera, sent as UVC control requests
//   through UVCDevice.c. AVFoundation streams the video; this only changes the camera's
//   settings. Cameras without these controls, or that refuse the requests, simply have none.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// The UVC exposure and gain controls of one USB camera. Not thread-safe: the owner
/// (`VideoCaptureSource`) calls it from its session queue only.
final class UVCCameraControl {
    /// The camera's exposure range in UVC units (100 µs), when manual exposure works.
    let exposureRange: ClosedRange<UInt32>?
    /// The camera's gain range, when it has a gain control.
    let gainRange: ClosedRange<Int>?

    private let device: OpaquePointer
    private let units: UVCControlUnits

    // Standard USB request: GET_DESCRIPTOR from the device.
    /// Request type for reading a standard descriptor from the device (USB 2.0).
    private static let getDescriptorType: UInt8 = 0x80
    /// Number of the standard GET_DESCRIPTOR request.
    private static let getDescriptor: UInt8 = 0x06
    /// wValue for the first configuration descriptor (type 2, index 0).
    private static let configurationDescriptor: UInt16 = 0x0200
    /// Bytes in a configuration descriptor's header (wTotalLength is at offset 2).
    private static let configurationHeaderLength: UInt16 = 9

    /// Connects to the camera and switches it to manual exposure.
    /// - Parameters:
    ///   - vendorID: USB vendor ID, from the AVCaptureDevice's model ID.
    ///   - productID: USB product ID, from the AVCaptureDevice's model ID.
    ///   - locationID: IOKit location ID, from the AVCaptureDevice's unique ID, or 0 for any.
    /// - Returns: nil when the device is not found, its descriptor cannot be read, or it has
    ///   neither manual exposure nor gain.
    init?(vendorID: UInt16, productID: UInt16, locationID: UInt32) {
        guard let device = UVCDeviceOpen(vendorID, productID, locationID) else { return nil }
        guard let config = Self.readConfiguration(device),
              let units = UVCControlUnits.parse(configuration: config) else {
            UVCDeviceClose(device)
            return nil
        }
        self.device = device
        self.units = units

        var exposure: ClosedRange<UInt32>?
        if units.supportsManualExposure, let ct = units.cameraTerminalID,
           Self.set(device, units, unit: ct, selector: UVC.CameraControl.autoExposureMode.rawValue,
                    bytes: [UVC.autoExposureManual]) {
            if units.supportsExposurePriority {
                // Let the frame rate drop so exposures longer than a frame are possible.
                _ = Self.set(device, units, unit: ct, selector: UVC.CameraControl.autoExposurePriority.rawValue, bytes: [1])
            }
            let sel = UVC.CameraControl.exposureTimeAbsolute.rawValue
            if let lo = Self.get(device, units, .getMin, unit: ct, selector: sel, length: 4),
               let hi = Self.get(device, units, .getMax, unit: ct, selector: sel, length: 4) {
                exposure = UInt32(max(lo, 1))...UInt32(max(hi, max(lo, 1)))
            }
        }
        var gain: ClosedRange<Int>?
        if units.supportsGain, let pu = units.processingUnitID {
            let sel = UVC.ProcessingControl.gain.rawValue
            if let lo = Self.get(device, units, .getMin, unit: pu, selector: sel, length: 2),
               let hi = Self.get(device, units, .getMax, unit: pu, selector: sel, length: 2) {
                gain = lo...max(lo, hi)
            }
        }
        guard exposure != nil || gain != nil else {
            UVCDeviceClose(device)
            return nil
        }
        exposureRange = exposure
        gainRange = gain
    }

    deinit {
        UVCDeviceClose(device)
    }

    /// Sets the exposure time.
    /// - Parameter units: 100 µs units; clamped to `exposureRange`.
    /// - Returns: false when the camera has no manual exposure or refused the value.
    @discardableResult
    func setExposure(units value: UInt32) -> Bool {
        guard let range = exposureRange, let ct = units.cameraTerminalID else { return false }
        let v = min(max(value, range.lowerBound), range.upperBound)
        return Self.set(device, units, unit: ct, selector: UVC.CameraControl.exposureTimeAbsolute.rawValue,
                        bytes: Self.littleEndian(Int(v), count: 4))
    }

    /// Sets the gain.
    /// - Parameter value: The camera's own units; clamped to `gainRange`.
    /// - Returns: false when the camera has no gain control or refused the value.
    @discardableResult
    func setGain(_ value: Int) -> Bool {
        guard let range = gainRange, let pu = units.processingUnitID else { return false }
        return Self.set(device, units, unit: pu, selector: UVC.ProcessingControl.gain.rawValue,
                        bytes: Self.littleEndian(value.clamped(to: range), count: 2))
    }

    // MARK: Requests

    /// The first configuration descriptor with everything after it (interfaces, units).
    /// - Parameter device: The opened USB device.
    /// - Returns: The descriptors, or nil when they can't be read.
    private static func readConfiguration(_ device: OpaquePointer) -> [UInt8]? {
        var header = [UInt8](repeating: 0, count: Int(configurationHeaderLength))
        guard request(device, getDescriptorType, getDescriptor, configurationDescriptor, 0, &header) == header.count
        else { return nil }
        let total = Int(header[2]) | Int(header[3]) << 8
        guard total >= header.count else { return nil }
        var full = [UInt8](repeating: 0, count: total)
        let got = request(device, getDescriptorType, getDescriptor, configurationDescriptor, 0, &full)
        guard let got, got > 0 else { return nil }
        return Array(full.prefix(got))
    }

    /// A GET_MIN/GET_MAX/GET_CUR of a little-endian unsigned control value.
    /// - Parameters:
    ///   - device: The opened USB device.
    ///   - units: The camera's units.
    ///   - req: Which value to ask for.
    ///   - unit: The unit or terminal. Valid range: 1 to 255.
    ///   - selector: The control's selector.
    ///   - length: The control's size in bytes. Valid range: 1 to 8.
    /// - Returns: The value, or nil when the camera didn't answer in full.
    private static func get(_ device: OpaquePointer, _ units: UVCControlUnits, _ req: UVC.Request,
                            unit: Int, selector: UInt8, length: Int) -> Int? {
        var data = [UInt8](repeating: 0, count: length)
        guard request(device, UVC.requestTypeGet, req.rawValue, UVC.value(selector: selector),
                      UVC.index(unitID: unit, interfaceNumber: units.interfaceNumber), &data) == length
        else { return nil }
        return data.enumerated().reduce(0) { $0 | Int($1.element) << (8 * $1.offset) }
    }

    /// A SET_CUR; true when the camera accepted it.
    /// - Parameters:
    ///   - device: The opened USB device.
    ///   - units: The camera's units.
    ///   - unit: The unit or terminal. Valid range: 1 to 255.
    ///   - selector: The control's selector.
    ///   - bytes: The new value, lowest byte first.
    /// - Returns: Whether the camera accepted it.
    private static func set(_ device: OpaquePointer, _ units: UVCControlUnits,
                            unit: Int, selector: UInt8, bytes: [UInt8]) -> Bool {
        var data = bytes
        return request(device, UVC.requestTypeSet, UVC.Request.setCur.rawValue, UVC.value(selector: selector),
                       UVC.index(unitID: unit, interfaceNumber: units.interfaceNumber), &data) == bytes.count
    }

    /// Sends a control request with `data` as the buffer.
    /// - Parameters:
    ///   - device: The opened USB device.
    ///   - type: The request's type and direction.
    ///   - req: The request's number.
    ///   - value: The request's value.
    ///   - index: The request's index.
    ///   - data: The bytes to send, or space for the answer.
    /// - Returns: The bytes transferred, or nil when the request failed.
    private static func request(_ device: OpaquePointer, _ type: UInt8, _ req: UInt8, _ value: UInt16,
                                _ index: UInt16, _ data: inout [UInt8]) -> Int? {
        var transferred: UInt32 = 0
        let count = UInt16(min(data.count, Int(UInt16.max)))
        let result = data.withUnsafeMutableBytes {
            UVCDeviceRequest(device, type, req, value, index, $0.baseAddress, count, &transferred)
        }
        return result == 0 ? Int(transferred) : nil
    }

    /// `value` as `count` little-endian bytes.
    /// - Parameters:
    ///   - value: The number.
    ///   - count: How many bytes. Valid range: 0 to 8.
    /// - Returns: The bytes, lowest first.
    private static func littleEndian(_ value: Int, count: Int) -> [UInt8] {
        (0..<count).map { UInt8(truncatingIfNeeded: value >> (8 * $0)) }
    }
}
