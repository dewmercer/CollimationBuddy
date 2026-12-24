// Packages/CollimationKit/Sources/CelestronAUX/MountCoordinator.swift
//
// Purpose:
//   Everything the app does with a mount: connecting and reconnecting, jogging with a dead-man
//   timeout, learning which way each axis moves the star, recentering, searching for a lost star and
//   slewing to one.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// Where the star is: its offset from the frame center in analysis-image pixels.
public struct StarFix: Sendable, Equatable {
    public var offset: Point2
    public var frameWidth: Int
    public var frameHeight: Int

    /// Where the star is in a frame.
    /// - Parameters:
    ///   - offset: The star's offset from the middle of the frame, in pixels.
    ///   - frameWidth: The frame's width in pixels. Valid range: above 0.
    ///   - frameHeight: The frame's height in pixels. Valid range: above 0.
    public init(offset: Point2, frameWidth: Int, frameHeight: Int) {
        self.offset = offset
        self.frameWidth = frameWidth
        self.frameHeight = frameHeight
    }

    var minDimension: Double { Double(min(frameWidth, frameHeight)) }

    /// How far toward the frame's edge the star is: 0 at the center, 1 on the nearest edge it heads for.
    var edgeFraction: Double {
        max(abs(offset.x) / (Double(frameWidth) / 2), abs(offset.y) / (Double(frameHeight) / 2))
    }
}

/// Jogging, mount calibration, recentering and keep-centered on top of a `MountController`.
///
/// Safety: every timed move ends with an explicit stop (also when cancelled), jogs stop by
/// themselves unless refreshed (dead-man), and `stop()`/`disconnect()` stop both axes.
///
/// If the connection drops by itself (WiFi lost, SkyPortal restarted, or it stops answering the
/// heartbeat), the coordinator reconnects with backoff and restores tracking-off and keep-centered.
@MainActor
public final class MountCoordinator {
    public struct Tuning: Sendable {
        /// Wait after a move before measuring (mount settling, frames in the pipeline).
        public var settle: Double = 0.5
        /// A jog stops unless refreshed within this time.
        public var jogTimeout: Double = 0.75
        /// Rate used to calibrate (and the fastest rate used to recenter).
        public var calibrationRate = 3
        /// Star movement to aim for when calibrating each axis, as a fraction of the frame.
        public var calibrationMove = 0.12
        /// Star movement that shows the gears have crossed their slack, as a fraction of the frame.
        public var backlashMove = 0.02
        /// A slack that moves the star less than this fraction of the frame counts as none.
        public var smallestBacklash = 0.01
        /// How many moves back are tried before giving up on measuring the slack.
        public var backlashTries = 5
        /// Centered when within this fraction of the frame's shorter side.
        public var centeredTolerance = 0.04
        /// Keep-centered recenters after the star stays beyond this fraction for `driftHold` s.
        public var driftThreshold = 0.12
        public var driftHold = 1.5
        public var maxIterations = 10
        /// Finding a lost star. Keep-centered (and recentering while collimating) start a search
        /// when the star was last seen beyond `searchEdge` toward an edge and has been gone for
        /// `searchAfter` s; a star that vanishes from the middle is more likely hidden (a cloud,
        /// a hand) than moved, so that is left alone.
        public var searchEdge = 0.5
        public var searchAfter = 3.0
        /// Spacing of the places tried, as a fraction of the frame's shorter side (overlapping views).
        public var searchStep = 0.6
        /// Square rings tried around the first guess: 2 rings = 24 places.
        public var searchRings = 2
        /// A slew to a star gives up (and stops) after this long.
        public var slewTimeout: Double = 180
        /// Seconds between heartbeat pings while idle (detects a silent WiFi drop); nil = none.
        public var heartbeat: Double? = 3
        /// Missed heartbeats in a row that count as a lost connection.
        public var missedHeartbeats = 2
        /// Waits between reconnection attempts (the last one repeats).
        public var reconnectDelays: [Double] = [1, 2, 4, 8, 10]
        /// Give up reconnecting after this long.
        public var reconnectFor: Double = 300

        /// The app's normal timings and limits.
        public init() {}
    }

    public private(set) var state = MountState() {
        didSet { if state != oldValue { onChange?() } }
    }
    public private(set) var calibration: MountCalibration?
    public private(set) var log: [MountLogEntry] = []
    /// Called when `state`, `calibration` or `log` changes.
    public var onChange: (() -> Void)?

    public var tuning = Tuning()
    /// Whether calibrating measures the backlash (the slack in the gears) and the app's own moves make up
    /// for it when an axis reverses. Changes nothing until the mount has been calibrated with this on.
    public var compensatesBacklash = false

    private var controller: (any MountController)?
    private let measureStar: @MainActor () async -> StarFix?
    private let optics: @MainActor () -> (zoom: Double, lens: CameraLens)
    private let clock: any MountClock
    private var logTask: Task<Void, Never>?
    private var lostTask: Task<Void, Never>?
    private var heartbeatTask: Task<Void, Never>?
    private var reconnectTask: Task<Void, Never>?
    /// Counts connection drops; a reconnect task acts only while its drop is the latest.
    private var reconnectGeneration = 0
    /// Day mode asked for tracking off: redone after a reconnect. Follows the current observing
    /// mode through `setTracking(enabled:)`, even while disconnected or reconnecting.
    private var wantsTrackingOff = false
    private var activity: Task<Void, Never>?
    private var activityID = 0
    /// The automation's movement in progress, or its last one: it ends once the movement's stop has
    /// been sent, also after a cancellation.
    private var automationMotion: Task<Void, Never>?
    /// Which mounts may still be moving (true for the simulated one), because the link dropped while
    /// they moved. The next connect or reconnect stops them.
    private var stopsOwed: Set<Bool> = []
    /// From `prepareForSleep()` until `wake()`: nothing may start moving the mount.
    private var isAsleep = false
    // Jogging
    private var jogMove: (axis: MountAxis, direction: MoveDirection)?
    private var jogDeadline = 0.0
    private var jogWatchdog: Task<Void, Never>?
    private var jogCommands: Task<Void, Never>?
    /// Raised by a stop, a drop and a disconnect: jog moves queued before it are not sent.
    private var jogEpoch = 0
    // Keep centered
    private var driftSince: Double?
    /// The last place the star was seen, for searching; cleared once a search has used it.
    private var lastFix: StarFix?
    private var lostSince: Double?
    /// Where the gears of each axis with a measured backlash stand.
    private var gears: [MountAxis: GearPlay] = [:]

