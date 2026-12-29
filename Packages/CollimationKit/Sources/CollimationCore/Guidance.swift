// Packages/CollimationKit/Sources/CollimationCore/Guidance.swift
//
// Purpose:
//   Turns measured errors into instructions for the three secondary screws: learning what each screw
//   does, solving for the turns needed, and deciding when the telescope is collimated.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

// MARK: - Thresholds

/// Thresholds for calling the scope collimated (to be tuned on real data in M6).
public enum CollimationThresholds {
    /// Coarse mode: shadow offset / ring radius.
    public static let coarse = 0.015
    /// Fine mode: relative ring brightness asymmetry.
    public static let fine = 0.05

    /// The largest error that counts as collimated.
    /// - Parameters:
    ///   - mode: The analysis mode the error is measured in.
    ///   - tolerance: How strict to be.
    /// - Returns: The limit, in the units of the mode's error.
    public static func threshold(for mode: AnalysisMode, tolerance: CollimationTolerance = .standard) -> Double {
        (mode == .coarse ? coarse : fine) * tolerance.factor
    }
}

/// How close is close enough. The standard thresholds are first estimates; until they are tuned
/// on recordings from real telescopes, the user can make them stricter or looser.
public enum CollimationTolerance: String, Codable, Sendable, CaseIterable, Identifiable {
    case strict
    case standard
    case relaxed

    public var id: String { rawValue }

    public var factor: Double {
        switch self {
        case .strict: 0.6
        case .standard: 1.0
        case .relaxed: 1.7
        }
    }

    public var title: String {
        switch self {
        case .strict: "Strict"
        case .standard: "Standard"
        case .relaxed: "Relaxed"
        }
    }
}

// MARK: - Screws

/// The three collimation screws on the SCT secondary holder. The user picks any screw as A;
/// B and C follow clockwise as seen from the front of the telescope.
public enum ScrewID: String, Codable, Sendable, CaseIterable, Identifiable, Comparable {
    case a, b, c

    public var id: String { rawValue }
    public var label: String { rawValue.uppercased() }
    public var next: ScrewID? {
        switch self {
        case .a: .b
        case .b: .c
        case .c: nil
        }
    }

    public static func < (l: ScrewID, r: ScrewID) -> Bool { l.rawValue < r.rawValue }
}

extension Point2 {
    /// 2-D cross product (z component).
    /// - Parameter o: The other vector.
    /// - Returns: Twice the signed area of the triangle the vectors span.
    public func cross(_ o: Point2) -> Double { x * o.y - y * o.x }
}

/// Learned effect of each screw on the measured error vector.
///
/// The error vector is the shadow offset divided by the ring radius (coarse mode) or the ring
/// asymmetry vector (fine mode). Both are independent of zoom and defocus, so the calibration
/// stays valid until the phone is rotated in its adapter.
public struct ScrewCalibration: Codable, Sendable, Equatable {
    public var mode: AnalysisMode
    /// Change of the error vector per full turn of tightening.
    public var responses: [ScrewID: Point2]
    public var date: Date

    /// What each screw does in one analysis mode.
    /// - Parameters:
    ///   - mode: The mode it was measured in.
    ///   - responses: How far the error moves per full turn of each screw.
    ///   - date: When it was measured.
    public init(mode: AnalysisMode, responses: [ScrewID: Point2], date: Date = Date()) {
        self.mode = mode
        self.responses = responses
        self.date = date
    }

    /// True when every direction can be corrected by tightening only (the three response
    /// vectors surround the origin).
    public var tighteningCoversAllDirections: Bool {
        guard let a = responses[.a], let b = responses[.b], let c = responses[.c] else { return false }
        let s1 = a.cross(b), s2 = b.cross(c), s3 = c.cross(a)
        return (s1 > 0 && s2 > 0 && s3 > 0) || (s1 < 0 && s2 < 0 && s3 < 0)
    }
}

/// One instruction: turn `screw` by `turns` (positive = tighten / clockwise from the front).
public struct ScrewInstruction: Codable, Sendable, Equatable, Identifiable {
    public var screw: ScrewID
    public var turns: Double

    /// A turn of one screw.
    /// - Parameters:
    ///   - screw: The screw.
    ///   - turns: Full turns; positive tightens.
    public init(screw: ScrewID, turns: Double) {
        self.screw = screw
        self.turns = turns
    }

