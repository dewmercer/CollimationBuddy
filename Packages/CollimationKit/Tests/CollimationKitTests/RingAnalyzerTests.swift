// Packages/CollimationKit/Tests/CollimationKitTests/RingAnalyzerTests.swift
//
// Purpose:
//   Tests for the image analysis with artificial stars, and for smoothing its results.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct RingAnalyzerCoarseTests {
    /// Shadow offsets to try, as fractions of the ring's radius.
    static let offsets = [0.0, 0.01, 0.03, 0.06, 0.1]
    /// Directions to try, in degrees.
    static let anglesDeg = [0.0, 45, 135, 250, 330]

    /// The shadow's offset is measured right, in size and direction.
    /// - Parameters:
    ///   - fraction: The offset as a fraction of the ring's radius.
    ///   - angleDeg: The direction in degrees.
    /// - Throws: When no ring is found.
    @Test(arguments: offsets, anglesDeg)
    func recoversShadowOffset(fraction: Double, angleDeg: Double) throws {
        var s = StarRenderer.Defocused()
        let a = angleDeg * .pi / 180
        s.shadowOffset = Point2(cos(a), sin(a)) * (fraction * s.outerRadius)
        s.center = Point2(331.3, 228.7) // off-pixel center
        s.seed = UInt64(fraction * 1000 + angleDeg)
        let r = RingAnalyzer.analyze(StarRenderer.render(s))

        #expect(r.quality.isEmpty, "quality: \(r.quality)")
        let c = try #require(r.coarse)
        #expect(abs(c.outer.radius - s.outerRadius) < 1.0)
        #expect(abs(c.inner.radius - s.innerRadius) < 1.0)
        #expect(c.outer.center.distance(to: s.center) < 0.3)
        // Offset accurate to 0.3% of the outer radius.
        #expect((c.offset - s.shadowOffset).length < 0.003 * s.outerRadius,
                "offset \(c.offset) expected \(s.shadowOffset)")
        #expect(abs(c.normalizedError - fraction) < 0.003)
        if fraction >= 0.02 {
            #expect(abs(angleDifference(c.thinnestAngle, a)) < 5 * .pi / 180)
        }
    }

    /// Blur, noise and an uneven ring don't disturb the measurement.
    @Test func toleratesBlurNoiseAndBrightnessGradient() throws {
        var s = StarRenderer.Defocused()
        s.shadowOffset = Point2(4, -3)
        s.edgeWidth = 4
        s.noise = 10
        s.brightness = 120
        s.thinSideBrightening = 0.3
        let c = try #require(RingAnalyzer.analyze(StarRenderer.render(s)).coarse)
        #expect((c.offset - s.shadowOffset).length < 0.6)
    }

    /// A picture made smaller gives the same result.
    @Test func worksOnDownscaledImage() throws {
        var s = StarRenderer.Defocused()
        s.width = 1280; s.height = 960
        s.center = Point2(640, 480)
        s.outerRadius = 240; s.innerRadius = 90
        s.shadowOffset = Point2(-12, 6)
        let small = StarRenderer.render(s).downscaled(by: 2)
        let c = try #require(RingAnalyzer.analyze(small).coarse)
        #expect((c.offset - s.shadowOffset / 2).length < 0.4)
    }

    /// An empty picture has no star.
    @Test func blankImageHasNoStar() {
        var s = StarRenderer.Defocused()
        s.brightness = 0
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        #expect(r.quality.contains(.noStar))
        #expect(!r.isUsable)
    }

    /// A star at the picture's edge is flagged.
    @Test func starNearEdgeIsFlagged() {
        var s = StarRenderer.Defocused()
        s.center = Point2(100, 240)
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        #expect(r.quality.contains(.nearEdge))
    }

    /// An overexposed star is flagged.
    @Test func overexposedStarIsFlagged() {
        var s = StarRenderer.Defocused()
        s.brightness = 300
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        #expect(r.quality.contains(.saturated))
        #expect(r.coarse != nil) // still measurable, just a warning
    }

    /// A disk without a shadow is flagged.
    @Test func filledDiskHasNoShadow() {
        var s = StarRenderer.Defocused()
        s.innerRadius = 0
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        #expect(r.quality.contains(.noShadow))
        #expect(!r.isUsable)
    }

    /// A shadow of an unlikely size is flagged.
    @Test func implausibleShadowRatioIsFlagged() {
        var s = StarRenderer.Defocused()
        s.innerRadius = 90 // ratio 0.75
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        #expect(r.quality.contains(.ratioImplausible))
    }

    /// The star's offset from the middle is measured right.
    @Test func starOffsetFromFrameCenter() throws {
        var s = StarRenderer.Defocused()
        s.center = Point2(359.5, 219.5)
        let r = RingAnalyzer.analyze(StarRenderer.render(s))
        let d = try #require(r.starOffsetFromFrameCenter)
        #expect(d.distance(to: Point2(40, -20)) < 0.3)
    }
}

