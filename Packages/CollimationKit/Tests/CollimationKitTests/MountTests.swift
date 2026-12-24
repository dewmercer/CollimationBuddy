// Packages/CollimationKit/Tests/CollimationKitTests/MountTests.swift
//
// Purpose:
//   Tests for the mount protocol, connecting, and the automation (calibrating, recentering,
//   searching, slewing), run in virtual time with simulated mounts.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

@testable import CelestronAUX
import CollimationCore
import Foundation
import Network
import Testing

    /// A move command has the right bytes.
@Suite struct AUXPacketTests {
    @Test func encodesMoveCommand() {
        let p = AUXPacket(to: .azimuthMotor, .movePositive, [3])
        // len 4, src 0x20, dst 0x10, cmd 0x24, rate 3; checksum = -(04+20+10+24+03) & FF = A5
        #expect(p.bytes == [0x3B, 0x04, 0x20, 0x10, 0x24, 0x03, 0xA5])
        #expect(p.summary == "APP→AZM MOVE_POS [03]")
    }

    /// Fractions of a turn become the right 24-bit positions.
    @Test func encodesGotoPositions() {
        #expect(AUXMount.positionBytes(0.5) == [0x80, 0x00, 0x00])
        #expect(AUXMount.positionBytes(0.25) == [0x40, 0x00, 0x00])
        #expect(AUXMount.positionBytes(-0.25) == [0xC0, 0x00, 0x00]) // wraps
        #expect(AUXMount.positionBytes(1.0) == [0x00, 0x00, 0x00])
        let p = AUXPacket(to: .altitudeMotor, .gotoFast, AUXMount.positionBytes(0.5))
        #expect(p.summary.hasPrefix("APP→ALT GOTO_FAST"))
    }

    /// Packets are found when they arrive in pieces and among other bytes.
    @Test func parsesAcrossChunksSkippingGarbage() {
        let a = AUXPacket(source: 0x10, destination: 0x20, command: 0xFE, data: [7, 11, 0x13, 0x88])
        let b = AUXPacket(to: .altitudeMotor, .moveNegative, [9])
        var corrupt = AUXPacket(to: .azimuthMotor, .getPosition).bytes
        corrupt[corrupt.count - 1] ^= 0xFF
        let stream: [UInt8] = [0x00, 0x3B] + corrupt + a.bytes + [0x55] + b.bytes
        var parser = AUXParser()
        var out: [AUXPacket] = []
        for chunk in stride(from: 0, to: stream.count, by: 3) {
            out += parser.feed(stream[chunk..<min(chunk + 3, stream.count)])
        }
        #expect(out == [a, b])
    }
}

@Suite struct MountMathTests {
    let responses: [MountAxis: Point2] = [.azimuth: Point2(-28, -10), .altitude: Point2(-12, 27)]

    /// The planned pulses cancel the offset.
    @Test func plannerCancelsOffset() throws {
        let offset = Point2(120, -45)
        let pulses = RecenterPlanner.plan(offset: offset, responses: responses, referenceRate: 3, maxRate: 3, minPulse: 0.3, maxPulse: 10)
        var moved = Point2.zero
        for p in pulses {
            let speed = SlewRate.speed(p.rate) / SlewRate.speed(3)
            let r = try #require(responses[p.axis])
            moved = moved + r * (speed * p.duration * Double(p.direction.rawValue))
        }
        #expect((moved + offset).length < 0.5)
    }

    /// A small move uses a slower rate.
    @Test func plannerUsesSlowerRateForSmallMoves() {
        let pulses = RecenterPlanner.plan(offset: Point2(4, 0), responses: responses, referenceRate: 3, maxRate: 3, minPulse: 0.3)
        #expect(!pulses.isEmpty)
        #expect(pulses.allSatisfy { $0.rate < 3 })
    }

    /// A jog picks the axis that moves the star the right way.
    @Test func jogPicksAxisThatMovesStarThatWay() {
        let cal = MountCalibration(responses: responses, rate: 3, zoom: 1, lens: .wide)
        #expect(cal.isUsable)
        let right = cal.axisMove(toward: JogDirection.right.vector)
        #expect(right.0 == .azimuth && right.1 == .negative) // azimuth+ moves the star left
        let down = cal.axisMove(toward: JogDirection.down.vector)
        #expect(down.0 == .altitude && down.1 == .positive)
    }

    /// A calibration follows the zoom, and isn't used with another lens.
    @Test func calibrationScalesWithZoomAndRejectsLensChange() throws {
        let cal = MountCalibration(responses: responses, rate: 3, zoom: 1, lens: .wide)
        let az = try #require(cal.responses(zoom: 2, lens: .wide)?[.azimuth])
        #expect(az == Point2(-56, -20))
        #expect(cal.responses(zoom: 1, lens: .telephoto) == nil)
    }
}

/// Where the gears stand within their slack.
@Suite struct GearPlayTests {
    /// Nothing is made up for until a move was long enough to cross the slack; then each reversal is.
    @Test func followsTheMoves() {
        var g = GearPlay(width: 300, time: 0)
        #expect(g.isUncertain)
        #expect(g.slack(toward: .positive) == 0 && g.slack(toward: .negative) == 0)
        g.drive(at: 120, now: 0, tracking: false)
        g.drive(at: 0, now: 1, tracking: false)
        #expect(g.slack(toward: .negative) == 120) // at least what it just turned
        g.drive(at: 120, now: 1, tracking: false)
        g.drive(at: 0, now: 5, tracking: false)
        #expect(!g.isUncertain)
        #expect(g.slack(toward: .positive) == 0 && g.slack(toward: .negative) == 300)
        g.engage(.negative)
        #expect(g.slack(toward: .positive) == 300 && g.slack(toward: .negative) == 0)
    }

    /// While the mount tracks, the place is slowly forgotten, because tracking turns the gears too.
    @Test func trackingMakesThePlaceUncertain() {
        var g = GearPlay(width: 300, time: 0)
        g.engage(.positive)
        g.drive(at: 0, now: 2, tracking: true)
        #expect(abs(g.slack(toward: .negative) - 270) < 1)
        g.drive(at: 0, now: 60, tracking: true)
        #expect(g.isUncertain && g.slack(toward: .negative) == 0)
    }

