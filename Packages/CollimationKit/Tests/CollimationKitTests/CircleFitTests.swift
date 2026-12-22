// Packages/CollimationKit/Tests/CollimationKitTests/CircleFitTests.swift
//
// Purpose:
//   Tests for fitting circles to points.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct CircleFitTests {
    /// Points on a circle give that circle.
    @Test func kasaRecoversExactCircle() throws {
        let pts = (0..<36).map { k -> Point2 in
            let a = Double(k) * .pi / 18
            return Point2(50 + 20 * cos(a), -30 + 20 * sin(a))
        }
        let c = try #require(CircleFit.kasa(pts))
        #expect(abs(c.center.x - 50) < 1e-9)
        #expect(abs(c.center.y + 30) < 1e-9)
        #expect(abs(c.radius - 20) < 1e-9)
    }

    /// Wrong points don't disturb the robust fit.
    @Test func robustFitIgnoresOutliers() throws {
        var rng = SplitMix64(seed: 7)
        var pts = (0..<180).map { k -> Point2 in
            let a = Double(k) * 2 * .pi / 180
            let r = 100 + 0.3 * rng.nextGaussian()
            return Point2(200 + r * cos(a), 150 + r * sin(a))
        }
        // 10% gross outliers.
        for k in stride(from: 0, to: 180, by: 10) { pts[k] = pts[k] * 0.7 }
        let fit = try #require(CircleFit.robust(pts))
        #expect(fit.circle.center.distance(to: Point2(200, 150)) < 0.15)
        #expect(abs(fit.circle.radius - 100) < 0.15)
        #expect(fit.inlierCount <= 162)
    }

    /// Too few points, or points on a line, give no circle.
    @Test func tooFewPointsFails() {
        #expect(CircleFit.kasa([Point2(0, 0), Point2(1, 1)]) == nil)
        #expect(CircleFit.kasa([Point2(0, 0), Point2(1, 1), Point2(2, 2)]) == nil) // collinear
    }
}
