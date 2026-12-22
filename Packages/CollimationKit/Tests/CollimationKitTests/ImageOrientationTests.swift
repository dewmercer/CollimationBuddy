// Packages/CollimationKit/Tests/CollimationKitTests/ImageOrientationTests.swift
//
// Purpose:
//   Tests for turning and mirroring frames and calibrations, and for the simulated camera's default
//   view.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct ImageRotationTests {
    /// A 3×2 image with distinct pixels: 0 1 2 / 3 4 5.
    static let small = LumaImage(width: 3, height: 2, pixels: [0, 1, 2, 3, 4, 5])

    /// A quarter turn moves every pixel clockwise.
    @Test func rotatesPixelsClockwise() {
        let cw = Self.small.rotated(.clockwise90)
        #expect(cw.width == 2 && cw.height == 3)
        #expect(cw.pixels == [3, 0, 4, 1, 5, 2]) // the left column becomes the top row
        #expect(Self.small.rotated(.upsideDown).pixels == [5, 4, 3, 2, 1, 0])
        let ccw = Self.small.rotated(.counterclockwise90)
        #expect(ccw.width == 2 && ccw.height == 3)
        #expect(ccw.pixels == [2, 5, 1, 4, 0, 3])
        #expect(Self.small.rotated(.none) == Self.small)
    }

    /// Four quarter turns give the image back.
    @Test func fourQuarterTurnsAreIdentity() {
        var img = Self.small
        for _ in 0..<4 { img = img.rotated(.clockwise90) }
        #expect(img == Self.small)
        #expect(Self.small.rotated(.clockwise90).rotated(.counterclockwise90) == Self.small)
    }

    /// Vectors turn the same way as the pixels.
    /// - Parameter rotation: The turn.
    /// - Throws: When a star isn't found.
    @Test(arguments: ImageRotation.allCases)
    func vectorsTurnLikePixels(rotation: ImageRotation) throws {
        // Two stars: the vector between them, measured after rotating the image, must equal
        // the rotated vector measured before. This is what keeps rotated calibrations valid.
        var s = StarRenderer.Defocused()
        s.width = 480; s.height = 270
        s.center = Point2(200, 100)
        let a = StarRenderer.render(s)
        s.center = Point2(260, 150)
        let b = StarRenderer.render(s)
        let before = try #require(RingAnalyzer.analyze(b).starCenter) - #require(RingAnalyzer.analyze(a).starCenter)
        let after = try #require(RingAnalyzer.analyze(b.rotated(rotation)).starCenter)
            - #require(RingAnalyzer.analyze(a.rotated(rotation)).starCenter)
        #expect((after - rotation.rotate(before)).length < 0.5, "\(rotation): \(after) vs \(rotation.rotate(before))")
    }

    /// The turn between two orientations is right.
    @Test func relativeRotations() {
        #expect(ImageRotation.clockwise90.next == .upsideDown)
        #expect(ImageRotation.counterclockwise90.next == .none)
        #expect(ImageRotation.none.relative(to: .clockwise90) == .counterclockwise90)
        #expect(ImageRotation.upsideDown.relative(to: .clockwise90) == .clockwise90)
        for r in ImageRotation.allCases {
            for from in ImageRotation.allCases {
                // Turning by `from`, then by the relative rotation, gives `r`.
                let v = Point2(3, -7)
                #expect(r.relative(to: from).rotate(from.rotate(v)) == r.rotate(v))
            }
        }
    }

    /// Turning a calibration turns its responses.
    @Test func calibrationsTurnTheirResponses() {
        let screw = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)])
        let turned = screw.rotated(by: .clockwise90)
        #expect(turned.responses[.a] == Point2(0, 1)) // right becomes down
        #expect(turned.responses[.b] == Point2(-2, 0)) // down becomes left
        let mount = MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 1, lens: .wide)
        let m = mount.rotated(by: .counterclockwise90)
        #expect(m.responses[.azimuth] == Point2(0, -5)) // right becomes up
        #expect(m.rotated(by: .clockwise90) == mount)
    }
}

struct ImageOrientationTests {
    static let small = ImageRotationTests.small // 0 1 2 / 3 4 5

    /// Every combination of turning and mirroring.
    static let all: [ImageOrientation] = ImageRotation.allCases.flatMap { r in
        [false, true].flatMap { h in [false, true].map { v in ImageOrientation(rotation: r, flipHorizontal: h, flipVertical: v) } }
    }

