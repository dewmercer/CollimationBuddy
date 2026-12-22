// Packages/CollimationKit/Sources/CollimationCore/FrameSource.swift
//
// Purpose:
//   What the app needs from a camera, whether it is real or simulated.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// One luminance frame from a camera (already downscaled for analysis).
public struct CapturedFrame: Sendable {
    public var image: LumaImage
    /// Seconds, monotonic within one stream.
    public var timestamp: Double

    /// A frame from a camera.
    /// - Parameters:
    ///   - image: The picture's brightness.
    ///   - timestamp: When it was taken, in seconds on the source's clock.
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

    /// What a camera reports when it starts.
    /// - Parameters:
    ///   - frames: The frames as they arrive.
    ///   - capabilities: What the camera can do.
    ///   - settings: The settings actually in use.
    public init(frames: AsyncStream<CapturedFrame>, capabilities: CameraCapabilities, settings: CameraSettings) {
        self.frames = frames
        self.capabilities = capabilities
        self.settings = settings
    }
}

/// A camera (real or simulated) that produces luminance frames.
public protocol FrameSource: AnyObject, Sendable {
    /// Starts capturing. Each call returns a new stream; the previous one finishes.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: An error when the camera can't be opened or used.
    func start(settings: CameraSettings) async throws -> FrameStreamStart
    /// Applies new settings; returns the settings actually used and the (possibly changed) capabilities.
    /// - Parameter settings: The settings to use.
    /// - Returns: The settings in use and what the camera can do now.
    /// - Throws: An error when the camera refuses them or isn't running.
    func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities)
    /// Stops capturing and finishes the stream of frames.
    func stop() async
}

/// A frame source that can say why its frame stream ended.
public protocol CameraErrorReporting: AnyObject {
    /// Why the current stream ended (the camera failed, was unplugged or refused a setting),
    /// or nil while it runs, after `stop`, or before any `start`. Read it once the stream ends.
    var lastError: (any Error)? { get }
}
