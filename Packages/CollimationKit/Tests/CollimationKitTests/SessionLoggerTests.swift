// Packages/CollimationKit/Tests/CollimationKitTests/SessionLoggerTests.swift
//
// Purpose:
//   Tests for what goes into the history, and when.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SessionLoggerTests {
    /// Two telescope profiles.
    static let a = UUID(), b = UUID()
    /// The time the tests start at.
    static let t0 = Date(timeIntervalSince1970: 1_000_000)

    /// A smoothed estimate.
    /// - Parameters:
    ///   - error: The error.
    ///   - samples: How many frames it is from.
    ///   - confidence: Its confidence. Valid range: 0 to 1.
    ///   - mode: The analysis mode.
    /// - Returns: The estimate.
    static func est(error: Double = 0.095, samples: Int = 10, confidence: Double = 0.5,
                    mode: AnalysisMode = .coarse) -> RollingEstimator.Estimate {
        .init(mode: mode, vector: Point2(0, 0), error: error, radius: 80, confidence: confidence, sampleCount: samples)
    }

    /// A logger with a session.
    /// - Parameter profile: The telescope profile.
    /// - Returns: The logger.
    static func started(_ profile: UUID = a) -> SessionLogger {
        var logger = SessionLogger()
        logger.startSession(profileID: profile)
        return logger
    }

    /// Nothing is logged before a steady reading.
    @Test func noEntryWithoutSteadyReading() {
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(samples: 9), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
        #expect(logger.observe(estimate: Self.est(confidence: 0.3), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
        #expect(logger.observe(estimate: nil, seeing: nil, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
    }

    /// The first steady reading begins an entry, once.
    @Test func beginsOnceOnFirstSteadyReading() throws {
        var logger = Self.started()
        let actions = logger.observe(estimate: Self.est(), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0)
        guard case .began(let entry) = try #require(actions.first), actions.count == 1 else {
            Issue.record("expected one .began, got \(actions)"); return
        }
        #expect(entry.before == LoggedReading(mode: .coarse, error: 0.095, seeing: .fair))
        #expect(entry.profileID == Self.a)
        #expect(entry.started == Self.t0)
        #expect(entry.after == nil)
        #expect(logger.observe(estimate: Self.est(), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
    }

    /// Nothing is logged while that isn't allowed.
    @Test func skipsWhenCannotLog() {
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: false, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        #expect(actions.count == 1)
        if case .began = actions.first {} else { Issue.record("expected .began, got \(actions)") }
    }

    /// "Collimated" is logged once, and only after the entry began.
    @Test func collimatedOnlyOnceAfterBegin() {
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(samples: 3), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
        guard case .began(let began) = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false,
                                                      canLog: true, now: Self.t0).first else {
            Issue.record("expected .began"); return
        }
        let t1 = Self.t0.addingTimeInterval(600)
        let actions = logger.observe(estimate: Self.est(error: 0.008), seeing: .good, isCollimated: true, canLog: true, now: t1)
        guard case .collimated(let done) = actions.first, actions.count == 1 else {
            Issue.record("expected one .collimated, got \(actions)"); return
        }
        #expect(done.id == began.id)
        #expect(done.before == began.before)
        #expect(done.after == LoggedReading(mode: .coarse, error: 0.008, seeing: .good))
        #expect(done.collimatedAt == t1)
        #expect(logger.observe(estimate: Self.est(error: 0.005), seeing: .good, isCollimated: true, canLog: true, now: t1).isEmpty)
    }

    /// A frame that is steady and collimated logs both.
    @Test func steadyAndCollimatedInOneFrame() {
        var logger = Self.started()
        let actions = logger.observe(estimate: Self.est(error: 0.004), seeing: nil, isCollimated: true, canLog: true, now: Self.t0)
        guard actions.count == 2, case .began(let e) = actions[0], case .collimated(let e2) = actions[1] else {
            Issue.record("expected [.began, .collimated], got \(actions)"); return
        }
        #expect(e.id == e2.id)
        #expect(e2.after?.error == 0.004)
    }

    /// Another profile begins a new entry.
    @Test func newSessionAfterProfileChange() {
        var logger = Self.started(Self.a)
        _ = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        logger.startSession(profileID: Self.b)
        #expect(logger.observe(estimate: Self.est(samples: 2), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        guard case .began(let entry) = actions.first else { Issue.record("expected .began, got \(actions)"); return }
        #expect(entry.profileID == Self.b)
    }

    /// Starting again with the same profile keeps the session.
    @Test func restartingSameProfileKeepsTheSession() {
        // Control Center or a permission prompt reactivates the scope camera without stopping it.
        var logger = Self.started(Self.a)
        guard case .began(let began) = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false,
                                                      canLog: true, now: Self.t0).first else {
            Issue.record("expected .began"); return
        }
        logger.startSession(profileID: Self.a)
        #expect(logger.observe(estimate: Self.est(error: 0.03), seeing: nil, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(error: 0.005), seeing: nil, isCollimated: true, canLog: true, now: Self.t0)
        guard case .collimated(let done) = actions.first else { Issue.record("expected .collimated, got \(actions)"); return }
        #expect(done.id == began.id)
        #expect(done.before.error == 0.095)
    }

    /// A telescope already collimated when the reading gets steady is logged as such.
    @Test func alreadyCollimatedWhenSteadyRecordsAfter() {
        // The detector can call it collimated before the reading is steady enough to log.
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(samples: 6), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(error: 0.004), seeing: nil, isCollimated: true, canLog: true, now: Self.t0)
        #expect(actions.count == 2, "expected .began and .collimated, got \(actions)")
    }

    /// An entry the user deleted isn't logged again.
    @Test func discardedEntryIsNotLoggedAgain() {
        var logger = Self.started()
        guard case .began(let began) = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false,
                                                      canLog: true, now: Self.t0).first else {
            Issue.record("expected .began"); return
        }
        logger.discard(entryID: began.id)
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
    }

    /// Nothing is logged after the session has ended.
    @Test func nothingAfterEndSession() {
        var logger = Self.started()
        logger.endSession()
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
    }
}
