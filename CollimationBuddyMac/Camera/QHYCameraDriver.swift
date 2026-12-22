// CollimationBuddyMac/Camera/QHYCameraDriver.swift
//
// Purpose:
//   A QHYCCD camera driven by ZWOFrameSource like a ZWO camera: the first camera found, live
//   (video) mode at bin 1 and 16 bits, manual exposure and gain. The app does not ship QHY's
//   SDK: it loads libqhyccd.dylib if the user installed it (QHY's macOS SDK installer puts it
//   in /usr/local/lib; see `QHYSDK`), and otherwise offers no QHY cameras. The few functions
//   used are declared here from QHY's documented C API; no part of their header is copied.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Synchronization

/// The functions the driver calls in an installed libqhyccd.dylib.
struct QHYSDK: @unchecked Sendable {
    typealias Handle = OpaquePointer

    let scan: @convention(c) () -> UInt32
    let getID: @convention(c) (UInt32, UnsafeMutablePointer<CChar>) -> UInt32
    let getModel: @convention(c) (UnsafeMutablePointer<CChar>, UnsafeMutablePointer<CChar>) -> UInt32
    let open: @convention(c) (UnsafeMutablePointer<CChar>) -> Handle?
    let close: @convention(c) (Handle) -> UInt32
    let setStreamMode: @convention(c) (Handle, UInt8) -> UInt32
    let initCamera: @convention(c) (Handle) -> UInt32
    let isControlAvailable: @convention(c) (Handle, Int32) -> UInt32
    let setParam: @convention(c) (Handle, Int32, Double) -> UInt32
    let getParamMinMaxStep: @convention(c) (Handle, Int32, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>) -> UInt32
    let getChipInfo: @convention(c) (Handle, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>,
                                     UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>,
                                     UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>, UnsafeMutablePointer<UInt32>) -> UInt32
    let setResolution: @convention(c) (Handle, UInt32, UInt32, UInt32, UInt32) -> UInt32
    let setBinMode: @convention(c) (Handle, UInt32, UInt32) -> UInt32
    let setBitsMode: @convention(c) (Handle, UInt32) -> UInt32
    let getMemLength: @convention(c) (Handle) -> UInt32
    let beginLive: @convention(c) (Handle) -> UInt32
    let getLiveFrame: @convention(c) (Handle, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>,
                                      UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt8>) -> UInt32
    let stopLive: @convention(c) (Handle) -> UInt32

    /// Where QHY's library may be installed: its macOS installer uses /usr/local/lib.
    static let directories = ["/usr/local/lib", "/opt/homebrew/lib"]
    /// UserDefaults key (or launch argument) with a full path to try first; debug builds only.
    static let overrideKey = "qhyccdLibraryPath"

    // Constants from QHY's documented API.
    static let success: UInt32 = 0          // QHYCCD_SUCCESS
    static let controlGain: Int32 = 6       // CONTROL_GAIN
    static let controlExposure: Int32 = 8   // CONTROL_EXPOSURE, microseconds
    static let controlTransferBit: Int32 = 10 // CONTROL_TRANSFERBIT
    /// Bytes for a camera ID or model name (QHY uses 32 or 64; this is generous).
    static let idBytes = 256

