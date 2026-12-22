// Packages/CollimationKit/Sources/CollimationCore/ZWOFrameSource.swift
//
// Purpose:
//   Runs an astronomy camera through its driver: opening it, reading frames on a thread of its own
//   and changing settings between frames. Used for ZWO and similar cameras.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Synchronization

/// What a connected ZWO camera reports when opened.
public struct ZWOCameraInfo: Sendable, Equatable {
    public var name: String
    public var sensorWidth: Int
    public var sensorHeight: Int
    public var gainRange: ClosedRange<Int>
    /// Seconds.
    public var exposureRange: ClosedRange<Double>

    /// What a camera reports about itself.
    /// - Parameters:
    ///   - name: The camera's name.
    ///   - sensorWidth: Width of the sensor in pixels. Valid range: above 0.
    ///   - sensorHeight: Height of the sensor in pixels. Valid range: above 0.
    ///   - gainRange: Gains in 0.1 dB steps.
    ///   - exposureRange: Exposure times in seconds.
    public init(name: String, sensorWidth: Int, sensorHeight: Int,
                gainRange: ClosedRange<Int>, exposureRange: ClosedRange<Double>) {
        self.name = name
        self.sensorWidth = sensorWidth
        self.sensorHeight = sensorHeight
        self.gainRange = gainRange
        self.exposureRange = exposureRange
    }
}

/// Errors from the Mac's cameras (ZWO or USB). `noCamera` and `unplugged` are retried.
public enum ZWOCameraError: LocalizedError, Equatable {
    case noCamera
    /// The camera went away while running.
    case unplugged
    case sdk(String)

    public var errorDescription: String? {
        switch self {
        case .noCamera: "No camera found. Plug a ZWO or USB camera into this Mac and try again."
        case .unplugged: "The camera was unplugged."
        case .sdk(let message): message
        }
    }

    /// No camera is there (never plugged in, or unplugged): plugging one in fixes it, so it is
    /// worth trying again. Other errors would most likely just happen again.
    public var isCameraMissing: Bool {
        self == .noCamera || self == .unplugged
    }
}

/// The calls `ZWOFrameSource` makes on a ZWO camera. The Mac app implements it on ZWO's
/// SDK; tests use a fake. `ZWOFrameSource` never calls a driver from two threads at once.
public protocol ZWOCameraDriver: AnyObject, Sendable {
    /// Opens the first camera found.
    /// - Returns: What the camera reports about itself.
    /// - Throws: An error when there is no camera or it can't be opened.
    func open() throws -> ZWOCameraInfo
    /// Stops/restarts video as needed; RAW16, bin 1.
    /// - Parameter r: The part of the sensor to read.
    /// - Throws: An error when the camera refuses it.
    func setRegion(_ r: ZWORegion) throws
    /// Sets the exposure time and the gain.
    /// - Parameters:
    ///   - seconds: The exposure time, within the camera's range.
    ///   - gain: The gain in 0.1 dB steps, within the camera's range.
    /// - Throws: An error when the camera refuses them.
    func setExposure(seconds: Double, gain: Int) throws
    /// Starts the stream of frames.
    /// - Throws: An error when the camera can't start.
    func startVideo() throws
    /// Fills `buffer` (region width×height); false on timeout; throws when the camera is gone.
    /// - Parameters:
    ///   - buffer: Gets the pixels, row by row.
    ///   - timeout: Seconds to wait for a frame. Valid range: above 0.
    /// - Returns: Whether a frame was read.
    /// - Throws: An error when the camera is gone.
    func readFrame(into buffer: UnsafeMutableBufferPointer<UInt16>, timeout: Double) throws -> Bool
    /// Stops the video and closes the camera. Does nothing when it isn't open.
    func close()
}

