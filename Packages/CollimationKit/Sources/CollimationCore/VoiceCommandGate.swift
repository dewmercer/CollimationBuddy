// Packages/CollimationKit/Sources/CollimationCore/VoiceCommandGate.swift
//
// Purpose:
//   Decides when a heard "Done" confirms a screw turn, so that the app doesn't react to its own
//   voice or to old words.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Decides when a spoken "done" confirms a screw-calibration turn.
///
/// The speech recognizer reports a running transcript of everything heard since it started. The
/// gate counts "done" only when:
/// - the wizard is waiting for that screw to be turned,
/// - it doesn't follow a word that turns it around ("not done", "almost done"),
/// - the word was said after the step was asked for (plus a moment to start turning), and
/// - the app wasn't speaking at the time, so it never confirms on its own voice ("…then say Done").
///
/// Words heard while the step isn't armed, or while the app is speaking, are marked as consumed,
/// so they can't confirm later.
public struct VoiceCommandGate: Sendable {
    /// Seconds after a step is asked for before "done" counts (no one turns a screw that fast).
    public var armDelay: Double
    /// Seconds after the app stops speaking before what is heard counts (echo, recognizer lag).
    public var speechTail: Double

    private var armedScrew: ScrewID?
    private var armedAt = 0.0
    /// Words of the current transcript already accounted for.
    private var consumedWords = 0

    /// A gate that is closed.
    /// - Parameters:
    ///   - armDelay: Seconds to wait after a step begins before listening. Valid range: 0 or more.
    ///   - speechTail: Seconds after the app's own speech in which words are ignored. Valid range: 0 or
    ///     more.
    public init(armDelay: Double = 1.5, speechTail: Double = 0.8) {
        self.armDelay = armDelay
        self.speechTail = speechTail
    }

    /// Whether the microphone should be listening at all.
    public var isListening: Bool { armedScrew != nil }

    /// The screw the wizard is waiting on, from the calibration phase.
    /// - Parameters:
    ///   - phase: The calibration step under way, or nil.
    ///   - time: Seconds on any steady clock.
    public mutating func update(phase: CalibrationPhase?, time: Double) {
        let screw: ScrewID? = if case .awaitingTurn(let s)? = phase { s } else { nil }
        guard screw != armedScrew else { return }
        armedScrew = screw
        armedAt = time
    }

    /// The recognizer started a new transcript.
    public mutating func transcriptRestarted() {
        consumedWords = 0
    }

    /// Feeds the latest transcript. Returns true when it confirms the current turn; the caller then
    /// confirms it (and the next step re-arms the gate).
    /// - Parameter speakingUntil: when the app's own speech ended, or `.infinity` while speaking.
    /// - Parameter transcript: Everything recognized so far.
    /// - Parameter time: Seconds on the same clock as in `update`.
    /// - Returns: Whether the turn is confirmed.
    public mutating func heard(_ transcript: String, time: Double, speakingUntil: Double) -> Bool {
        let words = Self.words(transcript)
        // A revised transcript can be shorter; keep the consumed count within it.
        consumedWords = min(consumedWords, words.count)
        let fresh = consumedWords..<words.count
        consumedWords = words.count
        guard armedScrew != nil, time >= armedAt + armDelay, time >= speakingUntil + speechTail else { return false }
        guard fresh.contains(where: { Self.confirms(words, at: $0) }) else { return false }
        armedScrew = nil // one confirmation per step
        return true
    }

    /// How many words before "done" may turn it around: "not done", "not quite done". Valid range: 1 or more.
    private static let negationReach = 2

    /// Whether the word at `index` is a "done" that isn't turned around by the words just before it.
    /// - Parameters:
    ///   - words: The words of the transcript, also those already accounted for: "I'm not" may have
    ///     arrived before "done" did.
    ///   - index: A valid index of `words`.
    /// - Returns: False for any other word, and for "not done", "isn't quite done", "almost done".
    static func confirms(_ words: [String], at index: Int) -> Bool {
        guard isDone(words[index]) else { return false }
        for word in words[..<index].suffix(negationReach).reversed() {
            if isDone(word) { return true } // what came before belongs to that one
            if ["not", "never", "almost", "nearly"].contains(word) || word.hasSuffix("n't") { return false }
        }
        return true
    }

    /// The lower-cased words of a transcript, with typographic apostrophes made plain.
    /// - Parameter transcript: The transcript.
    /// - Returns: The words in order.
    static func words(_ transcript: String) -> [String] {
        transcript.lowercased().replacingOccurrences(of: "\u{2019}", with: "'")
            .split { !$0.isLetter && $0 != "'" }
            .map(String.init)
    }

    /// "Done", and close mishearings of it on its own.
    /// - Parameter word: The word, in lower case.
    /// - Returns: Whether it confirms.
    static func isDone(_ word: String) -> Bool {
        ["done", "dun"].contains(word)
    }
}