    /// The installed SDK, initialised once, or nil when it is not installed or fails to start.
    static let shared: QHYSDK? = {
        let names = ["InitQHYCCDResource", "ScanQHYCCD", "GetQHYCCDId", "GetQHYCCDModel", "OpenQHYCCD", "CloseQHYCCD",
                     "SetQHYCCDStreamMode", "InitQHYCCD", "IsQHYCCDControlAvailable", "SetQHYCCDParam",
                     "GetQHYCCDParamMinMaxStep", "GetQHYCCDChipInfo", "SetQHYCCDResolution", "SetQHYCCDBinMode",
                     "SetQHYCCDBitsMode", "GetQHYCCDMemLength", "BeginQHYCCDLive", "GetQHYCCDLiveFrame",
                     "StopQHYCCDLive"]
        guard let lib = InstalledLibrary.load(name: "libqhyccd.dylib", overrideKey: overrideKey,
                                              directories: directories, requiredSymbols: names) else { return nil }
        let initResource = lib.required("InitQHYCCDResource", as: (@convention(c) () -> UInt32).self)
        guard initResource() == success else { return nil }
        return QHYSDK(
            scan: lib.required("ScanQHYCCD", as: (@convention(c) () -> UInt32).self),
            getID: lib.required("GetQHYCCDId", as: (@convention(c) (UInt32, UnsafeMutablePointer<CChar>) -> UInt32).self),
            getModel: lib.required("GetQHYCCDModel",
                as: (@convention(c) (UnsafeMutablePointer<CChar>, UnsafeMutablePointer<CChar>) -> UInt32).self),
            open: lib.required("OpenQHYCCD", as: (@convention(c) (UnsafeMutablePointer<CChar>) -> Handle?).self),
            close: lib.required("CloseQHYCCD", as: (@convention(c) (Handle) -> UInt32).self),
            setStreamMode: lib.required("SetQHYCCDStreamMode", as: (@convention(c) (Handle, UInt8) -> UInt32).self),
            initCamera: lib.required("InitQHYCCD", as: (@convention(c) (Handle) -> UInt32).self),
            isControlAvailable: lib.required("IsQHYCCDControlAvailable", as: (@convention(c) (Handle, Int32) -> UInt32).self),
            setParam: lib.required("SetQHYCCDParam", as: (@convention(c) (Handle, Int32, Double) -> UInt32).self),
            getParamMinMaxStep: lib.required("GetQHYCCDParamMinMaxStep",
                as: (@convention(c) (Handle, Int32, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>) -> UInt32).self),
            getChipInfo: lib.required("GetQHYCCDChipInfo",
                as: (@convention(c) (Handle, UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>,
                                     UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>,
                                     UnsafeMutablePointer<Double>, UnsafeMutablePointer<Double>, UnsafeMutablePointer<UInt32>) -> UInt32).self),
            setResolution: lib.required("SetQHYCCDResolution", as: (@convention(c) (Handle, UInt32, UInt32, UInt32, UInt32) -> UInt32).self),
            setBinMode: lib.required("SetQHYCCDBinMode", as: (@convention(c) (Handle, UInt32, UInt32) -> UInt32).self),
            setBitsMode: lib.required("SetQHYCCDBitsMode", as: (@convention(c) (Handle, UInt32) -> UInt32).self),
            getMemLength: lib.required("GetQHYCCDMemLength", as: (@convention(c) (Handle) -> UInt32).self),
            beginLive: lib.required("BeginQHYCCDLive", as: (@convention(c) (Handle) -> UInt32).self),
            getLiveFrame: lib.required("GetQHYCCDLiveFrame",
                as: (@convention(c) (Handle, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>,
                                     UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt8>) -> UInt32).self),
            stopLive: lib.required("StopQHYCCDLive", as: (@convention(c) (Handle) -> UInt32).self)
        )
    }()

    /// The number of QHY cameras plugged in, 0 when the SDK is not installed.
    /// Doesn't load the SDK unless the user allows it.
    static var connectedCount: Int {
        guard InstalledLibrary.isAllowed, let sdk = shared else { return 0 }
        return Int(sdk.scan())
    }
}

/// The first QHYCCD camera. `ZWOFrameSource` never calls it from two threads at once; the
/// lock only keeps the camera's state consistent if that ever changes.
final class QHYCameraDriver: ZWOCameraDriver {
    private struct State {
        var handle: QHYSDK.Handle?
        var live = false
        var region: ZWORegion?
        var consecutiveTimeouts = 0
        /// The SDK writes a whole frame of its own size here (GetQHYCCDMemLength bytes).
        var scratch: [UInt8] = []
    }

    private let state = Mutex(State())

    /// Timeouts in a row that count as the camera being gone.
    private static let maxConsecutiveTimeouts = 3
    /// How long to wait between polls for a live frame, in microseconds.
    private static let pollInterval: UInt32 = 2_000