    /// - Parameters:
    ///   - measureStar: the star position from fresh frames taken after this call (nil if not found).
    ///   - optics: current zoom and lens, to scale or invalidate the calibration.
    ///   - calibration: The mount calibration saved in the telescope profile, or nil.
    ///   - clock: The time to run on; tests pass a virtual one.
    public init(
        calibration: MountCalibration?,
        measureStar: @escaping @MainActor () async -> StarFix?,
        optics: @escaping @MainActor () -> (zoom: Double, lens: CameraLens),
        clock: any MountClock = SystemMountClock()
    ) {
        self.calibration = calibration
        self.measureStar = measureStar
        self.optics = optics
        self.clock = clock
        resetGears()
        refreshCalibrationState()
    }

    // MARK: Connection

    /// Shown while disconnected from a mount that was left moving.
    public static let leftMoving = "The mount may still be moving. Connect again to stop it, or use the hand control."

    private var isStopOwed: Bool { stopsOwed.contains(state.isSimulated) }

    /// Tells the user when a mount may still be moving because its stop could not be sent.
    private func warnIfLeftMoving() {
        if isStopOwed { state.message = Self.leftMoving }
    }

    /// Connects to a mount, closing any earlier connection. The result shows in `state.connection`.
    /// - Parameters:
    ///   - controller: The mount.
    ///   - simulated: Whether it is the simulated mount.
    ///   - stopTracking: Whether to turn tracking off once connected (day mode).
    public func connect(_ controller: any MountController, simulated: Bool, stopTracking: Bool) async {
        await disconnect()
        self.controller = controller
        state.isSimulated = simulated
        state.connection = .connecting
        state.message = nil
        wantsTrackingOff = stopTracking
        resetGears() // the hand control may have moved the mount
        // The streams live as long as this controller, across reconnections.
        let stream = controller.log
        logTask = Task { [weak self] in
            for await entry in stream { self?.append(entry) }
        }
        let lost = controller.connectionLost
        lostTask = Task { [weak self] in
            for await reason in lost { self?.connectionLost(controller, reason: reason) }
        }
        do {
            let description = try await controller.connect()
            guard self.controller === controller else { return }
            state.connection = .connected(description)
            if isStopOwed {
                await controller.stopAll() // left moving when the link was lost
                guard self.controller === controller, state.connection.isConnected else { return }
                stopsOwed.remove(state.isSimulated)
            }
            if stopTracking { await setTracking(enabled: false) }
            startHeartbeat(controller)
        } catch {
            guard self.controller === controller else { return }
            state.connection = .failed(error.localizedDescription)
            warnIfLeftMoving()
            self.controller = nil
            stopConnectionTasks()
            await controller.disconnect()
        }
    }

    /// Stops the motors and closes the connection.
    public func disconnect() async {
        jogEpoch += 1
        cancelActivity()
        endJog()
        state.keepCentered = false
        guard let controller else { return }
        self.controller = nil
        stopConnectionTasks()
        let linkWasUp = state.connection.isConnected // without a link the stop doesn't arrive
        await controller.stopAll()
        if linkWasUp { stopsOwed.remove(state.isSimulated) }
        await controller.disconnect()
        state.connection = .disconnected
        state.activity = .idle
        warnIfLeftMoving()
    }

    /// Ends the tasks that belong to a connection: log, drop detection, heartbeat and reconnecting.
    private func stopConnectionTasks() {
        logTask?.cancel()
        logTask = nil
        lostTask?.cancel()
        lostTask = nil
        heartbeatTask?.cancel()
        heartbeatTask = nil
        reconnectTask?.cancel()
        reconnectTask = nil
    }

    // MARK: Reconnection

    /// Pings the mount while idle; repeated failures count as a lost connection.
    /// - Parameter controller: The connected mount. Pinging ends when another one takes its place.
    private func startHeartbeat(_ controller: any MountController) {
        heartbeatTask?.cancel()
        guard let interval = tuning.heartbeat else { return }
        let missedLimit = tuning.missedHeartbeats
        heartbeatTask = Task { [weak self, clock] in
            var missed = 0
            while !Task.isCancelled {
                try? await clock.sleep(interval)
                guard let self, !Task.isCancelled, self.controller === controller,
                      self.state.connection.isConnected else { return }
                guard self.state.activity == .idle else { missed = 0; continue } // commands are flowing
                do {
                    try await controller.ping()
                    missed = 0
                } catch {
                    missed += 1
                    if missed >= missedLimit {
                        self.connectionLost(controller, reason: "SkyPortal stopped answering.")
                        return
                    }
                }
            }
        }
    }

