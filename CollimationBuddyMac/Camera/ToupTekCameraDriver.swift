// CollimationBuddyMac/Camera/ToupTekCameraDriver.swift
//
// Purpose:
//   A ToupTek-branded camera driven by ZWOFrameSource like a ZWO camera: the first camera
//   found, raw video at bin 1, manual exposure and gain. The app does not ship ToupTek's SDK:
//   it loads libtoupcam.dylib if the user installed it (see `ToupTekSDK`), and otherwise
//   offers no ToupTek cameras. The few functions used are declared here from ToupTek's
//   documented C API; no part of their header is copied. Brands built on ToupTek's hardware
//   (Altair, Omegon, Risingcam, Bresser, Meade) ship their own renamed copies of the SDK
//   that only see their own cameras, so they are not found through libtoupcam.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Synchronization

/// The functions the driver calls in an installed libtoupcam.dylib.
struct ToupTekSDK: @unchecked Sendable {
    typealias Handle = OpaquePointer
    typealias EventCallback = @convention(c) (UInt32, UnsafeMutableRawPointer?) -> Void

    let enumV2: @convention(c) (UnsafeMutableRawPointer) -> UInt32
    let open: @convention(c) (UnsafePointer<CChar>?) -> Handle?
    let close: @convention(c) (Handle) -> Void
    let startPullModeWithCallback: @convention(c) (Handle, EventCallback?, UnsafeMutableRawPointer?) -> Int32
    let stop: @convention(c) (Handle) -> Int32
    let waitImage: @convention(c) (Handle, UInt32, UnsafeMutableRawPointer, Int32, Int32, Int32, UnsafeMutableRawPointer?) -> Int32
    let putOption: @convention(c) (Handle, UInt32, Int32) -> Int32
    let putESize: @convention(c) (Handle, UInt32) -> Int32
    let getResolution: @convention(c) (Handle, UInt32, UnsafeMutablePointer<Int32>, UnsafeMutablePointer<Int32>) -> Int32
    let putRoi: @convention(c) (Handle, UInt32, UInt32, UInt32, UInt32) -> Int32
    let putAutoExpoEnable: @convention(c) (Handle, Int32) -> Int32
    let putExpoTime: @convention(c) (Handle, UInt32) -> Int32
    let getExpTimeRange: @convention(c) (Handle, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>) -> Int32
    let putExpoAGain: @convention(c) (Handle, UInt16) -> Int32
    let getExpoAGainRange: @convention(c) (Handle, UnsafeMutablePointer<UInt16>, UnsafeMutablePointer<UInt16>, UnsafeMutablePointer<UInt16>) -> Int32
    let getMaxBitDepth: @convention(c) (Handle) -> Int32

    /// Where ToupTek's library may be installed. Their SDK has no installer, so these are
    /// the usual places to copy libtoupcam.dylib to.
    static let directories = ["/usr/local/lib", "/opt/homebrew/lib"]
    /// UserDefaults key (or launch argument) with a full path to try first; debug builds only.
    static let overrideKey = "toupcamLibraryPath"

