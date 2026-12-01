@testable import CelestronAUX
import CollimationCore
import Foundation
import Network
import Testing

@Suite struct AUXPacketTests {
    @Test func encodesMoveCommand() {
        let p = AUXPacket(to: .azimuthMotor, .movePositive, [3])
        // len 4, src 0x20, dst 0x10, cmd 0x24, rate 3; checksum = -(04+20+10+24+03) & FF = A5
        #expect(p.bytes == [0x3B, 0x04, 0x20, 0x10, 0x24, 0x03, 0xA5])
        #expect(p.summary == "APP→AZM MOVE_POS [03]")
    }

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

    @Test func plannerUsesSlowerRateForSmallMoves() {
        let pulses = RecenterPlanner.plan(offset: Point2(4, 0), responses: responses, referenceRate: 3, maxRate: 3, minPulse: 0.3)
        #expect(!pulses.isEmpty)
        #expect(pulses.allSatisfy { $0.rate < 3 })
    }

    @Test func jogPicksAxisThatMovesStarThatWay() {
        let cal = MountCalibration(responses: responses, rate: 3, zoom: 1, lens: .wide)
        #expect(cal.isUsable)
        let right = cal.axisMove(toward: JogDirection.right.vector)
        #expect(right.0 == .azimuth && right.1 == .negative) // azimuth+ moves the star left
        let down = cal.axisMove(toward: JogDirection.down.vector)
        #expect(down.0 == .altitude && down.1 == .positive)
    }

    @Test func calibrationScalesWithZoomAndRejectsLensChange() throws {
        let cal = MountCalibration(responses: responses, rate: 3, zoom: 1, lens: .wide)
        let az = try #require(cal.responses(zoom: 2, lens: .wide)?[.azimuth])
        #expect(az == Point2(-56, -20))
        #expect(cal.responses(zoom: 1, lens: .telephoto) == nil)
    }
}

/// A minimal SkyPortal stand-in: echoes each packet (like the AUX bus) and answers as the motor.
final class FakeSkyPortal: @unchecked Sendable {
    let listener: NWListener
    private let queue = DispatchQueue(label: "FakeSkyPortal")
    private var received: [AUXPacket] = []
    private let lock = NSLock()

    var packets: [AUXPacket] {
        lock.lock()
        defer { lock.unlock() }
        return received
    }

    init() throws {
        listener = try NWListener(using: .tcp, on: .any)
    }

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

    private func receive(_ conn: NWConnection, parser: ParserBox) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 1024) { [weak self] data, _, done, error in
            guard let self else { return }
            if let data {
                for p in parser.parser.feed(data) {
                    self.lock.lock()
                    self.received.append(p)
                    self.lock.unlock()
                    var reply = AUXPacket(source: p.destination, destination: p.source, command: p.command)
                    switch AUXCommand(rawValue: p.command) {
                    case .getVersion: reply.data = [7, 11, 0x13, 0x88]
                    case .getPosition: reply.data = [0x40, 0x00, 0x00] // quarter turn
                    default: break
                    }
                    conn.send(content: Data(p.bytes + reply.bytes), completion: .idempotent)
                }
            }
            if !done, error == nil { self.receive(conn, parser: parser) }
        }
    }
}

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

    @Test func connectFailsWhenNothingListens() async {
        let mount = AUXMount(host: "127.0.0.1", port: 1, requireWiFi: false)
        await #expect(throws: MountError.self) { _ = try await mount.connect() }
    }
}

/// Calibration and recentering against the simulated mount moving the synthetic star.
@MainActor
@Suite(.serialized) struct MountAutomationTests {
    @MainActor final class Rig {
        let source: SyntheticFrameSource
        var latest: StarFix?
        var frameCount = 0
        var task: Task<Void, Never>?