    /// Handles a connection that dropped by itself: ends every movement and tries to connect again.
    /// - Parameters:
    ///   - controller: The mount that dropped; ignored when it is no longer the current one.
    ///   - reason: Why, for the user.
    private func connectionLost(_ controller: any MountController, reason: String) {
        guard self.controller === controller, state.connection.isConnected else { return }
        let keepCentered = state.keepCentered
        if state.activity != .idle { stopsOwed.insert(state.isSimulated) }
        jogEpoch += 1
        cancelActivity()
        jogWatchdog?.cancel()
        jogWatchdog = nil
        jogMove = nil
        resetGears()
        state.activity = .idle
        state.keepCentered = false
        heartbeatTask?.cancel()
        heartbeatTask = nil
        state.connection = .reconnecting(reason)
        append(MountLogEntry(id: 0, kind: .error, text: "Connection lost: \(reason) Reconnecting…"))
        reconnectGeneration += 1
        let generation = reconnectGeneration
        reconnectTask = Task { [weak self, clock] in
            let start = clock.now
            var attempt = 0
            while !Task.isCancelled {
                guard let self else { return }
                let tuning = self.tuning
                let delays = tuning.reconnectDelays
                let delay = delays.isEmpty ? 2 : delays[min(attempt, delays.count - 1)]
                attempt += 1
                do { try await clock.sleep(delay) } catch { return }
                guard self.controller === controller else { return }
                await controller.disconnect() // clean slate before trying again
                do {
                    let description = try await controller.connect()
                    guard self.controller === controller, !Task.isCancelled else { return }
                    self.state.connection = .connected(description)
                    self.append(MountLogEntry(id: 0, kind: .info, text: "Reconnected after \(attempt) attempt\(attempt == 1 ? "" : "s")"))
                    // The link can drop again during these awaits; a newer drop then owns the
                    // state and its own reconnect task, so this one stops.
                    await controller.stopAll() // nothing should be moving after a drop
                    guard self.isCurrent(generation, controller) else { return }
                    self.stopsOwed.remove(self.state.isSimulated)
                    if self.wantsTrackingOff { await self.setTracking(enabled: false) }
                    guard self.isCurrent(generation, controller) else { return }
                    self.state.keepCentered = keepCentered && self.state.isCalibrated
                    self.state.message = "Reconnected to the mount."
                    self.reconnectTask = nil
                    self.startHeartbeat(controller)
                    return
                } catch {
                    guard self.controller === controller else { return }
                    if clock.now - start >= tuning.reconnectFor {
                        self.state.connection = .failed("Lost the connection (\(reason)) and could not reconnect.")
                        self.warnIfLeftMoving()
                        self.controller = nil
                        self.stopConnectionTasks()
                        await controller.disconnect() // the last attempt may have left the connection open
                        return
                    }
                    self.state.connection = .reconnecting("\(reason) Attempt \(attempt + 1)…")
                }
            }
        }
    }

    /// Whether a reconnect task started for drop `generation` may still change the state.
    /// - Parameters:
    ///   - generation: The drop the task is handling.
    ///   - controller: The controller it reconnected.
    /// - Returns: True while that drop is the latest, the controller current and the link up.
    private func isCurrent(_ generation: Int, _ controller: any MountController) -> Bool {
        generation == reconnectGeneration && self.controller === controller
            && state.connection.isConnected && !Task.isCancelled
    }

    /// Follows the observing mode: day mode (fixed artificial star) turns the mount's tracking
    /// off; night mode stops asking for that. The wish is kept and redone after a reconnect.
    /// Tracking cannot be turned back on from here (night mode leaves it as the mount has it).
    /// - Parameter enabled: False for day mode, true for night mode.
    public func setTracking(enabled: Bool) async {
        wantsTrackingOff = !enabled
        guard let controller, !enabled, state.connection.isConnected else { return }
        do {
            try await controller.stopTracking()
            state.message = "Tracking off for the artificial star. If the scope still drifts, turn tracking off on the hand control."
        } catch {
            state.message = "Could not turn tracking off: \(error.localizedDescription)"
        }
    }

    /// Reads the axis positions into the log (protocol check).
    public func probe() async {
        guard let controller else { return }
        do {
            let p = try await controller.positions()
            let text = p.keys.sorted { $0.rawValue < $1.rawValue }
                .map { String(format: "%@ %.4f°", $0.shortName, (p[$0] ?? 0) * 360) }
                .joined(separator: ", ")
            append(MountLogEntry(id: nextLogID(), kind: .info, text: "Position: \(text.isEmpty ? "n/a" : text)"))
        } catch {
            append(MountLogEntry(id: nextLogID(), kind: .error, text: error.localizedDescription))
        }
    }

    // MARK: Stop

    /// Cancels any automation and stops both axes.
    public func stop() {
        jogEpoch += 1 // jog moves still queued behind a slow command are not sent
        cancelActivity()
        endJog()
        let controller = self.controller
        Task { await controller?.stopAll() }
    }

    // MARK: Sleep

    /// How the messages about going to sleep begin.
    private static let slept = "The Mac went to sleep, so "

    /// The Mac goes to sleep, after which nothing can stop a moving mount: stops whatever moves it and
    /// turns Keep Centered off. Nothing can start a movement until `wake()`. A mount that isn't moving is
    /// left alone, because the hand control may be slewing it. Let the Mac sleep once this returns: the
    /// mount has then confirmed the stop, or failed to answer.
    public func prepareForSleep() async {
        isAsleep = true
        let wasCentering = state.keepCentered
        setKeepCentered(false)
        let moves = activity != nil || state.activity != .idle
        guard let controller, moves else {
            if wasCentering { state.message = Self.slept + "Keep Centered was turned off." }
            await finishMovements() // the stop of an arrow just let go may still be on its way
            return
        }
        jogEpoch += 1
        cancelActivity()
        endJog()
        let stopped = await stopMotors(of: controller)
        await finishMovements()
        guard self.controller === controller else { return }
        state.message = stopped
            ? Self.slept + "the mount was stopped" + (wasCentering ? " and Keep Centered was turned off." : ".")
            : Self.leftMoving
    }

