// CollimationBuddyMac/Camera/ASICameraDriver.swift
//
// Purpose:
//   The driver for ZWO cameras, using ZWO's ASI library.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Synchronization

/// A ZWO ASI camera on ZWO's SDK (Vendor/ZWO): the first camera found, RAW16 video at bin 1,
/// manual exposure and gain. `ZWOFrameSource` never calls it from two threads at once; the
/// lock only keeps the camera's state consistent if that ever changes.
final class ASICameraDriver: ZWOCameraDriver {
    private struct State {
        var cameraID: Int32?
        var videoRunning = false
        var region: ZWORegion?
        var consecutiveTimeouts = 0
    }

    private let state = Mutex(State())

    /// USB bandwidth share (percent) when the camera lets us set it.
    private static let bandwidth = 80
    /// Some SDK builds keep timing out instead of reporting CAMERA_REMOVED after an unplug, so
    /// this many timeouts in a row also count as the camera being gone.
    private static let maxConsecutiveTimeouts = 3
    /// The error for a camera that was unplugged.
    private static let unplugged = ZWOCameraError.unplugged

    /// Opens the first camera found.
    /// - Returns: What the camera reports about itself.
    /// - Throws: `ZWOCameraError` when there is no camera or it can't be opened.
    func open() throws -> ZWOCameraInfo {
        try state.withLock { s in
            Self.close(&s)
            guard ASIGetNumOfConnectedCameras() > 0 else { throw ZWOCameraError.noCamera }
            var property = ASI_CAMERA_INFO()
            try Self.check(ASIGetCameraProperty(&property, 0))
            let id = property.CameraID
            try Self.check(ASIOpenCamera(id))
            do {
                try Self.check(ASIInitCamera(id))
                let caps = try Self.controlCaps(id)
                guard let gain = caps[Int32(ASI_GAIN.rawValue)],
                      let exposure = caps[Int32(ASI_EXPOSURE.rawValue)] else {
                    throw ZWOCameraError.sdk("The camera has no gain or exposure control.")
                }
                // Manual exposure; leave USB headroom; no high-speed (lower bit depth) mode.
                if let bw = caps[Int32(ASI_BANDWIDTHOVERLOAD.rawValue)], bw.IsWritable.rawValue != 0 {
                    let value = min(max(Self.bandwidth, bw.MinValue), bw.MaxValue)
                    try Self.check(ASISetControlValue(id, Int32(ASI_BANDWIDTHOVERLOAD.rawValue), value, Self.off))
                }
                if let hs = caps[Int32(ASI_HIGH_SPEED_MODE.rawValue)], hs.IsWritable.rawValue != 0 {
                    try Self.check(ASISetControlValue(id, Int32(ASI_HIGH_SPEED_MODE.rawValue), 0, Self.off))
                }
                s.cameraID = id
                let minExposure = Double(exposure.MinValue) / 1_000_000
                let maxExposure = max(minExposure, Double(exposure.MaxValue) / 1_000_000)
                return ZWOCameraInfo(
                    name: Self.string(property.Name),
                    sensorWidth: property.MaxWidth,
                    sensorHeight: property.MaxHeight,
                    gainRange: gain.MinValue...max(gain.MinValue, gain.MaxValue),
                    exposureRange: minExposure...maxExposure
                )
            } catch {
                ASICloseCamera(id)
                throw error
            }
        }
    }