    public var id: ScrewID { screw }
    public var tighten: Bool { turns > 0 }

    /// "1/8 turn", "3/16 turn", "1 1/4 turns" — rounded to the nearest 1/16.
    public var amountText: String { Self.formatTurns(abs(turns)) }

    /// The amount for display, such as "1/8 turn", rounded to the nearest 1/16.
    /// - Parameter t: Full turns. Valid range: 0 or more.
    /// - Returns: The text.
    public static func formatTurns(_ t: Double) -> String {
        let sixteenths = Int((t * 16).rounded())
        guard sixteenths > 0 else { return "a tiny amount" }
        let whole = sixteenths / 16
        var frac = sixteenths % 16, den = 16
        while frac > 0 && frac % 2 == 0 { frac /= 2; den /= 2 }
        let fracText = frac > 0 ? "\(frac)/\(den)" : ""
        switch (whole, fracText.isEmpty) {
        case (0, _): return "\(fracText) turn"
        case (1, true): return "1 turn"
        case (_, true): return "\(whole) turns"
        default: return "\(whole) \(fracText) turns"
        }
    }

    /// The amount as it should be spoken: "an eighth of a turn", "a quarter turn", "half a turn",
    /// "three sixteenths of a turn", "one and a quarter turns" (rounded to the nearest 1/16).
    /// - Parameter t: Full turns; the sign is ignored.
    /// - Returns: The text.
    public static func spokenTurns(_ t: Double) -> String {
        let sixteenths = Int((abs(t) * 16).rounded())
        guard sixteenths > 0 else { return "a tiny amount" }
        let whole = sixteenths / 16
        var num = sixteenths % 16, den = 16
        while num > 0 && num % 2 == 0 { num /= 2; den /= 2 }
        guard num > 0 else { return whole == 1 ? "one full turn" : "\(spokenNumber(whole)) full turns" }
        let fraction: String
        let unit = [2: ("half", "halves"), 4: ("quarter", "quarters"), 8: ("eighth", "eighths"), 16: ("sixteenth", "sixteenths")][den]!
        if num == 1 {
            fraction = (den == 8 ? "an " : "a ") + unit.0
        } else {
            fraction = "\(spokenNumber(num)) \(unit.1)"
        }
        if whole > 0 { return "\(spokenNumber(whole)) and \(fraction) turns" }
        switch (num, den) {
        case (1, 2): return "half a turn"
        case (1, 4): return "a quarter turn"
        default: return "\(fraction) of a turn"
        }
    }

    /// A number as a word.
    /// - Parameter n: The number. Valid range: 0 or more.
    /// - Returns: The word up to fifteen, digits above that.
    private static func spokenNumber(_ n: Int) -> String {
        let words = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
                     "eleven", "twelve", "thirteen", "fourteen", "fifteen"]
        return n < words.count ? words[n] : "\(n)"
    }
}

// MARK: - Calibration

public enum CalibrationPhase: Codable, Sendable, Equatable {
    /// Hold steady while the current pattern is measured.
    case measuringBaseline(ScrewID)
    /// User should tighten the screw by the calibration step, then confirm.
    case awaitingTurn(ScrewID)
    /// Measuring the pattern after the turn.
    case measuringResponse(ScrewID)
    case failed(String)

    public var screw: ScrewID? {
        switch self {
        case .measuringBaseline(let s), .awaitingTurn(let s), .measuringResponse(let s): s
        case .failed: nil
        }
    }

    public var isMeasuring: Bool {
        switch self {
        case .measuringBaseline, .measuringResponse: true
        default: false
        }
    }
}

/// Walks the user through tightening each screw by a small step and records how the error
/// vector moves. The caller supplies stable (smoothed) measurements when `phase.isMeasuring`.
public struct ScrewCalibrator: Sendable {
    public let mode: AnalysisMode
    /// Turn used per screw, in turns.
    public let step: Double
    /// Smallest error-vector change a step must produce to count as a real response.
    public let minimumChange: Double
    public private(set) var phase: CalibrationPhase
    public private(set) var result: ScrewCalibration?
    private var current: Point2?
    private var responses: [ScrewID: Point2] = [:]

