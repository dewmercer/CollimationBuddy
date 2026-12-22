// CollimationBuddy/Camera/CameraService.swift
//
// Purpose:
//   The iPhone's camera as a source of frames: choosing the lens, setting exposure, zoom and focus,
//   and carrying on after interruptions.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

@preconcurrency import AVFoundation
import CollimationCore
import Synchronization

enum CameraError: LocalizedError {
    case notAuthorized
    case noCamera
    case cannotAddInput

    var errorDescription: String? {
        switch self {
        case .notAuthorized: "Camera access is off. Enable it in Settings › Collimation Buddy."
        case .noCamera: "No back camera is available on this device."
        case .cannotAddInput: "The camera could not be started."
        }
    }
}

/// The back camera with manual exposure, ISO, zoom and locked focus. Frames are the Y
/// (luminance) plane, box-downscaled 2× (1920×1080 → 960×540) for analysis and display.
///
/// Threading: all session and device state lives on `sessionQueue`; frames arrive on
/// `videoQueue`; the frame continuation is guarded by a mutex.
final class CameraService: NSObject, FrameSource, CameraErrorReporting, AVCaptureVideoDataOutputSampleBufferDelegate, @unchecked Sendable {
    private let session = AVCaptureSession()
    private let output = AVCaptureVideoDataOutput()
    private let sessionQueue = DispatchQueue(label: "CameraService.session")
    private let videoQueue = DispatchQueue(label: "CameraService.video", qos: .userInitiated)
    private let continuation = Mutex<AsyncStream<CapturedFrame>.Continuation?>(nil)
    private let downscale = 2
    private let error = Mutex<(any Error)?>(nil)
    /// Told why the system took the camera away for now. Set before `start`; called on any thread.
    var onInterruption: (@Sendable (String) -> Void)?
    /// A second failure within this many seconds of restarting the camera ends the stream.
    private static let restartInterval: TimeInterval = 5

    // sessionQueue only
    private var device: AVCaptureDevice?
    private var input: AVCaptureDeviceInput?
    private var lens: CameraLens?
    private var observers: [any NSObjectProtocol] = []
    private var lastRestart = -TimeInterval.infinity

    var lastError: (any Error)? { error.withLock { $0 } }

    deinit { observers.forEach(NotificationCenter.default.removeObserver) }

    // MARK: FrameSource

    /// Starts the camera, asking for permission first. An earlier stream finishes.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: `CameraError` when access isn't allowed or there is no camera; an AVFoundation error when
    ///   it can't be set up.
    func start(settings: CameraSettings) async throws -> FrameStreamStart {
        guard await AVCaptureDevice.requestAccess(for: .video) else { throw CameraError.notAuthorized }
        let (stream, cont) = AsyncStream.makeStream(of: CapturedFrame.self, bufferingPolicy: .bufferingNewest(1))
        continuation.withLock { old in
            old?.finish()
            old = cont
        }
        error.withLock { $0 = nil }
        let (applied, caps) = try await onSessionQueue {
            self.observeSession()
            let r = try self.configure(settings)
            if !self.session.isRunning { self.session.startRunning() }
            return r
        }
        return FrameStreamStart(frames: stream, capabilities: caps, settings: applied)
    }