    /// Opens the first camera found.
    /// - Returns: What the camera reports about itself.
    /// - Throws: `ZWOCameraError` when the library or a camera is missing, or it can't be opened.
    func open() throws -> ZWOCameraInfo {
        guard let sdk = QHYSDK.shared else { throw ZWOCameraError.noCamera }
        return try state.withLock { s in
            Self.close(&s, sdk)
            guard sdk.scan() > 0 else { throw ZWOCameraError.noCamera }
            var id = [CChar](repeating: 0, count: QHYSDK.idBytes)
            try Self.check(sdk.getID(0, &id), "camera ID")
            var model = [CChar](repeating: 0, count: QHYSDK.idBytes)
            let name = Self.string(sdk.getModel(&id, &model) == QHYSDK.success ? model : id)
            guard let h = sdk.open(&id) else { throw ZWOCameraError.noCamera }
            do {
                try Self.check(sdk.setStreamMode(h, 1), "live mode") // 1: live (video) frames
                try Self.check(sdk.initCamera(h), "initialisation")
                var chipW = 0.0, chipH = 0.0, pixW = 0.0, pixH = 0.0
                var width: UInt32 = 0, height: UInt32 = 0, bpp: UInt32 = 0
                try Self.check(sdk.getChipInfo(h, &chipW, &chipH, &width, &height, &pixW, &pixH, &bpp), "sensor size")
                if sdk.isControlAvailable(h, QHYSDK.controlTransferBit) == QHYSDK.success {
                    try Self.check(sdk.setBitsMode(h, 16), "16-bit mode")
                }
                try Self.check(sdk.setBinMode(h, 1, 1), "bin 1")
                var eMin = 0.0, eMax = 0.0, eStep = 0.0, gMin = 0.0, gMax = 0.0, gStep = 0.0
                try Self.check(sdk.getParamMinMaxStep(h, QHYSDK.controlExposure, &eMin, &eMax, &eStep), "exposure range")
                try Self.check(sdk.getParamMinMaxStep(h, QHYSDK.controlGain, &gMin, &gMax, &gStep), "gain range")

                // Room for a whole 16-bit sensor frame even if the SDK reports less (or 0).
                let wholeFrame = Int(width) * Int(height) * 2
                guard wholeFrame > 0 else { throw ZWOCameraError.sdk("QHY camera: the sensor size is 0.") }
                s.handle = h // last: when something above fails, `h` is closed below and must not be kept
                s.scratch = [UInt8](repeating: 0, count: max(Int(sdk.getMemLength(h)), wholeFrame))
                // QHY gain has no fixed unit; it is passed through like ZWO gain.
                let gainLow = Int(gMin.rounded()), gainHigh = max(gainLow, Int(gMax.rounded()))
                let minExposure = max(eMin, 1) / 1_000_000
                return ZWOCameraInfo(name: name, sensorWidth: Int(width), sensorHeight: Int(height),
                                     gainRange: gainLow...gainHigh,
                                     exposureRange: minExposure...max(minExposure, eMax / 1_000_000))
            } catch {
                _ = sdk.close(h)
                throw error
            }
        }
    }

    /// Sets the part of the sensor to read.
    /// - Parameter r: The part to read.
    /// - Throws: `ZWOCameraError` when the camera isn't open or refuses it.
    func setRegion(_ r: ZWORegion) throws {
        let sdk = try Self.sdk()
        try state.withLock { s in
            let h = try Self.openHandle(s)
            let wasLive = s.live
            if wasLive {
                _ = sdk.stopLive(h)
                s.live = false
            }
            try Self.check(sdk.setResolution(h, UInt32(r.x), UInt32(r.y), UInt32(r.width), UInt32(r.height)), "region")
            s.region = r
            s.consecutiveTimeouts = 0
            if wasLive {
                try Self.check(sdk.beginLive(h), "live start")
                s.live = true
            }
        }
    }

    /// Sets the exposure time and the gain.
    /// - Parameters:
    ///   - seconds: The exposure time, within the camera's range.
    ///   - gain: The gain, within the range the driver reports.
    /// - Throws: `ZWOCameraError` when the camera isn't open or refuses them.
    func setExposure(seconds: Double, gain: Int) throws {
        let sdk = try Self.sdk()
        try state.withLock { s in
            let h = try Self.openHandle(s)
            try Self.check(sdk.setParam(h, QHYSDK.controlExposure, max(1, (seconds * 1_000_000).rounded())), "exposure")
            try Self.check(sdk.setParam(h, QHYSDK.controlGain, Double(gain)), "gain")
            s.consecutiveTimeouts = 0
        }
    }

    /// Starts the stream of frames, unless it is running.
    /// - Throws: `ZWOCameraError` when the camera isn't open or can't start.
    func startVideo() throws {
        let sdk = try Self.sdk()
        try state.withLock { s in
            let h = try Self.openHandle(s)
            guard !s.live else { return }
            try Self.check(sdk.beginLive(h), "live start")
            s.live = true
        }
    }