    /// The installed SDK, or nil when it is not installed or too old (no Toupcam_WaitImageV3).
    /// Loaded once, on first use.
    static let shared: ToupTekSDK? = {
        // Toupcam_WaitImageV4 is preferred, V3 accepted; both take the same arguments here.
        let names = ["Toupcam_EnumV2", "Toupcam_Open", "Toupcam_Close", "Toupcam_StartPullModeWithCallback",
                     "Toupcam_Stop", "Toupcam_put_Option", "Toupcam_put_eSize", "Toupcam_get_Resolution",
                     "Toupcam_put_Roi", "Toupcam_put_AutoExpoEnable", "Toupcam_put_ExpoTime",
                     "Toupcam_get_ExpTimeRange", "Toupcam_put_ExpoAGain", "Toupcam_get_ExpoAGainRange",
                     "Toupcam_get_MaxBitDepth", "Toupcam_WaitImageV3"]
        guard let lib = InstalledLibrary.load(name: "libtoupcam.dylib", overrideKey: overrideKey,
                                              directories: directories, requiredSymbols: names) else { return nil }
        return ToupTekSDK(
            enumV2: lib.required("Toupcam_EnumV2", as: (@convention(c) (UnsafeMutableRawPointer) -> UInt32).self),
            open: lib.required("Toupcam_Open", as: (@convention(c) (UnsafePointer<CChar>?) -> Handle?).self),
            close: lib.required("Toupcam_Close", as: (@convention(c) (Handle) -> Void).self),
            startPullModeWithCallback: lib.required("Toupcam_StartPullModeWithCallback",
                as: (@convention(c) (Handle, EventCallback?, UnsafeMutableRawPointer?) -> Int32).self),
            stop: lib.required("Toupcam_Stop", as: (@convention(c) (Handle) -> Int32).self),
            waitImage: lib.function("Toupcam_WaitImageV4",
                as: (@convention(c) (Handle, UInt32, UnsafeMutableRawPointer, Int32, Int32, Int32, UnsafeMutableRawPointer?) -> Int32).self)
                ?? lib.required("Toupcam_WaitImageV3",
                as: (@convention(c) (Handle, UInt32, UnsafeMutableRawPointer, Int32, Int32, Int32, UnsafeMutableRawPointer?) -> Int32).self),
            putOption: lib.required("Toupcam_put_Option", as: (@convention(c) (Handle, UInt32, Int32) -> Int32).self),
            putESize: lib.required("Toupcam_put_eSize", as: (@convention(c) (Handle, UInt32) -> Int32).self),
            getResolution: lib.required("Toupcam_get_Resolution",
                as: (@convention(c) (Handle, UInt32, UnsafeMutablePointer<Int32>, UnsafeMutablePointer<Int32>) -> Int32).self),
            putRoi: lib.required("Toupcam_put_Roi", as: (@convention(c) (Handle, UInt32, UInt32, UInt32, UInt32) -> Int32).self),
            putAutoExpoEnable: lib.required("Toupcam_put_AutoExpoEnable", as: (@convention(c) (Handle, Int32) -> Int32).self),
            putExpoTime: lib.required("Toupcam_put_ExpoTime", as: (@convention(c) (Handle, UInt32) -> Int32).self),
            getExpTimeRange: lib.required("Toupcam_get_ExpTimeRange",
                as: (@convention(c) (Handle, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>, UnsafeMutablePointer<UInt32>) -> Int32).self),
            putExpoAGain: lib.required("Toupcam_put_ExpoAGain", as: (@convention(c) (Handle, UInt16) -> Int32).self),
            getExpoAGainRange: lib.required("Toupcam_get_ExpoAGainRange",
                as: (@convention(c) (Handle, UnsafeMutablePointer<UInt16>, UnsafeMutablePointer<UInt16>, UnsafeMutablePointer<UInt16>) -> Int32).self),
            getMaxBitDepth: lib.required("Toupcam_get_MaxBitDepth", as: (@convention(c) (Handle) -> Int32).self)
        )
    }()

    // Constants from ToupTek's documented API.
    /// TOUPCAM_MAX: the most cameras Toupcam_EnumV2 reports.
    static let maxCameras = 128
    /// Bytes per ToupcamDeviceV2 on macOS (displayname[64], id[64], model pointer), rounded
    /// up generously so a larger future struct still fits.
    static let deviceEntryBytes = 256
    /// Bytes reserved for the frame-info struct Toupcam_WaitImage fills (about 150 in V4).
    static let frameInfoBytes = 1024
    /// Option for frames as the sensor gives them, without color processing.
    static let optionRaw: UInt32 = 0x04
    /// Option for more than 8 bits per pixel.
    static let optionBitDepth: UInt32 = 0x06
    /// Event: the camera has failed.
    static let eventError: UInt32 = 0x80
    /// Event: the camera was unplugged.
    static let eventDisconnected: UInt32 = 0x81
    /// Event: no frame arrived in time.
    static let eventNoFrameTimeout: UInt32 = 0x82
    static let timeout = Int32(bitPattern: 0x8001_011F)    // E_TIMEOUT
    static let pending = Int32(bitPattern: 0x8000_000A)    // E_PENDING