    /// The Mac is awake again: movements may start. A stop that the mount had not confirmed is sent again.
    public func wake() {
        guard isAsleep else { return }
        isAsleep = false
        guard isStopOwed, let controller, state.connection.isConnected else { return } // else connecting stops it
        Task {
            guard await stopMotors(of: controller), self.controller === controller else { return }
            state.message = "The mount was stopped."
        }
    }

    /// Stops both axes, and remembers that a stop is owed until both have confirmed it.
    /// - Parameter controller: The mount.
    /// - Returns: Whether both axes confirmed.
    private func stopMotors(of controller: any MountController) async -> Bool {
        let simulated = state.isSimulated
        stopsOwed.insert(simulated)
        // Both at once, so that no other request gets between them.
        async let azimuth = Self.confirmsStop(.azimuth, of: controller)
        async let altitude = Self.confirmsStop(.altitude, of: controller)
        let confirmed = await (azimuth, altitude)
        guard confirmed.0, confirmed.1 else { return false }
        stopsOwed.remove(simulated)
        return true
    }

    /// Stops an axis.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - controller: The mount.
    /// - Returns: Whether the axis confirmed.
    private nonisolated static func confirmsStop(_ axis: MountAxis, of controller: any MountController) async -> Bool {
        do {
            try await controller.stop(axis)
            return true
        } catch {
            return false
        }
    }

    /// Waits until a cancelled automation and the arrows have sent their own last stops.
    private func finishMovements() async {
        await automationMotion?.value
        await jogCommands?.value
    }

    /// Cancels the running automation, if any. A jog is left alone.
    private func cancelActivity() {
        activity?.cancel()
        activity = nil
        activityID += 1
        if case .jogging = state.activity {} else { state.activity = .idle }
    }

    // MARK: Jog

    /// Sets the speed of the arrows; a jog that is under way changes speed at once.
    /// - Parameter rate: Hand-control rate; clamped to `SlewRate.range`.
    public func setJogRate(_ rate: Int) {
        state.jogRate = rate.clamped(to: SlewRate.range)
        if let move = jogMove { send(move.axis, move.direction, rate: state.jogRate) }
    }

    /// Starts (or keeps alive) a jog; nil stops. Callers repeat the call every ~0.25 s while held.
    /// - Parameter direction: Where the star should go on the screen, or nil to stop.
    public func jog(_ direction: JogDirection?) {
        guard controller != nil, state.connection.isConnected else { return }
        guard let direction else {
            endJog()
            return
        }
        guard !isAsleep else { return }
        if activity != nil { cancelActivity() } // manual control overrides automation
        let move = axisMove(for: direction)
        jogDeadline = clock.now + tuning.jogTimeout
        if let current = jogMove, current == move { return }
        if let current = jogMove, current.axis != move.axis { send(current.axis, nil, rate: 0) }
        jogMove = move
        state.activity = .jogging
        send(move.axis, move.direction, rate: state.jogRate)
        if jogWatchdog == nil {
            jogWatchdog = Task { [weak self, clock] in
                while !Task.isCancelled {
                    try? await clock.sleep(0.1)
                    guard let self, !Task.isCancelled else { return }
                    if clock.now > self.jogDeadline {
                        self.endJog()
                        return
                    }
                }
            }
        }
    }

    /// Screen direction → axis move: learned mapping when calibrated, else AZ = left/right.
    /// - Parameter direction: Where the star should go on the screen.
    /// - Returns: The axis to move and which way.
    public func axisMove(for direction: JogDirection) -> (axis: MountAxis, direction: MoveDirection) {
        if let c = calibration, c.isUsable { return c.axisMove(toward: direction.vector) }
        return direction.rawAxisMove
    }

    /// Stops the jog that is under way, if any.
    private func endJog() {
        jogWatchdog?.cancel()
        jogWatchdog = nil
        guard let move = jogMove else { return }
        jogMove = nil
        send(move.axis, nil, rate: 0)
        if state.activity == .jogging { state.activity = .idle }
    }

    /// Sends move/stop commands in order without blocking the caller.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - direction: Which way to move, or nil to stop the axis.
    ///   - rate: Hand-control rate. Valid range: 0 to 9; ignored for a stop.
    private func send(_ axis: MountAxis, _ direction: MoveDirection?, rate: Int) {
        guard let controller else { return }
        let previous = jogCommands
        let epoch = jogEpoch
        jogCommands = Task { [weak self] in
            await previous?.value
            // An automation that the arrow interrupted sends its last stop first, or that stop would end this move.
            await self?.automationMotion?.value
            do {
                if let direction, rate > 0 {
                    guard self?.jogEpoch == epoch else { return }
                    try await controller.move(axis, direction, rate: rate)
                    self?.noteDrive(axis, direction, rate: rate)
                } else {
                    try await controller.stop(axis)
                    self?.noteDrive(axis, nil)
                }
            } catch {
                self?.resetGears()
                self?.state.message = error.localizedDescription
                if direction == nil { await controller.stopAll() } // a stop must not be lost
            }
        }
    }

    // MARK: Calibration and recentering

    /// Learns how far and which way each axis moves the star. Replaces any running automation.
    public func calibrate() {
        run { [weak self] in try await self?.runCalibration() }
    }

    /// Moves the star to the middle of the frame. Replaces any running automation.
    public func recenter() {
        run { [weak self] in try await self?.runRecenter() }
    }

    /// Turns keeping the star centered on or off. It needs a calibrated mount.
    /// - Parameter enabled: Whether to follow the star.
    public func setKeepCentered(_ enabled: Bool) {
        state.keepCentered = enabled
        driftSince = nil
        if enabled, !state.isCalibrated {
            state.message = "Calibrate the mount first, so it knows which way to move."
        }
    }

