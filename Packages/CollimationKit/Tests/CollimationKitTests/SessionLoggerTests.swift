import Foundation
import Testing
@testable import CollimationCore

struct SessionLoggerTests {
    static let a = UUID(), b = UUID()
    static let t0 = Date(timeIntervalSince1970: 1_000_000)

    static func est(error: Double = 0.095, samples: Int = 10, confidence: Double = 0.5,
                    mode: AnalysisMode = .coarse) -> RollingEstimator.Estimate {
        .init(mode: mode, vector: Point2(0, 0), error: error, radius: 80, confidence: confidence, sampleCount: samples)
    }

    static func started(_ profile: UUID = a) -> SessionLogger {
        var logger = SessionLogger()
        logger.startSession(profileID: profile)
        return logger
    }

    @Test func noEntryWithoutSteadyReading() {
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(samples: 9), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
        #expect(logger.observe(estimate: Self.est(confidence: 0.3), seeing: .fair, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
        #expect(logger.observe(estimate: nil, seeing: nil, isCollimated: false, canLog: true, now: Self.t0).isEmpty)
    }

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

    @Test func skipsWhenCannotLog() {
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: false, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        #expect(actions.count == 1)
        if case .began = actions.first {} else { Issue.record("expected .began, got \(actions)") }
    }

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

    @Test func steadyAndCollimatedInOneFrame() {
        var logger = Self.started()
        let actions = logger.observe(estimate: Self.est(error: 0.004), seeing: nil, isCollimated: true, canLog: true, now: Self.t0)
        guard actions.count == 2, case .began(let e) = actions[0], case .collimated(let e2) = actions[1] else {
            Issue.record("expected [.began, .collimated], got \(actions)"); return
        }
        #expect(e.id == e2.id)
        #expect(e2.after?.error == 0.004)
    }

    @Test func newSessionAfterProfileChange() {
        var logger = Self.started(Self.a)
        _ = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        logger.startSession(profileID: Self.b)
        #expect(logger.observe(estimate: Self.est(samples: 2), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false, canLog: true, now: Self.t0)
        guard case .began(let entry) = actions.first else { Issue.record("expected .began, got \(actions)"); return }
        #expect(entry.profileID == Self.b)
    }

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

    @Test func alreadyCollimatedWhenSteadyRecordsAfter() {
        // The detector can call it collimated before the reading is steady enough to log.
        var logger = Self.started()
        #expect(logger.observe(estimate: Self.est(samples: 6), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
        let actions = logger.observe(estimate: Self.est(error: 0.004), seeing: nil, isCollimated: true, canLog: true, now: Self.t0)
        #expect(actions.count == 2, "expected .began and .collimated, got \(actions)")
    }

    @Test func discardedEntryIsNotLoggedAgain() {
        var logger = Self.started()
        guard case .began(let began) = logger.observe(estimate: Self.est(), seeing: nil, isCollimated: false,
                                                      canLog: true, now: Self.t0).first else {
            Issue.record("expected .began"); return
        }
        logger.discard(entryID: began.id)
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
    }

    @Test func nothingAfterEndSession() {
        var logger = Self.started()
        logger.endSession()
        #expect(logger.observe(estimate: Self.est(), seeing: nil, isCollimated: true, canLog: true, now: Self.t0).isEmpty)
    }
}