        init() async throws {
            var scene = SyntheticFrameSource.Scene()
            scene.framesPerSecond = 30
            scene.starOffset = Point2(150, -80)
            source = SyntheticFrameSource(scene: scene)
            let start = try await source.start(settings: CameraSettings())
            task = Task { @MainActor [weak self] in
                for await frame in start.frames {
                    let r = RingAnalyzer.analyze(frame.image, mode: .coarse)
                    self?.latest = r.starOffsetFromFrameCenter.map {
                        StarFix(offset: $0, frameWidth: r.imageWidth, frameHeight: r.imageHeight)
                    }
                    self?.frameCount += 1
                }
            }
        }

        /// The second frame analyzed after this call (the first may have been rendered before it).
        func measure() async -> StarFix? {
            let start = frameCount
            for _ in 0..<200 {
                try? await Task.sleep(for: .milliseconds(10))
                if frameCount >= start + 2 { return latest }
            }
            return nil
        }
    }

    @Test(.timeLimit(.minutes(1))) func calibratesThenRecenters() async throws {
        let rig = try await Rig()
        let source = rig.source
        let mount = SimulatedMount(azimuthAngle: 200 * .pi / 180, altitudeAngle: 115 * .pi / 180) { delta in
            await source.moveStar(by: delta)
        }
        let coordinator = MountCoordinator(calibration: nil, measureStar: { await rig.measure() }, optics: { (1, .wide) })
        coordinator.tuning.settle = 0.1
        await coordinator.connect(mount, simulated: true, stopTracking: false)
        #expect(coordinator.state.connection.isConnected)

        coordinator.calibrate()
        while coordinator.state.activity != .idle || !coordinator.state.isCalibrated {
            try await Task.sleep(for: .milliseconds(100))
            if coordinator.state.activity == .idle, coordinator.state.message != nil, !coordinator.state.isCalibrated { break }
        }
        #expect(coordinator.state.isCalibrated, "\(coordinator.state.message ?? "")")
        let cal = try #require(coordinator.calibration)
        // Simulated: rate 3 = 120"/s × 0.25 px/" = 30 px/s along 200° and 115°.
        let az = try #require(cal.responses[.azimuth])
        #expect(abs(az.length - 30) < 4, "\(az.length)")
        #expect(abs(atan2(az.y, az.x) * 180 / .pi - (-160)) < 6)

        // Calibration finishes by recentering.
        let fix = try #require(await rig.measure())
        #expect(fix.offset.length <= 0.04 * 540 + 3)

        // Jogging moves the star in the screen direction asked for.
        let before = try #require(await rig.measure())
        for _ in 0..<6 {
            coordinator.jog(.right)
            try await Task.sleep(for: .milliseconds(200))
        }
        coordinator.jog(nil)
        try await Task.sleep(for: .milliseconds(200))
        let after = try #require(await rig.measure())
        let moved = after.offset - before.offset
        #expect(moved.x > 15 && abs(moved.y) < moved.x * 0.4)

        // Move the star well off center and recenter.
        await source.moveStar(by: Point2(-180, 90))
        coordinator.recenter()
        try await Task.sleep(for: .milliseconds(100))
        while coordinator.state.activity != .idle { try await Task.sleep(for: .milliseconds(100)) }
        #expect(coordinator.state.message == nil)
        let end = try #require(await rig.measure())
        #expect(end.offset.length <= 0.04 * 540 + 3)
        await coordinator.disconnect()
        rig.task?.cancel()
    }

    @Test(.timeLimit(.minutes(1))) func jogStopsWithoutRefresh() async throws {
        let rig = try await Rig()
        let source = rig.source
        let mount = SimulatedMount { delta in await source.moveStar(by: delta) }
        let coordinator = MountCoordinator(calibration: nil, measureStar: { await rig.measure() }, optics: { (1, .wide) })
        await coordinator.connect(mount, simulated: true, stopTracking: false)
        coordinator.jog(.up) // never refreshed, never released
        try await Task.sleep(for: .seconds(1.2))
        #expect(coordinator.state.activity == .idle)
        let a = try #require(await rig.measure())
        try await Task.sleep(for: .milliseconds(400))
        let b = try #require(await rig.measure())
        #expect((b.offset - a.offset).length < 3) // stopped (allowing for seeing jitter)
        await coordinator.disconnect()
        rig.task?.cancel()
    }
}
