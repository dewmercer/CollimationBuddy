// Packages/CollimationKit/Tests/CollimationKitTests/ScrewPlacementTests.swift
//
// Purpose:
//   Tests where the screws are marked on the picture, and which one is pointed out.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Testing

/// Where the screws go on the picture.
struct ScrewPlacementTests {
    /// A calibration whose screws go around in steps of 120°.
    /// - Parameters:
    ///   - a: The direction in which screw A moves the pattern, in degrees.
    ///   - mirrored: Whether B and C follow clockwise on the screen.
    ///   - mode: The mode.
    /// - Returns: The calibration.
    private func calibration(a: Double, mirrored: Bool, mode: AnalysisMode = .coarse) -> ScrewCalibration {
        var responses: [ScrewID: Point2] = [:]
        for (k, screw) in ScrewID.allCases.enumerated() {
            let angle = (a + (mirrored ? 120 : -120) * Double(k)) * .pi / 180
            responses[screw] = Point2(cos(angle), sin(angle)) * 0.2
        }
        return ScrewCalibration(mode: mode, responses: responses)
    }

    /// Whether an angle is the expected one, whole turns aside.
    /// - Parameters:
    ///   - angle: The angle in radians.
    ///   - degrees: The expected angle in degrees.
    /// - Returns: True when they are the same.
    private func isAt(_ angle: Double, _ degrees: Double) -> Bool {
        let d = angle - degrees * .pi / 180
        return abs(atan2(sin(d), cos(d))) < 1e-9
    }

    /// B and C follow clockwise in a mirrored picture and counterclockwise in an unmirrored one.
    @Test func mirroringDecidesTheOrder() {
        let mirrored = ScrewPlacement(angle: 0, isMirrored: true)
        #expect(isAt(mirrored.angle(of: .a), 0) && isAt(mirrored.angle(of: .b), 120) && isAt(mirrored.angle(of: .c), 240))
        let plain = ScrewPlacement(angle: 0, isMirrored: false)
        #expect(isAt(plain.angle(of: .b), -120) && isAt(plain.angle(of: .c), -240))
    }