    /// A damaged width counts as no slack.
    @Test func damagedWidthIsNone() {
        var g = GearPlay(width: -5, time: 0)
        g.drive(at: 120, now: 1, tracking: true)
        #expect(g.slack(toward: .negative) == 0 && g.slack(toward: .positive) == 0)
    }

    /// Calibrations saved before the backlash was measured can still be read, and a measured one is kept.
    @Test func calibrationKeepsTheBacklash() throws {
        let old = MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 1, lens: .wide)
        let data = try JSONEncoder().encode(old)
        #expect(!String(decoding: data, as: UTF8.self).contains("backlash"))
        #expect(try JSONDecoder().decode(MountCalibration.self, from: data) == old)
        var new = old
        new.backlash = [.azimuth: 300, .altitude: 0]
        #expect(try JSONDecoder().decode(MountCalibration.self, from: JSONEncoder().encode(new)) == new)
        #expect(new.transformed(by: ImageRotation.clockwise90.transform).backlash == new.backlash)
    }
}

/// A minimal SkyPortal stand-in: echoes each packet (like the AUX bus) and answers as the motor.
final class FakeSkyPortal: @unchecked Sendable {
    let listener: NWListener
    private let queue = DispatchQueue(label: "FakeSkyPortal")
    private var received: [AUXPacket] = []
    private let lock = NSLock()
    private var isSilent = false
    private var heldReplies: [@Sendable () -> Void]?
    private var isForHandControl = false
    private var position: UInt8 = 0x40

    /// While set, the fake neither echoes nor answers: a mount that has gone quiet.
    var silent: Bool {
        get { lock.lock(); defer { lock.unlock() }; return isSilent }
        set { lock.lock(); defer { lock.unlock() }; isSilent = newValue }
    }

    /// While set, replies go out at once, addressed to the hand control instead of to the app.
    var sendToHandControl: Bool {
        get { lock.withLock { isForHandControl } }
        set { lock.withLock { isForHandControl = newValue } }
    }

    /// The first byte of the positions answered from now on.
    var nextPosition: UInt8 {
        get { lock.withLock { position } }
        set { lock.withLock { position = newValue } }
    }

    /// Keeps replies to the app back until `releaseReplies()`: a mount that answers late.
    func holdReplies() {
        lock.withLock { heldReplies = heldReplies ?? [] }
    }

    /// How many replies are held back.
    var heldCount: Int { lock.withLock { heldReplies?.count ?? 0 } }

    /// Sends the replies held back, in order, and stops holding.
    func releaseReplies() {
        let held = lock.withLock { () -> [@Sendable () -> Void] in
            defer { heldReplies = nil }
            return heldReplies ?? []
        }
        for send in held { send() }
    }

    var packets: [AUXPacket] {
        lock.lock()
        defer { lock.unlock() }
        return received
    }

    /// A SkyPortal imitation that isn't listening yet.
    /// - Throws: When it can't open a port.
    init() throws {
        listener = try NWListener(using: .tcp, on: .any)
    }

    /// Starts listening.
    /// - Returns: The port.
    /// - Throws: When it can't listen.
    func start() async throws -> UInt16 {
        listener.newConnectionHandler = { [weak self] conn in
            guard let self else { return }
            conn.start(queue: self.queue)
            self.receive(conn, parser: ParserBox())
        }
        return try await withCheckedThrowingContinuation { cont in
            let once = OnceFlag()
            listener.stateUpdateHandler = { [listener] state in
                switch state {
                case .ready: if once.set() { cont.resume(returning: listener.port!.rawValue) }
                case .failed(let e): if once.set() { cont.resume(throwing: e) }
                default: break
                }
            }
            listener.start(queue: queue)
        }
    }

    final class ParserBox: @unchecked Sendable { var parser = AUXParser() } // used on `queue` only

    /// Answers the requests on a connection.
    /// - Parameters:
    ///   - conn: The connection.
    ///   - parser: Finds the packets.
    private func receive(_ conn: NWConnection, parser: ParserBox) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 1024) { [weak self] data, _, done, error in
            guard let self else { return }
            if let data {
                for p in parser.parser.feed(data) {
                    self.lock.lock()
                    self.received.append(p)
                    let quiet = self.isSilent
                    let forHandControl = self.isForHandControl
                    let position = self.position
                    self.lock.unlock()
                    if quiet { continue }
                    let destination = forHandControl ? AUXDevice.handControl.rawValue : p.source
                    var reply = AUXPacket(source: p.destination, destination: destination, command: p.command)
                    switch AUXCommand(rawValue: p.command) {
                    case .getVersion: reply.data = [7, 11, 0x13, 0x88]
                    case .getPosition: reply.data = [position, 0x00, 0x00] // 0x40: a quarter turn
                    default: break
                    }
                    let bytes = Data(p.bytes + reply.bytes)
                    let send: @Sendable () -> Void = { conn.send(content: bytes, completion: .idempotent) }
                    let isHeld = self.lock.withLock { () -> Bool in
                        if forHandControl { return false }
                        self.heldReplies?.append(send)
                        return self.heldReplies != nil
                    }
                    if !isHeld { send() }
                }
            }
            if !done, error == nil { self.receive(conn, parser: parser) }
        }
    }
}

    /// The driver connects, moves and reads positions with an imitation of SkyPortal.
@Suite struct AUXMountTests {
    @Test func talksToFakeSkyPortal() async throws {
        let fake = try FakeSkyPortal()
        let port = try await fake.start()
        defer { fake.listener.cancel() }
        let mount = AUXMount(host: "127.0.0.1", port: port, requireWiFi: false)

        let description = try await mount.connect()
        #expect(description == "AZM 7.11.5000, ALT 7.11.5000")
        try await mount.move(.altitude, .negative, rate: 5)
        try await mount.stop(.altitude)
        let positions = try await mount.positions()
        #expect(positions[.azimuth] == 0.25)
        await mount.disconnect()

        let sent = fake.packets.map(\.summary)
        #expect(sent.contains("APP→ALT MOVE_NEG [05]"))
        #expect(sent.contains("APP→ALT MOVE_POS [00]"))
    }