    /// The number of ToupTek cameras plugged in, 0 when the SDK is not installed.
    /// Doesn't load the SDK unless the user allows it.
    static var connectedCount: Int {
        guard InstalledLibrary.isAllowed, let sdk = shared else { return 0 }
        let buffer = UnsafeMutableRawPointer.allocate(byteCount: maxCameras * deviceEntryBytes, alignment: 16)
        defer { buffer.deallocate() }
        buffer.initializeMemory(as: UInt8.self, repeating: 0, count: maxCameras * deviceEntryBytes)
        return Int(sdk.enumV2(buffer))
    }

    /// The display name of the first camera Toupcam_EnumV2 reports (its first field).
    static var firstCameraName: String? {
        guard let sdk = shared else { return nil }
        let buffer = UnsafeMutableRawPointer.allocate(byteCount: maxCameras * deviceEntryBytes, alignment: 16)
        defer { buffer.deallocate() }
        buffer.initializeMemory(as: UInt8.self, repeating: 0, count: maxCameras * deviceEntryBytes)
        guard sdk.enumV2(buffer) > 0 else { return nil }
        let name = UnsafeRawBufferPointer(start: buffer, count: 64).prefix { $0 != 0 }
        return String(decoding: name, as: UTF8.self)
    }
}

/// Memory the SDK writes each frame into, sized for a whole-sensor frame. Frames queued
/// before a region change still arrive at the old size, so they are never written straight
/// into the caller's region-sized buffer. Only the capture thread uses it after `open`.
private final class FrameScratch: @unchecked Sendable {
    private(set) var pointer: UnsafeMutableRawPointer?
    private(set) var capacity = 0

    /// Makes room for at least `bytes`, keeping the current memory if it is large enough.
    /// - Parameter bytes: Bytes needed, 0 or more.
    func reserve(_ bytes: Int) {
        guard bytes > capacity else { return }
        pointer?.deallocate()
        pointer = UnsafeMutableRawPointer.allocate(byteCount: bytes, alignment: 16)
        capacity = bytes
    }

    deinit { pointer?.deallocate() }
}

/// Whether the camera reported that it went away; written by the SDK's event thread.
private final class ToupTekEvents: Sendable {
    let lost = Atomic<Bool>(false)
}

/// The first ToupTek camera. `ZWOFrameSource` never calls it from two threads at
/// once; the lock only keeps the camera's state consistent if that ever changes.
final class ToupTekCameraDriver: ZWOCameraDriver {
    private struct State {
        var handle: ToupTekSDK.Handle?
        var started = false
        var region: ZWORegion?
        var sensorWidth = 0
        var sensorHeight = 0
        var bitDepth = 16
        var gainPercent: ClosedRange<Int> = 100...100
        var exposureMicros: ClosedRange<UInt32> = 1...1
        var consecutiveTimeouts = 0
    }

    private let state = Mutex(State())
    private let events = ToupTekEvents()
    private let scratch = FrameScratch()

    /// Timeouts in a row that count as the camera being gone.
    private static let maxConsecutiveTimeouts = 3

    /// Records disconnects and errors; runs on the SDK's thread, so it only sets a flag.
    private static let eventCallback: ToupTekSDK.EventCallback = { event, context in
        guard let context else { return }
        let events = Unmanaged<ToupTekEvents>.fromOpaque(context).takeUnretainedValue()
        if event == ToupTekSDK.eventDisconnected || event == ToupTekSDK.eventError
            || event == ToupTekSDK.eventNoFrameTimeout {
            events.lost.store(true, ordering: .relaxed)
        }
    }

