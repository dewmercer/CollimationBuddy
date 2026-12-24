// Packages/CollimationKit/Tests/CollimationKitTests/CalibrationMonitorTests.swift
//
// Purpose:
//   Tests for noticing that a screw calibration may no longer fit.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct CalibrationMonitorTests {
    /// A monitor and the clock its frames come by.
    struct Run {
        /// The monitor under test.
        var monitor = CalibrationMonitor()
        /// The time of the last frame, in seconds.
        var time = 0.0

        /// What the monitor doubts in coarse mode.
        var doubt: CalibrationDoubt? { monitor.doubt(for: .coarse) }

        /// Feeds the same reading ten times a second.
        /// - Parameters:
        ///   - x: The horizontal error, as a fraction of the radius.
        ///   - y: The vertical error.
        ///   - seconds: For how long.
        ///   - collimated: Whether the scope counts as collimated.
        ///   - samples: Samples behind each estimate.
        ///   - measured: Whether the frames could be measured.
        mutating func feed(_ x: Double, _ y: Double = 0, seconds: Double = 3, collimated: Bool = false,
                           samples: Int = 15, measured: Bool = true) {
            let v = Point2(x, y)
            let e = RollingEstimator.Estimate(mode: .coarse, vector: v * 100, error: v.length, radius: 100,
                                              confidence: 0.9, sampleCount: samples)
            for _ in 0..<Int((seconds * 10).rounded()) {
                time += 0.1
                monitor.observe(e, measured: measured, isCalibrated: true, isCollimated: collimated, time: time)
            }
        }
    }

    /// A calibration; what the screws do doesn't matter here.
    /// - Parameters:
    ///   - mode: The mode.
    ///   - days: When it was made, in days from a fixed date.
    /// - Returns: The calibration.
    static func calibration(_ mode: AnalysisMode, days: Double = 0) -> ScrewCalibration {
        ScrewCalibration(mode: mode, responses: [.a: Point2(1, 0), .b: Point2(0, 1), .c: Point2(-1, -1)],
                         date: Date(timeIntervalSinceReferenceDate: 800_000_000 + days * 86_400))
    }

    /// A run whose coarse calibration has just been made.
    /// - Returns: The run.
    static func calibratedRun() -> Run {
        var run = Run()
        run.monitor.calibrated(.coarse)
        return run
    }

    /// A saved calibration is doubted until the user says nothing moved.
    @Test func aSavedCalibrationIsAskedAbout() {
        var run = Run()
        #expect(run.doubt == .mayHaveMoved)
        run.monitor.keep(.coarse, of: [Self.calibration(.coarse)])
        #expect(run.doubt == nil)
        run.monitor.doubtAll()
        #expect(run.doubt == .mayHaveMoved)
    }

    /// A calibration just made needs no question, and says nothing about the other mode's.
    @Test func aFreshCalibrationIsTrusted() {
        let run = Self.calibratedRun()
        #expect(run.doubt == nil)
        #expect(run.monitor.doubt(for: .fine) == .mayHaveMoved)
    }

    /// Not having moved since one calibration vouches for later ones, not for earlier ones.
    /// - Parameters:
    ///   - fineDays: Days from the coarse to the fine calibration.
    ///   - trusted: Whether the fine one is trusted too.
    @Test(arguments: [(0.01, true), (-5, false)])
    func oneAnswerCoversLaterCalibrations(fineDays: Double, trusted: Bool) {
        var run = Run()
        run.monitor.keep(.coarse, of: [Self.calibration(.coarse), Self.calibration(.fine, days: fineDays)])
        #expect(run.doubt == nil)
        #expect((run.monitor.doubt(for: .fine) == nil) == trusted)
    }

    /// Without a star for ten minutes, the camera may have been taken off.
    /// - Parameters:
    ///   - minutes: How long there was no star.
    ///   - asks: Whether to ask again.
    @Test(arguments: [(9.0, false), (11, true)])
    func aLongBreakAsksAgain(minutes: Double, asks: Bool) {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.feed(0.1, seconds: 30, measured: false) // frames without a star don't count
        run.time += minutes * 60 - 30
        run.feed(0.1, seconds: 0.1)
        #expect((run.doubt == .mayHaveMoved) == asks)
    }

    /// A turn that makes the reading clearly worse casts doubt, until the user keeps or replaces the
    /// calibration.
    @Test func aWorseReadingCastsDoubt() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.feed(0.15)
        #expect(run.doubt == .gotWorse)
        run.feed(0.1) // turning it back doesn't make the calibration right
        #expect(run.doubt == .gotWorse)
        run.monitor.keep(.coarse, of: [Self.calibration(.coarse)])
        #expect(run.doubt == nil)
        run.feed(0.1)
        #expect(run.doubt == nil)
        run.feed(0.15)
        #expect(run.doubt == .gotWorse)
        run.monitor.calibrated(.coarse)
        run.feed(0.15)
        #expect(run.doubt == nil)
    }

    /// Only the size of the error counts: a turn may swing it to another side.
    @Test func aBetterOrSimilarReadingIsFine() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.feed(0, 0.11) // the second screw first: a little worse is normal
        #expect(run.doubt == nil)
        run.feed(-0.05)
        run.feed(0.02)
        #expect(run.doubt == nil)
        run.feed(0.026) // well above by ratio, but within the noise
        #expect(run.doubt == nil)
    }

    /// Several turns that each make it a little worse add up.
    @Test func smallStepsTheWrongWayAddUp() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.feed(0.11)
        #expect(run.doubt == nil)
        run.feed(0.125)
        #expect(run.doubt == .gotWorse)
    }

    /// A reading counts only once it has settled, with enough samples.
    @Test func anUnsettledReadingIsIgnored() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.feed(0.2, seconds: 1.5) // a hand in the light, say
        run.feed(0.1)
        run.feed(0.2, samples: 5)
        #expect(run.doubt == nil)
    }

    /// The mount recenters the star after a turn; the readings before and after are still compared.
    @Test func aGapBetweenReadingsIsBridged() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.time += 5
        run.monitor.observe(nil, measured: true, isCalibrated: true, isCollimated: false, time: run.time)
        run.feed(0.15)
        #expect(run.doubt == .gotWorse)
    }

    /// Once collimated, no turn is expected, so a change (refocusing, say) says nothing.
    @Test func afterCollimatedComparingStartsOver() {
        var run = Self.calibratedRun()
        run.feed(0.01)
        run.feed(0.01, seconds: 1, collimated: true)
        run.feed(0.05)
        #expect(run.doubt == nil)
        run.feed(0.1)
        #expect(run.doubt == .gotWorse)
        run.feed(0.01, seconds: 1, collimated: true)
        #expect(run.doubt == nil)
    }

    /// After a restart (another mode or orientation), earlier readings are not compared.
    @Test func restartForgetsTheReadings() {
        var run = Self.calibratedRun()
        run.feed(0.1)
        run.monitor.restart()
        run.feed(0.2)
        #expect(run.doubt == nil)
    }
}