    /// A mount that goes quiet and comes back must not poison the request key: after one request
    /// swallowed as stale, later requests with the same source and command succeed again.
    @Test func recoversAfterTheMountGoesQuietAndComesBack() async throws {
        let fake = try FakeSkyPortal()
        let port = try await fake.start()
        defer { fake.listener.cancel() }
        let mount = AUXMount(host: "127.0.0.1", port: port, requireWiFi: false)
        _ = try await mount.connect()
        let version = AUXPacket(source: AUXDevice.app.rawValue, destination: AUXDevice.azimuthMotor.rawValue,
                                command: AUXCommand.getVersion.rawValue)

        fake.silent = true
        await #expect(throws: MountError.self) { _ = try await mount.request(version, timeout: 0.2) }
        fake.silent = false
        // The first request after the quiet spell may lose its reply to the stale marker...
        _ = try? await mount.request(version, timeout: 0.3)
        // ...but the marker is not re-armed, so the next one is answered.
        let reply = try await mount.request(version, timeout: 2)
        #expect(reply.command == AUXCommand.getVersion.rawValue)
        await mount.disconnect()
    }

    /// The mount's answer to the hand control must not be mistaken for our own late reply, which would
    /// let that late reply answer the next request.
    @Test func aReplyToTheHandControlIsNotTheLateReply() async throws {
        let fake = try FakeSkyPortal()
        let port = try await fake.start()
        defer { fake.listener.cancel() }
        let mount = AUXMount(host: "127.0.0.1", port: port, requireWiFi: false)
        _ = try await mount.connect()
        let position = AUXPacket(source: AUXDevice.app.rawValue, destination: AUXDevice.azimuthMotor.rawValue,
                                 command: AUXCommand.getPosition.rawValue)

        fake.holdReplies()
        await #expect(throws: MountError.self) { _ = try await mount.request(position, timeout: 0.2) }
        fake.sendToHandControl = true
        await #expect(throws: MountError.self) { _ = try await mount.request(position, timeout: 0.2) }
        #expect(fake.heldCount == 1)

        // The third request is waiting when the first one's late reply comes, just before its own.
        fake.sendToHandControl = false
        fake.nextPosition = 0x80
        async let third = mount.request(position, timeout: 5)
        while fake.heldCount < 2 { try await Task.sleep(for: .milliseconds(5)) }
        fake.releaseReplies()
        let reply = try await third
        #expect(reply.data.first == 0x80)
        await mount.disconnect()
    }

    /// Connecting fails when there is nothing to connect to.
    @Test func connectFailsWhenNothingListens() async {
        let mount = AUXMount(host: "127.0.0.1", port: 1, requireWiFi: false)
        await #expect(throws: MountError.self) { _ = try await mount.connect() }
    }
}

/// Where the simulated mount has put the star, with a little deterministic "seeing" noise.
actor StarField {
    var position: Point2
    private var step = 0

    /// A star at a place.
    /// - Parameter start: Its offset from the middle, in pixels.
    init(_ start: Point2) { position = start }

    /// Moves the star.
    /// - Parameter delta: How far, in pixels.
    func move(by delta: Point2) { position = position + delta }

    /// Something in front of the star (a cloud, a hand): not seen, though it has not moved.
    var hidden = false

    /// Hides the star, as a cloud would, or shows it again.
    /// - Parameter h: Whether it is hidden.
    func setHidden(_ h: Bool) { hidden = h }

    /// Where the star is, with a little movement as from seeing.
    /// - Returns: The star's place.
    func fix() -> StarFix {
        step += 1
        let wobble = Point2(sin(Double(step) * 2.1), cos(Double(step) * 1.3)) * 0.5
        return StarFix(offset: position + wobble, frameWidth: 960, frameHeight: 540)
    }

    /// What the camera sees: nothing when the star is outside the 960 × 540 frame or hidden.
    /// - Returns: The star's place, or nil.
    func visibleFix() -> StarFix? {
        guard !hidden, abs(position.x) < 480, abs(position.y) < 270 else { return nil }
        return fix()
    }
}

/// Calibration, recentering, jogging and reconnection against the simulated mount, in virtual
/// time: timed moves are exact and nothing depends on how busy the machine is.
@MainActor
@Suite struct MountAutomationTests {
    @MainActor struct Rig {
        let clock = VirtualMountClock()
        let field: StarField
        let mount: SimulatedMount
        let coordinator: MountCoordinator

        /// A simulated mount with a star and a coordinator.
        /// - Parameters:
        ///   - star: The star's offset from the middle, in pixels.
        ///   - heartbeat: Seconds between the coordinator's pings, or nil for none.
        ///   - backlash: The slack in the mount's gears, in arcseconds.
        init(star: Point2 = Point2(150, -80), heartbeat: Double? = nil, backlash: [MountAxis: Double] = [:]) {
            let field = StarField(star)
            let clock = self.clock
            let mount = SimulatedMount(azimuthAngle: 200 * .pi / 180, altitudeAngle: 115 * .pi / 180,
                                       backlash: backlash, clock: clock, tickInterval: nil) { delta in await field.move(by: delta) }
            self.field = field
            self.mount = mount
            coordinator = MountCoordinator(
                calibration: nil,
                measureStar: {
                    await mount.sync()
                    return await field.visibleFix()
                },
                optics: { (1, .wide) },
                clock: clock
            )
            coordinator.tuning.heartbeat = heartbeat
        }

        /// Where the star is, seen or not (for checking results).
        /// - Returns: The star's place.
        func measure() async -> StarFix {
            await mount.sync()
            return await field.fix()
        }

        /// What the camera sees (for feeding `observe`).
        /// - Returns: The star's place, or nil when it can't be seen.
        func seen() async -> StarFix? {
            await mount.sync()
            return await field.visibleFix()
        }