    /// Mirroring moves the pixels as it should.
    @Test func flipsPixels() {
        #expect(Self.small.flipped(horizontal: true, vertical: false).pixels == [2, 1, 0, 5, 4, 3])
        #expect(Self.small.flipped(horizontal: false, vertical: true).pixels == [3, 4, 5, 0, 1, 2])
        // Both flips are a half turn.
        #expect(Self.small.flipped(horizontal: true, vertical: true) == Self.small.rotated(.upsideDown))
        #expect(Self.small.flipped(horizontal: false, vertical: false) == Self.small)
    }

    /// The image is turned first, then mirrored.
    @Test func rotatesThenFlips() {
        // 90° clockwise gives 3 0 / 4 1 / 5 2; then left to right gives 0 3 / 1 4 / 2 5.
        let o = ImageOrientation(rotation: .clockwise90, flipHorizontal: true)
        #expect(Self.small.oriented(o).pixels == [0, 3, 1, 4, 2, 5])
    }

    /// Vectors follow the pixels in every orientation.
    @Test func vectorsFollowPixelsForEveryOrientation() throws {
        var s = StarRenderer.Defocused()
        s.width = 480; s.height = 270
        s.center = Point2(200, 100)
        let a = StarRenderer.render(s)
        s.center = Point2(260, 150)
        let b = StarRenderer.render(s)
        let before = try #require(RingAnalyzer.analyze(b).starCenter) - #require(RingAnalyzer.analyze(a).starCenter)
        for o in Self.all {
            let after = try #require(RingAnalyzer.analyze(b.oriented(o)).starCenter)
                - #require(RingAnalyzer.analyze(a.oriented(o)).starCenter)
            #expect((after - o.transform.apply(before)).length < 0.5, "\(o)")
        }
    }

    /// Changes between orientations can be combined.
    @Test func changesBetweenOrientationsCompose() {
        let v = Point2(3, -7)
        for old in Self.all {
            for new in Self.all {
                // A calibration measured under `old`, carried to `new`, equals one measured under `new`.
                #expect(new.change(from: old).apply(old.transform.apply(v)) == new.transform.apply(v), "\(old) → \(new)")
            }
        }
        let o = ImageOrientation(rotation: .none, flipHorizontal: true)
        #expect(o.change(from: ImageOrientation(rotation: .none)) == .flipHorizontal)
    }
}

/// Why the simulated star keeps its own camera settings: it responds to them like a real
/// camera, so a daytime telephoto setup saved from the real camera leaves it invisible.
struct SimulatedStarSettingsTests {
    /// The analysis of the simulated camera's first frame.
    /// - Parameter settings: The camera settings.
    /// - Returns: The analysis.
    /// - Throws: When no frame arrives.
    static func firstFrame(_ settings: CameraSettings) async throws -> AnalysisResult {
        let source = SyntheticFrameSource()
        let started = try await source.start(settings: settings)
        var frames = started.frames.makeAsyncIterator()
        let frame = try #require(await frames.next())
        await source.stop()
        return RingAnalyzer.analyze(frame.image)
    }

    /// The default settings show the simulated star.
    @Test func defaultSettingsShowTheStar() async throws {
        let r = try await Self.firstFrame(.default)
        #expect(r.starCenter != nil)
        #expect(!r.quality.contains(.noStar))
    }

    /// Settings from daytime use would hide the simulated star, so it has its own.
    @Test func savedDaytimeCameraSettingsWouldHideIt() async throws {
        var s = CameraSettings()
        s.lens = .telephoto; s.zoom = 1.15; s.lensPosition = 0.58
        s.exposureDuration = 0.0133; s.iso = 207
        #expect(try await Self.firstFrame(s).quality.contains(.noStar))
    }
}

struct StarOffFrameTests {
    /// The simulated mount can move the star any distance past any edge.
    /// - Parameter center: The star's center in pixels.
    @Test(arguments: [Point2(2000, 240), Point2(320, 2000), Point2(-2000, 240), Point2(320, -2000), Point2(1e300, -1e300)])
    func aStarOutsideTheFrameLeavesOnlyBackground(center: Point2) {
        var s = StarRenderer.Defocused()
        s.center = center
        var empty = s
        empty.brightness = 0
        #expect(StarRenderer.render(s) == StarRenderer.render(empty))
    }
}