    /// The camera image was turned or mirrored: keep the calibration, transformed the same way.
    /// - Parameter t: How the image was turned or mirrored.
    public func transformCalibration(by t: VectorTransform) {
        guard t != .identity, let c = calibration else { return }
        calibration = c.transformed(by: t)
        refreshCalibrationState()
        onChange?()
    }

    /// Another telescope profile was chosen: stop what is running and use its calibration.
    /// - Parameter calibration: The calibration of the new profile, or nil when it has none.
    public func setCalibration(_ calibration: MountCalibration?) {
        stop()
        setKeepCentered(false)
        self.calibration = calibration
        resetGears()
        refreshCalibrationState()
        onChange?()
    }

    /// Forgets the mount calibration.
    public func clearCalibration() {
        calibration = nil
        resetGears()
        refreshCalibrationState()
        onChange?()
    }

    /// Call when the zoom or lens changes.
    public func refreshCalibrationState() {
        let o = optics()
        state.isCalibrated = calibration.map { $0.isUsable && $0.responses(zoom: o.zoom, lens: o.lens) != nil } ?? false
    }

    /// Calibration or recentering is running (set as soon as it is asked for).
    public var isAutomating: Bool { activity != nil }

    /// True when a recenter can start now.
    public var canRecenter: Bool {
        state.connection.isConnected && state.isCalibrated && state.activity == .idle && !isAsleep
    }

    /// Feed every analyzed frame; recenters when the star has drifted past the keep-centered
    /// threshold (when on) or `recenterBeyond` (a fraction of the frame, e.g. while collimating).
    /// When the star has left by an edge and stays gone, recentering searches for it.
    /// - Parameters:
    ///   - fix: Where the star is, or nil when it was not found in this frame.
    ///   - recenterBeyond: How far from the middle the star may get before it is recentered, as a fraction
    ///     of the frame's smaller side; nil for no such limit. Valid range: 0 to 0.5.
    public func observe(_ fix: StarFix?, recenterBeyond: Double? = nil) {
        if let fix {
            lastFix = fix
            lostSince = nil
        }
        let threshold = [state.keepCentered ? tuning.driftThreshold : nil, recenterBeyond].compactMap { $0 }.min()
        guard let threshold, canRecenter else {
            driftSince = nil
            lostSince = nil
            return
        }
        guard let fix else {
            driftSince = nil
            guard let last = lastFix, last.edgeFraction >= tuning.searchEdge else {
                lostSince = nil
                return
            }
            let now = clock.now
            if let since = lostSince {
                if now - since > tuning.searchAfter {
                    lostSince = nil
                    recenter() // searches, from where the star was last seen
                }
            } else {
                lostSince = now
            }
            return
        }
        if fix.offset.length > threshold * fix.minDimension {
            let now = clock.now
            if let since = driftSince {
                if now - since > tuning.driftHold {
                    driftSince = nil
                    recenter()
                }
            } else {
                driftSince = now
            }
        } else {
            driftSince = nil
        }
    }

    /// Runs an automation, after ending the jog and the automation before it. An error is shown as a
    /// message.
    /// - Parameter body: What to do.
    private func run(_ body: @escaping @MainActor () async throws -> Void) {
        guard controller != nil, state.connection.isConnected else {
            state.message = MountError.notConnected.localizedDescription
            return
        }
        guard !isAsleep else { return }
        endJog()
        let previous = activity
        let jogs = jogCommands
        previous?.cancel()
        activityID += 1
        let id = activityID
        state.message = nil
        activity = Task { [weak self] in
            // Let the cancelled activity send its last stop first: otherwise that stop can
            // reach the mount after this activity's first move and cut it short.
            await previous?.value
            // The same goes for an activity cancelled by a stop or an arrow, and for the arrow's own stop.
            await self?.automationMotion?.value
            await jogs?.value
            do {
                try Task.checkCancellation()
                try await body()
            } catch is CancellationError {
                // stopped by the user
            } catch {
                if let self, self.activityID == id { self.state.message = error.localizedDescription }
            }
            guard let self, self.activityID == id else { return }
            self.activity = nil
            self.state.activity = .idle
        }
    }

    /// Moves each axis a little, measures how the star moves and saves the result.
    /// - Throws: `AutomationError` when the star is lost or the movement can't be measured; a `MountError`
    ///   when the mount fails; `CancellationError` when stopped.
    private func runCalibration() async throws {
        var responses: [MountAxis: Point2] = [:]
        var backlash: [MountAxis: Double] = [:]
        let measuresBacklash = compensatesBacklash
        for axis in MountAxis.allCases {
            state.activity = .calibrating("Moving \(axis == .azimuth ? "azimuth" : "altitude")…")
            (responses[axis], backlash[axis]) = try await calibrateAxis(axis, measuresBacklash: measuresBacklash)
        }
        let o = optics()
        let result = MountCalibration(responses: responses, rate: tuning.calibrationRate, zoom: o.zoom, lens: o.lens,
                                      backlash: measuresBacklash ? backlash : nil)
        guard result.isUsable else {
            throw AutomationError("The two axes moved the star in nearly the same direction. Check the star stays in view and try again.")
        }
        calibration = result
        resetGears()
        for axis in gears.keys { gears[axis]?.engage(.negative) } // each axis ended with the star moving back
        refreshCalibrationState()
        onChange?()
        try await runRecenter()
        state.message = "Mount calibrated." + (measuresBacklash ? " " + Self.backlashText(backlash) : "")
    }