/// A ZWO ASI camera as a frame source. Zoom is 1× (the whole sensor, downscaled 4×) or 2× (its
/// centre, downscaled 2×), so luminance frames are always a quarter of the sensor's size
/// (960×540 for a 3840×2160 sensor) and pixel scale follows zoom. ISO maps to gain (`ZWOGain`).
///
/// Threading: driver calls never overlap. `start` and `stop` run one at a time, in call
/// order, under `lifecycle` (an async lock). `stop` asks the capture thread to end and waits
/// for it (at most one read timeout); the thread closes the driver as it exits. `start`
/// stops any previous run the same way before `open()`, so a new `open()` never overlaps the
/// old thread and the old `close()` never lands after it. `start` configures the driver
/// before its capture thread exists; from then on only that thread calls the driver.
/// `apply` only queues a pending region/exposure under the run's mutex, and the capture
/// thread picks it up between reads. The source's own state is under `state`.
///
/// Ordering: whichever of `start`/`stop` reaches the lock last wins, so a `stop` scheduled
/// after a `start` stops the new run. Callers that restart must await `stop()` before
/// calling `start` if they need the stop to land first.
public final class ZWOFrameSource: FrameSource, CameraErrorReporting, @unchecked Sendable {
    private struct State {
        var info: ZWOCameraInfo?
        var capabilities: CameraCapabilities?
        var settings = CameraSettings()
        var run: CaptureRun?
    }

    private let driver: any ZWOCameraDriver
    private let state = Mutex(State())
    private let lifecycle = AsyncSerialLock()

    /// A source that is stopped.
    /// - Parameter driver: The camera's driver.
    public init(driver: any ZWOCameraDriver) {
        self.driver = driver
    }

    // MARK: FrameSource

    /// Opens the camera and starts capturing; an earlier capture ends first.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: An error when there is no camera or it can't be started.
    public func start(settings: CameraSettings) async throws -> FrameStreamStart {
        try await lifecycle.withLock { try await startLocked(settings: settings) }
    }

    /// The work of `start`. Call it only while holding `lifecycle`.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: An error when there is no camera or it can't be started.
    private func startLocked(settings: CameraSettings) async throws -> FrameStreamStart {
        await stopLocked()
        let info = try driver.open()
        let caps = Self.capabilities(for: info)
        let applied = Self.snapped(caps.clamped(settings))
        let region = ZWORegion.centered(sensorWidth: info.sensorWidth, sensorHeight: info.sensorHeight,
                                        zoom: applied.zoom)
        let exposure = ZWOExposure(seconds: applied.exposureDuration, gain: Self.gain(for: applied.iso, info: info))
        do {
            try driver.setRegion(region)
            try driver.setExposure(seconds: exposure.seconds, gain: exposure.gain)
            try driver.startVideo()
        } catch {
            driver.close()
            throw error
        }

        let (stream, cont) = AsyncStream.makeStream(of: CapturedFrame.self, bufferingPolicy: .bufferingNewest(1))
        let run = CaptureRun(driver: driver, continuation: cont, region: region, exposure: exposure)
        state.withLock { s in
            s.info = info
            s.capabilities = caps
            s.settings = applied
            s.run = run
        }
        run.launch()
        return FrameStreamStart(frames: stream, capabilities: caps, settings: applied)
    }