        /// Waits (in real time) until the condition holds.
        /// - Parameters:
        ///   - what: What is waited for, for the message.
        ///   - condition: The condition.
        /// - Throws: When it takes too long.
        func wait(_ what: String, _ condition: @MainActor () -> Bool) async throws {
            for _ in 0..<2000 where !condition() {
                try await Task.sleep(for: .milliseconds(2))
            }
            #expect(condition(), "Timed out waiting for \(what)")
        }

        /// Calibrates the mount.
        /// - Throws: When it doesn't finish.
        func calibrate() async throws {
            coordinator.calibrate()
            try await wait("calibration to finish") { !coordinator.isAutomating }
            #expect(coordinator.state.isCalibrated, "\(coordinator.state.message ?? "")")
        }
    }

    /// Another profile's calibration takes effect at once.
    @Test func setCalibrationReplacesAndRefreshes() {
        let rig = Rig()
        let c = rig.coordinator
        var changes = 0
        c.onChange = { changes += 1 }
        let cal = MountCalibration(responses: [.azimuth: Point2(-28, -10), .altitude: Point2(-12, 27)],
                                   rate: 3, zoom: 1, lens: .wide)
        c.setKeepCentered(true)
        c.setCalibration(cal)
        #expect(!c.state.keepCentered, "A new telescope's mount must not start moving by itself")
        #expect(c.calibration == cal)
        #expect(c.state.isCalibrated)
        #expect(changes >= 1)
        let before = changes
        c.setCalibration(nil)
        #expect(c.calibration == nil)
        #expect(!c.state.isCalibrated)
        #expect(changes > before)
    }

    /// The mount can be calibrated, recentered and moved by hand.
    @Test func calibratesRecentersAndJogs() async throws {
        let rig = Rig()
        let c = rig.coordinator
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        #expect(c.state.connection.isConnected)

        try await rig.calibrate()
        let cal = try #require(c.calibration)
        // Simulated: rate 3 = 120"/s × 0.25 px/" = 30 px/s along 200° and 115°.
        let az = try #require(cal.responses[.azimuth])
        let alt = try #require(cal.responses[.altitude])
        #expect(abs(az.length - 30) < 1, "\(az.length)")
        #expect(abs(alt.length - 30) < 1, "\(alt.length)")
        #expect(abs(atan2(az.y, az.x) * 180 / .pi - (-160)) < 2)
        #expect(abs(atan2(alt.y, alt.x) * 180 / .pi - 115) < 2)

        // Calibration finishes by recentering.
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)

        // A jog that is never refreshed moves the star the way asked, then stops by itself.
        let before = await rig.measure()
        c.jog(.right)
        try await rig.wait("the jog to time out") { c.state.activity == .idle }
        let after = await rig.measure()
        let moved = after.offset - before.offset
        #expect(moved.x > 15 && abs(moved.y) < moved.x * 0.4, "\(moved)")
        rig.clock.advance(5)
        #expect((await rig.measure().offset - after.offset).length < 2, "Stopped")

