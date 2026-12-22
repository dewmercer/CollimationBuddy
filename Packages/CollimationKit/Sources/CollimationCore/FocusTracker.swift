// Packages/CollimationKit/Sources/CollimationCore/FocusTracker.swift
//
// Purpose:
//   Follows the size of the star while focusing, and remembers the smallest size reached.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// The focus helper's reading: star size now, the best seen, and recent history.
public struct FocusReading: Codable, Sendable, Equatable {
    /// Half-flux radius, pixels (median of the last few frames).
    public var current: Double
    /// Smallest `current` since the last reset.
    public var best: Double
    /// Recent `current` values, oldest first (for a sparkline).
    public var history: [Double]

    /// A focus reading.
    /// - Parameters:
    ///   - current: The star's size now (half-flux radius), in pixels.
    ///   - best: The smallest size so far, in pixels.
    ///   - history: Recent sizes, oldest first.
    public init(current: Double, best: Double, history: [Double]) {
        self.current = current
        self.best = best
        self.history = history
    }

    /// 1 at the best focus seen, falling toward 0 as the star grows.
    public var quality: Double { current > 0 ? min(1, best / current) : 0 }
}

/// Smooths half-flux radii from Fine-mode frames and remembers the best focus.
public struct FocusTracker: Sendable {
    public var window = 5
    public var historyLength = 60
    private var recent: [Double] = []
    private var history: [Double] = []
    private var best: Double?

    /// A tracker without measurements.
    public init() {}

    /// Adds the star's size in a frame.
    /// - Parameter halfFluxRadius: The half-flux radius in pixels. Valid range: above 0.
    public mutating func add(_ halfFluxRadius: Double) {
        recent.append(halfFluxRadius)
        if recent.count > window { recent.removeFirst(recent.count - window) }
        guard recent.count >= min(3, window), let m = Self.median(recent) else { return }
        best = min(best ?? m, m)
        history.append(m)
        if history.count > historyLength { history.removeFirst(history.count - historyLength) }
    }

    /// Forgets all measurements, including the best one.
    public mutating func reset() {
        recent.removeAll()
        history.removeAll()
        best = nil
    }

    public var reading: FocusReading? {
        guard let best, let current = history.last else { return nil }
        return FocusReading(current: current, best: best, history: history)
    }

    /// The middle value.
    /// - Parameter v: The values, in any order.
    /// - Returns: The median, or nil when there are no values.
    static func median(_ v: [Double]) -> Double? {
        guard !v.isEmpty else { return nil }
        let s = v.sorted()
        return s.count % 2 == 1 ? s[s.count / 2] : (s[s.count / 2 - 1] + s[s.count / 2]) / 2
    }
}
