// Packages/CollimationKit/Sources/CollimationCore/Seeing.swift
//
// Purpose:
//   Rates the seeing (how much the air makes the star move) from the scatter between frames.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// How steady the air is, judged by how much the measurement wobbles from frame to frame
/// compared with the collimation threshold.
public enum SeeingRating: String, Codable, Sendable, CaseIterable {
    /// The wobble is well under the threshold: the reading settles quickly.
    case good
    /// The wobble is comparable to the threshold: the reading settles, slowly.
    case fair
    /// The wobble is larger than the threshold: the reading can't resolve collimation this fine.
    case poor

    public var title: String {
        switch self {
        case .good: "Good"
        case .fair: "Fair"
        case .poor: "Poor"
        }
    }
}

public struct SeeingReading: Codable, Sendable, Equatable {
    public var mode: AnalysisMode
    public var rating: SeeingRating
    /// Frame-to-frame scatter of a single measurement, in error units
    /// (coarse: fraction of the ring radius; fine: asymmetry), per axis.
    public var scatter: Double
    /// `scatter` divided by the collimation threshold it was rated against.
    public var ratio: Double

    /// A seeing reading.
    /// - Parameters:
    ///   - mode: The analysis mode it was measured in.
    ///   - rating: The rating.
    ///   - scatter: How much the error jumps from frame to frame, in the units of the mode's error.
    ///   - ratio: The scatter divided by the limit for collimated.
    public init(mode: AnalysisMode, rating: SeeingRating, scatter: Double, ratio: Double) {
        self.mode = mode
        self.rating = rating
        self.scatter = scatter
        self.ratio = ratio
    }

    /// Advice to show (and nil when there is nothing to do about it).
    public var advice: String? {
        switch (rating, mode) {
        case (.good, _): nil
        case (.fair, _): "Fair seeing: the reading takes longer to settle."
        case (.poor, .fine): "Poor seeing: Fine mode can't settle tonight. Coarse is as close as it gets."
        case (.poor, .coarse): "Poor seeing: the reading wanders. Wait for steadier air, or use Relaxed."
        }
    }
}

/// Rates the seeing from the scatter between consecutive measurements.
///
/// Differences between consecutive frames cancel slow changes, such as a screw being turned,
/// so only the fast wobble from the air counts. For independent Gaussian scatter σ per axis,
/// the length of a difference vector is Rayleigh distributed with scale σ√2, whose median is
/// σ·√(4 ln 2) ≈ 1.665σ.
public struct SeeingMonitor: Sendable {
    /// Ratio (scatter ÷ threshold) below which the seeing is good.
    public static let goodBelow = 0.5
    /// Ratio above which the seeing is poor.
    public static let poorAbove = 1.25
    /// How far past a boundary the ratio must go before the rating changes (fraction of the boundary).
    public static let hysteresis = 0.15
    /// The median length of a difference between two frames, for a scatter of 1 (a Rayleigh distribution).
    static let rayleighMedian = (4 * log(2.0)).squareRoot()

    /// Differences kept (about 2–4 s of frames).
    public var capacity: Int
    /// Differences needed before rating.
    public var minimumSamples: Int
    /// Consecutive usable frames further apart than this are not compared, seconds.
    public var maxGap: Double

    private var mode: AnalysisMode?
    private var last: (vector: Point2, time: Double)?
    private var differences: [Double] = []
    private var rating: SeeingRating?

    /// A meter without frames.
    /// - Parameters:
    ///   - capacity: How many differences between frames to keep. Valid range: `minimumSamples` or more.
    ///   - minimumSamples: How many are needed for a reading. Valid range: above 0.
    ///   - maxGap: Frames farther apart than this many seconds are not compared. Valid range: above 0.
    public init(capacity: Int = 40, minimumSamples: Int = 12, maxGap: Double = 1.5) {
        precondition(capacity >= minimumSamples && minimumSamples > 0)
        self.capacity = capacity
        self.minimumSamples = minimumSamples
        self.maxGap = maxGap
    }

    /// Forgets all frames and the last rating.
    public mutating func reset() {
        mode = nil
        last = nil
        differences.removeAll()
        rating = nil
    }

    /// Adds a frame's result taken at `time` (seconds). Unusable results are skipped; a mode change resets.
    /// - Parameters:
    ///   - result: The frame's analysis.
    ///   - time: When the frame was taken, in seconds.
    public mutating func add(_ result: AnalysisResult, time: Double) {
        guard result.isUsable, let v = Self.vector(result) else { return }
        if mode != result.mode { reset(); mode = result.mode }
        if let last, time - last.time <= maxGap, time > last.time {
            differences.append((v - last.vector).length)
            if differences.count > capacity { differences.removeFirst(differences.count - capacity) }
        }
        last = (v, time)
    }

    /// The current reading against `threshold` (the collimation threshold for the mode and tolerance),
    /// nil until enough frames have been seen. Updates the remembered rating (for hysteresis).
    /// - Parameter threshold: The largest error that counts as collimated. Valid range: above 0; otherwise
    ///   there is no reading.
    /// - Returns: The reading, or nil.
    public mutating func reading(threshold: Double) -> SeeingReading? {
        guard let mode, differences.count >= minimumSamples, threshold > 0 else { return nil }
        let scatter = median(differences) / Self.rayleighMedian
        let ratio = scatter / threshold
        let next = Self.rate(ratio, previous: rating)
        rating = next
        return SeeingReading(mode: mode, rating: next, scatter: scatter, ratio: ratio)
    }

    /// The rating for a scatter, slow to change near a boundary.
    /// - Parameters:
    ///   - ratio: The scatter divided by the limit for collimated. Valid range: 0 or more.
    ///   - previous: The last rating, or nil.
    /// - Returns: The rating.
    static func rate(_ ratio: Double, previous: SeeingRating?) -> SeeingRating {
        let plain: SeeingRating = ratio < goodBelow ? .good : ratio > poorAbove ? .poor : .fair
        guard let previous, previous != plain else { return plain }
        // Only leave the previous rating once the ratio is clearly past the boundary.
        let h = 1 + hysteresis
        switch (previous, plain) {
        case (.good, _): return ratio > goodBelow * h ? plain : .good
        case (.poor, _): return ratio < poorAbove / h ? plain : .poor
        case (.fair, .good): return ratio < goodBelow / h ? .good : .fair
        case (.fair, .poor): return ratio > poorAbove * h ? .poor : .fair
        default: return plain
        }
    }

    /// The per-frame error vector, in the same units as the error (so its length is the error).
    /// - Parameter r: The frame's analysis.
    /// - Returns: The vector, or nil when the frame has none.
    static func vector(_ r: AnalysisResult) -> Point2? {
        switch r.mode {
        case .coarse:
            guard let c = r.coarse, c.outer.radius > 0 else { return nil }
            return c.offset * (1 / c.outer.radius)
        case .fine:
            guard let f = r.fine else { return nil }
            return Point2(cos(f.asymmetryAngle), sin(f.asymmetryAngle)) * f.asymmetry
        }
    }
}