        // Move the star well off center and recenter.
        await rig.field.move(by: Point2(-180, 90))
        c.recenter()
        #expect(c.isAutomating)
        try await rig.wait("recentering") { !c.isAutomating }
        #expect(c.state.message == nil)
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)

        // Keep centered: a drift past the threshold is corrected once it has lasted.
        c.setKeepCentered(true)
        await rig.field.move(by: Point2(0, 120))
        c.observe(await rig.measure())
        rig.clock.advance(2)
        c.observe(await rig.measure())
        #expect(c.isAutomating, "Keep centered should recenter")
        try await rig.wait("keep-centered to finish") { !c.isAutomating }
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
        await c.disconnect()
    }

    /// Calibrating measures the slack of each axis, also when it is longer than the first move back.
    /// - Parameter slack: Arcseconds for azimuth and altitude.
    @Test(arguments: [(300.0, 180.0), (900, 60), (0, 0), (0, 420)])
    func measuresBacklash(slack: (Double, Double)) async throws {
        let rig = Rig(backlash: [.azimuth: slack.0, .altitude: slack.1])
        rig.coordinator.compensatesBacklash = true
        await rig.coordinator.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.calibrate()
        let measured = try #require(rig.coordinator.calibration?.backlash)
        // 6 arcseconds move the star 1.5 pixels, about the error of the measured star.
        #expect(abs((measured[.azimuth] ?? -99) - slack.0) < 0.05 * slack.0 + 6, "\(measured)")
        #expect(abs((measured[.altitude] ?? -99) - slack.1) < 0.05 * slack.1 + 6, "\(measured)")
        #expect(rig.coordinator.state.message?.hasPrefix("Mount calibrated. Backlash: azimuth ") == true)
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
        await rig.coordinator.disconnect()
    }

    /// With the backlash made up for, a small correction the other way takes one move; without, it needs more.
    @Test func makesUpForBacklashOnAReversal() async throws {
        var moves: [Bool: Int] = [:]
        for compensates in [true, false] {
            let rig = Rig(backlash: [.azimuth: 480, .altitude: 480])
            let c = rig.coordinator
            c.compensatesBacklash = true
            await c.connect(rig.mount, simulated: true, stopTracking: true)
            try await rig.calibrate()
            c.compensatesBacklash = compensates
            var most = 0
            c.onChange = { if case .recentering(let i) = c.state.activity { most = max(most, i) } }
            // There and back along azimuth (200 degrees), so that the second correction reverses.
            for distance in [60.0, -60] {
                let now = await rig.measure().offset
                await rig.field.move(by: Point2(cos(200 * .pi / 180), sin(200 * .pi / 180)) * distance - now)
                c.recenter()
                try await rig.wait("recentering") { !c.isAutomating }
            }
            moves[compensates] = most
            if compensates {
                #expect(c.state.message == nil)
                #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
            }
            await c.disconnect()
        }
        // The last look, which finds the star centered, counts too.
        #expect(moves[true] == 2, "\(moves)")
        #expect((moves[false] ?? 0) > 2, "\(moves)")
    }

    /// The arrows are followed too: recentering after one makes up for the reversal at once.
    @Test func backlashFollowsTheArrows() async throws {
        let rig = Rig(backlash: [.azimuth: 300, .altitude: 300])
        let c = rig.coordinator
        c.compensatesBacklash = true
        await c.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.calibrate()
        var most = 0
        c.onChange = { if case .recentering(let i) = c.state.activity { most = max(most, i) } }
        c.setJogRate(6)
        c.jog(.left)
        try await rig.wait("the jog to time out") { c.state.activity == .idle }
        // Left was positive, so this reverses.
        await rig.field.move(by: Point2(cos(200 * .pi / 180), sin(200 * .pi / 180)) * 60 - (await rig.measure().offset))
        c.recenter()
        try await rig.wait("recentering") { !c.isAutomating }
        #expect(most == 2)
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
        await c.disconnect()
    }

    /// After connecting, nobody knows where the gears stand: the app keeps pushing until the star follows.
    @Test func recentersWithUnknownGears() async throws {
        let rig = Rig(backlash: [.azimuth: 600, .altitude: 600])
        let c = rig.coordinator
        c.compensatesBacklash = true
        await c.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.calibrate()
        await c.disconnect()
        await c.connect(rig.mount, simulated: true, stopTracking: true)
        await rig.field.move(by: Point2(cos(200 * .pi / 180), sin(200 * .pi / 180)) * -35 - (await rig.measure().offset))
        c.recenter()
        try await rig.wait("recentering") { !c.isAutomating }
        #expect(c.state.message == nil)
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
        await c.disconnect()
    }

    /// Switched off, calibrating doesn't measure the backlash.
    @Test func backlashIsNotMeasuredWhenOff() async throws {
        let rig = Rig(backlash: [.azimuth: 300, .altitude: 300])
        await rig.coordinator.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.calibrate()
        #expect(rig.coordinator.calibration?.backlash == nil)
        #expect(rig.coordinator.state.message == "Mount calibrated.")
        await rig.coordinator.disconnect()
    }

    /// The star is recentered when it is farther off than the caller allows.
    @Test func recentersBeyondACallerThreshold() async throws {
        let rig = Rig()
        let c = rig.coordinator
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        try await rig.calibrate()
        // 0.08 of the frame is below keep-centered's threshold but beyond the caller's 0.06.
        await rig.field.move(by: Point2(0.08 * 540, 0))
        c.observe(await rig.measure())
        rig.clock.advance(2)
        c.observe(await rig.measure())
        #expect(!c.isAutomating, "Keep centered is off")
        c.observe(await rig.measure(), recenterBeyond: 0.06)
        rig.clock.advance(2)
        c.observe(await rig.measure(), recenterBeyond: 0.06)
        #expect(c.isAutomating, "Should recenter beyond the caller's threshold")
        try await rig.wait("recentering to finish") { !c.isAutomating }
        #expect(await rig.measure().offset.length <= 0.04 * 540 + 1)
        await c.disconnect()
    }

    /// A dropped connection is made again.
    @Test func reconnectsAfterADrop() async throws {
        let rig = Rig()
        let c = rig.coordinator
        await c.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.calibrate()
        c.setKeepCentered(true)

        await rig.mount.failNextConnects(2)
        await rig.mount.simulateConnectionLoss()
        // Virtual time makes the retries instant, so follow it in the log. The message is set
        // last, but mount log lines reach `c.log` later through the mount's log stream, so wait
        // for the second "Tracking off" as well.
        try await rig.wait("reconnection") {
            c.state.message == "Reconnected to the mount." && c.log.filter { $0.text == "Tracking off" }.count == 2
        }
        #expect(c.log.contains { $0.text.hasPrefix("Connection lost") })
        #expect(c.state.connection.isConnected)
        #expect(c.state.keepCentered, "Keep centered is restored")
        #expect(c.state.message == "Reconnected to the mount.")
        #expect(c.log.filter { $0.text == "Tracking off" }.count == 2, "Tracking turned off again")
        #expect(c.log.contains { $0.text.hasPrefix("Reconnected after 3 attempts") })
        await c.disconnect()
        #expect(c.state.connection == .disconnected)
    }

    /// After a reconnection, tracking follows the present mode.
    @Test func aReconnectFollowsTheCurrentObservingMode() async throws {
        let rig = Rig()
        let c = rig.coordinator
        let trackingOff = { c.log.filter { $0.text == "Tracking off" }.count }
        let reconnects = { c.log.filter { $0.text.hasPrefix("Reconnected after") }.count }
        // Connected in day mode, then switched to night: a reconnect must leave tracking alone.
        await c.connect(rig.mount, simulated: true, stopTracking: true)
        try await rig.wait("tracking off at connect") { trackingOff() == 1 }
        await c.setTracking(enabled: true)
        await rig.mount.simulateConnectionLoss()
        // "Reconnected after" is logged before the reconnect decides about tracking; the message comes last.
        // Switching to day mode in between would rightly turn tracking off once more.
        try await rig.wait("the first reconnect") { reconnects() == 1 && c.state.message == "Reconnected to the mount." }
        // Back to day mode: tracking goes off now and again after the next reconnect.
        await c.setTracking(enabled: false)
        await rig.mount.simulateConnectionLoss()
        try await rig.wait("the second reconnect") {
            reconnects() == 2 && trackingOff() >= 3 && c.state.message == "Reconnected to the mount."
        }
        try await Task.sleep(for: .milliseconds(50)) // let any stray mount log lines arrive
        #expect(trackingOff() == 3, "at connect, on switching to day and after the second reconnect only")
        await c.disconnect()
    }

    /// Reconnecting stops after enough failures.
    @Test func givesUpReconnectingEventually() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.reconnectFor = 30
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        await rig.mount.failNextConnects(1000)
        await rig.mount.simulateConnectionLoss()
        try await rig.wait("giving up") {
            if case .failed = c.state.connection { return true }
            return false
        }
        // The last attempt may have left a connection open, which would keep other apps out.
        try await rig.wait("closing the last attempt") { mount.disconnects == mount.connects }
        // The user can connect again afterwards.
        await rig.mount.failNextConnects(0)
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        #expect(c.state.connection.isConnected)
        await c.disconnect()
    }

    /// A mount that silently stops answering counts as lost.
    @Test func heartbeatNoticesASilentDrop() async throws {
        let rig = Rig(heartbeat: 3)
        let c = rig.coordinator
        c.tuning.reconnectFor = 1e9
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        await rig.mount.setAnswering(false) // WiFi gone without the socket closing
        try await rig.wait("the heartbeat to notice") {
            if case .reconnecting = c.state.connection { return true }
            return false
        }
        await rig.mount.setAnswering(true)
        try await rig.wait("reconnection") { c.state.connection.isConnected }
        await c.disconnect()
    }
}