    /// Changes the camera's settings.
    /// - Parameter settings: The settings.
    /// - Returns: The settings in use and what the camera can do now.
    /// - Throws: `CameraError.noCamera` without a camera; an AVFoundation error when it can't be set up.
    func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities) {
        try await onSessionQueue { try self.configure(settings) }
    }

    /// Stops the camera and finishes the stream.
    func stop() async {
        continuation.withLock { c in
            c?.finish()
            c = nil
        }
        _ = try? await onSessionQueue { self.session.stopRunning() }
    }

    // MARK: Failures

    /// Listens for the session failing or being interrupted, from the first start on.
    private func observeSession() {
        guard observers.isEmpty else { return }
        let center = NotificationCenter.default
        observers = [
            center.addObserver(forName: AVCaptureSession.runtimeErrorNotification, object: session, queue: nil) { [weak self] note in
                let error = note.userInfo?[AVCaptureSessionErrorKey] as? AVError
                guard let self else { return }
                self.sessionQueue.async { self.sessionFailed(error) }
            },
            center.addObserver(forName: AVCaptureSession.wasInterruptedNotification, object: session, queue: nil) { [weak self] note in
                let reason = (note.userInfo?[AVCaptureSessionInterruptionReasonKey] as? Int)
                    .flatMap(AVCaptureSession.InterruptionReason.init)
                if let message = Self.message(for: reason) { self?.onInterruption?(message) }
            }
        ]
    }

    /// The session stopped by itself (sessionQueue): starts it again, or ends the stream when that
    /// was tried a moment ago.
    /// - Parameter failure: Why it stopped, or nil when unknown.
    private func sessionFailed(_ failure: AVError?) {
        guard continuation.withLock({ $0 != nil }) else { return } // stopped in the meantime
        let now = ProcessInfo.processInfo.systemUptime
        if now - lastRestart > Self.restartInterval {
            lastRestart = now
            if !session.isRunning { session.startRunning() }
            if session.isRunning { return }
        }
        error.withLock { $0 = failure ?? CameraError.cannotAddInput }
        continuation.withLock { c in
            c?.finish()
            c = nil
        }
    }

    /// What to tell the user about an interruption; nil when the app went to the background, where
    /// the camera is off anyway.
    /// - Parameter reason: The reason the system gives, or nil.
    /// - Returns: The message, or nil.
    private static func message(for reason: AVCaptureSession.InterruptionReason?) -> String? {
        switch reason {
        case .videoDeviceNotAvailableInBackground: nil
        case .videoDeviceInUseByAnotherClient: "Another app is using the camera. It comes back when that app is done."
        case .videoDeviceNotAvailableWithMultipleForegroundApps: "The camera is off while another app shares the screen."
        case .videoDeviceNotAvailableDueToSystemPressure: "The camera is off because the iPhone is too hot. Let it cool down."
        default: "The camera was interrupted."
        }
    }

    // MARK: Frames

    /// Turns a frame from the camera into a grayscale image and passes it on. Runs on the video queue.
    /// - Parameters:
    ///   - output: The camera's output.
    ///   - sampleBuffer: The frame.
    ///   - connection: Where it comes from.
    func captureOutput(_ output: AVCaptureOutput, didOutput sampleBuffer: CMSampleBuffer, from connection: AVCaptureConnection) {
        guard let pb = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        CVPixelBufferLockBaseAddress(pb, .readOnly)
        defer { CVPixelBufferUnlockBaseAddress(pb, .readOnly) }
        guard let base = CVPixelBufferGetBaseAddressOfPlane(pb, 0) else { return }
        let w = CVPixelBufferGetWidthOfPlane(pb, 0)
        let h = CVPixelBufferGetHeightOfPlane(pb, 0)
        let bpr = CVPixelBufferGetBytesPerRowOfPlane(pb, 0)
        let image = LumaImage(
            width: w, height: h, bytesPerRow: bpr,
            base: UnsafeRawBufferPointer(start: base, count: bpr * h),
            downscale: downscale
        )
        let t = CMSampleBufferGetPresentationTimeStamp(sampleBuffer).seconds
        continuation.withLock { _ = $0?.yield(CapturedFrame(image: image, timestamp: t)) }
    }

    // MARK: Configuration (sessionQueue)

    /// Runs something on the session's queue and waits for it.
    /// - Parameter body: What to run.
    /// - Returns: What `body` returns.
    /// - Throws: Whatever `body` throws.
    private func onSessionQueue<T: Sendable>(_ body: @escaping @Sendable () throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { cont in
            sessionQueue.async { cont.resume(with: Result { try body() }) }
        }
    }

    /// Sets the camera up for the settings, changing the lens when needed. Runs on the session's queue.
    /// - Parameter requested: The settings asked for.
    /// - Returns: The settings in use and what the camera can do.
    /// - Throws: `CameraError.noCamera` without a camera; an AVFoundation error when it can't be set up.
    private func configure(_ requested: CameraSettings) throws -> (CameraSettings, CameraCapabilities) {
        if device == nil || lens != requested.lens {
            try selectDevice(requested.lens)
        }
        guard let device else { throw CameraError.noCamera }
        let caps = capabilities(of: device)
        var s = caps.clamped(requested)
        s.lens = lens ?? .wide

        try device.lockForConfiguration()
        defer { device.unlockForConfiguration() }

        if caps.supportsFocusLock {
            device.setFocusModeLocked(lensPosition: Float(s.lensPosition), completionHandler: nil)
        }

        // Frame duration must cover the exposure, within what the format supports.
        let fmt = device.activeFormat
        let ranges = fmt.videoSupportedFrameRateRanges
        let shortestFrame = ranges.map(\.minFrameDuration).min() ?? CMTime(value: 1, timescale: 60)
        let longestFrame = ranges.map(\.maxFrameDuration).max() ?? CMTime(value: 1, timescale: 2)
        var exposure = CMTime(seconds: s.exposureDuration, preferredTimescale: 1_000_000)
        exposure = CMTimeMinimum(exposure, longestFrame)
        var frame = CMTimeMaximum(exposure, CMTime(value: 1, timescale: 30))
        frame = CMTimeMinimum(CMTimeMaximum(frame, shortestFrame), longestFrame)
        device.activeVideoMinFrameDuration = frame
        device.activeVideoMaxFrameDuration = frame

        if device.isExposureModeSupported(.custom) {
            exposure = CMTimeMaximum(CMTimeMinimum(exposure, fmt.maxExposureDuration), fmt.minExposureDuration)
            device.setExposureModeCustom(duration: exposure, iso: Float(s.iso), completionHandler: nil)
            s.exposureDuration = exposure.seconds
        }
        if device.isWhiteBalanceModeSupported(.locked) {
            device.whiteBalanceMode = .locked
        }
        device.videoZoomFactor = CGFloat(s.zoom)
        return (s, caps)
    }

    /// Switches the session to a lens. Runs on the session's queue.
    /// - Parameter lens: The lens; the wide one is used when the iPhone doesn't have it.
    /// - Throws: `CameraError.noCamera` without a camera; an AVFoundation error when it can't be opened.
    private func selectDevice(_ lens: CameraLens) throws {
        let type: AVCaptureDevice.DeviceType = lens == .telephoto ? .builtInTelephotoCamera : .builtInWideAngleCamera
        guard let dev = AVCaptureDevice.default(type, for: .video, position: .back)
            ?? AVCaptureDevice.default(.builtInWideAngleCamera, for: .video, position: .back)
        else { throw CameraError.noCamera }

        // Made before the session changes, so a failure here leaves the current camera running.
        let newInput = try AVCaptureDeviceInput(device: dev)
        session.beginConfiguration()
        defer { session.commitConfiguration() }
        if session.canSetSessionPreset(.hd1920x1080) { session.sessionPreset = .hd1920x1080 }
        // Two camera inputs rarely fit at once, so the old one goes before the check.
        if let input { session.removeInput(input) }
        guard session.canAddInput(newInput) else {
            if let input, session.canAddInput(input) {
                session.addInput(input) // keep the camera we had
            } else {
                // No input at all: forget the old camera so the next configure selects one.
                input = nil
                device = nil
                self.lens = nil
            }
            throw CameraError.cannotAddInput
        }
        session.addInput(newInput)
        if !session.outputs.contains(output) {
            output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarFullRange]
            output.alwaysDiscardsLateVideoFrames = true
            output.setSampleBufferDelegate(self, queue: videoQueue)
            if session.canAddOutput(output) { session.addOutput(output) }
        }
        input = newInput
        device = dev
        self.lens = dev.deviceType == .builtInTelephotoCamera ? .telephoto : .wide
    }

    /// What the camera can do.
    /// - Parameter dev: The camera.
    /// - Returns: Its capabilities.
    private func capabilities(of dev: AVCaptureDevice) -> CameraCapabilities {
        let fmt = dev.activeFormat
        let longestFrame = fmt.videoSupportedFrameRateRanges.map(\.maxFrameDuration).max()?.seconds ?? 0.5
        let maxExposure = min(fmt.maxExposureDuration.seconds, longestFrame)
        let hasTele = AVCaptureDevice.default(.builtInTelephotoCamera, for: .video, position: .back) != nil
        return CameraCapabilities(
            lenses: hasTele ? [.wide, .telephoto] : [.wide],
            exposureRange: fmt.minExposureDuration.seconds...max(maxExposure, fmt.minExposureDuration.seconds),
            isoRange: Double(fmt.minISO)...Double(fmt.maxISO),
            zoomRange: Double(dev.minAvailableVideoZoomFactor)...Double(min(dev.maxAvailableVideoZoomFactor, 10)),
            supportsFocusLock: dev.isLockingFocusWithCustomLensPositionSupported
        )
    }
}