    /// The measured backlash, for the user.
    /// - Parameter backlash: Arcseconds for each axis that could be measured.
    /// - Returns: A sentence such as "Backlash: azimuth 5.0 arcmin, altitude none."
    static func backlashText(_ backlash: [MountAxis: Double]) -> String {
        let parts = MountAxis.allCases.map { axis in
            let amount = backlash[axis].map { $0 > 0 ? String(format: "%.1f arcmin", $0 / 60) : "none" }
            return "\(axis.rawValue) \(amount ?? "not measured")"
        }
        return "Backlash: \(parts.joined(separator: ", "))."
    }

    /// Pixels per second (at the calibration rate) that `axis` moves the star.
    /// - Parameters:
    ///   - axis: The axis to calibrate.
    ///   - measuresBacklash: Whether to measure the slack in its gears on the way back.
    /// - Returns: The star's speed in image pixels per second, and the slack in arcseconds (nil when not measured).
    /// - Throws: `AutomationError` when the star is lost or barely moves; a `MountError` when the mount
    ///   fails; `CancellationError` when stopped.
    private func calibrateAxis(_ axis: MountAxis, measuresBacklash: Bool) async throws -> (response: Point2, backlash: Double?) {
        let rate = tuning.calibrationRate
        guard var last = await measureStar() else { throw AutomationError.starLost }
        // First move: takes up backlash and gives a rough speed.
        var duration = 0.8
        var rough = Point2.zero
        for _ in 0..<3 {
            try await pulse(axis, .positive, rate: rate, seconds: duration)
            guard let fix = await measureStar() else { throw AutomationError.starLost }
            rough = fix.offset - last.offset
            last = fix
            if rough.length >= 0.02 * fix.minDimension { break }
            duration *= 3
        }
        guard rough.length >= 0.02 * last.minDimension else {
            throw AutomationError("The star did not move when the \(axis == .azimuth ? "azimuth" : "altitude") motor ran. Is the mount powered and the clutch locked?")
        }
        // Second move in the same direction (no backlash) measures the speed.
        let target = tuning.calibrationMove * last.minDimension
        let t2 = (duration * target / rough.length).clamped(to: 0.3...4)
        try await pulse(axis, .positive, rate: rate, seconds: t2)
        guard let fix = await measureStar() else { throw AutomationError.starLost }
        let response = (fix.offset - last.offset) * (1 / t2)
        // Return roughly to where we started.
        let back = (fix.offset - last.offset).length + rough.length
        let tBack = min(back / max(response.length, 1e-6), 8)
        guard measuresBacklash else {
            try await pulse(axis, .negative, rate: rate, seconds: tBack)
            return (response, nil)
        }
        return (response, try await measureBacklash(axis, response: response, from: fix, seconds: tBack))
    }

    /// Moves an axis back until the star clearly follows. The time the star lagged behind is the slack.
    /// - Parameters:
    ///   - axis: The axis, whose last move was positive and moved the star.
    ///   - response: The star's speed for a positive move at the calibration rate, in pixels per second.
    ///   - start: Where the star is now.
    ///   - seconds: How long each move takes. Valid range: above 0.
    /// - Returns: The slack in arcseconds, 0 when too small to matter, or nil when the star was lost or never followed.
    /// - Throws: A `MountError` when the mount fails; `CancellationError` when stopped.
    private func measureBacklash(_ axis: MountAxis, response: Point2, from start: StarFix, seconds: Double) async throws -> Double? {
        let speed = response.length
        var total = 0.0
        for _ in 0..<tuning.backlashTries {
            try await pulse(axis, .negative, rate: tuning.calibrationRate, seconds: seconds)
            total += seconds
            guard let fix = await measureStar() else { return nil }
            let moved = start.offset - fix.offset
            let back = (moved.x * response.x + moved.y * response.y) / speed
            guard back >= tuning.backlashMove * fix.minDimension else { continue }
            let late = total - back / speed
            return late * speed >= tuning.smallestBacklash * fix.minDimension ? late * SlewRate.speed(tuning.calibrationRate) : 0
        }
        return nil
    }

    /// Moves the star to the middle in a few corrections, searching for it first when it is not in view.
    /// - Throws: `AutomationError` when the mount is not calibrated, the lens changed or the star is not
    ///   found; a `MountError` when the mount fails; `CancellationError` when stopped.
    private func runRecenter() async throws {
        guard let cal = calibration else {
            throw AutomationError("Calibrate the mount first, so it knows which way to move.")
        }
        let o = optics()
        guard let responses = cal.responses(zoom: o.zoom, lens: o.lens) else {
            throw AutomationError("The lens changed since the mount was calibrated. Calibrate the mount again.")
        }
        var errors: [Double] = []
        var searched = false
        for iteration in 1...tuning.maxIterations {
            state.activity = .recentering(iteration: iteration)
            var found = await measureStar()
            if found == nil, !searched {
                searched = true
                found = try await search(responses: responses, rate: cal.rate)
                state.activity = .recentering(iteration: iteration)
            }
            guard let fix = found else { throw AutomationError.starLost }
            lastFix = fix
            let error = fix.offset.length
            if error <= tuning.centeredTolerance * fix.minDimension { return }
            // While the gears may still be crossing their slack, a star that stays put says nothing.
            let crossing = compensatesBacklash && gears.values.contains { $0.isUncertain }
            if !crossing { errors.append(error) }
            if errors.count >= 4, error > 0.8 * errors[errors.count - 3] {
                throw AutomationError("Recentering is not converging. Calibrate the mount again.")
            }
            let pulses = RecenterPlanner.plan(
                offset: fix.offset, responses: responses, referenceRate: cal.rate,
                maxRate: cal.rate, minPulse: 0.3, maxPulse: 4
            )
            if pulses.isEmpty { return }
            for p in pulses { try await correct(p, slackRate: cal.rate) }
        }
        throw AutomationError("Could not center the star in \(tuning.maxIterations) moves.")
    }