/// Finding a star that has left the field.
@MainActor
@Suite struct StarSearchTests {
    typealias Rig = MountAutomationTests.Rig
    /// How far from the middle a star still counts as centered, in pixels.
    static let centered = 0.04 * 540 + 1

    /// A connected, calibrated mount.
    /// - Returns: The mount with its star.
    /// - Throws: When calibrating doesn't finish.
    static func calibratedRig() async throws -> Rig {
        let rig = Rig()
        await rig.coordinator.connect(rig.mount, simulated: true, stopTracking: false)
        try await rig.calibrate()
        return rig
    }

    /// The places to search spiral out from the first guess.
    @Test func placesSpiralOutFromTheFirstGuess() {
        let last = StarFix(offset: Point2(400, 0), frameWidth: 960, frameHeight: 540)
        let edge = MountCoordinator.searchPlaces(lastSeen: last, step: 100, rings: 2, nearEdge: true)
        #expect(edge.count == 25)
        #expect(abs(edge[0].x - 535) < 0.01 && edge[0].y == 0, "just past where it left")
        let middle = MountCoordinator.searchPlaces(lastSeen: last, step: 100, rings: 2, nearEdge: false)
        #expect(middle.count == 24)
        #expect(Set(middle.map { "\($0.x),\($0.y)" }).count == 24, "no place twice")
        // The first ring (8 places) comes before the second, and nothing is farther than 2 steps.
        #expect(middle.prefix(8).allSatisfy { max(abs($0.x), abs($0.y)) == 100 })
        #expect(middle.allSatisfy { max(abs($0.x), abs($0.y)) <= 200 })
    }

    /// A star that drifted out past an edge is found again.
    @Test func keepCenteredFindsAStarThatDriftedOutByAnEdge() async throws {
        let rig = try await Self.calibratedRig()
        let c = rig.coordinator
        c.setKeepCentered(true)
        await rig.field.move(by: Point2(400, 0) - (await rig.measure()).offset)
        c.observe(await rig.seen()) // last seen near the right edge
        await rig.field.move(by: Point2(300, 50)) // then gone
        #expect(await rig.seen() == nil)
        c.observe(await rig.seen())
        rig.clock.advance(2)
        c.observe(await rig.seen())
        #expect(!c.isAutomating, "waits a moment first")
        rig.clock.advance(2)
        c.observe(await rig.seen())
        #expect(c.isAutomating, "should go looking")
        try await rig.wait("the search") { !c.isAutomating }
        #expect(c.state.message == nil, "\(c.state.message ?? "")")
        #expect(await rig.measure().offset.length <= Self.centered)
        #expect(c.log.contains { $0.text == "Found the star at search step 1" })
        await c.disconnect()
    }

    /// Without a clue to where the star is, the search spirals out.
    @Test func recenterSpiralsWhenThereIsNoClue() async throws {
        let rig = try await Self.calibratedRig()
        let c = rig.coordinator
        c.observe(await rig.seen()) // seen in the middle
        await rig.field.move(by: Point2(-330, 330) - (await rig.measure()).offset)
        #expect(await rig.seen() == nil)
        c.recenter()
        try await rig.wait("the search") { !c.isAutomating }
        #expect(c.state.message == nil, "\(c.state.message ?? "")")
        #expect(await rig.measure().offset.length <= Self.centered)
        // Spiral: right, down, left… At the third place, (0, +1) steps, the star is 330 px
        // left of center: inside the 960-wide frame.
        #expect(c.log.contains { $0.text == "Found the star at search step 3" })
        await c.disconnect()
    }

    /// A star that vanished in the middle (a cloud) isn't searched for.
    @Test func aStarHiddenInTheMiddleIsNotSearchedFor() async throws {
        let rig = try await Self.calibratedRig()
        let c = rig.coordinator
        c.setKeepCentered(true)
        c.observe(await rig.seen())
        await rig.field.setHidden(true) // a cloud or a hand
        for _ in 0..<5 {
            c.observe(await rig.seen())
            rig.clock.advance(2)
        }
        #expect(!c.isAutomating)
        await c.disconnect()
    }

    /// A failed search goes back to where it began, and isn't repeated by itself.
    @Test func givesUpReturnsAndDoesNotRetryByItself() async throws {
        let rig = try await Self.calibratedRig()
        let c = rig.coordinator
        c.setKeepCentered(true)
        await rig.field.move(by: Point2(420, 0) - (await rig.measure()).offset)
        c.observe(await rig.seen())
        await rig.field.move(by: Point2(5000, 5000))
        let start = await rig.measure().offset
        c.observe(await rig.seen())
        rig.clock.advance(4)
        c.observe(await rig.seen())
        #expect(c.isAutomating)
        try await rig.wait("the search to give up") { !c.isAutomating }
        #expect(c.state.message == "Could not find the star nearby. Move it back into view and try again.")
        #expect((await rig.measure().offset - start).length < 5, "back where it started")
        for _ in 0..<3 {
            rig.clock.advance(4)
            c.observe(await rig.seen())
        }
        #expect(!c.isAutomating, "a failed search is not repeated by itself")
        await c.disconnect()
    }
}

/// Going to a star: sync, then slew with the motors' goto.
@MainActor
@Suite struct StarSlewTests {
    typealias Rig = MountAutomationTests.Rig

