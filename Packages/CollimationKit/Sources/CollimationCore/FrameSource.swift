import Foundation

/// One luminance frame from a camera (already downscaled for analysis).
public struct CapturedFrame: Sendable {
    public var image: LumaImage
    /// Seconds, monotonic within one stream.
    public var timestamp: Double

    public init(image: LumaImage, timestamp: Double) {
        self.image = image
        self.timestamp = timestamp
    }
}

public struct FrameStreamStart: Sendable {
    /// Frames keep only the newest pending frame, so a slow consumer never falls behind.
    public var frames: AsyncStream<CapturedFrame>
    public var capabilities: CameraCapabilities
    /// Settings actually applied (clamped to capabilities).
    public var settings: CameraSettings

    public init(frames: AsyncStream<CapturedFrame>, capabilities: CameraCapabilities, settings: CameraSettings) {
        self.frames = frames
        self.capabilities = capabilities
        self.settings = settings
    }
}

/// A camera (real or simulated) that produces luminance frames.
public protocol FrameSource: AnyObject, Sendable {
    /// Starts capturing. Each call returns a new stream; the previous one finishes.
    func start(settings: CameraSettings) async throws -> FrameStreamStart
    /// Applies new settings; returns the settings actually used and the (possibly changed) capabilities.
    func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities)
    func stop() async
}

/// A frame source that can say why its frame stream ended.
public protocol CameraErrorReporting: AnyObject {
    /// Why the current stream ended (the camera failed, was unplugged or refused a setting),
    /// or nil while it runs, after `stop`, or before any `start`. Read it once the stream ends.
    var lastError: (any Error)? { get }
}
