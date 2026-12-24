// Packages/CollimationKit/Sources/CelestronAUX/SimulatedMount.swift
//
// Purpose:
//   A mount that exists only in software: it moves the simulated star as a real mount would, and can
//   lose its connection or stop answering for tests.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// A mount that moves the simulated star, for the Simulator, demos and tests.
///
/// Motion is integrated at every command from `clock`, so the star moves exactly
/// speed × time between a move and its stop however late the periodic ticks run.
public actor SimulatedMount: MountController {
    public nonisolated let log: AsyncStream<MountLogEntry>
    private let logContinuation: AsyncStream<MountLogEntry>.Continuation
    public nonisolated let connectionLost: AsyncStream<String>
    private let lostContinuation: AsyncStream<String>.Continuation

    /// Moves the star by an image offset at zoom 1 (e.g. `SyntheticFrameSource.moveStar`).
    private let moveStar: @Sendable (Point2) async -> Void
    /// Star motion (pixels/second at zoom 1) per axis at rate 1. Deliberately rotated and
    /// non-orthogonal, like a phone at an arbitrary angle behind a star diagonal.
    private let axisVectors: [MountAxis: Point2]
    private let pixelsPerArcsec: Double
    /// Slack in the gears of each axis, arcseconds, and where in it they stand: 0 when they push the
    /// negative way, up to the full slack the positive way. The star moves only at either end.
    private let backlash: [MountAxis: Double]
    private var play: [MountAxis: Double] = [:]
    private let clock: any MountClock
    /// Seconds between updates while moving, so the star glides on screen; nil moves it only
    /// at commands and `sync()` (tests).
    private let tickInterval: Double?

    /// Axis angles and speeds, arcseconds; a goto turns its axis at the fastest rate.
    private var angles: [MountAxis: Double] = [:]
    private var rates: [MountAxis: Double] = [:]
    private var gotoTargets: [MountAxis: Double] = [:]
    /// Arcseconds in a full turn.
    private static let fullTurn = 1_296_000.0
    /// Goto speed, arcseconds per second (the fastest hand-control rate).
    private var gotoSpeed = SlewRate.speed(9)
    private var lastUpdate = 0.0
    private var ticker: Task<Void, Never>?
    private var connected = false
    private var logID = 0
    /// Test hook: this many of the next connection attempts fail.
    private var failingConnects = 0
    /// Test hook: false makes every request fail as if the mount went silent.
    private var answering = true

    /// A simulated mount at rest.
    /// - Parameters:
    ///   - pixelsPerArcsec: How far the star moves in the image per arcsecond. Valid range: above 0.
    ///   - azimuthAngle: The direction in the image in which azimuth moves the star, in radians.
    ///   - altitudeAngle: The same for altitude.
    ///   - backlash: How far each axis turns after a reversal before the star follows, in arcseconds; an
    ///     axis that is missing has none. Valid range: 0 or more.
    ///   - clock: The time it moves on.
    ///   - tickInterval: Seconds between updates of the star, or nil to update it only when a command
    ///     arrives (virtual time). Valid range: above 0.
    ///   - moveStar: Called with how far the star moved, in pixels.
    public init(
        pixelsPerArcsec: Double = 0.25,
        azimuthAngle: Double = 200 * .pi / 180,
        altitudeAngle: Double = 115 * .pi / 180,
        backlash: [MountAxis: Double] = [:],
        clock: any MountClock = SystemMountClock(),
        tickInterval: Double? = 0.02,
        moveStar: @escaping @Sendable (Point2) async -> Void
    ) {
        self.moveStar = moveStar
        self.pixelsPerArcsec = pixelsPerArcsec
        self.backlash = backlash
        self.clock = clock
        self.tickInterval = tickInterval
        axisVectors = [
            .azimuth: Point2(cos(azimuthAngle), sin(azimuthAngle)),
            .altitude: Point2(cos(altitudeAngle), sin(altitudeAngle)),
        ]
        (log, logContinuation) = AsyncStream.makeStream(of: MountLogEntry.self, bufferingPolicy: .bufferingNewest(500))
        (connectionLost, lostContinuation) = AsyncStream.makeStream(of: String.self, bufferingPolicy: .bufferingNewest(4))
    }

    /// Connects, unless a test asked for a failure.
    /// - Returns: A description of the simulated mount.
    /// - Throws: `MountError.connectionFailed` when it was told to fail or not to answer.
    public func connect() async throws -> String {
        guard answering else { throw MountError.connectionFailed("timed out") }
        if failingConnects > 0 {
            failingConnects -= 1
            note("Simulated mount: connection refused")
            throw MountError.connectionFailed("simulated failure")
        }
        connected = true
        lastUpdate = clock.now
        note("Simulated mount connected")
        if let tickInterval, ticker == nil {
            ticker = Task { [weak self] in
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(tickInterval))
                    await self?.sync()
                }
            }
        }
        return "Simulated"
    }

    /// Stops all movement and disconnects.
    public func disconnect() async {
        await sync()
        connected = false
        rates.removeAll()
        gotoTargets.removeAll()
        ticker?.cancel()
        ticker = nil
        note("Simulated mount disconnected")
    }

    /// Starts moving an axis, or stops it with rate 0.
    /// - Parameters:
    ///   - axis: The axis to move.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9.
    /// - Throws: `MountError.notConnected` without a connection.
    public func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        guard connected else { throw MountError.notConnected }
        await sync()
        gotoTargets[axis] = nil
        rates[axis] = rate == 0 ? nil : SlewRate.speed(rate) * Double(direction.rawValue)
        note("\(axis.shortName) \(rate == 0 ? "stop" : "\(direction == .positive ? "+" : "−") rate \(rate)")")
    }

    /// Stops an axis.
    /// - Parameter axis: The axis to stop.
    /// - Throws: `MountError.notConnected` without a connection.
    public func stop(_ axis: MountAxis) async throws {
        try await move(axis, .positive, rate: 0)
    }

    /// Stops both axes.
    public func stopAll() async {
        await sync()
        rates.removeAll()
        gotoTargets.removeAll()
        note("Stop all")
    }

    /// Notes in the log that tracking is off; the simulated mount doesn't track.
    /// - Throws: `MountError.notConnected` without a connection.
    public func stopTracking() async throws {
        guard connected else { throw MountError.notConnected }
        note("Tracking off")
    }

    /// The axis positions now.
    /// - Returns: Fractions of a turn for both axes, 0 up to but not including 1.
    /// - Throws: `MountError.notConnected` without a connection.
    public func positions() async throws -> [MountAxis: Double] {
        guard connected else { throw MountError.notConnected }
        await sync()
        var out: [MountAxis: Double] = [:]
        for axis in MountAxis.allCases {
            let f = (angles[axis] ?? 0) / Self.fullTurn
            out[axis] = f - f.rounded(.down)
        }
        return out
    }

    /// Starts turning an axis to a position.
    /// - Parameters:
    ///   - axis: The axis to turn.
    ///   - position: The target as a fraction of a turn.
    /// - Throws: `MountError.notConnected` without a connection.
    public func goto(_ axis: MountAxis, position: Double) async throws {
        guard connected else { throw MountError.notConnected }
        await sync()
        rates[axis] = nil
        gotoTargets[axis] = position * Self.fullTurn
        note("\(axis.shortName) goto \(String(format: "%.4f", position))")
    }

    /// Whether an axis has reached the target of its goto.
    /// - Parameter axis: The axis to ask about.
    /// - Returns: True when it is not slewing.
    /// - Throws: `MountError.notConnected` without a connection.
    public func isSlewDone(_ axis: MountAxis) async throws -> Bool {
        guard connected else { throw MountError.notConnected }
        await sync()
        return gotoTargets[axis] == nil
    }

    /// Checks that the mount answers.
    /// - Throws: `MountError.notConnected` without a connection, `MountError.timeout` when it was told not
    ///   to answer.
    public func ping() async throws {
        guard connected else { throw MountError.notConnected }
        guard answering else { throw MountError.timeout("ping") }
    }

    /// Applies the motion since the last update to the star.
    public func sync() async {
        let now = clock.now
        let dt = now - lastUpdate
        lastUpdate = now
        guard dt > 0 else { return }
        var image = Point2.zero
        for axis in MountAxis.allCases {
            var turn = (rates[axis] ?? 0) * dt
            if let target = gotoTargets[axis] {
                // The short way round to the target, at full speed.
                var remaining = (target - (angles[axis] ?? 0)).truncatingRemainder(dividingBy: Self.fullTurn)
                if remaining > Self.fullTurn / 2 { remaining -= Self.fullTurn }
                if remaining < -Self.fullTurn / 2 { remaining += Self.fullTurn }
                let step = gotoSpeed * dt
                if abs(remaining) <= step {
                    turn = remaining
                    gotoTargets[axis] = nil
                } else {
                    turn = remaining > 0 ? step : -step
                }
            }
            angles[axis, default: 0] += turn
            // The gears cross their slack first; only the rest of the turn moves the star.
            let before = play[axis] ?? 0
            let after = (before + turn).clamped(to: 0...(backlash[axis] ?? 0))
            play[axis] = after
            image = image + axisVectors[axis]! * (pixelsPerArcsec * (turn - (after - before)))
        }
        guard image != .zero else { return }
        await moveStar(image)
    }

    // MARK: Test hooks

    /// Drops the connection as if the WiFi went away (the motors stop).
    public func simulateConnectionLoss() async {
        await sync()
        connected = false
        rates.removeAll()
        gotoTargets.removeAll()
        note("Simulated mount: connection lost")
        lostContinuation.yield("Simulated connection loss")
    }

    /// False: requests time out but the connection is not reported closed (silent WiFi drop).
    /// - Parameter on: Whether the mount answers.
    public func setAnswering(_ on: Bool) {
        answering = on
    }

    /// Slows gotos down (arcseconds per second), so a test can stop one partway.
    /// - Parameter arcsecPerSecond: The speed. Valid range: above 0.
    public func setGotoSpeed(_ arcsecPerSecond: Double) {
        gotoSpeed = arcsecPerSecond
    }

    /// Makes the next `count` connection attempts fail.
    /// - Parameter count: How many attempts. Valid range: 0 or more.
    public func failNextConnects(_ count: Int) {
        failingConnects = count
    }

    /// Adds a line to the log.
    /// - Parameter text: The line.
    private func note(_ text: String) {
        logID += 1
        logContinuation.yield(MountLogEntry(id: logID, kind: .info, text: text))
    }
}