    /// A slew turns both axes to their targets and reports it.
    @Test func slewsBothAxesToThePositionsAndReports() async throws {
        let rig = Rig()
        let c = rig.coordinator
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        let start = try #require(await c.axisPositions())
        #expect(abs(start[.azimuth]!) < 1e-9 && abs(start[.altitude]!) < 1e-9)
        c.slew(to: [.azimuth: 0.1, .altitude: 0.95], name: "Vega") // altitude the short way: backwards
        #expect(c.isAutomating)
        try await rig.wait("the slew") { !c.isAutomating }
        let end = try #require(await c.axisPositions())
        #expect(abs(end[.azimuth]! - 0.1) < 1e-6, "\(end)")
        #expect(abs(end[.altitude]! - 0.95) < 1e-6, "\(end)")
        #expect(c.state.message == "Arrived at Vega.")
        #expect(c.log.contains { $0.text == "Arrived at Vega" })
        await c.disconnect()
    }

    /// Stopping a slew stops the motors.
    @Test func stoppingASlewStopsTheMotors() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.slewTimeout = 1e9
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        await rig.mount.setGotoSpeed(10) // 144° at 10″/s: it will not arrive during the test
        c.slew(to: [.azimuth: 0.4, .altitude: 0.2], name: "Deneb")
        try await rig.wait("the slew to start") { c.state.activity == .slewing("Deneb") }
        c.stop()
        try await rig.wait("the stop") { !c.isAutomating }
        // The stop goes to the motors in the background: wait until it has.
        try await rig.wait("the motors to stop") { c.log.contains { $0.text == "Stop all" } }
        let stoppedAt = try #require(await c.axisPositions())
        rig.clock.advance(60)
        let later = try #require(await c.axisPositions())
        #expect(stoppedAt == later, "the motors kept going")
        #expect(abs(later[.azimuth]! - 0.4) > 0.01, "should not have arrived")
        await c.disconnect()
    }

    /// A slew stopped during the first axis doesn't move the second.
    @Test func aStoppedSlewDoesNotMoveTheSecondAxis() async throws {
        let rig = Rig()
        let c = rig.coordinator
        let gated = GatedGotoMount(rig.mount)
        await c.connect(gated, simulated: true, stopTracking: false)
        c.slew(to: [.azimuth: 0.4, .altitude: 0.2], name: "Deneb")
        try await rig.wait("the first goto to be held") { gated.heldCount == 1 }
        c.stop()
        gated.release() // the azimuth goto is answered after the stop was asked for
        try await rig.wait("the held goto to finish") { gated.gotoAxes.contains(.azimuth) }
        try await rig.wait("the motors to stop") { c.log.contains { $0.text == "Stop all" } }
        #expect(gated.gotoAxes == [.azimuth], "the altitude goto was sent after Stop: \(gated.gotoAxes)")
        await c.disconnect()
    }

    /// The slew's last stop comes before the arrow's move, or it would end the move while the arrow is held.
    @Test func anArrowDuringASlewKeepsMoving() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.jogTimeout = 1e9
        let gated = GatedGotoMount(rig.mount)
        await c.connect(gated, simulated: true, stopTracking: false)
        c.slew(to: [.azimuth: 0.4, .altitude: 0.2], name: "Deneb")
        try await rig.wait("the first goto to be held") { gated.heldCount == 1 }
        c.jog(.left)
        gated.release()
        try await rig.wait("the slew's stop") { gated.commands.contains("stopAll") }
        c.jog(.left) // still held
        try await Task.sleep(for: .milliseconds(50))
        #expect(gated.commands == ["stopAll", "move"])
        #expect(c.state.activity == .jogging)
        await c.disconnect()
    }

    /// A mount whose link dropped while it was moving is stopped by the next connect.
    @Test func connectingStopsAMountThatWasLeftMoving() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.jogTimeout = 1e9
        c.tuning.reconnectFor = 30
        let mount = GatedGotoMount(rig.mount)
        await c.connect(mount, simulated: true, stopTracking: false)
        c.jog(.right)
        await rig.mount.failNextConnects(1000)
        await rig.mount.simulateConnectionLoss()
        try await rig.wait("giving up") {
            if case .failed = c.state.connection { return true }
            return false
        }
        #expect(c.state.message == MountCoordinator.leftMoving)
        await rig.mount.failNextConnects(0)
        let stops = mount.commands.filter { $0 == "stopAll" }.count
        await c.connect(mount, simulated: true, stopTracking: false)
        #expect(mount.commands.filter { $0 == "stopAll" }.count == stops + 1)
        #expect(c.state.message == nil)
        await c.disconnect()
    }

    /// A slew that never arrives is given up, and the motors are stopped.
    @Test func aSlewThatNeverArrivesTimesOutAndStops() async throws {
        let rig = Rig()
        let c = rig.coordinator
        c.tuning.slewTimeout = 20
        await c.connect(rig.mount, simulated: true, stopTracking: false)
        await rig.mount.setGotoSpeed(10)
        c.slew(to: [.azimuth: 0.4, .altitude: 0.2], name: "Deneb")
        try await rig.wait("the timeout") { c.state.message?.hasPrefix("The mount did not reach Deneb") == true }
        try await rig.wait("the slew to end") { !c.isAutomating }
        let stoppedAt = try #require(await c.axisPositions())
        rig.clock.advance(60)
        #expect(try #require(await c.axisPositions()) == stoppedAt, "the motors kept going")
        await c.disconnect()
    }
}

/// Wraps a mount and holds its first goto until `release()`, to test a Stop that lands in between.
final class GatedGotoMount: MountController, @unchecked Sendable {
    private let inner: SimulatedMount
    private let lock = NSLock()
    private var held: CheckedContinuation<Void, Never>?
    private var released = false
    private var axes: [MountAxis] = []
    private var holds = 0
    private var sent: [String] = []
    private var opened = 0
    private var closed = 0
    private var stopsFail = false

    /// A mount that passes calls on and can hold a goto back.
    /// - Parameter inner: The simulated mount.
    init(_ inner: SimulatedMount) { self.inner = inner }

    /// Number of gotos currently held (0 or 1).
    var heldCount: Int { lock.withLock { holds } }
    /// The axes a goto was completed for, in order.
    var gotoAxes: [MountAxis] { lock.withLock { axes } }
    /// "move", "stop" and "stopAll", in the order they were sent.
    var commands: [String] { lock.withLock { sent } }
    /// Calls of `connect()`, also those that failed.
    var connects: Int { lock.withLock { opened } }
    /// Calls of `disconnect()`.
    var disconnects: Int { lock.withLock { closed } }

