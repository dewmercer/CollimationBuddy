// CollimationBuddyMac/Camera/PlayerOneCameraDriver.swift
//
// Purpose:
//   A Player One Astronomy camera (Mars, Neptune, Saturn, Apollo, ...) on Player One's camera
//   SDK (Vendor/PlayerOne), driven by ZWOFrameSource like a ZWO camera: the first camera
//   found, RAW16 video at bin 1, manual exposure and gain. Player One's gain uses the same
//   kind of scale as ZWO's, so it is passed through unchanged.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Synchronization

/// The first Player One camera. `ZWOFrameSource` never calls it from two threads at once;
/// the lock only keeps the camera's state consistent if that ever changes.
final class PlayerOneCameraDriver: ZWOCameraDriver {
    private struct State {
        var cameraID: Int32?
        var videoRunning = false
        var region: ZWORegion?
        var consecutiveTimeouts = 0
    }

    private let state = Mutex(State())

    /// USB bandwidth share (percent) when the camera lets us set it. Valid range 35 to 100.
    private static let bandwidth = 80
    /// Timeouts in a row that count as the camera being gone, in case an unplugged camera
    /// keeps timing out instead of reporting that it is missing.
    private static let maxConsecutiveTimeouts = 3

    /// The number of Player One cameras plugged in.
    static var connectedCount: Int { Int(POAGetCameraCount()) }

    func open() throws -> ZWOCameraInfo {
        try state.withLock { s in
            Self.close(&s)
            guard POAGetCameraCount() > 0 else { throw ZWOCameraError.noCamera }
            var props = POACameraProperties()
            try Self.check(POAGetCameraProperties(0, &props))
            let id = props.cameraID
            try Self.check(POAOpenCamera(id))
            do {
                try Self.check(POAInitCamera(id))
                var gain = POAConfigAttributes(), exposure = POAConfigAttributes()
                try Self.check(POAGetConfigAttributesByConfigID(id, POA_GAIN, &gain))
                try Self.check(POAGetConfigAttributesByConfigID(id, POA_EXPOSURE, &exposure))
                // Leave USB headroom; frames come as 16-bit raw at bin 1.
                var bw = POAConfigAttributes()
                if POAGetConfigAttributesByConfigID(id, POA_USB_BANDWIDTH_LIMIT, &bw) == POA_OK,
                   bw.isWritable == POA_TRUE {
                    let value = min(max(Self.bandwidth, bw.minValue.intValue), bw.maxValue.intValue)
                    try Self.check(POASetConfig(id, POA_USB_BANDWIDTH_LIMIT, Self.int(value), POA_FALSE))
                }
                try Self.check(POASetImageBin(id, 1))
                try Self.check(POASetImageFormat(id, POA_RAW16))
                s.cameraID = id
                // POA_EXPOSURE is in microseconds.
                let minExposure = Double(max(1, exposure.minValue.intValue)) / 1_000_000
                let maxExposure = max(minExposure, Double(exposure.maxValue.intValue) / 1_000_000)
                let gainMin = Int(gain.minValue.intValue), gainMax = Int(gain.maxValue.intValue)
                return ZWOCameraInfo(
                    name: Self.string(props.cameraModelName),
                    sensorWidth: Int(props.maxWidth),
                    sensorHeight: Int(props.maxHeight),
                    gainRange: gainMin...max(gainMin, gainMax),
                    exposureRange: minExposure...maxExposure
                )
            } catch {
                POACloseCamera(id)
                throw error
            }
        }
    }

    func setRegion(_ r: ZWORegion) throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            let wasRunning = s.videoRunning
            if wasRunning {
                POAStopExposure(id)
                s.videoRunning = false
            }
            // Size before position: the start position must fit the new size.
            try Self.check(POASetImageSize(id, Int32(r.width), Int32(r.height)))
            try Self.check(POASetImageStartPos(id, Int32(r.x), Int32(r.y)))
            s.region = r
            s.consecutiveTimeouts = 0
            if wasRunning {
                try Self.check(POAStartExposure(id, POA_FALSE))
                s.videoRunning = true
            }
        }
    }

    func setExposure(seconds: Double, gain: Int) throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            let micros = max(1, Int((seconds * 1_000_000).rounded()))
            try Self.check(POASetConfig(id, POA_EXPOSURE, Self.int(micros), POA_FALSE))
            try Self.check(POASetConfig(id, POA_GAIN, Self.int(gain), POA_FALSE))
            s.consecutiveTimeouts = 0
        }
    }

    func startVideo() throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            guard !s.videoRunning else { return }
            try Self.check(POAStartExposure(id, POA_FALSE)) // POA_FALSE: continuous video
            s.videoRunning = true
        }
    }

    func readFrame(into buffer: UnsafeMutableBufferPointer<UInt16>, timeout: Double) throws -> Bool {
        try state.withLock { s in
            let id = try Self.openID(s)
            guard let region = s.region, let base = buffer.baseAddress,
                  buffer.count >= region.width * region.height else {
                throw ZWOCameraError.sdk("The frame buffer does not match the camera region.")
            }
            let bytes = region.width * region.height * MemoryLayout<UInt16>.stride
            let waitMs = Int32(min(max(timeout * 1000, 1), Double(Int32.max)))
            let result = base.withMemoryRebound(to: UInt8.self, capacity: bytes) {
                POAGetImageData(id, $0, bytes, waitMs)
            }
            if result == POA_ERROR_TIMEOUT {
                guard POAGetCameraCount() > 0 else { throw ZWOCameraError.unplugged }
                s.consecutiveTimeouts += 1
                if s.consecutiveTimeouts >= Self.maxConsecutiveTimeouts { throw ZWOCameraError.unplugged }
                return false
            }
            if result == POA_ERROR_DEVICE_NOT_FOUND || result == POA_ERROR_OPERATION_FAILED {
                throw ZWOCameraError.unplugged
            }
            try Self.check(result)
            s.consecutiveTimeouts = 0
            return true
        }
    }

    func close() {
        state.withLock { Self.close(&$0) }
    }

    // MARK: Helpers

    private static func close(_ s: inout State) {
        guard let id = s.cameraID else { return }
        POAStopExposure(id)
        POACloseCamera(id)
        s = State()
    }

    private static func openID(_ s: State) throws -> Int32 {
        guard let id = s.cameraID else { throw ZWOCameraError.sdk("The camera is not open.") }
        return id
    }

    /// Throws the SDK's description of any result but POA_OK.
    private static func check(_ code: POAErrors) throws {
        guard code != POA_OK else { return }
        let message = POAGetErrorString(code).map { String(cString: $0) } ?? "error \(code.rawValue)"
        throw ZWOCameraError.sdk("Player One camera: \(message)")
    }

    /// An integer config value.
    private static func int(_ value: Int) -> POAConfigValue {
        var v = POAConfigValue()
        v.intValue = value
        return v
    }

    /// A fixed-size C `char` array (imported as a tuple) as a string.
    private static func string<T>(_ tuple: T) -> String {
        withUnsafeBytes(of: tuple) { raw in
            String(decoding: raw.prefix { $0 != 0 }, as: UTF8.self)
        }
    }
}
