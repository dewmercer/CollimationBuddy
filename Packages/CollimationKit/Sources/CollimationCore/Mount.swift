// Packages/CollimationKit/Sources/CollimationCore/Mount.swift
//
// Purpose:
//   What mount control is built on: axes, directions, slew rates, the mount calibration and the
//   planning of recentering moves.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

// MARK: - Basic types

public enum MountAxis: String, Codable, Sendable, CaseIterable {
    case azimuth
    case altitude

    public var shortName: String { self == .azimuth ? "AZ" : "ALT" }
}

public enum MoveDirection: Int, Codable, Sendable {
    case positive = 1
    case negative = -1

    public var opposite: MoveDirection { self == .positive ? .negative : .positive }
}

/// A jog request from the UI, in screen terms.
public enum JogDirection: String, Codable, Sendable, CaseIterable {
    case up, down, left, right

    /// Unit vector in image coordinates (y down).
    public var vector: Point2 {
        switch self {
        case .up: Point2(0, -1)
        case .down: Point2(0, 1)
        case .left: Point2(-1, 0)
        case .right: Point2(1, 0)
        }
    }

    /// Fallback before the mount is calibrated: left/right = azimuth, up/down = altitude.
    public var rawAxisMove: (MountAxis, MoveDirection) {
        switch self {
        case .up: (.altitude, .positive)
        case .down: (.altitude, .negative)
        case .left: (.azimuth, .negative)
        case .right: (.azimuth, .positive)
        }
    }
}

/// Celestron hand-control slew rates 1…9, as approximate speeds (arcsec/s).
public enum SlewRate {
    /// The rates the user can choose.
    public static let range = 1...9
    /// The speed of each rate, from 0 (stopped) to 9 (fastest).
    static let arcsecPerSecond: [Double] = [0, 30, 60, 120, 240, 480, 1080, 1800, 7200, 14400]

    /// The speed of a hand-control rate.
    /// - Parameter rate: The rate. Valid range: 0 to 9; other values are clamped.
    /// - Returns: The speed in arcseconds per second.
    public static func speed(_ rate: Int) -> Double { arcsecPerSecond[rate.clamped(to: 0...9)] }
}

// MARK: - Mount calibration

/// How the star moves on screen when each mount axis is driven in the positive direction at
/// `rate`, learned by pulsing each axis and watching the star (like autoguider calibration).
public struct MountCalibration: Codable, Sendable, Equatable {
    /// Image pixels per second for each axis at `rate`.
    public var responses: [MountAxis: Point2]
    public var rate: Int
    /// Camera zoom and lens at calibration time; pixel scale changes with zoom.
    public var zoom: Double
    public var lens: CameraLens
    public var date: Date
    /// How far each axis turns after a reversal before the star follows, in arcseconds at the speeds of
    /// `SlewRate`; 0 when too little to matter. An axis that is missing, or nil: not measured.
    public var backlash: [MountAxis: Double]?

    /// How each axis moves the star in the image.
    /// - Parameters:
    ///   - responses: The star's speed for a positive move of each axis, in pixels per second at `rate`.
    ///   - rate: The hand-control rate it was measured at. Valid range: 1 to 9.
    ///   - zoom: The camera's zoom while measuring. Valid range: above 0.
    ///   - lens: The lens used.
    ///   - date: When it was measured.
    ///   - backlash: The slack of each axis in arcseconds, or nil when not measured. Valid range: 0 or more.
    public init(responses: [MountAxis: Point2], rate: Int, zoom: Double, lens: CameraLens, date: Date = Date(),
                backlash: [MountAxis: Double]? = nil) {
        self.responses = responses
        self.rate = rate
        self.zoom = zoom
        self.lens = lens
        self.date = date
        self.backlash = backlash
    }

    /// Responses scaled to the current zoom, or nil if the lens changed (unknown scale).
    /// - Parameters:
    ///   - currentZoom: The zoom now.
    ///   - currentLens: The lens now.
    /// - Returns: The speeds in pixels per second at the calibration's rate, or nil.
    public func responses(zoom currentZoom: Double, lens currentLens: CameraLens) -> [MountAxis: Point2]? {
        guard currentLens == lens, zoom > 0 else { return nil }
        let k = currentZoom / zoom
        return responses.mapValues { $0 * k }
    }

