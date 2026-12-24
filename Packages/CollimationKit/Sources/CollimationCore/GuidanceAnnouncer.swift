// Packages/CollimationKit/Sources/CollimationCore/GuidanceAnnouncer.swift
//
// Purpose:
//   Decides what spoken guidance says and when, so that it is helpful without repeating itself.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Decides what to say aloud as guidance changes, so the user can listen from the front of the
/// telescope instead of watching a screen. Pure logic: call `update` whenever the guidance
/// changes and a couple of times a second in between; it returns a phrase when one is due.
///
/// Instructions are recomputed every frame and their amounts wobble with seeing, so one is
/// spoken only after it has held for `settleSeconds`, and a new one only when the screw, the
/// direction or the amount (beyond a small tolerance) changes. Only the first, largest turn is
/// spoken, as the screen advises making one adjustment and letting the reading settle.
public struct GuidanceAnnouncer: Sendable {
    public struct Tuning: Sendable {
        /// An instruction must hold this long before it is spoken.
        public var settleSeconds = 2.0
        /// An unchanged instruction is said again after this long...
        public var repeatSeconds = 30.0
        /// ...at most this many times, then not until it changes.
        public var maxRepeats = 2
        /// "Lost the star" after it has been missing this long.
        public var starLostSeconds = 4.0

        /// The app's normal timing.
        public init() {}
    }

    public var tuning: Tuning
    /// The device is listening for a spoken "done", so calibration steps ask for it.
    public var confirmsByVoice = false

    private struct Heard: Sendable {
        var screw: ScrewID
        var tighten: Bool
        var sixteenths: Int
        var time: Double

        /// Whether two instructions sound the same to the user: same screw, same direction and about the
        /// same amount.
        /// - Parameter other: The instruction to compare with.
        /// - Returns: True when they count as the same.
        func matches(_ other: Heard) -> Bool {
            screw == other.screw && tighten == other.tighten
                && abs(sixteenths - other.sixteenths) <= GuidanceAnnouncer.tolerance(other.sixteenths)
        }
    }

    private var started = false
    private var mode: AnalysisMode = .coarse
    private var phase: CalibrationPhase?
    /// The doubt about the calibration in the last update.
    private var doubt: CalibrationDoubt?
    private var collimated = false
    /// The instruction currently on screen, and since when.
    private var candidate: Heard?
    /// The instruction last spoken, and when.
    private var spoken: Heard?
    private var repeats = 0
    private var seenStar = false
    private var starMissingSince: Double?
    private var starLostSaid = false

    /// An announcer that has said nothing yet.
    /// - Parameter tuning: Its timing.
    public init(tuning: Tuning = Tuning()) {
        self.tuning = tuning
    }

    /// - Parameters:
    ///   - starMissing: true when the latest frame has no star, nil when there are no frames.
    ///   - time: seconds on any monotonic clock.
    ///   - g: The guidance now.
    /// - Returns: a phrase to speak now, or nil.
    public mutating func update(_ g: GuidanceState, starMissing: Bool?, time: Double) -> String? {
        if !started || g.mode != mode {
            // First look, or a different mode (calibrations and readings are per mode).
            started = true
            mode = g.mode
            phase = nil
            doubt = nil
            collimated = false
            forgetInstruction()
            starMissingSince = nil
            starLostSaid = false
        }
        if let s = phaseChange(g) { return s }
        if let s = collimationChange(g) { return s }
        if let s = doubtChange(g) { return s }
        if let s = starCheck(g, starMissing: starMissing, time: time) { return s }
        return instruction(g, time: time)
    }

    /// Spoken amounts within this many sixteenths count as the same instruction.
    /// - Parameter sixteenths: The amount, in sixteenths of a turn. Valid range: 0 or more.
    /// - Returns: The tolerance in sixteenths, at least 1.
    static func tolerance(_ sixteenths: Int) -> Int {
        max(1, Int((Double(sixteenths) * 0.25).rounded()))
    }

    /// Forgets the last instruction, so that the next one is spoken afresh.
    private mutating func forgetInstruction() {
        candidate = nil
        spoken = nil
        repeats = 0
    }

    // MARK: Calibration wizard

