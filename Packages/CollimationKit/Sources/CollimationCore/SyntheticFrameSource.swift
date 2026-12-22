// Packages/CollimationKit/Sources/CollimationCore/SyntheticFrameSource.swift
//
// Purpose:
//   A simulated camera that shows an artificial star, which reacts to the camera settings, the
//   screws and the mount.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A simulated defocused star for the iOS Simulator, the Mac, demos and tests.
/// It responds to exposure, ISO, zoom and focus like a real camera would, and adds
/// seeing jitter. Later milestones move the star (mount) and the shadow (screws).
public actor SyntheticFrameSource: FrameSource {
    public struct Scene: Sendable, Equatable {
        public var width = 960
        public var height = 540
        /// Star center relative to the frame center, pixels.
        public var starOffset = Point2(0, 0)
        /// Shadow offset at zoom 1, pixels. Zero = collimated.
        public var shadowOffset = Point2(6, -3)
        /// Radii at zoom 1, pixels.
        public var outerRadius = 70.0
        public var innerRadius = 25.0
        /// RMS image motion from seeing, pixels.
        public var seeingJitter = 0.6
        public var noise = 3.0
        public var framesPerSecond = 10.0
        /// Shadow movement per full turn of tightening each secondary screw, pixels at zoom 1.
        /// Three directions 120° apart, rotated arbitrarily like a phone in an adapter.
        public var screwResponses: [ScrewID: Point2] = SyntheticFrameSource.Scene.defaultScrewResponses

        /// How far each screw moves the shadow per full turn, in pixels.
        public static let defaultScrewResponses: [ScrewID: Point2] = {
            let magnitude = 16.0 // 1/8 turn ≈ 2 px
            let base = 100.0 * .pi / 180
            var r: [ScrewID: Point2] = [:]
            for (k, id) in ScrewID.allCases.enumerated() {
                let a = base + Double(k) * 2 * .pi / 3
                r[id] = Point2(cos(a), sin(a)) * magnitude
            }
            return r
        }()

        /// The star shown in demo mode: out of collimation.
        public init() {}
    }

    public private(set) var scene: Scene
    public let capabilities = CameraCapabilities(
        lenses: [.wide, .telephoto],
        exposureRange: 0.001...1,
        isoRange: 50...3200,
        zoomRange: 1...5,
        supportsFocusLock: true
    )

    private var settings = CameraSettings()
    private var continuation: AsyncStream<CapturedFrame>.Continuation?
    private var task: Task<Void, Never>?
    private var rng = SplitMix64(seed: 42)
    private var frameIndex: UInt64 = 0

    /// A simulated camera that is stopped.
    /// - Parameter scene: The star to show.
    public init(scene: Scene = Scene()) {
        self.scene = scene
    }

    /// Shows another star from the next frame on.
    /// - Parameter scene: The star.
    public func setScene(_ scene: Scene) { self.scene = scene }

    /// Moves the star in the field (used by the simulated mount).
    /// - Parameter delta: How far, in pixels at 1× zoom.
    public func moveStar(by delta: Point2) { scene.starOffset = scene.starOffset + delta }

    /// Moves the shadow directly.
    /// - Parameter delta: How far, in pixels at 1× zoom.
    public func moveShadow(by delta: Point2) { scene.shadowOffset = scene.shadowOffset + delta }

    /// Simulates turning a secondary screw (positive = tighten).
    /// - Parameters:
    ///   - screw: The screw.
    ///   - turns: Full turns.
    public func turnScrew(_ screw: ScrewID, turns: Double) {
        guard let r = scene.screwResponses[screw] else { return }
        scene.shadowOffset = scene.shadowOffset + r * turns
    }

    /// Starts producing frames; an earlier stream finishes.
    /// - Parameter settings: The settings to start with.
    /// - Returns: The frames, and the capabilities and settings in use.
    /// - Throws: Nothing; the protocol allows it for real cameras.
    public func start(settings: CameraSettings) async throws -> FrameStreamStart {
        stopLoop()
        let (stream, cont) = AsyncStream.makeStream(of: CapturedFrame.self, bufferingPolicy: .bufferingNewest(1))
        continuation = cont
        self.settings = capabilities.clamped(settings)
        task = Task { [weak self] in
            while !Task.isCancelled {
                guard let interval = await self?.emitFrame() else { return }
                try? await Task.sleep(for: .seconds(interval))
            }
        }
        return FrameStreamStart(frames: stream, capabilities: capabilities, settings: self.settings)
    }

    /// Uses new settings from the next frame on.
    /// - Parameter settings: The settings.
    /// - Returns: The settings within what the camera can do, and those capabilities.
    /// - Throws: Nothing; the protocol allows it for real cameras.
    public func apply(_ settings: CameraSettings) async throws -> (CameraSettings, CameraCapabilities) {
        self.settings = capabilities.clamped(settings)
        return (self.settings, capabilities)
    }

    /// Stops producing frames and finishes the stream.
    public func stop() async { stopLoop() }

    /// Ends the task that produces frames and its stream.
    private func stopLoop() {
        task?.cancel()
        task = nil
        continuation?.finish()
        continuation = nil
    }

    /// Renders and publishes one frame; returns the delay until the next one.
    /// - Returns: Seconds.
    private func emitFrame() -> Double {
        let s = settings
        let lensScale = s.lens == .telephoto ? 2.0 : 1.0
        let zoom = s.zoom * lensScale
        var star = StarRenderer.Defocused()
        star.width = scene.width
        star.height = scene.height
        let jitter = Point2(rng.nextGaussian(), rng.nextGaussian()) * scene.seeingJitter
        star.center = Point2(Double(scene.width - 1) / 2, Double(scene.height - 1) / 2)
            + scene.starOffset * zoom + jitter
        star.outerRadius = scene.outerRadius * zoom
        star.innerRadius = scene.innerRadius * zoom
        star.shadowOffset = scene.shadowOffset * zoom + Point2(rng.nextGaussian(), rng.nextGaussian()) * (scene.seeingJitter * 0.3)
        // Same light spread over a larger disk when zoomed in.
        star.brightness = 170 * (s.exposureDuration * s.iso) / (400.0 / 30) / (zoom * zoom)
        star.edgeWidth = 1.5 + 25 * abs(1 - s.lensPosition)
        star.noise = scene.noise * (s.iso / 400).squareRoot()
        star.seed = rng.next()
        let image = StarRenderer.render(star)
        frameIndex += 1
        continuation?.yield(CapturedFrame(image: image, timestamp: Double(frameIndex) / scene.framesPerSecond))
        return max(1 / scene.framesPerSecond, s.exposureDuration)
    }
}