    /// The axis move that best pushes the star in a screen direction.
    /// - Parameter direction: Where the star should go, in image coordinates.
    /// - Returns: The axis and which way to move it.
    public func axisMove(toward direction: Point2) -> (MountAxis, MoveDirection) {
        var best: (MountAxis, MoveDirection, Double) = (.azimuth, .positive, -.infinity)
        for (axis, r) in responses {
            let len = max(r.length, 1e-9)
            let dot = (r.x * direction.x + r.y * direction.y) / len
            if abs(dot) > abs(best.2) || best.2 == -.infinity {
                best = (axis, dot >= 0 ? .positive : .negative, dot)
            }
        }
        return (best.0, best.1)
    }

    /// Two axes moving the star along (nearly) the same line cannot center it.
    public var isUsable: Bool {
        guard let a = responses[.azimuth], let b = responses[.altitude] else { return false }
        let la = a.length, lb = b.length
        guard la > 0, lb > 0 else { return false }
        return abs(a.cross(b)) / (la * lb) > 0.3 // > ~17° apart
    }
}

/// Where an axis's gears stand within their slack (backlash), worked out from the moves that were sent.
///
/// After a reversal the motor first turns through the slack, and only then does the star follow. The
/// place is kept as a range, because it is unknown until a move has been long enough to cross the slack.
public struct GearPlay: Sendable, Equatable {
    /// How fast a tracking mount may turn an axis by itself, in arcseconds per second (the sky's speed).
    static let trackingSpeed = 15.041

    /// The slack in arcseconds, 0 or more.
    public let width: Double
    /// The place is between these: 0 when the gears push the negative way, `width` the positive way.
    private var low = 0.0
    private var high: Double
    /// The speed the motor is driven at, in arcseconds per second (negative the negative way).
    private var speed = 0.0
    /// The time up to which `low` and `high` are worked out.
    private var time: Double

    /// Gears that may stand anywhere in their slack.
    /// - Parameters:
    ///   - width: The slack in arcseconds. Anything but a finite number above 0 (a damaged file) counts as none.
    ///   - time: The time now, in seconds.
    public init(width: Double, time: Double) {
        self.width = width.isFinite && width > 0 ? width : 0
        high = self.width
        self.time = time
    }

    /// Whether the place is too uncertain to rely on the slack that `slack(toward:)` gives.
    public var isUncertain: Bool { high - low > width / 2 }

    /// Brings the place up to date and notes the motor's new speed.
    /// - Parameters:
    ///   - newSpeed: Arcseconds per second from now on, negative the negative way; 0 is stopped.
    ///   - now: The time, in seconds.
    ///   - tracking: Whether the mount may be tracking, which slowly turns the axis either way.
    public mutating func drive(at newSpeed: Double, now: Double, tracking: Bool) {
        let elapsed = max(now - time, 0)
        let drift = tracking ? Self.trackingSpeed * elapsed : 0
        low = (low + speed * elapsed - drift).clamped(to: 0...width)
        high = (high + speed * elapsed + drift).clamped(to: 0...width)
        speed = newSpeed
        time = now
    }

    /// The gears are known to push one way, because the star followed a move that way.
    /// - Parameter direction: The way of that move.
    public mutating func engage(_ direction: MoveDirection) {
        low = direction == .positive ? width : 0
        high = low
    }

    /// How far the axis certainly has to turn before the star follows.
    /// - Parameter direction: The way it is about to turn.
    /// - Returns: Arcseconds, 0 to `width`.
    public func slack(toward direction: MoveDirection) -> Double {
        direction == .positive ? width - high : low
    }
}

/// One timed axis move.
public struct MountPulse: Sendable, Equatable {
    public var axis: MountAxis
    public var direction: MoveDirection
    public var rate: Int
    public var duration: Double

