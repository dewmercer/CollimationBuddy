// Packages/CollimationKit/Tests/CollimationKitTests/GuidanceAnnouncerTests.swift
//
// Purpose:
//   Tests for what spoken guidance says, and when.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SpokenTurnsTests {
    /// Turns and how they should be spoken.
    static let cases: [(Double, String)] = [
        (1.0 / 16, "a sixteenth of a turn"),
        (1.0 / 8, "an eighth of a turn"),
        (3.0 / 16, "three sixteenths of a turn"),
        (0.25, "a quarter turn"),
        (3.0 / 8, "three eighths of a turn"),
        (0.5, "half a turn"),
        (0.75, "three quarters of a turn"),
        (1.0, "one full turn"),
        (1.25, "one and a quarter turns"),
        (1.5, "one and a half turns"),
        (2.125, "two and an eighth turns"),
        (2.0, "two full turns"),
        (0.01, "a tiny amount"),
        (-0.25, "a quarter turn"),
    ]

    /// Amounts are spoken as people say them.
    @Test func amounts() {
        for (turns, spoken) in Self.cases {
            #expect(ScrewInstruction.spokenTurns(turns) == spoken, "\(turns)")
        }
    }
}

struct GuidanceAnnouncerTests {
    /// Guidance with screw instructions.
    /// - Parameters:
    ///   - instructions: The instructions.
    ///   - mode: The analysis mode.
    /// - Returns: The guidance.
    static func guiding(_ instructions: [ScrewInstruction], mode: AnalysisMode = .coarse) -> GuidanceState {
        GuidanceState(mode: mode, isCalibrated: true, instructions: instructions)
    }

    /// Instructions that begin with a quarter turn of screw B.
    static let bQuarter = [ScrewInstruction(screw: .b, turns: 0.25), ScrewInstruction(screw: .c, turns: -0.0625)]

    /// Feeds the same guidance every half second from `from` to `to`; returns what was said, with times.
    /// - Parameters:
    ///   - a: The announcer.
    ///   - g: The guidance.
    ///   - from: The first time, in seconds.
    ///   - to: The last time, in seconds.
    ///   - starMissing: Whether the frames have no star; nil without frames.
    /// - Returns: What was said, and when.
    static func run(_ a: inout GuidanceAnnouncer, _ g: GuidanceState, from: Double, to: Double,
                    starMissing: Bool? = false) -> [(Double, String)] {
        var said: [(Double, String)] = []
        var t = from
        while t <= to + 1e-9 {
            if let s = a.update(g, starMissing: starMissing, time: t) { said.append((t, s)) }
            t += 0.5
        }
        return said
    }

