// CollimationBuddyMac/Camera/VideoCaptureSource.swift
//
// Purpose:
//   An ordinary USB (UVC) camera on the Mac as a frame source: a webcam-style planetary or
//   guide camera, a modified webcam, or a capture device. AVFoundation streams the video;
//   UVCCameraControl sets manual exposure and gain when the camera supports them, since
//   AVFoundation cannot on macOS. Only cameras attached by USB are used:
//   never the Mac's own, a virtual one or an iPhone (Continuity Camera).
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

@preconcurrency import AVFoundation
import CollimationCore
import Synchronization

/// Errors only a USB camera reports. Missing and unplugged cameras use `ZWOCameraError`, so
/// the session retries them like a ZWO camera.
enum VideoCaptureError: LocalizedError {
    case notAuthorized
    case cannotAddInput

    var errorDescription: String? {
        switch self {
        case .notAuthorized: "Camera access is off. Turn on Collimation Buddy in System Settings › Privacy & Security › Camera."
        case .cannotAddInput: "The USB camera could not be started."
        }
    }
}

/// The first external USB camera, with UVC manual exposure and gain when available.
/// Frames are the luminance plane, cropped for zoom (1× whole frame, 2× its centre) and
/// box-downscaled to about 960 pixels wide (`UVCConversions.crop`).
///
/// Threading: session, device and UVC calls run on `sessionQueue`; frames arrive on
/// `videoQueue`; what both read (continuation, zoom, error) is under `state`.
final class VideoCaptureSource: NSObject, FrameSource, CameraErrorReporting,
    AVCaptureVideoDataOutputSampleBufferDelegate, @unchecked Sendable {
    private struct State {
        var continuation: AsyncStream<CapturedFrame>.Continuation?
        var zoom: Double = 1
        var error: (any Error)?
    }

    private let session = AVCaptureSession()
    private let output = AVCaptureVideoDataOutput()
    private let sessionQueue = DispatchQueue(label: "VideoCaptureSource.session")
    private let videoQueue = DispatchQueue(label: "VideoCaptureSource.video", qos: .userInitiated)
    private let state = Mutex(State())

    /// The longest exposure offered, in seconds (as for ZWO cameras).
    private static let maxExposure = 5.0
    /// Exposure and ISO shown when the camera sets its own exposure.
    private static let fixedExposure = 1.0 / 30
    /// The ISO shown for a camera whose gain can't be set.
    private static let fixedISO = 100.0

    // sessionQueue only
    private var device: AVCaptureDevice?
    private var input: AVCaptureDeviceInput?
    private var controls: UVCCameraControl?
    private var capabilities: CameraCapabilities?
    /// Told when the camera is unplugged or the session fails; empty while stopped.
    private var observers: [any NSObjectProtocol] = []

    /// The first camera attached by USB, or nil when there is none. Never the Mac's own camera or
    /// an iPhone: "external" alone is not enough, as macOS can list an iPhone as external too
    /// (NSCameraUseContinuityCameraDeviceType in Info.plist also keeps it off this list).
    /// - Returns: The camera, or nil.
    static func firstUSBDevice() -> AVCaptureDevice? {
        AVCaptureDevice.DiscoverySession(deviceTypes: [.external], mediaType: .video, position: .unspecified)
            .devices.first {
                $0.isConnected && !$0.isSuspended
                    && UVCConversions.isUSBCamera(transportType: $0.transportType, isContinuityCamera: $0.isContinuityCamera)
            }
    }

    // MARK: FrameSource

    /// Starts the USB camera, asking for permission first. An earlier stream finishes.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: `VideoCaptureError.notAuthorized` when access isn't allowed, `ZWOCameraError.noCamera`
    ///   without a USB camera, or an error when it can't be set up.
    func start(settings: CameraSettings) async throws -> FrameStreamStart {
        guard await AVCaptureDevice.requestAccess(for: .video) else { throw VideoCaptureError.notAuthorized }
        let (stream, cont) = AsyncStream.makeStream(of: CapturedFrame.self, bufferingPolicy: .bufferingNewest(1))
        state.withLock { s in
            s.continuation?.finish()
            s.continuation = cont
            s.error = nil
        }
        do {
            let (applied, caps) = try await onSessionQueue { try self.startSession(settings) }
            return FrameStreamStart(frames: stream, capabilities: caps, settings: applied)
        } catch {
            state.withLock { s in
                s.continuation?.finish()
                s.continuation = nil
            }
            throw error
        }
    }

    /// Changes the camera's settings.
    /// - Parameter settings: The settings.
    /// - Returns: The settings in use and what the camera can do.
    /// - Throws: `ZWOCameraError.noCamera` when the camera isn't running.
    func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities) {
        try await onSessionQueue {
            guard let caps = self.capabilities else { throw ZWOCameraError.noCamera }
            return (self.applyLocked(settings, caps: caps), caps)
        }
    }

    /// Stops the camera and finishes the stream.
    func stop() async {
        state.withLock { s in
            s.continuation?.finish()
            s.continuation = nil
        }
        _ = try? await onSessionQueue { self.teardown() }
    }

    var lastError: (any Error)? { state.withLock { $0.error } }

    // MARK: Frames (videoQueue)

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
        let zoom = state.withLock { $0.zoom }
        let crop = UVCConversions.crop(width: w, height: h, zoom: zoom)
        let start = crop.y * bpr + crop.x
        let image = LumaImage(
            width: crop.width, height: crop.height, bytesPerRow: bpr,
            base: UnsafeRawBufferPointer(start: base + start, count: bpr * h - start),
            downscale: crop.downscale
        )
        let t = CMSampleBufferGetPresentationTimeStamp(sampleBuffer).seconds
        state.withLock { _ = $0.continuation?.yield(CapturedFrame(image: image, timestamp: t)) }
    }

    // MARK: Session (sessionQueue)

    /// Runs something on the session's queue and waits for it.
    /// - Parameter body: What to run.
    /// - Returns: What `body` returns.
    /// - Throws: Whatever `body` throws.
    private func onSessionQueue<T: Sendable>(_ body: @escaping @Sendable () throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { cont in
            sessionQueue.async { cont.resume(with: Result { try body() }) }
        }
    }

    /// Sets up the first USB camera and starts it. Runs on the session's queue.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The settings in use and what the camera can do.
    /// - Throws: `ZWOCameraError.noCamera` without a USB camera, or an error when it can't be set up.
    private func startSession(_ settings: CameraSettings) throws -> (CameraSettings, CameraCapabilities) {
        teardown()
        guard let dev = Self.firstUSBDevice() else { throw ZWOCameraError.noCamera }

        session.beginConfiguration()
        do {
            let newInput = try AVCaptureDeviceInput(device: dev)
            guard session.canAddInput(newInput) else { throw VideoCaptureError.cannotAddInput }
            session.addInput(newInput)
            input = newInput
            if let format = Self.largestFormat(of: dev) {
                try dev.lockForConfiguration()
                dev.activeFormat = format
                dev.unlockForConfiguration()
            }
            if !session.outputs.contains(output) {
                output.videoSettings = [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarFullRange]
                output.alwaysDiscardsLateVideoFrames = true
                output.setSampleBufferDelegate(self, queue: videoQueue)
                guard session.canAddOutput(output) else { throw VideoCaptureError.cannotAddInput }
                session.addOutput(output)
            }
            session.commitConfiguration()
        } catch {
            session.commitConfiguration()
            teardown()
            throw error
        }
        device = dev
        let center = NotificationCenter.default
        observers = [
            center.addObserver(forName: AVCaptureDevice.wasDisconnectedNotification, object: dev, queue: nil) { [weak self] _ in
                self?.cameraFailed(ZWOCameraError.unplugged)
            },
            center.addObserver(forName: AVCaptureSession.runtimeErrorNotification, object: session, queue: nil) { [weak self] note in
                self?.cameraFailed(note.userInfo?[AVCaptureSessionErrorKey] as? AVError ?? VideoCaptureError.cannotAddInput)
            }
        ]
        session.startRunning()

        // After the session starts: starting the stream can reset the camera's settings.
        let ids = Self.usbIDs(of: dev)
        controls = ids.flatMap { UVCCameraControl(vendorID: $0.vendor, productID: $0.product, locationID: $0.location) }
        let dims = CMVideoFormatDescriptionGetDimensions(dev.activeFormat.formatDescription)
        let caps = Self.capabilities(controls: controls, frameWidth: Int(dims.width))
        capabilities = caps
        return (applyLocked(settings, caps: caps), caps)
    }

    /// Clamps the settings, sends exposure and gain to the camera, and records the zoom.
    /// - Parameters:
    ///   - settings: The settings asked for.
    ///   - caps: What the camera can do.
    /// - Returns: The settings in use.
    private func applyLocked(_ settings: CameraSettings, caps: CameraCapabilities) -> CameraSettings {
        var s = caps.clamped(settings)
        if caps.zoomRange.upperBound >= 2 { s.zoom = ZWORegion.snappedZoom(s.zoom) }
        if let controls {
            controls.setExposure(units: UVCConversions.exposureUnits(seconds: s.exposureDuration))
            if let range = controls.gainRange {
                controls.setGain(UVCConversions.gain(isoEquivalent: s.iso, range: range))
            }
        }
        let zoom = s.zoom
        state.withLock { $0.zoom = zoom }
        return s
    }

    /// Stops the session and lets go of the camera.
    private func teardown() {
        observers.forEach(NotificationCenter.default.removeObserver)
        observers = []
        if session.isRunning { session.stopRunning() }
        if let input {
            session.beginConfiguration()
            session.removeInput(input)
            session.commitConfiguration()
        }
        input = nil
        device = nil
        controls = nil
        capabilities = nil
    }

    /// The camera went away or stopped by itself: ends the stream with `error`. The session retries
    /// after `unplugged` and shows anything else.
    /// - Parameter error: Why. When there are several, the first is kept: unplugging can also fail
    ///   the session.
    private func cameraFailed(_ error: any Error) {
        state.withLock { s in
            if s.error == nil || (error as? ZWOCameraError)?.isCameraMissing == true { s.error = error }
            s.continuation?.finish()
            s.continuation = nil
        }
        sessionQueue.async { self.teardown() }
    }

    // MARK: Helpers

    /// What the camera offers: UVC exposure and gain when it has them, otherwise a fixed
    /// exposure that the camera chooses itself.
    /// - Parameters:
    ///   - controls: The camera's USB controls, or nil when it has none.
    ///   - frameWidth: Width of its frames in pixels.
    /// - Returns: The capabilities.
    static func capabilities(controls: UVCCameraControl?, frameWidth: Int) -> CameraCapabilities {
        let zoom = UVCConversions.zoomRange(width: frameWidth)
        guard let controls, let units = controls.exposureRange else {
            return CameraCapabilities(lenses: [.wide], exposureRange: fixedExposure...fixedExposure,
                                      isoRange: fixedISO...fixedISO, zoomRange: zoom, supportsFocusLock: false,
                                      sensitivity: .gain, manualExposure: false)
        }
        let lo = UVCConversions.seconds(exposureUnits: units.lowerBound)
        let hi = max(lo, min(UVCConversions.seconds(exposureUnits: units.upperBound), maxExposure))
        let iso = controls.gainRange.map {
            UVCConversions.isoEquivalent(gain: $0.lowerBound, range: $0)...UVCConversions.isoEquivalent(gain: $0.upperBound, range: $0)
        } ?? fixedISO...fixedISO
        return CameraCapabilities(lenses: [.wide], exposureRange: lo...hi, isoRange: iso, zoomRange: zoom,
                                  supportsFocusLock: false, sensitivity: .gain, manualExposure: true)
    }

    /// The format with the most pixels, preferring higher frame rates among equal sizes.
    /// - Parameter device: The camera.
    /// - Returns: The format, or nil when the camera has none.
    private static func largestFormat(of device: AVCaptureDevice) -> AVCaptureDevice.Format? {
        device.formats.max { a, b in
            let da = CMVideoFormatDescriptionGetDimensions(a.formatDescription)
            let db = CMVideoFormatDescriptionGetDimensions(b.formatDescription)
            let pa = Int(da.width) * Int(da.height), pb = Int(db.width) * Int(db.height)
            if pa != pb { return pa < pb }
            let ra = a.videoSupportedFrameRateRanges.map(\.maxFrameRate).max() ?? 0
            let rb = b.videoSupportedFrameRateRanges.map(\.maxFrameRate).max() ?? 0
            return ra < rb
        }
    }

    /// USB vendor and product IDs from a UVC device's model ID ("UVC Camera VendorID_1133
    /// ProductID_2093"), and its IOKit location ID from the start of its unique ID
    /// ("0x14100000046d085c"). Nil when the model ID has no USB IDs.
    /// - Parameter device: The camera.
    /// - Returns: The IDs, or nil when the model ID doesn't hold them.
    static func usbIDs(of device: AVCaptureDevice) -> (vendor: UInt16, product: UInt16, location: UInt32)? {
        usbIDs(modelID: device.modelID, uniqueID: device.uniqueID)
    }

    /// See `usbIDs(of:)`. The location is 0 (any device) when the unique ID has none.
    /// - Parameters:
    ///   - modelID: The camera's model ID.
    ///   - uniqueID: The camera's unique ID.
    /// - Returns: The IDs, or nil when the model ID doesn't hold them.
    static func usbIDs(modelID: String, uniqueID: String) -> (vendor: UInt16, product: UInt16, location: UInt32)? {
        /// The number right after a word in the model ID.
        func number(after key: String) -> UInt16? {
            guard let r = modelID.range(of: key) else { return nil }
            return UInt16(modelID[r.upperBound...].prefix { $0.isNumber })
        }
        guard let vendor = number(after: "VendorID_"), let product = number(after: "ProductID_") else { return nil }
        var location: UInt32 = 0
        if uniqueID.hasPrefix("0x"), uniqueID.count >= 18 {
            location = UInt32(uniqueID.dropFirst(2).prefix(8), radix: 16) ?? 0
        }
        return (vendor, product, location)
    }
}