    /// Reads the next frame.
    /// - Parameters:
    ///   - buffer: Gets the pixels, row by row; must hold a whole frame.
    ///   - timeout: Seconds to wait. Valid range: above 0.
    /// - Returns: Whether a frame was read.
    /// - Throws: `ZWOCameraError` when the camera isn't open or is gone.
    func readFrame(into buffer: UnsafeMutableBufferPointer<UInt16>, timeout: Double) throws -> Bool {
        let sdk = try Self.sdk()
        return try state.withLock { s in
            let h = try Self.openHandle(s)
            guard let region = s.region, buffer.count >= region.width * region.height else {
                throw ZWOCameraError.sdk("The frame buffer does not match the camera region.")
            }
            // Live frames are polled: the SDK reports an error until the next frame is ready.
            let deadline = Date().addingTimeInterval(timeout)
            var w: UInt32 = 0, hgt: UInt32 = 0, bpp: UInt32 = 0, channels: UInt32 = 0
            var got = false
            while !got {
                got = s.scratch.withUnsafeMutableBufferPointer {
                    sdk.getLiveFrame(h, &w, &hgt, &bpp, &channels, $0.baseAddress!) == QHYSDK.success
                }
                if !got {
                    if Date() >= deadline { break }
                    usleep(Self.pollInterval)
                }
            }
            guard got else {
                s.consecutiveTimeouts += 1
                if s.consecutiveTimeouts >= Self.maxConsecutiveTimeouts { throw ZWOCameraError.unplugged }
                return false
            }
            s.consecutiveTimeouts = 0
            guard Int(w) == region.width, Int(hgt) == region.height, channels == 1,
                  Int(w) * Int(hgt) * (bpp > 8 ? 2 : 1) <= s.scratch.count else {
                return false // a frame from before the region changed
            }
            let pixels = region.width * region.height
            let out = UnsafeMutableBufferPointer(rebasing: buffer[0..<pixels])
            s.scratch.withUnsafeBytes { raw in
                if bpp > 8 {
                    let src = raw.bindMemory(to: UInt16.self)
                    for i in 0..<min(pixels, src.count) { out[i] = src[i] }
                } else {
                    SDKCameraConversions.expand8(raw.bindMemory(to: UInt8.self), into: out)
                }
            }
            return true
        }
    }

    /// Stops the video and closes the camera.
    func close() {
        guard let sdk = QHYSDK.shared else { return }
        state.withLock { Self.close(&$0, sdk) }
    }

    // MARK: Helpers

    /// Closes the camera, if it is open.
    /// - Parameters:
    ///   - s: The driver's state.
    ///   - sdk: QHY's library.
    private static func close(_ s: inout State, _ sdk: QHYSDK) {
        guard let h = s.handle else { return }
        if s.live { _ = sdk.stopLive(h) }
        _ = sdk.close(h)
        s = State()
    }

    /// QHY's library.
    /// - Returns: The library.
    /// - Throws: `ZWOCameraError.noCamera` when it isn't installed.
    private static func sdk() throws -> QHYSDK {
        guard let sdk = QHYSDK.shared else { throw ZWOCameraError.noCamera }
        return sdk
    }

    /// The open camera.
    /// - Parameter s: The driver's state.
    /// - Returns: Its handle.
    /// - Throws: `ZWOCameraError.sdk` when no camera is open.
    private static func openHandle(_ s: State) throws -> QHYSDK.Handle {
        guard let h = s.handle else { throw ZWOCameraError.sdk("The camera is not open.") }
        return h
    }

    /// A NUL-terminated C string buffer as a string.
    /// - Parameter chars: The buffer.
    /// - Returns: The text before the first zero.
    private static func string(_ chars: [CChar]) -> String {
        String(decoding: chars.prefix { $0 != 0 }.map { UInt8(bitPattern: $0) }, as: UTF8.self)
    }

    /// Checks a result of the library.
    /// - Parameters:
    ///   - result: The result.
    ///   - what: What was tried, for the message.
    /// - Throws: `ZWOCameraError.sdk` when it isn't success.
    private static func check(_ result: UInt32, _ what: String) throws {
        guard result != QHYSDK.success else { return }
        throw ZWOCameraError.sdk("QHY camera: \(what) failed (error \(Int32(bitPattern: result)))")
    }
}
