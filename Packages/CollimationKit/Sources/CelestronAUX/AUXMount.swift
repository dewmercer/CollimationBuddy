// Packages/CollimationKit/Sources/CelestronAUX/AUXMount.swift
//
// Purpose:
//   A Celestron mount reached over WiFi through a SkyPortal module: opens the TCP connection, sends
//   one AUX request at a time and matches each reply to its request.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation
import Network

/// Drives a Celestron mount through the SkyPortal WiFi module (AUX bus over TCP).
///
/// Requests are sent one at a time; each waits for the matching reply from the motor
/// (the module also echoes our own packets back, which are skipped).
public actor AUXMount: MountController {
    public nonisolated let log: AsyncStream<MountLogEntry>
    private let logContinuation: AsyncStream<MountLogEntry>.Continuation
    public nonisolated let connectionLost: AsyncStream<String>
    private let lostContinuation: AsyncStream<String>.Continuation
    /// Heartbeat requests are kept out of the protocol log.
    private var quiet = false

    private let host: String
    private let port: UInt16
    private let queue = DispatchQueue(label: "AUXMount")
    private var connection: NWConnection?
    private var parser = AUXParser()
    private var logID = 0

    private struct Pending {
        let id: Int
        let from: UInt8
        let command: UInt8
        let continuation: CheckedContinuation<AUXPacket, Error>
    }
    private var pending: Pending?
    private var requestID = 0
    /// One request on the bus at a time.
    private var busy = false
    private var waiters: [CheckedContinuation<Void, Never>] = []
    /// The source and command of a request that timed out: its reply may still come, and the
    /// protocol has no request IDs, so the next such reply is dropped rather than taken as the
    /// answer to a newer request. At worst that newer request times out too.
    private var staleReply: (from: UInt8, command: UInt8)?
    /// Whether a late reply was dropped as stale while the current request was waiting. If one was,
    /// that request's own timeout does not mark its reply stale again: otherwise a mount that went
    /// quiet and came back would have every later request with the same source and command
    /// swallowed as "stale" and time out, until the next reconnect.
    private var droppedStaleThisRequest = false
    private let requireWiFi: Bool

    /// - Parameter requireWiFi: SkyPortal has no internet, so never fall back to cellular.
    ///   Tests against a local fake turn this off.
    /// - Parameter host: The module's address.
    /// - Parameter port: Its TCP port. Valid range: 1 to 65535.
    public init(host: String = CelestronAUX.defaultHost, port: UInt16 = CelestronAUX.defaultPort, requireWiFi: Bool = true) {
        self.host = host
        self.port = port
        self.requireWiFi = requireWiFi
        (log, logContinuation) = AsyncStream.makeStream(of: MountLogEntry.self, bufferingPolicy: .bufferingNewest(500))
        (connectionLost, lostContinuation) = AsyncStream.makeStream(of: String.self, bufferingPolicy: .bufferingNewest(4))
    }

    // MARK: Connection

    /// Connects to the module and asks both motors for their firmware version, to check that they answer.
    /// - Returns: The firmware versions, for display.
    /// - Throws: `MountError.connectionFailed` when the module can't be reached; `MountError.timeout` or
    ///   `MountError.notConnected` when a motor doesn't answer.
    public func connect() async throws -> String {
        await disconnect()
        note(.info, "Connecting to \(host):\(port)…")
        let params = NWParameters.tcp
        if requireWiFi { params.requiredInterfaceType = .wifi }
        let conn = NWConnection(host: NWEndpoint.Host(host), port: NWEndpoint.Port(rawValue: port)!, using: params)
        connection = conn
        parser = AUXParser() // no half packet from the last connection
        staleReply = nil

        // Bytes arrive on the network queue; an AsyncStream keeps them in order for the actor.
        let (bytes, bytesContinuation) = AsyncStream.makeStream(of: Data.self)
        Task { [weak self] in
            for await chunk in bytes { await self?.ingest(chunk, from: conn) }
            await self?.connectionEnded(conn)
        }

        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, Error>) in
            let once = OnceFlag()
            conn.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    if once.set() { cont.resume() }
                case .failed(let e), .waiting(let e):
                    if once.set() { cont.resume(throwing: MountError.connectionFailed(e.localizedDescription)) } else { bytesContinuation.finish() }
                case .cancelled:
                    if once.set() { cont.resume(throwing: MountError.connectionFailed("cancelled")) }
                    bytesContinuation.finish()
                default: break
                }
            }
            conn.start(queue: queue)
            queue.asyncAfter(deadline: .now() + 6) {
                if once.set() {
                    conn.cancel()
                    cont.resume(throwing: MountError.connectionFailed("timed out. Is this iPhone joined to the SkyPortal WiFi?"))
                }
            }
        }
        Self.receive(on: conn, into: bytesContinuation)
        note(.info, "TCP connected")

        let azm = try await version(of: .azimuthMotor)
        let alt = try await version(of: .altitudeMotor)
        let description = "AZM \(azm), ALT \(alt)"
        note(.info, "Motors: \(description)")
        return description
    }

    /// Closes the connection; a request still waiting for its reply fails with `MountError.notConnected`.
    public func disconnect() async {
        guard let conn = connection else { return }
        connection = nil
        conn.cancel()
        failPending(MountError.notConnected)
        note(.info, "Disconnected")
    }

    /// The byte stream ended: if this is still the current connection, it dropped by itself.
    /// - Parameter conn: The connection whose stream ended.
    private func connectionEnded(_ conn: NWConnection) {
        guard connection === conn else { return } // disconnect() or a newer connection
        connection = nil
        conn.cancel()
        failPending(MountError.notConnected)
        note(.error, "Connection lost")
        lostContinuation.yield("The SkyPortal connection closed.")
    }

    /// Keeps reading from a connection, passing the bytes on until it ends.
    /// - Parameters:
    ///   - conn: The connection to read.
    ///   - sink: Gets the bytes in order; finished when the connection ends or fails.
    private nonisolated static func receive(on conn: NWConnection, into sink: AsyncStream<Data>.Continuation) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 4096) { data, _, isComplete, error in
            if let data, !data.isEmpty { sink.yield(data) }
            if isComplete || error != nil {
                sink.finish()
                return
            }
            receive(on: conn, into: sink)
        }
    }

    // MARK: MountController

    /// Starts moving an axis, or stops it with rate 0.
    /// - Parameters:
    ///   - axis: The axis to move.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9; other values are clamped.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when the motor doesn't confirm; it may
    ///   be moving all the same.
    public func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        let cmd: AUXCommand = direction == .positive ? .movePositive : .moveNegative
        _ = try await request(AUXPacket(to: AUXDevice(axis: axis), cmd, [UInt8(rate.clamped(to: 0...9))]))
    }

    /// Stops an axis.
    /// - Parameter axis: The axis to stop.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when the motor doesn't confirm.
    public func stop(_ axis: MountAxis) async throws {
        try await move(axis, .positive, rate: 0)
    }

    /// Stops both axes. A failure is only logged.
    public func stopAll() async {
        // Both stops are queued at once so no other request can get between them.
        async let az: Void = stopLoggingFailure(.azimuth)
        async let alt: Void = stopLoggingFailure(.altitude)
        _ = await (az, alt)
    }

    /// Stops an axis and logs a failure instead of throwing it.
    /// - Parameter axis: The axis to stop.
    private func stopLoggingFailure(_ axis: MountAxis) async {
        do { try await stop(axis) } catch { note(.error, "Stop \(axis.shortName) failed: \(error.localizedDescription)") }
    }

    /// Sets the guide rate of both axes to zero, which turns tracking off.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when a motor doesn't confirm.
    public func stopTracking() async throws {
        for axis in MountAxis.allCases {
            _ = try await request(AUXPacket(to: AUXDevice(axis: axis), .setPositiveGuideRate, [0, 0, 0]))
        }
    }

    /// Asks both motors for their position.
    /// - Returns: The positions as fractions of a turn, 0 up to but not including 1. An axis whose reply is
    ///   too short is left out.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when a motor doesn't answer.
    public func positions() async throws -> [MountAxis: Double] {
        var out: [MountAxis: Double] = [:]
        for axis in MountAxis.allCases {
            let reply = try await request(AUXPacket(to: AUXDevice(axis: axis), .getPosition))
            guard reply.data.count >= 3 else { continue }
            let raw = Int(reply.data[0]) << 16 | Int(reply.data[1]) << 8 | Int(reply.data[2])
            out[axis] = Double(raw) / Double(1 << 24)
        }
        return out
    }

    /// Starts turning an axis to a position at full speed, and returns at once.
    /// - Parameters:
    ///   - axis: The axis to turn.
    ///   - position: The target as a fraction of a turn; whole turns are dropped.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when the motor doesn't confirm.
    public func goto(_ axis: MountAxis, position: Double) async throws {
        _ = try await request(AUXPacket(to: AUXDevice(axis: axis), .gotoFast, Self.positionBytes(position)))
    }

    /// The motor answers 0xFF when its goto is finished, 0x00 while it is still moving.
    /// - Parameter axis: The axis to ask about.
    /// - Returns: True when the axis is no longer slewing, or when the reply is empty.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when the motor doesn't answer.
    public func isSlewDone(_ axis: MountAxis) async throws -> Bool {
        let reply = try await request(AUXPacket(to: AUXDevice(axis: axis), .moveSwitchCheck), quiet: true)
        return reply.data.first.map { $0 != 0 } ?? true
    }

    /// A fraction of a turn as the motor's 24-bit position.
    /// - Parameter fraction: Any finite number of turns; whole turns are dropped.
    /// - Returns: Three bytes, most significant first.
    static func positionBytes(_ fraction: Double) -> [UInt8] {
        var f = fraction.truncatingRemainder(dividingBy: 1)
        if f < 0 { f += 1 }
        let raw = Int((f * Double(1 << 24)).rounded()) & 0xFF_FFFF
        return [UInt8(raw >> 16), UInt8((raw >> 8) & 0xFF), UInt8(raw & 0xFF)]
    }

    /// Checks that the mount still answers, by asking the azimuth motor for its version.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when it doesn't answer.
    public func ping() async throws {
        _ = try await request(AUXPacket(to: .azimuthMotor, .getVersion), timeout: 2, quiet: true)
    }

    /// Asks a motor for its firmware version.
    /// - Parameter device: The motor.
    /// - Returns: The version, such as "7.11.5100", or "?" when the reply is too short.
    /// - Throws: `MountError.notConnected` or `MountError.timeout` when the motor doesn't answer.
    private func version(of device: AUXDevice) async throws -> String {
        let reply = try await request(AUXPacket(to: device, .getVersion))
        let d = reply.data
        switch d.count {
        case 0, 1: return "?"
        case 2, 3: return "\(d[0]).\(d[1])"
        default: return "\(d[0]).\(d[1]).\(Int(d[2]) << 8 | Int(d[3]))"
        }
    }

    // MARK: Requests

    /// Sends a packet and waits for the motor's reply, one request at a time.
    /// - Parameters:
    ///   - packet: The request.
    ///   - timeout: Seconds to wait for the reply. Valid range: above 0.
    ///   - quiet: Keeps the request and its reply out of the log; errors are still logged.
    /// - Returns: The motor's reply.
    /// - Throws: `MountError.notConnected` without a connection, `MountError.timeout` when no reply comes
    ///   in time.
    func request(_ packet: AUXPacket, timeout: Double = 1.5, quiet: Bool = false) async throws -> AUXPacket {
        if busy {
            await withCheckedContinuation { waiters.append($0) }
        } else {
            busy = true
        }
        self.quiet = quiet // the bus is ours: only this request's traffic is affected
        defer {
            self.quiet = false
            if waiters.isEmpty { busy = false } else { waiters.removeFirst().resume() }
        }
        return try await send(packet, timeout: timeout)
    }

    /// Sends a packet and waits for its reply. Only `request` calls it, once the bus is free.
    /// - Parameters:
    ///   - packet: The request.
    ///   - timeout: Seconds to wait for the reply. Valid range: above 0.
    /// - Returns: The motor's reply.
    /// - Throws: `MountError.notConnected` without a connection, `MountError.timeout` when no reply comes
    ///   in time.
    private func send(_ packet: AUXPacket, timeout: Double) async throws -> AUXPacket {
        guard let conn = connection else { throw MountError.notConnected }
        requestID += 1
        let id = requestID
        note(.sent, packet.summary)
        droppedStaleThisRequest = false
        return try await withCheckedThrowingContinuation { cont in
            pending = Pending(id: id, from: packet.destination, command: packet.command, continuation: cont)
            conn.send(content: Data(packet.bytes), completion: .contentProcessed { _ in })
            Task { [weak self] in
                try? await Task.sleep(for: .seconds(timeout))
                await self?.expire(id, packet.summary)
            }
        }
    }

    /// Fails a request whose time is up; does nothing when it was answered meanwhile.
    /// - Parameters:
    ///   - id: The request's number.
    ///   - what: Which request it was, for the log and the error.
    private func expire(_ id: Int, _ what: String) {
        guard let p = pending, p.id == id else { return }
        pending = nil
        if !droppedStaleThisRequest { staleReply = (p.from, p.command) }
        note(.error, "Timeout: \(what)")
        p.continuation.resume(throwing: MountError.timeout(what))
    }

    /// Fails the request that is waiting for a reply, if there is one.
    /// - Parameter error: What to fail it with.
    private func failPending(_ error: Error) {
        guard let p = pending else { return }
        pending = nil
        p.continuation.resume(throwing: error)
    }

    /// Parses bytes from the mount and answers the pending request with its reply.
    /// - Parameters:
    ///   - data: Bytes as received.
    ///   - conn: The connection they came from; bytes from an older connection are ignored.
    private func ingest(_ data: Data, from conn: NWConnection) {
        guard connection === conn else { return }
        for packet in parser.feed(data) {
            if packet.source == AUXDevice.app.rawValue {
                note(.echo, packet.summary)
                continue
            }
            note(.received, packet.summary)
            guard packet.destination == AUXDevice.app.rawValue else { continue } // an answer to the hand control
            if let stale = staleReply, packet.source == stale.from, packet.command == stale.command {
                staleReply = nil // the late reply to a request that already timed out
                droppedStaleThisRequest = true
                continue
            }
            if let p = pending, packet.source == p.from, packet.command == p.command {
                pending = nil
                p.continuation.resume(returning: packet)
            }
        }
    }

    /// Adds a line to the log. While a quiet request runs, only errors are added.
    /// - Parameters:
    ///   - kind: The kind of line.
    ///   - text: The line.
    private func note(_ kind: MountLogEntry.Kind, _ text: String) {
        if quiet, kind != .error { return }
        logID += 1
        logContinuation.yield(MountLogEntry(id: logID, kind: kind, text: text))
    }
}

/// Thread-safe "first caller wins" flag for one-shot continuations.
final class OnceFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var done = false

    /// Returns true for the first caller only.
    /// - Returns: True for the first call, false for every later one.
    func set() -> Bool {
        lock.lock()
        defer { lock.unlock() }
        if done { return false }
        done = true
        return true
    }
}
