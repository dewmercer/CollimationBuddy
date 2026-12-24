// Packages/CollimationKit/Sources/CollimationCore/CalibrationMonitor.swift
//
// Purpose:
//   Notices when a screw calibration may no longer fit, because the camera may have been moved or
//   because a turn made the reading worse.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Why a screw calibration may no longer fit.
public enum CalibrationDoubt: String, Codable, Sendable {
    /// It was made earlier, and the camera may have been taken off or turned since.
    case mayHaveMoved
    /// The reading got worse after a turn.
    case gotWorse
}

/// Decides whether to ask about a screw calibration before using it. A calibration is only right
/// while the camera stays as it was, which the app can't see. So one that wasn't made just now is
/// doubted until the user says that nothing moved, and any is doubted when the reading gets clearly
/// worse.
public struct CalibrationMonitor: Sendable {
    /// Without a star for longer than this, the camera may have been taken off. Seconds.
    static let breakSeconds = 600.0
    /// A reading counts once it has stayed the same for this long. Seconds.
    static let settleSeconds = 2.0
    /// Samples a reading needs, as in the calibration.
    static let minimumSamples = 10
    /// Confidence a reading needs, 0 to 1, as in the calibration.
    static let minimumConfidence = 0.35
    /// An error this many times the earlier one is worse. Making the smaller of two turns first can
    /// raise it by 15 % with a perfect calibration.
    static let worseFactor = 1.2

    /// The modes whose calibration fits, as far as is known.
    private var trusted: Set<AnalysisMode> = []
    /// When a star was last measured, in seconds; nil before the first.
    private var lastMeasured: Double?
    /// The settled reading that later ones are compared with; nil until there is one.
    private var baseline: Point2?
    /// The newest reading, and since when it has stayed the same; nil when there is none.
    private var candidate: (reading: Point2, since: Double)?
    /// Whether the reading got worse after a turn.
    private var gotWorse = false

    /// A monitor that doubts every calibration.
    public init() {}

    /// How far apart two readings are that differ by more than noise.
    /// - Parameter mode: The analysis mode.
    /// - Returns: The distance, in the units of the mode's error.
    private static func noise(_ mode: AnalysisMode) -> Double { mode == .coarse ? 0.004 : 0.02 }

    /// Why the calibration of a mode may not fit.
    /// - Parameter mode: The mode; it must have a calibration.
    /// - Returns: The reason, or nil when there is none.
    public func doubt(for mode: AnalysisMode) -> CalibrationDoubt? {
        guard trusted.contains(mode) else { return .mayHaveMoved }
        return gotWorse ? .gotWorse : nil
    }

    /// Doubts every calibration: another telescope or camera is in use.
    public mutating func doubtAll() {
        trusted = []
        restart()
    }

    /// A mode has just been calibrated.
    /// - Parameter mode: The mode.
    public mutating func calibrated(_ mode: AnalysisMode) {
        trusted.insert(mode)
        restart()
    }

    /// The user wants to go on with a mode's calibration. If the camera hasn't moved since that one
    /// was made, the ones made after it fit too.
    /// - Parameters:
    ///   - mode: The mode.
    ///   - calibrations: All calibrations of the telescope.
    public mutating func keep(_ mode: AnalysisMode, of calibrations: some Collection<ScrewCalibration>) {
        guard let kept = calibrations.first(where: { $0.mode == mode }) else { return }
        for c in calibrations where c.date >= kept.date { trusted.insert(c.mode) }
        gotWorse = false
    }

    /// Forgets the readings, which can't be compared with the ones to come (another mode or
    /// orientation).
    public mutating func restart() {
        baseline = nil
        candidate = nil
        gotWorse = false
    }

    /// Follows the reading. Call it after every frame, except while calibrating.
    /// - Parameters:
    ///   - estimate: The smoothed estimate; nil when there is none.
    ///   - measured: Whether the frame could be measured (its star was found).
    ///   - isCalibrated: Whether the estimate's mode has a calibration.
    ///   - isCollimated: Whether the telescope counts as collimated.
    ///   - time: The time in seconds, on a clock that keeps running while the device sleeps.
    public mutating func observe(_ estimate: RollingEstimator.Estimate?, measured: Bool, isCalibrated: Bool,
                                 isCollimated: Bool, time: Double) {
        if measured {
            if let last = lastMeasured, time - last > Self.breakSeconds { doubtAll() }
            lastMeasured = time
        }
        guard isCalibrated, !isCollimated else {
            restart() // no turn is expected
            return
        }
        guard measured, let e = estimate, e.sampleCount >= Self.minimumSamples,
              e.confidence >= Self.minimumConfidence else {
            candidate = nil
            return
        }
        let reading = GuidanceSolver.errorVector(e)
        let noise = Self.noise(e.mode)
        guard let c = candidate, (reading - c.reading).length < noise else {
            candidate = (reading, time)
            return
        }
        guard time - c.since >= Self.settleSeconds else { return }
        guard let before = baseline else {
            baseline = reading
            return
        }
        let rise = reading.length - before.length
        if rise >= 2 * noise, reading.length > Self.worseFactor * before.length {
            gotWorse = true
            baseline = reading
        } else if rise <= 0 || (reading - before).length < noise {
            baseline = reading
        } // else a little worse: keep the earlier reading, so that small steps the wrong way add up
    }
}
