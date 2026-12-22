// Packages/CollimationKit/Tests/CollimationKitTests/FocusTests.swift
//
// Purpose:
//   Tests for measuring and following the star's size.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Testing

@Suite struct FocusTests {
    /// A star blurred by `scale`: core and faint rings spread out together, total light kept.
    /// - Parameter scale: How much wider the star is; 1 is in focus.
    /// - Returns: The picture.
    private func star(scale: Double) -> LumaImage {
        var s = StarRenderer.NearFocus()
        s.coreSigma = 2 * scale
        s.coreBrightness = 220 / (scale * scale)
        s.ringBrightness = 8 / (scale * scale)
        s.ringRadii = [10, 15, 20].map { $0 * scale }
        return StarRenderer.render(s)
    }

    /// The star's size grows as it goes out of focus.
    @Test func halfFluxRadiusGrowsWithDefocus() throws {
        let radii = try [1.0, 1.5, 2.2].map {
            try #require(RingAnalyzer.analyze(star(scale: $0), mode: .fine).halfFluxRadius)
        }
        #expect(radii[0] < radii[1] && radii[1] < radii[2], "\(radii)")
        #expect(radii[0] > 1 && radii[0] < 12, "\(radii[0])")
    }

    /// A star far out of focus measures larger than one near focus.
    @Test func wellDefocusedStarIsLarger() throws {
        let near = try #require(RingAnalyzer.analyze(star(scale: 1), mode: .fine).halfFluxRadius)
        let donut = try #require(RingAnalyzer.analyze(StarRenderer.render(StarRenderer.Defocused()), mode: .fine).halfFluxRadius)
        #expect(donut > 2 * near, "\(donut) vs \(near)")
    }

    /// The tracker evens out single readings and keeps the best size.
    @Test func trackerSmoothsAndRemembersBest() throws {
        var t = FocusTracker()
        #expect(t.reading == nil)
        for v in [6.0, 5.0, 40.0, 4.0, 4.2] { t.add(v) } // one outlier frame
        let r = try #require(t.reading)
        #expect(r.current == 5.0) // median of the last five
        #expect(r.best == 5.0)
        for v in [3.0, 3.0, 3.0, 3.0, 3.0] { t.add(v) }
        #expect(t.reading?.best == 3.0)
        for v in [6.0, 6.0, 6.0, 6.0, 6.0] { t.add(v) }
        #expect(t.reading?.current == 6.0)
        #expect(t.reading?.best == 3.0)
        #expect(t.reading?.quality == 0.5)
        t.reset()
        #expect(t.reading == nil)
    }
}