    /// Starts learning the screws, with the baseline for screw A.
    /// - Parameter mode: The analysis mode to calibrate.
    public init(mode: AnalysisMode) {
        self.mode = mode
        step = mode == .coarse ? 1.0 / 8 : 1.0 / 16
        minimumChange = mode == .coarse ? 0.004 : 0.02
        phase = .measuringBaseline(.a)
    }

    /// How far to turn each screw while calibrating.
    /// - Parameter mode: The analysis mode.
    /// - Returns: The amount in full turns.
    public static func step(for mode: AnalysisMode) -> Double { mode == .coarse ? 1.0 / 8 : 1.0 / 16 }

    /// Records a stable measurement of the error vector.
    /// - Parameter v: The measured error vector.
    public mutating func record(_ v: Point2) {
        switch phase {
        case .measuringBaseline(let s):
            current = v
            phase = .awaitingTurn(s)
        case .measuringResponse(let s):
            guard let before = current else { return }
            let delta = v - before
            guard delta.length >= minimumChange else {
                phase = .failed("Turning screw \(s.label) made no measurable change. Make sure it was screw \(s.label) and turn it a little more, then try again.")
                return
            }
            responses[s] = delta / step
            current = v
            if let next = s.next {
                phase = .awaitingTurn(next)
            } else {
                finish()
            }
        default:
            break
        }
    }

    /// The user has turned the screw.
    public mutating func confirmTurn() {
        if case .awaitingTurn(let s) = phase { phase = .measuringResponse(s) }
    }

    /// Works out the calibration from the three responses, or fails when they can't be right.
    private mutating func finish() {
        let r = ScrewID.allCases.compactMap { responses[$0] }
        let longest = r.map(\.length).max() ?? 0
        // All three moving the pattern along one line means two of them were not really turned.
        let spread = [r[0].cross(r[1]), r[1].cross(r[2]), r[2].cross(r[0])].map(abs).max() ?? 0
        guard spread > 0.15 * longest * longest else {
            phase = .failed("The three screws moved the pattern in the same direction. Check the screw order (A, B, C clockwise from the front) and try again.")
            return
        }
        result = ScrewCalibration(mode: mode, responses: responses)
    }
}

// MARK: - Guidance

public enum GuidanceSolver {
    /// Screw turns that move the error vector `error` to zero, using the two screws that need
    /// the least turning, and preferring tightening (Celestron advises keeping screws snug).
    /// Turns smaller than `minimumTurn` are dropped. Sorted by size, largest first.
    /// - Parameters:
    ///   - error: The error now.
    ///   - calibration: What each screw does.
    ///   - minimumTurn: The smallest turn worth making, in full turns. Valid range: 0 or more.
    /// - Returns: The turns to make; empty when none is needed or the calibration can't solve it.
    public static func solve(error: Point2, calibration: ScrewCalibration, minimumTurn: Double = 1.0 / 32) -> [ScrewInstruction] {
        let target = error * -1
        var best: (cost: Double, turns: [(ScrewID, Double)])?
        let ids = ScrewID.allCases
        for i in 0..<ids.count {
            for j in (i + 1)..<ids.count {
                guard let ri = calibration.responses[ids[i]], let rj = calibration.responses[ids[j]] else { continue }
                let det = ri.cross(rj)
                guard abs(det) > 1e-12 else { continue }
                let ti = target.cross(rj) / det
                let tj = ri.cross(target) / det
                let loosening = max(0, -ti) + max(0, -tj)
                let cost = abs(ti) + abs(tj) + 2 * loosening
                if best == nil || cost < best!.cost { best = (cost, [(ids[i], ti), (ids[j], tj)]) }
            }
        }
        return (best?.turns ?? [])
            .filter { abs($0.1) >= minimumTurn }
            .map { ScrewInstruction(screw: $0.0, turns: $0.1) }
            .sorted { abs($0.turns) > abs($1.turns) }
    }

    /// The error vector a guidance solver works on, from a smoothed estimate.
    /// - Parameter e: The smoothed estimate.
    /// - Returns: The vector: relative to the star's radius in coarse mode, as measured in fine mode.
    public static func errorVector(_ e: RollingEstimator.Estimate) -> Point2 {
        e.mode == .coarse ? e.vector / max(e.radius, 1e-9) : e.vector
    }
}

