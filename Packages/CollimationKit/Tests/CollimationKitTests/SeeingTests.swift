// Packages/CollimationKit/Tests/CollimationKitTests/SeeingTests.swift
//
// Purpose:
//   Tests for rating the seeing.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SeeingMonitorTests {
    /// A fine-mode analysis with a given error.
    /// - Parameters:
    ///   - v: The error.
    ///   - quality: The quality flags.
    /// - Returns: The analysis.
    static func fine(_ v: Point2, quality: AnalysisQuality = []) -> AnalysisResult {
        AnalysisResult(
            mode: .fine, quality: quality, imageWidth: 100, imageHeight: 100, background: 10, peak: 200,
            starCenter: Point2(50, 50), starRadius: 5, saturatedFraction: 0, coarse: nil,
            fine: FineMeasurement(coreCenter: Point2(50, 50), coreRadius: 3, annulusInner: 5, annulusOuter: 15,
                                  asymmetry: v.length, asymmetryAngle: atan2(v.y, v.x), sectorProfile: [])
        )
    }

    /// Feeds `count` fine frames at 10 fps: `base(i)` plus Gaussian scatter `sigma` per axis.
    /// - Parameters:
    ///   - m: The monitor.
    ///   - count: How many frames.
    ///   - sigma: The scatter. Valid range: 0 or more.
    ///   - seed: The noise's seed.
    ///   - base: The error of each frame before the scatter.
    static func feed(_ m: inout SeeingMonitor, count: Int, sigma: Double, seed: UInt64 = 7,
                     base: (Int) -> Point2 = { _ in Point2(0.03, 0.01) }) {
        var rng = SplitMix64(seed: seed)
        for i in 0..<count {
            let v = base(i) + Point2(rng.nextGaussian(), rng.nextGaussian()) * sigma
            m.add(fine(v), time: Double(i) / 10)
        }
    }

    let threshold = CollimationThresholds.threshold(for: .fine)

    /// The scatter is measured right.
    @Test func estimatesTheScatter() throws {
        for sigma in [0.005, 0.02, 0.06] {
            var m = SeeingMonitor(capacity: 400)
            Self.feed(&m, count: 401, sigma: sigma)
            let reading = m.reading(threshold: threshold)
            let r = try #require(reading)
            #expect(abs(r.scatter / sigma - 1) < 0.15, "σ \(sigma) → \(r.scatter)")
        }
    }

    /// The rating follows from the scatter and the limit.
    @Test func ratesAgainstTheThreshold() throws {
        let cases: [(Double, SeeingRating)] = [(0.3, .good), (0.85, .fair), (2.0, .poor)]
        for (factor, expected) in cases {
            var m = SeeingMonitor()
            Self.feed(&m, count: 41, sigma: factor * threshold)
            let reading = m.reading(threshold: threshold)
            let r = try #require(reading)
            #expect(r.rating == expected, "×\(factor): ratio \(r.ratio)")
            #expect(r.mode == .fine)
        }
    }

    /// A wider tolerance gives a better rating for the same scatter.
    @Test func aRelaxedThresholdImprovesTheRating() throws {
        var m = SeeingMonitor()
        Self.feed(&m, count: 41, sigma: 1.6 * threshold)
        #expect(m.reading(threshold: threshold)?.rating == .poor)
        let relaxed = CollimationThresholds.threshold(for: .fine, tolerance: .relaxed)
        #expect(m.reading(threshold: relaxed)?.rating == .fair)
    }

    /// A steady change, as from turning a screw, isn't taken for bad seeing.
    @Test func turningAScrewIsNotBadSeeing() throws {
        // The error sweeps across five thresholds in 4 s, with good-seeing scatter.
        var m = SeeingMonitor()
        Self.feed(&m, count: 41, sigma: 0.2 * threshold) { i in Point2(0.3 - 0.006 * Double(i), 0.05) }
        let reading = m.reading(threshold: threshold)
        #expect(reading?.rating == .good)
    }

    /// There is no reading before enough frames.
    @Test func needsEnoughFramesFirst() {
        var m = SeeingMonitor(minimumSamples: 12)
        Self.feed(&m, count: 12, sigma: 0.01) // 11 differences
        #expect(m.reading(threshold: threshold) == nil)
        m.add(Self.fine(Point2(0.03, 0.01)), time: 1.2)
        #expect(m.reading(threshold: threshold) != nil)
    }

    /// Unusable frames and gaps between frames are skipped.
    @Test func skipsUnusableFramesAndGaps() {
        var m = SeeingMonitor(minimumSamples: 2)
        m.add(Self.fine(Point2(0, 0)), time: 0)
        m.add(Self.fine(Point2(1, 1), quality: .poorFit), time: 0.1) // unusable: ignored
        m.add(Self.fine(Point2(0.01, 0)), time: 0.2)
        m.add(Self.fine(Point2(0.5, 0)), time: 5) // after a gap: not compared
        m.add(Self.fine(Point2(0.51, 0)), time: 5.1)
        let r = m.reading(threshold: threshold)
        #expect(r.map { abs($0.scatter - 0.01 / SeeingMonitor.rayleighMedian) < 1e-9 } == true)
    }

    /// Another mode starts afresh.
    @Test func aModeChangeStartsOver() {
        var m = SeeingMonitor()
        Self.feed(&m, count: 41, sigma: 0.01)
        var coarse = Self.fine(.zero)
        coarse.mode = .coarse
        coarse.fine = nil
        coarse.coarse = CoarseMeasurement(outer: Circle(center: Point2(50, 50), radius: 40),
                                          inner: Circle(center: Point2(51, 50), radius: 15),
                                          offset: Point2(1, 0), normalizedError: 0.025, thinnestAngle: 0,
                                          outerRMS: 0.5, innerRMS: 0.5)
        m.add(coarse, time: 5)
        #expect(m.reading(threshold: threshold) == nil)
    }

    /// Near a boundary the rating stays as it was.
    @Test func hysteresisHoldsTheRatingNearABoundary() {
        let g = SeeingMonitor.goodBelow, p = SeeingMonitor.poorAbove
        #expect(SeeingMonitor.rate(g * 1.05, previous: .good) == .good)
        #expect(SeeingMonitor.rate(g * 1.2, previous: .good) == .fair)
        #expect(SeeingMonitor.rate(g * 0.95, previous: .fair) == .fair)
        #expect(SeeingMonitor.rate(g * 0.8, previous: .fair) == .good)
        #expect(SeeingMonitor.rate(p * 0.95, previous: .poor) == .poor)
        #expect(SeeingMonitor.rate(p * 0.8, previous: .poor) == .fair)
        #expect(SeeingMonitor.rate(p * 1.05, previous: .fair) == .fair)
        #expect(SeeingMonitor.rate(p * 1.2, previous: .fair) == .poor)
        #expect(SeeingMonitor.rate(0.1, previous: .poor) == .good)
        #expect(SeeingMonitor.rate(3, previous: .good) == .poor)
        #expect(SeeingMonitor.rate(1, previous: nil) == .fair)
    }

    /// End to end on rendered coarse stars: a steady shadow rates good, a dancing one poor.
    @Test func ratesRenderedCoarseStars() throws {
        let coarseThreshold = CollimationThresholds.threshold(for: .coarse)
        for (shadowJitter, expected) in [(0.1, SeeingRating.good), (2.0, .poor)] {
            var m = SeeingMonitor()
            var rng = SplitMix64(seed: 3)
            for i in 0..<20 {
                var star = StarRenderer.Defocused()
                star.width = 200
                star.height = 160
                star.center = Point2(99.5, 79.5)
                star.outerRadius = 45
                star.innerRadius = 16
                star.shadowOffset = Point2(3, -1) + Point2(rng.nextGaussian(), rng.nextGaussian()) * shadowJitter
                star.seed = UInt64(i + 1)
                m.add(RingAnalyzer.analyze(StarRenderer.render(star), mode: .coarse), time: Double(i) / 10)
            }
            let reading = m.reading(threshold: coarseThreshold)
            let r = try #require(reading)
            #expect(r.rating == expected, "jitter \(shadowJitter): ratio \(r.ratio)")
        }
    }
}
