// Packages/CollimationKit/Tests/CollimationKitTests/GuidanceTests.swift
//
// Purpose:
//   Tests for solving for screw turns, the screw calibration, and deciding when the telescope is
//   collimated.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct GuidanceSolverTests {
    /// Responses 120° apart, rotated by `rotationDeg`, magnitude per full turn.
    /// - Parameters:
    ///   - rotationDeg: Direction of screw A's response in degrees.
    ///   - magnitude: How far a full turn moves the error.
    /// - Returns: The calibration.
    static func calibration(rotationDeg: Double = 30, magnitude: Double = 0.25) -> ScrewCalibration {
        var r: [ScrewID: Point2] = [:]
        for (k, id) in ScrewID.allCases.enumerated() {
            let a = (rotationDeg + Double(k) * 120) * .pi / 180
            r[id] = Point2(cos(a), sin(a)) * magnitude
        }
        return ScrewCalibration(mode: .coarse, responses: r)
    }

    /// The turns found cancel the error, in any direction.
    /// - Parameter angleDeg: Direction of the error in degrees.
    @Test(arguments: [0.0, 50, 100, 170, 222, 300])
    func instructionsCancelTheError(angleDeg: Double) {
        let cal = Self.calibration()
        let a = angleDeg * .pi / 180
        let error = Point2(cos(a), sin(a)) * 0.05
        let steps = GuidanceSolver.solve(error: error, calibration: cal, minimumTurn: 0)
        #expect(steps.count <= 2)
        let corrected = steps.reduce(error) { $0 + cal.responses[$1.screw]! * $1.turns }
        #expect(corrected.length < 1e-9)
        // Three responses surround the origin, so tightening alone always suffices.
        #expect(cal.tighteningCoversAllDirections)
        let allTighten = steps.allSatisfy { $0.tighten }
        #expect(allTighten)
    }

    /// Turns too small to make are left out.
    @Test func tinyTurnsAreDropped() {
        let steps = GuidanceSolver.solve(error: Point2(0.001, 0), calibration: Self.calibration())
        #expect(steps.isEmpty)
    }

    /// Amounts are shown to the nearest 1/16 turn.
    @Test func formatsTurns() {
        #expect(ScrewInstruction.formatTurns(0.125) == "1/8 turn")
        #expect(ScrewInstruction.formatTurns(0.19) == "3/16 turn")
        #expect(ScrewInstruction.formatTurns(0.5) == "1/2 turn")
        #expect(ScrewInstruction.formatTurns(1) == "1 turn")
        #expect(ScrewInstruction.formatTurns(1.25) == "1 1/4 turns")
        #expect(ScrewInstruction.formatTurns(0.01) == "a tiny amount")
    }

    /// A calibration survives being saved and read.
    @Test func calibrationRoundTripsThroughJSON() throws {
        let cal = Self.calibration()
        let back = try JSONDecoder().decode(ScrewCalibration.self, from: JSONEncoder().encode(cal))
        #expect(back == cal)
    }
}

struct ScrewCalibratorTests {
    /// The calibration finds the responses the screws really have.
    @Test func learnsResponsesFromMeasurements() throws {
        let truth = GuidanceSolverTests.calibration(rotationDeg: 75, magnitude: 0.2)
        var cal = ScrewCalibrator(mode: .coarse)
        var v = Point2(0.06, -0.02)
        cal.record(v)
        for id in ScrewID.allCases {
            #expect(cal.phase == .awaitingTurn(id))
            cal.confirmTurn()
            #expect(cal.phase == .measuringResponse(id))
            v = v + truth.responses[id]! * cal.step
            cal.record(v)
        }
        let result = try #require(cal.result)
        for id in ScrewID.allCases {
            #expect((result.responses[id]! - truth.responses[id]!).length < 1e-9)
        }
    }

    /// The calibration fails when a screw does nothing.
    @Test func failsWhenScrewDoesNothing() {
        var cal = ScrewCalibrator(mode: .coarse)
        cal.record(Point2(0.05, 0))
        cal.confirmTurn()
        cal.record(Point2(0.0505, 0))
        guard case .failed = cal.phase else {
            Issue.record("expected failure, got \(cal.phase)")
            return
        }
        #expect(cal.result == nil)
    }

    /// The calibration fails when all screws move the pattern the same way.
    @Test func failsWhenAllScrewsMoveTheSameWay() {
        var cal = ScrewCalibrator(mode: .coarse)
        var v = Point2(0.05, 0)
        cal.record(v)
        for _ in ScrewID.allCases {
            cal.confirmTurn()
            v = v + Point2(0.02, 0.0001)
            cal.record(v)
        }
        guard case .failed = cal.phase else {
            Issue.record("expected failure, got \(cal.phase)")
            return
        }
    }
}

