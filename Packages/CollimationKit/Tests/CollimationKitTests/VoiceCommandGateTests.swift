// Packages/CollimationKit/Tests/CollimationKitTests/VoiceCommandGateTests.swift
//
// Purpose:
//   Tests for when a spoken "done" counts.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Testing
@testable import CollimationCore

/// `heard` is mutating, so it can't be called inside `#expect` directly.
/// - Parameters:
///   - g: The gate.
///   - t: The transcript.
///   - time: The time in seconds.
///   - speakingUntil: When the app's own speech ended.
/// - Returns: Whether it confirmed the turn.
private func hear(_ g: inout VoiceCommandGate, _ t: String, time: Double, speakingUntil: Double) -> Bool {
    g.heard(t, time: time, speakingUntil: speakingUntil)
}

struct VoiceCommandGateTests {
    static let quiet = -100.0 // the app last spoke long ago

    /// A gate that waits for a screw turn.
    /// - Parameters:
    ///   - screw: The screw.
    ///   - time: The time in seconds.
    /// - Returns: The gate.
    func armed(_ screw: ScrewID = .a, at time: Double = 0) -> VoiceCommandGate {
        var g = VoiceCommandGate()
        g.update(phase: .awaitingTurn(screw), time: time)
        return g
    }

    /// "Done" confirms while a turn is awaited.
    @Test func confirmsOnDoneWhileAwaitingATurn() {
        var g = armed()
        #expect(g.isListening)
        #expect(!hear(&g, "okay", time: 2, speakingUntil: Self.quiet))
        #expect(hear(&g, "okay I'm done", time: 3, speakingUntil: Self.quiet))
        #expect(!g.isListening) // once per step
        #expect(!hear(&g, "okay I'm done done", time: 4, speakingUntil: Self.quiet))
    }

    /// The gate listens only while a turn is awaited.
    @Test func listensOnlyWhileAwaitingATurn() {
        var g = VoiceCommandGate()
        for phase: CalibrationPhase? in [nil, .measuringBaseline(.a), .measuringResponse(.a), .failed("x")] {
            g.update(phase: phase, time: 0)
            #expect(!g.isListening)
            #expect(!hear(&g, "done", time: 5, speakingUntil: Self.quiet))
            g.transcriptRestarted()
        }
    }

    /// "Done" right after a step began is ignored.
    @Test func ignoresDoneSaidTooSoonAfterTheStep() {
        var g = armed(at: 10)
        #expect(!hear(&g, "done", time: 10.5, speakingUntil: Self.quiet))
        // That "done" is used up; it doesn't confirm later.
        #expect(!hear(&g, "done", time: 12, speakingUntil: Self.quiet))
        #expect(hear(&g, "done done", time: 12.5, speakingUntil: Self.quiet))
    }

    /// The app's own voice never confirms.
    @Test func neverConfirmsOnItsOwnVoice() {
        var g = armed()
        // The app says "…then say Done." and the microphone hears it.
        #expect(!hear(&g, "then say done", time: 2, speakingUntil: .infinity))
        #expect(!hear(&g, "then say done", time: 3, speakingUntil: 2.8)) // just finished: echo tail
        #expect(!hear(&g, "then say done", time: 5, speakingUntil: 2.8)) // the old words stay used up
        #expect(hear(&g, "then say done done", time: 6, speakingUntil: 2.8))
    }

    /// The next step needs its own "done".
    @Test func aNewStepRearms() {
        var g = armed(.a)
        #expect(hear(&g, "done", time: 2, speakingUntil: Self.quiet))
        g.update(phase: .measuringResponse(.a), time: 2.1)
        g.update(phase: .awaitingTurn(.b), time: 5)
        g.transcriptRestarted()
        #expect(!hear(&g, "done", time: 5.5, speakingUntil: Self.quiet))
        g.transcriptRestarted()
        #expect(hear(&g, "done", time: 7, speakingUntil: Self.quiet))
    }

    /// A transcript that is corrected later can still confirm.
    @Test func aRevisedTranscriptCanStillConfirm() {
        var g = armed()
        #expect(!hear(&g, "i'm dawn now", time: 2, speakingUntil: Self.quiet))
        // The recognizer revises the words it already gave; the new word count matters.
        #expect(!hear(&g, "i'm done", time: 2.2, speakingUntil: Self.quiet))
        #expect(hear(&g, "i'm done ok done", time: 2.4, speakingUntil: Self.quiet))
    }

    /// Phrases that aren't "done" don't confirm.
    /// - Parameter phrase: The phrase.
    @Test(arguments: ["I'm not done", "not done", "I'm not quite done", "it isn't done", "it isn\u{2019}t done",
                      "almost done", "nearly done", "never done"])
    func notDoneDoesNotConfirm(phrase: String) {
        var g = armed()
        #expect(!hear(&g, phrase, time: 2, speakingUntil: Self.quiet))
        #expect(hear(&g, phrase + " okay done", time: 3, speakingUntil: Self.quiet))
    }

    /// The recognizer reports a sentence word by word.
    @Test func notDoneDoesNotConfirmWhenItArrivesInPieces() {
        var g = armed()
        #expect(!hear(&g, "I'm not", time: 2, speakingUntil: Self.quiet))
        #expect(!hear(&g, "I'm not done", time: 2.3, speakingUntil: Self.quiet))
    }

    /// Only whole words count.
    @Test func matchesWholeWordsOnly() {
        #expect(VoiceCommandGate.words("Done. I'm DONE!") == ["done", "i'm", "done"])
        var g = armed()
        #expect(!hear(&g, "undone abandoned", time: 2, speakingUntil: Self.quiet))
        #expect(hear(&g, "undone abandoned Done.", time: 3, speakingUntil: Self.quiet))
    }
}