    // MARK: Slewing to a star

    /// The axis positions now (fractions of a turn), or nil when they cannot be read.
    /// - Returns: A position for both axes, or nil.
    public func axisPositions() async -> [MountAxis: Double]? {
        guard let controller, state.connection.isConnected else { return nil }
        do {
            let p = try await controller.positions()
            return MountAxis.allCases.allSatisfy { p[$0] != nil } ? p : nil
        } catch {
            state.message = error.localizedDescription
            return nil
        }
    }

    /// Turns both axes to the positions (fractions of a turn), then puts the star in the
    /// middle with the camera: recentering when it is in view, searching when it is not
    /// (both need the mount calibration).
    /// - Parameters:
    ///   - positions: The target of each axis.
    ///   - name: The star's name, for display.
    public func slew(to positions: [MountAxis: Double], name: String) {
        run { [weak self] in try await self?.runSlew(positions, name: name) }
    }

    /// Turns the axes one after the other, waits until both arrive and centers the star.
    /// - Parameters:
    ///   - positions: The target of each axis, as fractions of a turn.
    ///   - name: The star's name, for display.
    /// - Throws: `AutomationError` when the slew takes too long or the star is not found; a `MountError`
    ///   when the mount fails; `CancellationError` when stopped.
    private func runSlew(_ positions: [MountAxis: Double], name: String) async throws {
        guard let controller else { throw MountError.notConnected }
        state.activity = .slewing(name)
        try await inMotion {
            defer { resetGears() } // a goto ends with moves of its own
            do {
                for axis in MountAxis.allCases {
                    guard let p = positions[axis] else { continue }
                    try Task.checkCancellation() // a Stop during the first goto must not start the second axis
                    try await controller.goto(axis, position: p)
                }
                let start = clock.now
                while true {
                    try await clock.sleep(0.5)
                    var done = true
                    for axis in MountAxis.allCases where !(try await controller.isSlewDone(axis)) { done = false }
                    if done { break }
                    if clock.now - start > tuning.slewTimeout {
                        throw AutomationError("The mount did not reach \(name). Check nothing is in its way.")
                    }
                }
            } catch {
                await controller.stopAll() // a goto keeps going on its own unless stopped
                throw error
            }
        }
        append(MountLogEntry(id: 0, kind: .info, text: "Arrived at \(name)"))
        try await clock.sleep(tuning.settle)
        // The old sighting says nothing about the new star; search around where we arrived.
        if let f = lastFix { lastFix = StarFix(offset: .zero, frameWidth: f.frameWidth, frameHeight: f.frameHeight) }
        if state.isCalibrated, lastFix != nil {
            try await runRecenter()
        }
        state.message = "Arrived at \(name)."
    }

    // MARK: Search

    /// Points the view at a series of nearby places until the star shows up: first just past
    /// where it was last seen (it usually left by that edge), then square rings around that.
    /// Gives up after the last ring and returns to where it started.
    /// - Parameters:
    ///   - responses: How each axis moves the star, in pixels per second at `rate`.
    ///   - rate: The hand-control rate `responses` was measured at. Valid range: 1 to 9.
    /// - Returns: Where the star was found.
    /// - Throws: `AutomationError.starLost` when it is not found or was never seen; a `MountError` when the
    ///   mount fails; `CancellationError` when stopped.
    private func search(responses: [MountAxis: Point2], rate: Int) async throws -> StarFix {
        guard let last = lastFix else { throw AutomationError.starLost } // nothing to go on (or tried already)
        lastFix = nil // one search per sighting: a failed search is not repeated automatically
        let size = last.minDimension
        let places = Self.searchPlaces(lastSeen: last, step: tuning.searchStep * size, rings: tuning.searchRings,
                                       nearEdge: last.edgeFraction >= tuning.searchEdge)
        var view = Point2.zero // where the view points now, in the image coordinates at the start
        for (k, place) in places.enumerated() {
            state.activity = .searching(step: k + 1, of: places.count)
            view = view + (try await moveView(by: place - view, responses: responses, rate: rate))
            if let fix = await measureStar() {
                append(MountLogEntry(id: 0, kind: .info, text: "Found the star at search step \(k + 1)"))
                return fix
            }
        }
        _ = try await moveView(by: Point2.zero - view, responses: responses, rate: rate)
        throw AutomationError("Could not find the star nearby. Move it back into view and try again.")
    }

    /// Where to look, as view positions relative to the starting view, in image pixels.
    /// - Parameters:
    ///   - lastSeen: The star's last sighting.
    ///   - step: The distance between places, in pixels. Valid range: above 0.
    ///   - rings: How many square rings to search. Valid range: 0 or more.
    ///   - nearEdge: Whether the star was last seen close to an edge.
    /// - Returns: The places in the order to visit them.
    static func searchPlaces(lastSeen: StarFix, step: Double, rings: Int, nearEdge: Bool) -> [Point2] {
        // Just past the last sighting puts a star that went out by that edge near the middle.
        let first = nearEdge && lastSeen.offset.length > 0
            ? lastSeen.offset + lastSeen.offset * (0.25 * lastSeen.minDimension / lastSeen.offset.length)
            : Point2.zero
        var places = nearEdge ? [first] : []
        // Square spiral: legs of 1, 1, 2, 2, 3, 3… steps, turning a quarter each time.
        let directions = [Point2(1, 0), Point2(0, 1), Point2(-1, 0), Point2(0, -1)]
        let total = (2 * rings + 1) * (2 * rings + 1) - 1
        var cell = (x: 0, y: 0), leg = 1, turn = 0, cells = 0
        while cells < total {
            for _ in 0..<2 {
                let d = directions[turn % 4]
                for _ in 0..<leg where cells < total {
                    cell = (cell.x + Int(d.x), cell.y + Int(d.y))
                    places.append(first + Point2(Double(cell.x), Double(cell.y)) * step)
                    cells += 1
                }
                turn += 1
            }
            leg += 1
        }
        return places
    }