    /// Uses new settings from the next frame on.
    /// - Parameter settings: The settings.
    /// - Returns: The settings in use and what the camera can do.
    /// - Throws: `ZWOCameraError.noCamera` when the camera isn't running.
    public func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities) {
        try state.withLock { s in
            guard let info = s.info, let caps = s.capabilities else { throw ZWOCameraError.noCamera }
            let applied = Self.snapped(caps.clamped(settings))
            let region = applied.zoom != s.settings.zoom
                ? ZWORegion.centered(sensorWidth: info.sensorWidth, sensorHeight: info.sensorHeight, zoom: applied.zoom)
                : nil
            s.run?.queue(region: region,
                         exposure: ZWOExposure(seconds: applied.exposureDuration, gain: Self.gain(for: applied.iso, info: info)))
            s.settings = applied
            return (applied, caps)
        }
    }

    /// Stops capturing and closes the camera.
    public func stop() async {
        await lifecycle.withLock { await stopLocked() }
    }

    /// Why the current run's frame stream ended (the camera failed or refused a setting), or
    /// nil while it runs, after `stop`, or before any `start`. Read it once the stream ends.
    public var lastError: (any Error)? {
        state.withLock { $0.run }?.error
    }

    /// The work of `stop`. Call it only while holding `lifecycle`.
    private func stopLocked() async {
        guard let run = state.withLock({ s -> CaptureRun? in
            defer { s.run = nil }
            return s.run
        }) else { return }
        await run.stop()
    }

    // MARK: Mapping

    /// What the app lets the user do with a camera.
    /// - Parameter info: What the camera reports about itself.
    /// - Returns: The capabilities; exposures are limited to 5 seconds.
    static func capabilities(for info: ZWOCameraInfo) -> CameraCapabilities {
        let maxExposure = min(info.exposureRange.upperBound, 5)
        let minExposure = min(info.exposureRange.lowerBound, maxExposure)
        return CameraCapabilities(
            lenses: [.wide],
            exposureRange: minExposure...maxExposure,
            isoRange: ZWOGain.isoEquivalent(gain: info.gainRange.lowerBound)...ZWOGain.isoEquivalent(gain: info.gainRange.upperBound),
            zoomRange: ZWORegion.zoomRange,
            supportsFocusLock: false,
            sensitivity: .gain
        )
    }

    /// The zoom snapped to one the camera offers (1× or 2×), so callers see the zoom in use.
    /// - Parameter settings: The settings asked for.
    /// - Returns: The settings with an offered zoom.
    static func snapped(_ settings: CameraSettings) -> CameraSettings {
        var s = settings
        s.zoom = ZWORegion.snappedZoom(s.zoom)
        return s
    }

    /// `iso` is already clamped to the ISO-equivalents of the gain range, so it is positive.
    /// - Parameters:
    ///   - iso: The ISO-equivalent.
    ///   - info: The camera.
    /// - Returns: The gain, within the camera's range.
    static func gain(for iso: Double, info: ZWOCameraInfo) -> Int {
        guard iso > 0, iso.isFinite else { return info.gainRange.lowerBound }
        return ZWOGain.gain(isoEquivalent: iso).clamped(to: info.gainRange)
    }
}

/// A FIFO lock for async code: holders may suspend while holding it.
private final class AsyncSerialLock: Sendable {
    private struct State {
        var held = false
        var waiters: [CheckedContinuation<Void, Never>] = []
    }

    private let state = Mutex(State())

    /// Runs something while no one else holds the lock.
    /// - Parameter body: What to run.
    /// - Returns: What `body` returns.
    /// - Throws: Whatever `body` throws.
    func withLock<T: Sendable>(_ body: () async throws -> T) async rethrows -> T {
        await lock()
        defer { unlock() }
        return try await body()
    }

    /// Waits for the lock and takes it. Waiting tasks get it in order.
    private func lock() async {
        await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
            let acquired = state.withLock { s in
                if s.held { s.waiters.append(c); return false }
                s.held = true
                return true
            }
            if acquired { c.resume() }
        }
    }

    /// Hands the lock straight to the next waiter, if any.
    private func unlock() {
        let next = state.withLock { s -> CheckedContinuation<Void, Never>? in
            if s.waiters.isEmpty { s.held = false; return nil }
            return s.waiters.removeFirst()
        }
        next?.resume()
    }
}

private struct ZWOExposure: Equatable, Sendable {
    var seconds: Double
    var gain: Int
}

/// One capture session: a thread reading frames until stopped or the camera fails.
private final class CaptureRun: @unchecked Sendable {
    private struct State {
        var continuation: AsyncStream<CapturedFrame>.Continuation?
        var region: ZWORegion
        var pendingRegion: ZWORegion?
        var pendingExposure: ZWOExposure?
        var stopRequested = false
        var finished = false
        var error: (any Error)?
        var exitWaiters: [CheckedContinuation<Void, Never>] = []
    }