    /// Opens the first camera found.
    /// - Returns: What the camera reports about itself.
    /// - Throws: `ZWOCameraError` when the library or a camera is missing, or it can't be opened.
    func open() throws -> ZWOCameraInfo {
        guard let sdk = ToupTekSDK.shared else { throw ZWOCameraError.noCamera }
        return try state.withLock { s in
            Self.close(&s, sdk)
            let name = ToupTekSDK.firstCameraName ?? "ToupTek camera"
            guard let h = sdk.open(nil) else { throw ZWOCameraError.noCamera } // nil: the first camera
            do {
                // Raw sensor data, 16 bits per pixel when the sensor has more than 8 bits.
                try Self.check(sdk.putOption(h, ToupTekSDK.optionRaw, 1), "raw mode")
                let depth = Int(sdk.getMaxBitDepth(h))
                s.bitDepth = depth > 8 ? depth : 8
                if depth > 8 { try Self.check(sdk.putOption(h, ToupTekSDK.optionBitDepth, 1), "16-bit mode") }
                try Self.check(sdk.putESize(h, 0), "full resolution")
                var w: Int32 = 0, hgt: Int32 = 0
                try Self.check(sdk.getResolution(h, 0, &w, &hgt), "resolution")
                try Self.check(sdk.putAutoExpoEnable(h, 0), "manual exposure")
                var tMin: UInt32 = 0, tMax: UInt32 = 0, tDef: UInt32 = 0
                try Self.check(sdk.getExpTimeRange(h, &tMin, &tMax, &tDef), "exposure range")
                var gMin: UInt16 = 0, gMax: UInt16 = 0, gDef: UInt16 = 0
                try Self.check(sdk.getExpoAGainRange(h, &gMin, &gMax, &gDef), "gain range")

                events.lost.store(false, ordering: .relaxed)
                s.handle = h
                s.sensorWidth = Int(w)
                s.sensorHeight = Int(hgt)
                // A whole-sensor frame at the camera's sample size (1 or 2 bytes per pixel).
                scratch.reserve(Int(w) * Int(hgt) * (s.bitDepth > 8 ? 2 : 1))
                s.exposureMicros = max(1, tMin)...max(max(1, tMin), tMax)
                s.gainPercent = Int(gMin)...max(Int(gMin), Int(gMax))
                let minExposure = Double(s.exposureMicros.lowerBound) / 1_000_000
                let maxExposure = Double(s.exposureMicros.upperBound) / 1_000_000
                // ZWOFrameSource works in ZWO-style gain (0.1 dB); ToupTek gain is a percentage.
                let gainTop = SDKCameraConversions.decibelTenths(percent: s.gainPercent.upperBound)
                return ZWOCameraInfo(name: name, sensorWidth: Int(w), sensorHeight: Int(hgt),
                                     gainRange: 0...gainTop, exposureRange: minExposure...maxExposure)
            } catch {
                sdk.close(h)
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
            // The whole sensor clears the ROI; otherwise offsets and sizes are even, as required.
            let whole = r.x == 0 && r.y == 0 && r.width == s.sensorWidth && r.height == s.sensorHeight
            try Self.check(whole ? sdk.putRoi(h, 0, 0, 0, 0)
                                 : sdk.putRoi(h, UInt32(r.x), UInt32(r.y), UInt32(r.width), UInt32(r.height)), "region")
            s.region = r
            s.consecutiveTimeouts = 0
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
            let micros = UInt32(min(max((seconds * 1_000_000).rounded(), 1), Double(UInt32.max)))
            try Self.check(sdk.putExpoTime(h, micros.clamped(to: s.exposureMicros)), "exposure")
            let percent = SDKCameraConversions.percent(decibelTenths: gain, range: s.gainPercent)
            try Self.check(sdk.putExpoAGain(h, UInt16(clamping: percent)), "gain")
            s.consecutiveTimeouts = 0
        }
    }

    /// Starts the stream of frames, unless it is running.
    /// - Throws: `ZWOCameraError` when the camera isn't open or can't start.
    func startVideo() throws {
        let sdk = try Self.sdk()
        try state.withLock { s in
            let h = try Self.openHandle(s)
            guard !s.started else { return }
            let context = Unmanaged.passUnretained(events).toOpaque()
            try Self.check(sdk.startPullModeWithCallback(h, Self.eventCallback, context), "start")
            s.started = true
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
        let (h, region, bitDepth) = try state.withLock { s in
            guard let region = s.region else { throw ZWOCameraError.sdk("The camera region is not set.") }
            return (try Self.openHandle(s), region, s.bitDepth)
        }
        let pixels = region.width * region.height
        guard let base = buffer.baseAddress, buffer.count >= pixels else {
            throw ZWOCameraError.sdk("The frame buffer does not match the camera region.")
        }
        guard let scratchBase = scratch.pointer else { throw ZWOCameraError.sdk("The camera is not open.") }
        if events.lost.load(ordering: .relaxed) { throw ZWOCameraError.unplugged }

        let waitMs = UInt32(min(max(timeout * 1000, 1), Double(UInt32.max)))
        let info = UnsafeMutableRawPointer.allocate(byteCount: ToupTekSDK.frameInfoBytes, alignment: 16)
        defer { info.deallocate() }
        info.initializeMemory(as: UInt8.self, repeating: 0, count: ToupTekSDK.frameInfoBytes)
        let result = sdk.waitImage(h, waitMs, scratchBase, 0, 0, 0, info)

        let lost = events.lost.load(ordering: .relaxed)
        if result == ToupTekSDK.timeout || result == ToupTekSDK.pending {
            if lost { throw ZWOCameraError.unplugged }
            let timeouts = state.withLock { s in
                s.consecutiveTimeouts += 1
                return s.consecutiveTimeouts
            }
            if timeouts >= Self.maxConsecutiveTimeouts { throw ZWOCameraError.unplugged }
            return false
        }
        guard result >= 0 else {
            if lost { throw ZWOCameraError.unplugged }
            throw Self.error(result, "frame")
        }
        state.withLock { $0.consecutiveTimeouts = 0 }

        // The frame info starts with the frame's width and height (both versions 3 and 4).
        let frameWidth = Int(info.load(fromByteOffset: 0, as: UInt32.self))
        let frameHeight = Int(info.load(fromByteOffset: 4, as: UInt32.self))
        guard frameWidth == region.width, frameHeight == region.height else {
            return false // queued before the region changed
        }
        let frame = UnsafeMutableBufferPointer(start: base, count: pixels)
        if bitDepth > 8 {
            frame.baseAddress!.update(from: scratchBase.assumingMemoryBound(to: UInt16.self), count: pixels)
            // ToupTek's raw 16-bit data uses the low bits; ZWOFrameSource expects 16-bit scale.
            SDKCameraConversions.leftAlign(frame, significantBits: bitDepth)
        } else {
            SDKCameraConversions.expand8(UnsafeBufferPointer(start: scratchBase.assumingMemoryBound(to: UInt8.self),
                                                             count: pixels), into: frame)
        }
        return true
    }

    /// Stops the video and closes the camera.
    func close() {
        guard let sdk = ToupTekSDK.shared else { return }
        state.withLock { Self.close(&$0, sdk) }
    }

    // MARK: Helpers

    /// Closes the camera, if it is open.
    /// - Parameters:
    ///   - s: The driver's state.
    ///   - sdk: ToupTek's library.
    private static func close(_ s: inout State, _ sdk: ToupTekSDK) {
        guard let h = s.handle else { return }
        sdk.close(h) // also stops the camera
        s = State()
    }

    /// ToupTek's library.
    /// - Returns: The library.
    /// - Throws: `ZWOCameraError.noCamera` when it isn't installed.
    private static func sdk() throws -> ToupTekSDK {
        guard let sdk = ToupTekSDK.shared else { throw ZWOCameraError.noCamera }
        return sdk
    }

    /// The open camera.
    /// - Parameter s: The driver's state.
    /// - Returns: Its handle.
    /// - Throws: `ZWOCameraError.sdk` when no camera is open.
    private static func openHandle(_ s: State) throws -> ToupTekSDK.Handle {
        guard let h = s.handle else { throw ZWOCameraError.sdk("The camera is not open.") }
        return h
    }

    /// Throws when an HRESULT is a failure (negative).
    /// - Parameters:
    ///   - result: The result.
    ///   - what: What was tried, for the message.
    /// - Throws: `ZWOCameraError.sdk` when it is a failure.
    private static func check(_ result: Int32, _ what: String) throws {
        guard result < 0 else { return }
        throw error(result, what)
    }

    /// The error for a failed call.
    /// - Parameters:
    ///   - result: The result.
    ///   - what: What was tried.
    /// - Returns: The error, with the result in hexadecimal.
    private static func error(_ result: Int32, _ what: String) -> ZWOCameraError {
        .sdk("ToupTek camera: \(what) failed (0x\(String(UInt32(bitPattern: result), radix: 16)))")
    }
}