    /// What to say when the calibration moves to another step.
    /// - Parameter g: The guidance now.
    /// - Returns: The phrase, or nil when the step is the same or needs no words.
    private mutating func phaseChange(_ g: GuidanceState) -> String? {
        guard g.calibrationPhase != phase else { return nil }
        let previous = phase
        phase = g.calibrationPhase
        forgetInstruction()
        switch g.calibrationPhase {
        case .measuringBaseline?:
            return "Calibrating the screws. Hold steady while the pattern is measured."
        case .awaitingTurn(let s)?:
            return "Tighten screw \(s.label) by \(ScrewInstruction.spokenTurns(g.calibrationStep)), then \(confirmsByVoice ? "say" : "tap") Done."
        case .measuringResponse?:
            return nil
        case .failed(let message)?:
            return "Calibration failed. \(message)"
        case nil:
            // The wizard ended: finished after measuring the last screw, or cancelled.
            if case .measuringResponse(.c)? = previous, g.isCalibrated { return "Calibration complete." }
            return nil
        }
    }

    // MARK: Collimated

    /// What to say when the telescope becomes collimated.
    /// - Parameter g: The guidance now.
    /// - Returns: The phrase, or nil.
    private mutating func collimationChange(_ g: GuidanceState) -> String? {
        guard g.isCollimated != collimated else { return nil }
        collimated = g.isCollimated
        guard g.isCollimated, g.calibrationPhase == nil else { return nil }
        forgetInstruction() // if it drifts off again, say the next instruction afresh
        return g.mode == .coarse
            ? "Collimated. For the final touch, focus close to the star and switch to Fine mode."
            : "Collimated. The rings are even."
    }

    // MARK: Doubt

    /// What to say when the calibration may no longer fit.
    /// - Parameter g: The guidance now.
    /// - Returns: The phrase, or nil.
    private mutating func doubtChange(_ g: GuidanceState) -> String? {
        guard g.calibrationDoubt != doubt else { return nil }
        doubt = g.calibrationDoubt
        forgetInstruction() // say the instruction afresh when it comes back
        return switch doubt {
        case .mayHaveMoved?: "Has the phone or camera moved since you calibrated the screws? Answer on the screen."
        case .gotWorse?: "The reading got worse. If you turned the screw as shown, calibrate the screws again."
        case nil: nil
        }
    }

    // MARK: Star

    /// What to say when the star is lost or found again.
    /// - Parameters:
    ///   - g: The guidance now.
    ///   - starMissing: Whether the latest frame has no star; nil without frames.
    ///   - time: Seconds on the same clock as in `update`.
    /// - Returns: The phrase, or nil.
    private mutating func starCheck(_ g: GuidanceState, starMissing: Bool?, time: Double) -> String? {
        guard let missing = starMissing else {
            starMissingSince = nil
            return nil
        }
        guard missing else {
            seenStar = true
            starMissingSince = nil
            starLostSaid = false
            return nil
        }
        guard seenStar else { return nil } // not found yet: nothing was lost
        let since = starMissingSince ?? time
        starMissingSince = since
        let guiding = g.calibrationPhase != nil || (g.isCalibrated && !g.isCollimated)
        guard guiding, !starLostSaid, time - since >= tuning.starLostSeconds else { return nil }
        starLostSaid = true
        forgetInstruction() // repeat the instruction once the star is back
        return "Lost the star. Recenter it."
    }

    // MARK: Instructions

    /// What to say about the first screw to turn, once the instruction is steady.
    /// - Parameters:
    ///   - g: The guidance now.
    ///   - time: Seconds on the same clock as in `update`.
    /// - Returns: The phrase, or nil.
    private mutating func instruction(_ g: GuidanceState, time: Double) -> String? {
        guard g.calibrationPhase == nil, !g.isCollimated, !starLostSaid, let first = g.instructions.first else {
            candidate = nil
            return nil
        }
        let now = Heard(screw: first.screw, tighten: first.tighten,
                        sixteenths: max(1, Int((abs(first.turns) * 16).rounded())), time: time)
        if let c = candidate, now.matches(c) {
            // Still the same instruction; keep timing from when it appeared.
        } else {
            candidate = now
        }
        guard let c = candidate, time - c.time >= tuning.settleSeconds else { return nil }
        if let s = spoken, now.matches(s) {
            guard repeats < tuning.maxRepeats, time - s.time >= tuning.repeatSeconds else { return nil }
            repeats += 1
        } else {
            repeats = 0
        }
        spoken = now
        return Self.phrase(first)
    }

    /// A screw instruction as it is spoken.
    /// - Parameter step: The instruction.
    /// - Returns: The phrase.
    static func phrase(_ step: ScrewInstruction) -> String {
        var s = "Screw \(step.screw.label), \(step.tighten ? "tighten" : "loosen") \(ScrewInstruction.spokenTurns(step.turns))."
        if abs(step.turns) > 0.5 { s += " That's a big correction. Do about half, then check again." }
        return s
    }
}