struct CollimationDetectorTests {
    /// An estimate with a given error.
    /// - Parameter error: The error.
    /// - Returns: The estimate.
    func estimate(_ error: Double) -> RollingEstimator.Estimate {
        .init(mode: .coarse, vector: .zero, error: error, radius: 100, confidence: 1, sampleCount: 10)
    }

    /// The error must stay small for the whole hold time.
    @Test func requiresSustainedLowError() {
        var d = CollimationDetector(holdSeconds: 3)
        let r1 = d.update(estimate: estimate(0.01), threshold: 0.015, time: 0)
        #expect(!r1)
        let r2 = d.update(estimate: estimate(0.01), threshold: 0.015, time: 2)
        #expect(!r2)
        let r3 = d.update(estimate: estimate(0.01), threshold: 0.015, time: 3.1)
        #expect(r3)
        #expect(d.isCollimated)
        // Small excursions above the threshold are tolerated (hysteresis)…
        let r4 = d.update(estimate: estimate(0.017), threshold: 0.015, time: 4)
        #expect(!r4)
        #expect(d.isCollimated)
        // …large ones are not.
        _ = d.update(estimate: estimate(0.03), threshold: 0.015, time: 5)
        #expect(!d.isCollimated)
    }

    /// A larger error in between starts the hold time again.
    @Test func interruptionRestartsTheClock() {
        var d = CollimationDetector(holdSeconds: 3)
        _ = d.update(estimate: estimate(0.01), threshold: 0.015, time: 0)
        _ = d.update(estimate: estimate(0.02), threshold: 0.015, time: 2)
        let r5 = d.update(estimate: estimate(0.01), threshold: 0.015, time: 3.5)
        #expect(!r5)
        let r6 = d.update(estimate: estimate(0.01), threshold: 0.015, time: 6.6)
        #expect(r6)
    }
}

extension CollimationDetectorTests {
    /// A frame without the star repeats the old estimate, which must not run out the clock.
    @Test func framesThatCouldNotBeMeasuredNeverComplete() {
        var d = CollimationDetector(holdSeconds: 3)
        _ = d.update(estimate: estimate(0.01), threshold: 0.015, time: 0)
        let unmeasured = d.update(estimate: estimate(0.01), threshold: 0.015, time: 4, measured: false)
        #expect(!unmeasured)
        #expect(!d.isCollimated)
        let measured = d.update(estimate: estimate(0.01), threshold: 0.015, time: 4.1)
        #expect(measured, "one bad frame does not restart the clock")
    }
}

/// Calibrate and collimate the simulated star using only what the app sees: frames.
struct EndToEndGuidanceTests {
    /// Feeds frames into a fresh estimator until it has `count` samples; returns the estimate.
    /// - Parameters:
    ///   - it: The frames.
    ///   - count: How many samples to take. Valid range: above 0.
    /// - Returns: The estimate.
    /// - Throws: When the frames end too soon.
    static func measure(_ it: inout AsyncStream<CapturedFrame>.Iterator, count: Int = 8) async throws -> RollingEstimator.Estimate {
        var est = RollingEstimator(capacity: count)
        _ = await it.next() // drop a frame that may predate the last change
        while (est.estimate?.sampleCount ?? 0) < count {
            let frame = try #require(await it.next())
            est.add(RingAnalyzer.analyze(frame.image))
        }
        return try #require(est.estimate)
    }

    /// Calibrating and following the instructions collimates the simulated telescope.
    @Test func calibratesAndConvergesOnSimulatedStar() async throws {
        var scene = SyntheticFrameSource.Scene()
        scene.shadowOffset = Point2(7, 4)   // ≈ 11% miscollimated
        scene.framesPerSecond = 200
        let source = SyntheticFrameSource(scene: scene)
        let start = try await source.start(settings: .default)
        var it = start.frames.makeAsyncIterator()

        // Calibration wizard.
        var calibrator = ScrewCalibrator(mode: .coarse)
        calibrator.record(GuidanceSolver.errorVector(try await Self.measure(&it)))
        while case .awaitingTurn(let screw) = calibrator.phase {
            await source.turnScrew(screw, turns: calibrator.step)
            calibrator.confirmTurn()
            calibrator.record(GuidanceSolver.errorVector(try await Self.measure(&it)))
        }
        let calibration = try #require(calibrator.result, "phase: \(calibrator.phase)")

        // Follow the guidance like a user would.
        var finalError = Double.infinity
        for _ in 0..<5 {
            let e = try await Self.measure(&it)
            finalError = e.error
            if e.error < CollimationThresholds.coarse { break }
            for step in GuidanceSolver.solve(error: GuidanceSolver.errorVector(e), calibration: calibration) {
                await source.turnScrew(step.screw, turns: step.turns)
            }
        }
        await source.stop()
        #expect(finalError < CollimationThresholds.coarse)
    }
}