    /// Moves the view by `delta` image pixels (the star moves by −delta); returns how far it went.
    /// - Parameters:
    ///   - delta: How far to move the view, in image pixels.
    ///   - responses: How each axis moves the star, in pixels per second at `rate`.
    ///   - rate: The hand-control rate `responses` was measured at. Valid range: 1 to 9.
    /// - Returns: The movement expected from the pulses that were sent, in image pixels.
    /// - Throws: A `MountError` when the mount fails; `CancellationError` when stopped.
    private func moveView(by delta: Point2, responses: [MountAxis: Point2], rate: Int) async throws -> Point2 {
        let pulses = RecenterPlanner.plan(offset: delta, responses: responses, referenceRate: rate,
                                          maxRate: min(rate + 2, 9), minPulse: 0.3, maxPulse: 30)
        var moved = Point2.zero
        for p in pulses {
            try await correct(p, slackRate: rate)
            let speed = SlewRate.speed(p.rate) / SlewRate.speed(rate)
            moved = moved - (responses[p.axis] ?? .zero) * (p.duration * speed * Double(p.direction.rawValue))
        }
        return moved
    }

    // MARK: Backlash

    /// Forgets where the gears stand, for example after moves that the app did not time itself.
    private func resetGears() {
        gears = (calibration?.backlash ?? [:]).mapValues { GearPlay(width: $0, time: clock.now) }
    }

    /// Notes that an axis started moving or stopped, to know where its gears stand.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - direction: Which way it moves, or nil when it stopped.
    ///   - rate: Hand-control rate. Valid range: 1 to 9; ignored for a stop.
    private func noteDrive(_ axis: MountAxis, _ direction: MoveDirection?, rate: Int = 0) {
        let speed = direction.map { SlewRate.speed(rate) * Double($0.rawValue) } ?? 0
        gears[axis]?.drive(at: speed, now: clock.now, tracking: !wantsTrackingOff)
    }

    /// Makes a planned move; when the axis reverses and backlash is compensated, turns through the slack first.
    /// - Parameters:
    ///   - p: The move.
    ///   - slackRate: Hand-control rate for turning through the slack. Valid range: 1 to 9.
    /// - Throws: A `MountError` when the mount fails; `CancellationError` when stopped.
    private func correct(_ p: MountPulse, slackRate: Int) async throws {
        if compensatesBacklash {
            noteDrive(p.axis, nil) // up to date with the tracking since the last move
            let seconds = (gears[p.axis]?.slack(toward: p.direction) ?? 0) / SlewRate.speed(slackRate)
            if seconds >= 0.05 { try await pulse(p.axis, p.direction, rate: slackRate, seconds: seconds, settles: false) }
        }
        try await pulse(p.axis, p.direction, rate: p.rate, seconds: p.duration)
    }

    /// Moves an axis for a time, always ending with a stop, then waits for the mount to settle.
    /// - Parameters:
    ///   - axis: The axis to move.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 1 to 9.
    ///   - seconds: How long. Valid range: above 0.
    ///   - settles: Whether to wait afterwards; false when another move of the axis follows at once.
    /// - Throws: A `MountError` when the mount fails; `CancellationError` when stopped.
    private func pulse(_ axis: MountAxis, _ direction: MoveDirection, rate: Int, seconds: Double,
                       settles: Bool = true) async throws {
        guard let controller else { throw MountError.notConnected }
        try Task.checkCancellation()
        try await inMotion {
            do {
                try await controller.move(axis, direction, rate: rate)
                noteDrive(axis, direction, rate: rate)
            } catch {
                resetGears()
                await controller.stopAll() // the motor may have started though its answer was lost
                throw error
            }
            do {
                try await clock.sleep(seconds)
            } catch {
                if (try? await controller.stop(axis)) != nil { noteDrive(axis, nil) } else { resetGears() }
                throw error
            }
            do {
                try await controller.stop(axis)
                noteDrive(axis, nil)
            } catch {
                resetGears()
                await controller.stopAll()
                throw error
            }
        }
        if settles { try await clock.sleep(tuning.settle) }
    }

    /// Runs a movement that ends with its own stop, and keeps it as `automationMotion` so that
    /// whatever moves the mount next can wait for that stop.
    /// - Parameter move: The movement, including its stop.
    /// - Throws: Whatever `move` throws.
    private func inMotion(_ move: @MainActor () async throws -> Void) async throws {
        let (ended, end) = AsyncStream.makeStream(of: Void.self)
        automationMotion = Task { for await _ in ended {} }
        defer { end.finish() }
        try await move()
    }

    // MARK: Log

    /// Adds a line to the log, which keeps the newest 200.
    /// - Parameter entry: The line; its ID is replaced.
    private func append(_ entry: MountLogEntry) {
        var e = entry
        e.id = nextLogID()
        log.append(e)
        if log.count > 200 { log.removeFirst(log.count - 200) }
        onChange?()
    }

    private var logCounter = 0
    /// Counts the log's lines.
    /// - Returns: A number not used before.
    private func nextLogID() -> Int {
        logCounter += 1
        return logCounter
    }
}

struct AutomationError: LocalizedError {
    let errorDescription: String?
    /// An error with a message for the user.
    /// - Parameter message: The message.
    init(_ message: String) { errorDescription = message }

    /// The star was not found where it was expected.
    static let starLost = AutomationError("Lost the star. Move it back into view and try again.")
}
