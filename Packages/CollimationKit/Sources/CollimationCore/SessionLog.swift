// Packages/CollimationKit/Sources/CollimationCore/SessionLog.swift
//
// Purpose:
//   Decides what of a collimation session goes into the history: the first steady reading, and the
//   one when collimated.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// One measurement kept in the history.
public struct LoggedReading: Codable, Sendable, Equatable {
    public var mode: AnalysisMode
    /// As shown on screen: 0.095 is 9.5%.
    public var error: Double
    public var seeing: SeeingRating?

    /// A logged reading.
    /// - Parameters:
    ///   - mode: The analysis mode.
    ///   - error: The error, in the units of the mode.
    ///   - seeing: The seeing at the time, or nil when unknown.
    public init(mode: AnalysisMode, error: Double, seeing: SeeingRating?) {
        self.mode = mode
        self.error = error
        self.seeing = seeing
    }
}

/// One collimation session on a telescope: how far off it was on arrival, and where it ended.
public struct SessionLogEntry: Codable, Sendable, Equatable, Identifiable {
    public var id: UUID
    public var profileID: UUID
    /// When the "before" reading was taken.
    public var started: Date
    public var before: LoggedReading
    /// The reading when the scope became collimated; nil if it never did.
    public var after: LoggedReading?
    public var collimatedAt: Date?
    public var hasBeforePicture: Bool
    public var hasAfterPicture: Bool

    /// An entry in the history.
    /// - Parameters:
    ///   - id: The entry's identifier.
    ///   - profileID: The telescope profile it belongs to.
    ///   - started: When the first reading was taken.
    ///   - before: The reading before collimating.
    ///   - after: The reading when collimated, or nil when it didn't get that far.
    ///   - collimatedAt: When it was collimated, or nil.
    ///   - hasBeforePicture: Whether there is a picture from before.
    ///   - hasAfterPicture: Whether there is a picture from after.
    public init(id: UUID = UUID(), profileID: UUID, started: Date, before: LoggedReading,
                after: LoggedReading? = nil, collimatedAt: Date? = nil,
                hasBeforePicture: Bool = false, hasAfterPicture: Bool = false) {
        self.id = id
        self.profileID = profileID
        self.started = started
        self.before = before
        self.after = after
        self.collimatedAt = collimatedAt
        self.hasBeforePicture = hasBeforePicture
        self.hasAfterPicture = hasAfterPicture
    }
}

/// Decides when readings become history: the first steady reading of a session is "before",
/// the first reading while the scope is collimated (from then on) is "after".
public struct SessionLogger: Sendable {
    public enum Action: Equatable {
        case began(SessionLogEntry)
        case collimated(SessionLogEntry)
    }

    /// The same bar screw calibration uses for a measurement.
    static let steadySamples = 10
    /// The confidence a reading needs before it is logged. Valid range: 0 to 1.
    static let steadyConfidence = 0.35

    private var profileID: UUID?
    private var entry: SessionLogEntry?
    private var finished = false

    /// A logger without a session.
    public init() {}

    /// The scope camera started, or another telescope profile was chosen. Starting again for the
    /// profile already in use keeps the session (the camera reactivates after Control Center or a
    /// permission prompt without having stopped).
    /// - Parameter profileID: The profile in use.
    public mutating func startSession(profileID: UUID) {
        guard profileID != self.profileID else { return }
        self.profileID = profileID
        entry = nil
        finished = false
    }

    /// The user deleted the entry in progress: record nothing more this session.
    /// - Parameter entryID: The deleted entry; any other is ignored.
    public mutating func discard(entryID: UUID) {
        guard entry?.id == entryID else { return }
        finished = true
    }

    /// The scope camera stopped: the next start is a new session.
    public mutating func endSession() {
        profileID = nil
        entry = nil
        finished = false
    }

    /// Looks at the newest readings and decides whether to log them.
    /// - Parameters:
    ///   - estimate: The smoothed error, or nil when there is none.
    ///   - seeing: The seeing now, or nil when unknown.
    ///   - isCollimated: Whether the telescope counts as collimated.
    ///   - canLog: False while nothing should be logged, such as during a calibration.
    ///   - now: The time.
    /// - Returns: What to save; usually empty.
    public mutating func observe(estimate: RollingEstimator.Estimate?, seeing: SeeingRating?,
                                 isCollimated: Bool, canLog: Bool, now: Date) -> [Action] {
        guard let profileID, canLog, let estimate else { return [] }
        var actions: [Action] = []
        let reading = LoggedReading(mode: estimate.mode, error: estimate.error, seeing: seeing)
        if entry == nil, !finished, estimate.sampleCount >= Self.steadySamples, estimate.confidence >= Self.steadyConfidence {
            let began = SessionLogEntry(profileID: profileID, started: now, before: reading)
            entry = began
            actions.append(.began(began))
        }
        if isCollimated, !finished, var done = entry {
            done.after = reading
            done.collimatedAt = now
            entry = done
            finished = true
            actions.append(.collimated(done))
        }
        return actions
    }
}