    /// Sets the part of the sensor to read, in 16 bits without binning.
    /// - Parameter r: The part to read.
    /// - Throws: `ZWOCameraError` when the camera isn't open or refuses it.
    func setRegion(_ r: ZWORegion) throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            let wasRunning = s.videoRunning
            if wasRunning {
                ASIStopVideoCapture(id)
                s.videoRunning = false
            }
            try Self.check(ASISetROIFormat(id, Int32(r.width), Int32(r.height), 1, Int32(ASI_IMG_RAW16.rawValue)))
            try Self.check(ASISetStartPos(id, Int32(r.x), Int32(r.y)))
            s.region = r
            s.consecutiveTimeouts = 0
            if wasRunning {
                try Self.check(ASIStartVideoCapture(id))
                s.videoRunning = true
            }
        }
    }

    /// Sets the exposure time and the gain.
    /// - Parameters:
    ///   - seconds: The exposure time, within the camera's range.
    ///   - gain: The gain in 0.1 dB steps, within the camera's range.
    /// - Throws: `ZWOCameraError` when the camera isn't open or refuses them.
    func setExposure(seconds: Double, gain: Int) throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            let micros = max(1, Int((seconds * 1_000_000).rounded()))
            try Self.check(ASISetControlValue(id, Int32(ASI_EXPOSURE.rawValue), micros, Self.off))
            try Self.check(ASISetControlValue(id, Int32(ASI_GAIN.rawValue), gain, Self.off))
            s.consecutiveTimeouts = 0
        }
    }

    /// Starts the stream of frames, unless it is running.
    /// - Throws: `ZWOCameraError` when the camera isn't open or can't start.
    func startVideo() throws {
        try state.withLock { s in
            let id = try Self.openID(s)
            guard !s.videoRunning else { return }
            try Self.check(ASIStartVideoCapture(id))
            s.videoRunning = true
        }
    }

    /// Reads the next frame.
    /// - Parameters:
    ///   - buffer: Gets the pixels, row by row; must hold a whole frame.
    ///   - timeout: Seconds to wait. Valid range: above 0.
    /// - Returns: Whether a frame was read.
    /// - Throws: `ZWOCameraError` when the camera isn't open or is gone.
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
                ASIGetVideoData(id, $0, bytes, waitMs)
            }
            if result == Int32(ASI_ERROR_TIMEOUT.rawValue) {
                guard ASIGetNumOfConnectedCameras() > 0 else { throw Self.unplugged }
                s.consecutiveTimeouts += 1
                if s.consecutiveTimeouts >= Self.maxConsecutiveTimeouts { throw Self.unplugged }
                return false
            }
            if result == Int32(ASI_ERROR_CAMERA_REMOVED.rawValue) { throw Self.unplugged }
            try Self.check(result) // INVALID_ID etc.: the camera is unusable
            s.consecutiveTimeouts = 0
            return true
        }
    }

    /// Stops the video and closes the camera.
    func close() {
        state.withLock { Self.close(&$0) }
    }

    // MARK: Helpers

    /// Tells the library not to adjust a setting automatically.
    private static let off = Int32(ASI_FALSE.rawValue)

    /// Closes the camera, if it is open.
    /// - Parameter s: The driver's state.
    private static func close(_ s: inout State) {
        guard let id = s.cameraID else { return }
        ASIStopVideoCapture(id)
        ASICloseCamera(id)
        s = State()
    }

    /// The open camera.
    /// - Parameter s: The driver's state.
    /// - Returns: Its number.
    /// - Throws: `ZWOCameraError.sdk` when no camera is open.
    private static func openID(_ s: State) throws -> Int32 {
        guard let id = s.cameraID else { throw ZWOCameraError.sdk("The camera is not open.") }
        return id
    }

    /// Checks a result of the library.
    /// - Parameter code: The result.
    /// - Throws: `ZWOCameraError.sdk` when it isn't success.
    private static func check(_ code: Int32) throws {
        guard code != Int32(ASI_SUCCESS.rawValue) else { return }
        throw ZWOCameraError.sdk("ASI error \(code)")
    }

    /// The camera's controls by control type.
    /// - Parameter id: The camera's number.
    /// - Returns: The controls.
    /// - Throws: `ZWOCameraError.sdk` when they can't be read.
    private static func controlCaps(_ id: Int32) throws -> [Int32: ASI_CONTROL_CAPS] {
        var count: Int32 = 0
        try check(ASIGetNumOfControls(id, &count))
        var caps: [Int32: ASI_CONTROL_CAPS] = [:]
        for index in 0..<count {
            var cap = ASI_CONTROL_CAPS()
            try check(ASIGetControlCaps(id, index, &cap))
            caps[Int32(cap.ControlType.rawValue)] = cap
        }
        return caps
    }

    /// A fixed-size C `char` array (imported as a tuple) as a string.
    /// - Parameter tuple: The array.
    /// - Returns: The text before the first zero byte.
    private static func string<T>(_ tuple: T) -> String {
        withUnsafeBytes(of: tuple) { raw in
            let bytes = raw.prefix { $0 != 0 }
            return String(decoding: bytes, as: UTF8.self)
        }
    }
}