/// Decides when the scope is collimated: error under the threshold continuously for a few
/// seconds. Uses hysteresis so the state does not flicker at the boundary.
public struct CollimationDetector: Sendable {
    public var holdSeconds: Double
    public var releaseFactor: Double
    public private(set) var isCollimated = false
    private var belowSince: Double?

    /// A detector that has seen nothing yet.
    /// - Parameters:
    ///   - holdSeconds: How long the error must stay small. Valid range: 0 or more.
    ///   - releaseFactor: How far above the limit the error may rise before the telescope no longer counts
    ///     as collimated. Valid range: 1 or more.
    public init(holdSeconds: Double = 3, releaseFactor: Double = 1.3) {
        self.holdSeconds = holdSeconds
        self.releaseFactor = releaseFactor
    }

    /// Starts over: not collimated.
    public mutating func reset() {
        isCollimated = false
        belowSince = nil
    }

    /// Feeds the latest estimate.
    /// - Parameters:
    ///   - estimate: The smoothed estimate; nil, or fewer than 5 samples, resets.
    ///   - threshold: The collimation threshold for the mode and tolerance.
    ///   - time: Monotonic time, seconds.
    ///   - measured: False when this frame could not be measured, so `estimate` only repeats
    ///     earlier frames. The scope never becomes collimated on such a frame.
    /// - Returns: True at the moment the scope becomes collimated.
    public mutating func update(estimate: RollingEstimator.Estimate?, threshold: Double, time: Double,
                                measured: Bool = true) -> Bool {
        guard let e = estimate, e.sampleCount >= 5 else {
            reset()
            return false
        }
        if isCollimated {
            if e.error > threshold * releaseFactor { reset() }
            return false
        }
        guard e.error < threshold else {
            belowSince = nil
            return false
        }
        let since = belowSince ?? time
        belowSince = since
        if measured, time - since >= holdSeconds {
            isCollimated = true
            return true
        }
        return false
    }
}

/// Everything the UI needs to show guidance.
public struct GuidanceState: Codable, Sendable, Equatable {
    public var mode: AnalysisMode
    /// A calibration exists for `mode`.
    public var isCalibrated: Bool
    /// Present while the calibration wizard runs.
    public var calibrationPhase: CalibrationPhase?
    /// Turn size used by the calibration wizard.
    public var calibrationStep: Double
    /// 0…1 progress of the current calibration measurement.
    public var measurementProgress: Double
    public var instructions: [ScrewInstruction]
    public var isCollimated: Bool
    /// Why the calibration may no longer fit, so there are no instructions; nil otherwise.
    public var calibrationDoubt: CalibrationDoubt?
    /// Whether the picture is mirrored, as the calibration shows; nil when it can't tell or may not fit.
    public var pictureIsMirrored: Bool?

    /// The guidance shown to the user.
    /// - Parameters:
    ///   - mode: The analysis mode.
    ///   - isCalibrated: Whether the screws are calibrated for this mode.
    ///   - calibrationPhase: The step of the calibration under way, or nil.
    ///   - calibrationStep: How far to turn each screw while calibrating, in full turns.
    ///   - measurementProgress: How much of the current measurement is done. Valid range: 0 to 1.
    ///   - instructions: The screw turns to make, largest first.
    ///   - isCollimated: Whether the telescope is collimated.
    ///   - calibrationDoubt: Why the calibration may no longer fit, or nil.
    ///   - pictureIsMirrored: Whether the calibration shows a mirrored picture, or nil when unknown.
    public init(mode: AnalysisMode = .coarse, isCalibrated: Bool = false, calibrationPhase: CalibrationPhase? = nil,
                calibrationStep: Double = 1.0 / 8, measurementProgress: Double = 0,
                instructions: [ScrewInstruction] = [], isCollimated: Bool = false,
                calibrationDoubt: CalibrationDoubt? = nil, pictureIsMirrored: Bool? = nil) {
        self.mode = mode
        self.isCalibrated = isCalibrated
        self.calibrationPhase = calibrationPhase
        self.calibrationStep = calibrationStep
        self.measurementProgress = measurementProgress
        self.instructions = instructions
        self.isCollimated = isCollimated
        self.calibrationDoubt = calibrationDoubt
        self.pictureIsMirrored = pictureIsMirrored
    }
}
