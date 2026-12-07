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

        func matches(_ other: Heard) -> Bool {
            screw == other.screw && tighten == other.tighten
                && abs(sixteenths - other.sixteenths) <= GuidanceAnnouncer.tolerance(other.sixteenths)
        }
    }

    private var started = false
    private var mode: AnalysisMode = .coarse
    private var phase: CalibrationPhase?
    private var collimated = false
    /// The instruction currently on screen, and since when.
    private var candidate: Heard?
    /// The instruction last spoken, and when.
    private var spoken: Heard?
    private var repeats = 0
    private var seenStar = false
    private var starMissingSince: Double?
    private var starLostSaid = false

    public init(tuning: Tuning = Tuning()) {
        self.tuning = tuning
    }

    /// - Parameters:
    ///   - starMissing: true when the latest frame has no star, nil when there are no frames.
    ///   - time: seconds on any monotonic clock.
    /// - Returns: a phrase to speak now, or nil.
    public mutating func update(_ g: GuidanceState, starMissing: Bool?, time: Double) -> String? {
        if !started || g.mode != mode {
            // First look, or a different mode (calibrations and readings are per mode).
            started = true
            mode = g.mode
            phase = nil
            collimated = false
            forgetInstruction()
            starMissingSince = nil
            starLostSaid = false
        }
        if let s = phaseChange(g) { return s }
        if let s = collimationChange(g) { return s }
        if let s = starCheck(g, starMissing: starMissing, time: time) { return s }
        return instruction(g, time: time)
    }

    /// Spoken amounts within this many sixteenths count as the same instruction.
    static func tolerance(_ sixteenths: Int) -> Int {
        max(1, Int((Double(sixteenths) * 0.25).rounded()))
    }

    private mutating func forgetInstruction() {
        candidate = nil
        spoken = nil
        repeats = 0
    }

    // MARK: Calibration wizard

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

    private mutating func collimationChange(_ g: GuidanceState) -> String? {
        guard g.isCollimated != collimated else { return nil }
        collimated = g.isCollimated
        guard g.isCollimated, g.calibrationPhase == nil else { return nil }
        forgetInstruction() // if it drifts off again, say the next instruction afresh
        return g.mode == .coarse
            ? "Collimated. For the final touch, focus close to the star and switch to Fine mode."
            : "Collimated. The rings are even."
    }

    // MARK: Star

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

    static func phrase(_ step: ScrewInstruction) -> String {
        var s = "Screw \(step.screw.label), \(step.tighten ? "tighten" : "loosen") \(ScrewInstruction.spokenTurns(step.turns))."
        if abs(step.turns) > 0.5 { s += " That's a big correction. Do about half, then check again." }
        return s
    }
}