struct RingAnalyzerFineTests {
    /// The direction of uneven rings near focus is measured right.
    /// - Parameter angleDeg: The direction in degrees.
    /// - Throws: When the star isn't found.
    @Test(arguments: [0.0, 90, 200, 300])
    func recoversRingAsymmetryDirection(angleDeg: Double) throws {
        var s = StarRenderer.NearFocus()
        s.asymmetry = 0.3
        s.asymmetryAngle = angleDeg * .pi / 180
        let r = RingAnalyzer.analyze(StarRenderer.render(s), mode: .fine)
        let f = try #require(r.fine)
        #expect(abs(angleDifference(f.asymmetryAngle, s.asymmetryAngle)) < 5 * .pi / 180)
        #expect(f.asymmetry > 0.15)
        #expect(f.coreCenter.distance(to: s.center) < 0.3)
    }

    /// Even rings show hardly any asymmetry.
    @Test func symmetricRingsHaveLowAsymmetry() throws {
        let r = RingAnalyzer.analyze(StarRenderer.render(StarRenderer.NearFocus()), mode: .fine)
        let f = try #require(r.fine)
        #expect(f.asymmetry < 0.03)
        #expect(r.isUsable)
    }
}

struct RollingEstimatorTests {
    /// The estimate goes away once the star has been gone for a full window of frames.
    @Test func aLostStarClearsTheEstimateAfterAFullWindowOfFrames() throws {
        let good = RingAnalyzer.analyze(StarRenderer.render(StarRenderer.Defocused()))
        let blank = RingAnalyzer.analyze(LumaImage(width: 640, height: 480, pixels: [UInt8](repeating: 12, count: 640 * 480)))
        try #require(good.isUsable && !blank.isUsable)
        var est = RollingEstimator(capacity: 5)
        for _ in 0..<5 { est.add(good) }
        for _ in 0..<4 { est.add(blank) }
        #expect(est.estimate?.sampleCount == 5, "A few bad frames are only seeing")
        est.add(good) // the count of bad frames starts over
        for _ in 0..<4 { est.add(blank) }
        #expect(est.estimate != nil)
        est.add(blank)
        #expect(est.estimate == nil, "The star is gone, so its last reading no longer holds")
    }

    /// Single jumps from the seeing don't disturb the estimate.
    @Test func medianRejectsSeeingSpikes() throws {
        var est = RollingEstimator(capacity: 9)
        for k in 0..<9 {
            var s = StarRenderer.Defocused()
            s.shadowOffset = k == 4 ? Point2(15, 0) : Point2(3, 0) // one bad-seeing frame
            s.seed = UInt64(k + 1)
            est.add(RingAnalyzer.analyze(StarRenderer.render(s)))
        }
        let e = try #require(est.estimate)
        #expect(e.sampleCount == 9)
        #expect(abs(e.vector.x - 3) < 0.3)
        #expect(abs(e.error - 3 / 120) < 0.003)
        #expect(e.confidence > 0.5)
    }

    /// Unusable frames are ignored, and another mode starts afresh.
    @Test func ignoresUnusableAndResetsOnModeChange() throws {
        var est = RollingEstimator(capacity: 5)
        var blank = StarRenderer.Defocused()
        blank.brightness = 0
        est.add(RingAnalyzer.analyze(StarRenderer.render(blank)))
        #expect(est.estimate == nil)

        est.add(RingAnalyzer.analyze(StarRenderer.render(StarRenderer.Defocused())))
        #expect(est.estimate?.mode == .coarse)
        est.add(RingAnalyzer.analyze(StarRenderer.render(StarRenderer.NearFocus()), mode: .fine))
        let e = try #require(est.estimate)
        #expect(e.mode == .fine)
        #expect(e.sampleCount == 1)
    }
}