    /// Makes every `stop(_:)` go unanswered, or answers them again.
    /// - Parameter fail: Whether they fail.
    func failStops(_ fail: Bool) { lock.withLock { stopsFail = fail } }

    /// Lets the held goto go ahead.
    func release() {
        let c: CheckedContinuation<Void, Never>? = lock.withLock {
            released = true
            defer { held = nil }
            return held
        }
        c?.resume()
    }

    /// Turns an axis; for azimuth it first waits until the test lets it.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - position: The target as a fraction of a turn.
    /// - Throws: Whatever the simulated mount throws.
    func goto(_ axis: MountAxis, position: Double) async throws {
        if axis == .azimuth {
            await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
                let resumeNow = lock.withLock { () -> Bool in
                    if released { return true }
                    held = c
                    holds += 1
                    return false
                }
                if resumeNow { c.resume() }
            }
        }
        lock.withLock { axes.append(axis) }
        try await inner.goto(axis, position: position)
    }

    var log: AsyncStream<MountLogEntry> { inner.log }
    var connectionLost: AsyncStream<String> { inner.connectionLost }
    /// Counts the call and passes it on.
    /// - Returns: The simulated mount's description.
    /// - Throws: Whatever the simulated mount throws.
    func connect() async throws -> String {
        lock.withLock { opened += 1 }
        return try await inner.connect()
    }
    /// Counts the call and passes it on.
    func disconnect() async {
        lock.withLock { closed += 1 }
        await inner.disconnect()
    }
    /// Notes the call and passes it on.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9.
    /// - Throws: Whatever the simulated mount throws.
    func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        lock.withLock { sent.append("move") }
        try await inner.move(axis, direction, rate: rate)
    }
    /// Notes the call and passes it on.
    /// - Parameter axis: The axis.
    /// - Throws: `MountError.timeout` while stops fail; whatever the simulated mount throws.
    func stop(_ axis: MountAxis) async throws {
        let fails = lock.withLock {
            sent.append("stop")
            return stopsFail
        }
        if fails { throw MountError.timeout("stop") }
        try await inner.stop(axis)
    }
    /// Notes the call and passes it on.
    func stopAll() async {
        lock.withLock { sent.append("stopAll") }
        await inner.stopAll()
    }
    /// Passes the call on.
    /// - Throws: Whatever the simulated mount throws.
    func stopTracking() async throws { try await inner.stopTracking() }
    /// Passes the call on.
    /// - Returns: The positions as fractions of a turn.
    /// - Throws: Whatever the simulated mount throws.
    func positions() async throws -> [MountAxis: Double] { try await inner.positions() }
    /// Passes the call on.
    /// - Parameter axis: The axis.
    /// - Returns: Whether the axis has stopped slewing.
    /// - Throws: Whatever the simulated mount throws.
    func isSlewDone(_ axis: MountAxis) async throws -> Bool { try await inner.isSlewDone(axis) }
    /// Passes the call on.
    /// - Throws: Whatever the simulated mount throws.
    func ping() async throws { try await inner.ping() }
}

/// A mount whose motor starts, but whose reply to the first move is lost.
final class LostReplyMount: MountController, @unchecked Sendable {
    let log = AsyncStream<MountLogEntry> { _ in }
    let connectionLost = AsyncStream<String> { _ in }
    private let lock = NSLock()
    private var moving: Set<MountAxis> = []

    /// The axes whose motors are running.
    var movingAxes: Set<MountAxis> { lock.withLock { moving } }

    /// Connects at once.
    /// - Returns: A description.
    /// - Throws: Nothing; the protocol allows it.
    func connect() async throws -> String { "Lost reply" }
    /// Does nothing.
    func disconnect() async {}
    /// Starts the axis, but reports that no answer came.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9.
    /// - Throws: `MountError.timeout`, always.
    func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        lock.withLock { _ = moving.insert(axis) }
        throw MountError.timeout("move")
    }
    /// Stops an axis.
    /// - Parameter axis: The axis.
    /// - Throws: Nothing; the protocol allows it.
    func stop(_ axis: MountAxis) async throws { lock.withLock { _ = moving.remove(axis) } }
    /// Stops both axes.
    func stopAll() async { lock.withLock { moving = [] } }
    /// Does nothing.
    /// - Throws: Nothing; the protocol allows it.
    func stopTracking() async throws {}
    /// Knows no positions.
    /// - Returns: Nothing.
    /// - Throws: Nothing; the protocol allows it.
    func positions() async throws -> [MountAxis: Double] { [:] }
    /// Does nothing.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - position: The target as a fraction of a turn.
    /// - Throws: Nothing; the protocol allows it.
    func goto(_ axis: MountAxis, position: Double) async throws {}
    /// Never slews.
    /// - Parameter axis: The axis.
    /// - Returns: Always true.
    /// - Throws: Nothing; the protocol allows it.
    func isSlewDone(_ axis: MountAxis) async throws -> Bool { true }
    /// Always answers.
    /// - Throws: Nothing; the protocol allows it.
    func ping() async throws {}
}

    /// A timed move whose answer is lost is stopped all the same.
@MainActor
@Suite struct LostReplyTests {
    @Test func aTimedMoveWhoseReplyIsLostIsStopped() async throws {
        let mount = LostReplyMount()
        let c = MountCoordinator(
            calibration: nil,
            measureStar: { StarFix(offset: Point2(100, 50), frameWidth: 960, frameHeight: 540) },
            optics: { (1, .wide) }, clock: VirtualMountClock())
        c.tuning.heartbeat = nil
        await c.connect(mount, simulated: false, stopTracking: false)
        c.calibrate()
        for _ in 0..<2000 where c.isAutomating { try await Task.sleep(for: .milliseconds(2)) }
        #expect(!c.isAutomating)
        #expect(mount.movingAxes.isEmpty, "The motor may have started, so it must be told to stop")
    }
}