    /// A doubt about the calibration is spoken once, and the instruction again after it.
    @Test func doubtsAreSpokenOnce() {
        var a = GuidanceAnnouncer()
        var asking = GuidanceState(isCalibrated: true, calibrationDoubt: .mayHaveMoved)
        #expect(Self.run(&a, asking, from: 0, to: 40).map(\.1)
            == ["Has the phone or camera moved since you calibrated the screws? Answer on the screen."])
        #expect(Self.run(&a, Self.guiding(Self.bQuarter), from: 40.5, to: 45).map(\.1) == ["Screw B, tighten a quarter turn."])
        asking.calibrationDoubt = .gotWorse
        #expect(Self.run(&a, asking, from: 45.5, to: 60).map(\.1)
            == ["The reading got worse. If you turned the screw as shown, calibrate the screws again."])
        #expect(Self.run(&a, Self.guiding(Self.bQuarter), from: 60.5, to: 65).map(\.1) == ["Screw B, tighten a quarter turn."])
    }

    /// An instruction is spoken once it has been the same for a while.
    @Test func instructionIsSpokenOnceItSettles() {
        var a = GuidanceAnnouncer()
        let said = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 10)
        #expect(said.map(\.1) == ["Screw B, tighten a quarter turn."]) // only the first, largest turn
        #expect(said.first?.0 == 2)
    }

    /// A small change in the amount is not spoken; a large one is.
    @Test func smallWobbleStaysQuietButARealChangeIsSpoken() {
        var a = GuidanceAnnouncer()
        _ = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 3)
        // 4/16 ↔ 5/16 is seeing, not a change.
        var said = Self.run(&a, Self.guiding([ScrewInstruction(screw: .b, turns: 5.0 / 16)]), from: 3.5, to: 10)
        #expect(said.isEmpty)
        // After the user turns part of the way: 2/16 is a new instruction.
        said = Self.run(&a, Self.guiding([ScrewInstruction(screw: .b, turns: 0.125)]), from: 10.5, to: 15)
        #expect(said.map(\.1) == ["Screw B, tighten an eighth of a turn."])
        #expect(said.first?.0 == 12.5)
        // A different screw or direction is new too.
        said = Self.run(&a, Self.guiding([ScrewInstruction(screw: .b, turns: -0.125)]), from: 15.5, to: 20)
        #expect(said.map(\.1) == ["Screw B, loosen an eighth of a turn."])
    }

    /// An instruction that keeps changing is not spoken until it holds.
    @Test func flickeringInstructionIsNotSpokenUntilItHolds() {
        var a = GuidanceAnnouncer()
        var said: [String] = []
        for k in 0..<10 { // alternates between two screws every half second
            let screw: ScrewID = k % 2 == 0 ? .a : .c
            if let s = a.update(Self.guiding([ScrewInstruction(screw: screw, turns: 0.25)]), starMissing: false, time: Double(k) * 0.5) {
                said.append(s)
            }
        }
        #expect(said.isEmpty)
    }

    /// An instruction that stays the same is repeated twice, then no more.
    @Test func unchangedInstructionIsRepeatedTwiceThenNot() {
        var a = GuidanceAnnouncer()
        let said = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 200)
        #expect(said.map(\.0) == [2, 32, 62])
    }

    /// A large turn comes with the advice to do half of it.
    @Test func bigCorrectionAdvisesHalf() {
        var a = GuidanceAnnouncer()
        let said = Self.run(&a, Self.guiding([ScrewInstruction(screw: .a, turns: 0.75)]), from: 0, to: 3)
        #expect(said.map(\.1) == ["Screw A, tighten three quarters of a turn. That's a big correction. Do about half, then check again."])
    }

    /// Each step of the screw calibration is spoken.
    @Test func calibrationWizardIsSpoken() {
        var a = GuidanceAnnouncer()
        var g = GuidanceState(mode: .coarse, isCalibrated: false, calibrationStep: 1.0 / 8)
        #expect(a.update(g, starMissing: false, time: 0) == nil)
        var said: [String?] = []
        for phase: CalibrationPhase in [.measuringBaseline(.a), .awaitingTurn(.a), .measuringResponse(.a),
                                         .awaitingTurn(.b), .measuringResponse(.b), .awaitingTurn(.c), .measuringResponse(.c)] {
            g.calibrationPhase = phase
            said.append(a.update(g, starMissing: false, time: 1))
            #expect(a.update(g, starMissing: false, time: 1.5) == nil) // once per phase
        }
        #expect(said == [
            "Calibrating the screws. Hold steady while the pattern is measured.",
            "Tighten screw A by an eighth of a turn, then tap Done.", nil,
            "Tighten screw B by an eighth of a turn, then tap Done.", nil,
            "Tighten screw C by an eighth of a turn, then tap Done.", nil,
        ])
        g.calibrationPhase = nil
        g.isCalibrated = true
        #expect(a.update(g, starMissing: false, time: 2) == "Calibration complete.")
    }

    /// With voice commands on, the calibration asks the user to say "done".
    @Test func listeningAsksToSayDone() {
        var a = GuidanceAnnouncer()
        a.confirmsByVoice = true
        let g = GuidanceState(mode: .fine, isCalibrated: false, calibrationPhase: .awaitingTurn(.b), calibrationStep: 1.0 / 16)
        #expect(a.update(g, starMissing: false, time: 0) == "Tighten screw B by a sixteenth of a turn, then say Done.")
    }

    /// Cancelling the calibration is silent.
    @Test func cancellingTheWizardSaysNothing() {
        var a = GuidanceAnnouncer()
        var g = GuidanceState(mode: .fine, isCalibrated: false, calibrationPhase: .awaitingTurn(.b), calibrationStep: 1.0 / 16)
        #expect(a.update(g, starMissing: false, time: 0) == "Tighten screw B by a sixteenth of a turn, then tap Done.")
        g.calibrationPhase = nil
        #expect(a.update(g, starMissing: false, time: 1) == nil)
    }

    /// A failed calibration is spoken with its reason.
    @Test func failureIsSpoken() {
        var a = GuidanceAnnouncer()
        let g = GuidanceState(calibrationPhase: .failed("Turning screw B made no measurable change."))
        #expect(a.update(g, starMissing: false, time: 0) == "Calibration failed. Turning screw B made no measurable change.")
    }

    /// "Collimated" is spoken, and an instruction after that is spoken as new.
    @Test func collimatedIsSpokenAndTheNextDriftIsSpokenAfresh() {
        var a = GuidanceAnnouncer()
        _ = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 5)
        var g = Self.guiding([])
        g.isCollimated = true
        #expect(a.update(g, starMissing: false, time: 6) ==
                "Collimated. For the final touch, focus close to the star and switch to Fine mode.")
        #expect(a.update(g, starMissing: false, time: 7) == nil)
        // It drifts: the same instruction as before is spoken again.
        let said = Self.run(&a, Self.guiding(Self.bQuarter), from: 8, to: 12)
        #expect(said.map(\.1) == ["Screw B, tighten a quarter turn."])

        var fine = GuidanceAnnouncer()
        let done = GuidanceState(mode: .fine, isCalibrated: true, isCollimated: true)
        #expect(fine.update(done, starMissing: false, time: 0) == "Collimated. The rings are even.")
    }

    /// A lost star is spoken only when it was seen before and guidance is under way.
    @Test func lostStarIsSpokenOnlyAfterItWasSeenAndWhileGuiding() {
        var a = GuidanceAnnouncer()
        let g = Self.guiding([])
        // Never had a star: no "lost".
        #expect(Self.run(&a, g, from: 0, to: 10, starMissing: true).isEmpty)
        _ = a.update(g, starMissing: false, time: 10.5)
        let said = Self.run(&a, g, from: 11, to: 30, starMissing: true)
        #expect(said.map(\.1) == ["Lost the star. Recenter it."])
        #expect(said.first?.0 == 15)
        // No frames at all (camera stopped) is not "lost".
        var b = GuidanceAnnouncer()
        _ = b.update(g, starMissing: false, time: 0)
        #expect(Self.run(&b, g, from: 1, to: 20, starMissing: nil).isEmpty)
        // Not calibrated and not calibrating: nothing to guide, so nothing to say.
        var c = GuidanceAnnouncer()
        let idle = GuidanceState(isCalibrated: false)
        _ = c.update(idle, starMissing: false, time: 0)
        #expect(Self.run(&c, idle, from: 1, to: 20, starMissing: true).isEmpty)
    }

    /// The instruction is repeated when a lost star comes back.
    @Test func instructionIsRepeatedWhenTheStarComesBack() {
        var a = GuidanceAnnouncer()
        _ = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 5) // spoken at 2
        _ = Self.run(&a, Self.guiding([]), from: 5.5, to: 12, starMissing: true) // lost at 9.5
        let said = Self.run(&a, Self.guiding(Self.bQuarter), from: 12.5, to: 16)
        #expect(said.map(\.1) == ["Screw B, tighten a quarter turn."])
    }

    /// Another analysis mode starts with a clean slate.
    @Test func changingModeStartsAfresh() {
        var a = GuidanceAnnouncer()
        _ = Self.run(&a, Self.guiding(Self.bQuarter), from: 0, to: 5)
        let said = Self.run(&a, Self.guiding(Self.bQuarter, mode: .fine), from: 5.5, to: 9)
        #expect(said.map(\.0) == [7.5])
    }
}