    private let driver: any ZWOCameraDriver
    private let state: Mutex<State>
    private let initialExposure: ZWOExposure

    /// A capture that hasn't started.
    /// - Parameters:
    ///   - driver: The opened camera.
    ///   - continuation: Gets the frames.
    ///   - region: The part of the sensor to read first.
    ///   - exposure: The exposure to start with.
    init(driver: any ZWOCameraDriver, continuation: AsyncStream<CapturedFrame>.Continuation,
         region: ZWORegion, exposure: ZWOExposure) {
        self.driver = driver
        self.initialExposure = exposure
        state = Mutex(State(continuation: continuation, region: region))
    }

    /// Starts the capture thread.
    func launch() {
        let thread = Thread { [self] in captureLoop() }
        thread.name = "ZWOFrameSource.capture"
        thread.qualityOfService = .userInitiated
        thread.start()
    }

    /// The error that ended the capture loop, if any; set before the stream finishes.
    var error: (any Error)? { state.withLock { $0.error } }

    /// Asks for new settings, used before the next frame.
    /// - Parameters:
    ///   - region: The part of the sensor to read, or nil to keep it.
    ///   - exposure: The exposure.
    func queue(region: ZWORegion?, exposure: ZWOExposure) {
        state.withLock { s in
            if let region { s.pendingRegion = region }
            s.pendingExposure = exposure
        }
    }

    /// Finishes the stream now, then waits for the capture thread to close the driver.
    func stop() async {
        state.withLock { s in
            s.stopRequested = true
            s.continuation?.finish()
            s.continuation = nil
        }
        await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
            let done = state.withLock { s in
                if s.finished { return true }
                s.exitWaiters.append(c)
                return false
            }
            if done { c.resume() }
        }
    }

    // MARK: Capture thread

    /// Reads frames until the capture is stopped or the camera is gone. Runs on the capture thread.
    private func captureLoop() {
        var region = state.withLock { $0.region }
        var exposure = initialExposure
        var buffer = [UInt16](repeating: 0, count: region.width * region.height)
        do {
            while true {
                let (stop, newRegion, newExposure) = state.withLock { s in
                    defer { s.pendingRegion = nil; s.pendingExposure = nil }
                    return (s.stopRequested, s.pendingRegion, s.pendingExposure)
                }
                if stop { break }
                if let newRegion, newRegion != region {
                    try driver.setRegion(newRegion)
                    region = newRegion
                    buffer = [UInt16](repeating: 0, count: region.width * region.height)
                    state.withLock { $0.region = newRegion }
                }
                if let newExposure, newExposure != exposure {
                    try driver.setExposure(seconds: newExposure.seconds, gain: newExposure.gain)
                    exposure = newExposure
                }
                let timeout = exposure.seconds * 2 + 0.5
                let got = try buffer.withUnsafeMutableBufferPointer {
                    try driver.readFrame(into: $0, timeout: timeout)
                }
                guard got else { continue }
                let image = buffer.withUnsafeBufferPointer {
                    ZWOFrameConverter.luma(raw16: $0, width: region.width, height: region.height,
                                           downscale: region.downscale, significantBits: 16)
                }
                let frame = CapturedFrame(image: image, timestamp: ProcessInfo.processInfo.systemUptime)
                state.withLock { _ = $0.continuation?.yield(frame) }
            }
        } catch {
            // The camera is gone (or refused a setting): end the stream, keeping the reason.
            state.withLock { $0.error = error }
        }
        driver.close()
        let waiters = state.withLock { s in
            s.continuation?.finish()
            s.continuation = nil
            s.finished = true
            defer { s.exitWaiters = [] }
            return s.exitWaiters
        }
        for w in waiters { w.resume() }
    }
}