    /// A move of one axis for a set time.
    /// - Parameters:
    ///   - axis: The axis to move.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 1 to 9.
    ///   - duration: Seconds. Valid range: above 0.
    public init(axis: MountAxis, direction: MoveDirection, rate: Int, duration: Double) {
        self.axis = axis
        self.direction = direction
        self.rate = rate
        self.duration = duration
    }
}

public enum RecenterPlanner {
    /// Pulses that move the star by `-offset` (back to the frame center).
    ///
    /// - Parameters:
    ///   - responses: pixels/second per axis at `referenceRate`.
    ///   - maxRate: fastest rate to use (fine pointing near the center wants slow rates).
    ///   - minPulse: preferred shortest pulse; shorter moves drop to a slower rate.
    ///   - maxPulse: longest pulse; bigger moves take several iterations.
    ///   - offset: The star's offset from the middle, in pixels.
    ///   - referenceRate: The rate `responses` was measured at. Valid range: 1 to 9.
    /// - Returns: The pulses, at most one per axis; empty when the calibration can't reach the target.
    public static func plan(
        offset: Point2, responses: [MountAxis: Point2], referenceRate: Int,
        maxRate: Int = 6, minPulse: Double = 0.4, maxPulse: Double = 2.0
    ) -> [MountPulse] {
        guard let ra = responses[.azimuth], let rb = responses[.altitude] else { return [] }
        let det = ra.cross(rb)
        guard abs(det) > 1e-9 else { return [] }
        // Solve ra·ta + rb·tb = -offset for seconds at the reference rate.
        let target = offset * -1
        let times: [(MountAxis, Double)] = [(.azimuth, target.cross(rb) / det), (.altitude, ra.cross(target) / det)]
        let refSpeed = SlewRate.speed(referenceRate)
        return times.compactMap { axis, t in
            guard abs(t) * refSpeed / SlewRate.speed(1) >= 0.05 else { return nil } // < 50 ms at rate 1
            var chosen = 1
            for rate in stride(from: maxRate, through: 1, by: -1)
            where abs(t) * refSpeed / SlewRate.speed(rate) >= minPulse {
                chosen = rate
                break
            }
            let duration = min(abs(t) * refSpeed / SlewRate.speed(chosen), maxPulse)
            return MountPulse(axis: axis, direction: t >= 0 ? .positive : .negative, rate: chosen, duration: duration)
        }
    }
}

// MARK: - State shown in the UI

public enum MountConnection: Codable, Sendable, Equatable {
    case disconnected
    case connecting
    /// Description such as firmware versions.
    case connected(String)
    /// The connection dropped by itself; trying again (with the reason and progress).
    case reconnecting(String)
    case failed(String)

    public var isConnected: Bool {
        if case .connected = self { return true }
        return false
    }
}

public enum MountActivity: Codable, Sendable, Equatable {
    case idle
    case jogging
    case calibrating(String)
    case recentering(iteration: Int)
    /// Looking for a star that has left the field: `step` of `of` places tried.
    case searching(step: Int, of: Int)
    /// Going to a star by name.
    case slewing(String)
}

public struct MountState: Codable, Sendable, Equatable {
    public var connection: MountConnection = .disconnected
    /// Simulated mount (drives the simulated star) instead of SkyPortal.
    public var isSimulated = false
    public var activity: MountActivity = .idle
    public var isCalibrated = false
    public var keepCentered = false
    /// Hand-control rate used for jogging, 1…9.
    public var jogRate = 3
    /// A notice such as the last error or a tracking hint.
    public var message: String?

    /// The state before a mount is connected.
    public init() {}
}

/// One line of the SkyPortal protocol log (diagnostics).
public struct MountLogEntry: Codable, Sendable, Equatable, Identifiable {
    public enum Kind: String, Codable, Sendable {
        case sent, received, echo, info, error
    }

    public var id: Int
    public var time: Date
    public var kind: Kind
    public var text: String

    /// A line in the mount's log.
    /// - Parameters:
    ///   - id: The line's number.
    ///   - time: When it was written.
    ///   - kind: The kind of line.
    ///   - text: The line.
    public init(id: Int, time: Date = Date(), kind: Kind, text: String) {
        self.id = id
        self.time = time
        self.kind = kind
        self.text = text
    }
}
