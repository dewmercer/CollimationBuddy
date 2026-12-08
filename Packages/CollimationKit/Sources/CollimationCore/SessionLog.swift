import Foundation

/// One measurement kept in the history.
public struct LoggedReading: Codable, Sendable, Equatable {
    public var mode: AnalysisMode
    /// As shown on screen: 0.095 is 9.5%.
    public var error: Double
    public var seeing: SeeingRating?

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
    static let steadyConfidence = 0.35

    private var profileID: UUID?
    private var entry: SessionLogEntry?
    private var finished = false

    public init() {}

    /// The scope camera started, or another telescope profile was chosen. Starting again for the
    /// profile already in use keeps the session (the camera reactivates after Control Center or a
    /// permission prompt without having stopped).
    public mutating func startSession(profileID: UUID) {
        guard profileID != self.profileID else { return }
        self.profileID = profileID
        entry = nil
        finished = false
    }

    /// The user deleted the entry in progress: record nothing more this session.
    public mutating func discard(entryID: UUID) {
        guard entry?.id == entryID else { return }
        finished = true
    }

    public mutating func endSession() {
        profileID = nil
        entry = nil
        finished = false
    }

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
