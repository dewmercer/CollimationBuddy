import Foundation

/// Decides when a spoken "done" confirms a screw-calibration turn.
///
/// The speech recognizer reports a running transcript of everything heard since it started. The
/// gate counts "done" only when:
/// - the wizard is waiting for that screw to be turned,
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

    public init(armDelay: Double = 1.5, speechTail: Double = 0.8) {
        self.armDelay = armDelay
        self.speechTail = speechTail
    }

    /// Whether the microphone should be listening at all.
    public var isListening: Bool { armedScrew != nil }

    /// The screw the wizard is waiting on, from the calibration phase.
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
    public mutating func heard(_ transcript: String, time: Double, speakingUntil: Double) -> Bool {
        let words = Self.words(transcript)
        // A revised transcript can be shorter; keep the consumed count within it.
        consumedWords = min(consumedWords, words.count)
        let fresh = words[consumedWords...]
        consumedWords = words.count
        guard armedScrew != nil, time >= armedAt + armDelay, time >= speakingUntil + speechTail else { return false }
        guard fresh.contains(where: Self.isDone) else { return false }
        armedScrew = nil // one confirmation per step
        return true
    }

    static func words(_ transcript: String) -> [String] {
        transcript.lowercased()
            .split { !$0.isLetter && $0 != "'" }
            .map(String.init)
    }

    /// "Done", and close mishearings of it on its own.
    static func isDone(_ word: String) -> Bool {
        ["done", "dun"].contains(word)
    }
}