    /// A calibration tells whether the picture is mirrored, unless its directions make no sense.
    @Test func calibrationShowsMirroring() {
        #expect(ScrewPlacement.isMirrored(in: calibration(a: 40, mirrored: true)) == true)
        #expect(ScrewPlacement.isMirrored(in: calibration(a: 40, mirrored: false)) == false)
        let odd = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(1, 0.1), .c: Point2(1, 0.2)])
        #expect(ScrewPlacement.isMirrored(in: odd) == nil)
    }

    /// After the camera was turned, a new calibration turns the marks by as much.
    @Test(arguments: [0.0, 35, 180, 260]) func followsTheCamera(turn: Double) {
        // The pattern moves away from the screw here: the app must not assume that it moves toward it.
        var p = ScrewPlacement(angle: 10 * .pi / 180, isMirrored: true)
        p.learn(from: calibration(a: 190, mirrored: true))
        p.follow(calibration(a: 190 + turn, mirrored: true))
        #expect(isAt(p.angle, 10 + turn))
        #expect(p.isMirrored)
    }

    /// Taking the diagonal off is noticed too.
    @Test func followsAChangeOfMirroring() {
        var p = ScrewPlacement(angle: 0, isMirrored: true)
        p.learn(from: calibration(a: 180, mirrored: true))
        p.follow(calibration(a: 90, mirrored: false))
        #expect(!p.isMirrored)
        #expect(isAt(p.angle(of: .a), -90) && isAt(p.angle(of: .b), -210))
    }

    /// The first calibration leaves the screws where the user put them, but corrects the mirroring.
    @Test func firstCalibrationKeepsThePlace() {
        var p = ScrewPlacement(angle: 1, isMirrored: true)
        p.follow(calibration(a: 200, mirrored: false))
        #expect(p.angle == 1 && !p.isMirrored)
        #expect(p.coarseOffset != nil && p.fineOffset == nil)
    }

    /// Each mode keeps its own relation, as Fine points to the bright side and Coarse to the thin one.
    @Test func modesAreLearnedSeparately() {
        var p = ScrewPlacement(angle: 0, isMirrored: true)
        p.learn(from: calibration(a: 0, mirrored: true))
        p.learn(from: calibration(a: 180, mirrored: true, mode: .fine))
        p.follow(calibration(a: 230, mirrored: true, mode: .fine))
        #expect(isAt(p.angle, 50))
        p.follow(calibration(a: 70, mirrored: true))
        #expect(isAt(p.angle, 70))
    }

    /// Turning and flipping the image takes the marks along, and what was learned still holds.
    @Test func transformsWithTheImage() {
        var p = ScrewPlacement(angle: 30 * .pi / 180, isMirrored: true)
        let c = calibration(a: 70, mirrored: true)
        p.learn(from: c)
        for t in [ImageRotation.clockwise90.transform, .flipHorizontal, .flipVertical] {
            let turned = p.transformed(by: t)
            for screw in ScrewID.allCases {
                let v = t.apply(Point2(cos(p.angle(of: screw)), sin(p.angle(of: screw))))
                #expect(isAt(turned.angle(of: screw), v.angle * 180 / .pi))
            }
            var followed = turned
            followed.follow(c.transformed(by: t))
            #expect(isAt(followed.angle, turned.angle * 180 / .pi) && followed.isMirrored == turned.isMirrored)
        }
    }

    /// The marks of the simulated star are where its screws pull the shadow.
    @Test func simulatedStarFits() throws {
        let orientation = ImageOrientation(rotation: .clockwise90, flipVertical: true)
        let p = ScrewPlacement.simulated(orientation: orientation)
        for (screw, v) in SyntheticFrameSource.Scene.defaultScrewResponses {
            #expect(isAt(p.angle(of: screw), orientation.transform.apply(v).angle * 180 / .pi))
        }
    }

    /// The instructions show at their screws.
    @Test func marksInstructions() {
        let p = ScrewPlacement(angle: 0, isMirrored: true)
        var g = GuidanceState(isCalibrated: true, instructions: [ScrewInstruction(screw: .b, turns: 0.25),
                                                               ScrewInstruction(screw: .c, turns: -0.125)])
        #expect(p.marks(for: g).map(\.text) == [nil, "Tighten 1/4 turn", "Loosen 1/8 turn"])
        #expect(p.marks(for: g).map(\.isActive) == [false, true, true])
        g.isCollimated = true
        #expect(p.marks(for: g).allSatisfy { !$0.isActive && $0.turns == nil })
        g.isCollimated = false
        g.calibrationDoubt = .mayHaveMoved
        #expect(p.marks(for: g).isEmpty)
    }

    /// The calibration's steps show at their screw, unless the calibration may move the marks.
    @Test func marksCalibrationSteps() {
        var p = ScrewPlacement(angle: 0, isMirrored: true)
        var g = GuidanceState(calibrationPhase: .awaitingTurn(.b))
        #expect(p.marks(for: g).map(\.text) == [nil, "Tighten 1/8 turn", nil])
        g.calibrationPhase = .measuringResponse(.b)
        #expect(p.marks(for: g).map(\.isActive) == [false, true, false])
        #expect(p.marks(for: g).allSatisfy { $0.text == nil })
        p.learn(from: calibration(a: 0, mirrored: true))
        #expect(p.marks(for: g).isEmpty)
    }

    /// The marks stay on the picture.
    @Test func marksStayInside() {
        #expect(ScrewPlacement.markDistance(star: 100, room: 300, mark: 10) == 120)
        #expect(ScrewPlacement.markDistance(star: 100, room: 115, mark: 10) == 105)
        #expect(ScrewPlacement.markDistance(star: 100, room: 5, mark: 10) == 25)
    }

    /// A text beside the star ends at its mark, and one above or below the star is centered on it.
    @Test func textRunsAwayFromTheStar() {
        #expect(ScrewPlacement.textShift(angle: 0, textWidth: 100, mark: 10) == 40)
        #expect(ScrewPlacement.textShift(angle: .pi, textWidth: 100, mark: 10) == -40)
        #expect(abs(ScrewPlacement.textShift(angle: .pi / 2, textWidth: 100, mark: 10)) < 1e-9)
        #expect(ScrewPlacement.textShift(angle: 0, textWidth: 10, mark: 10) == 0)
    }

    /// Profiles saved before this can still be read, and a placement survives saving.
    @Test func savesInTheProfile() throws {
        var profile = SetupProfile(name: "A")
        #expect(!String(decoding: try JSONEncoder().encode(profile), as: UTF8.self).contains("screwPlacement"))
        var p = ScrewPlacement(angle: 0.5, isMirrored: false)
        p.learn(from: calibration(a: 10, mirrored: false))
        profile.screwPlacement = p
        #expect(try JSONDecoder().decode(SetupProfile.self, from: JSONEncoder().encode(profile)) == profile)
    }
}
