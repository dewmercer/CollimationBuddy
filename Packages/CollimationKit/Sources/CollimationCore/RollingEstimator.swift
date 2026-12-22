// Packages/CollimationKit/Sources/CollimationCore/RollingEstimator.swift
//
// Purpose:
//   Smooths the measured error over the latest frames, because the air makes single frames jump
//   around.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Smooths frame-to-frame jitter from atmospheric seeing by taking the median of the
/// last N usable measurements.
public struct RollingEstimator: Sendable {
    public struct Estimate: Sendable, Equatable, Codable {
        public var mode: AnalysisMode
        /// Median offset vector (coarse: shadow offset in pixels; fine: asymmetry × unit direction).
        public var vector: Point2
        /// Median error metric (coarse: normalized error; fine: asymmetry).
        public var error: Double
        /// Median outer radius (coarse) or core radius (fine), pixels.
        public var radius: Double
        /// 0…1; high when recent measurements agree with each other.
        public var confidence: Double
        public var sampleCount: Int
    }

    public let capacity: Int
    /// Error spread at which confidence drops to 0.5.
    public var spreadScale: Double
    private var samples: [(vector: Point2, error: Double, radius: Double)] = []
    private var mode: AnalysisMode?
    /// Unusable results since the last usable one.
    private var misses = 0

    /// An estimator without frames.
    /// - Parameters:
    ///   - capacity: How many frames to smooth over. Valid range: above 0.
    ///   - spreadScale: The scatter at which the confidence has clearly dropped. Valid range: above 0.
    public init(capacity: Int = 15, spreadScale: Double = 0.01) {
        precondition(capacity > 0)
        self.capacity = capacity
        self.spreadScale = spreadScale
    }

    /// Forgets all frames.
    public mutating func reset() {
        samples.removeAll()
        mode = nil
        misses = 0
    }

    /// Adds a frame's result. A few unusable results are ignored (seeing); `capacity` of them in a
    /// row mean the star is gone and reset history, and so does a mode change.
    /// - Parameter result: The frame's analysis.
    public mutating func add(_ result: AnalysisResult) {
        guard result.isUsable else {
            misses += 1
            if misses >= capacity { reset() }
            return
        }
        misses = 0
        if mode != result.mode { reset(); mode = result.mode }
        switch result.mode {
        case .coarse:
            guard let c = result.coarse else { return }
            samples.append((c.offset, c.normalizedError, c.outer.radius))
        case .fine:
            guard let f = result.fine else { return }
            let v = Point2(cos(f.asymmetryAngle), sin(f.asymmetryAngle)) * f.asymmetry
            samples.append((v, f.asymmetry, f.coreRadius))
        }
        if samples.count > capacity { samples.removeFirst(samples.count - capacity) }
    }

    public var estimate: Estimate? {
        guard let mode, !samples.isEmpty else { return nil }
        let vx = median(samples.map(\.vector.x)), vy = median(samples.map(\.vector.y))
        let radius = median(samples.map(\.radius))
        let vector = Point2(vx, vy)
        // Error from the median vector (more robust than the median of magnitudes near zero).
        let error = mode == .coarse ? vector.length / radius : vector.length
        // Spread: MAD of each sample's distance from the median vector, in error units.
        let scale = mode == .coarse ? radius : 1
        let spread = samples.count > 1 ? median(samples.map { ($0.vector - vector).length / scale }) : spreadScale
        let confidence = 1 / (1 + spread / spreadScale) * min(1, Double(samples.count) / Double(capacity))
        return Estimate(mode: mode, vector: vector, error: error, radius: radius, confidence: confidence, sampleCount: samples.count)
    }
}
