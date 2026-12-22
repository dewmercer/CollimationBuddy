// Packages/CollimationKit/Sources/CelestronAUX/AUXPacket.swift
//
// Purpose:
//   The packets of Celestron's AUX bus: devices, commands, checksums, and a parser that finds
//   packets in a stream of bytes.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// Devices on the Celestron AUX bus.
public enum AUXDevice: UInt8, Sendable, CaseIterable {
    case mainBoard = 0x01
    case handControl = 0x04
    case nexstarHC = 0x0D
    case azimuthMotor = 0x10
    case altitudeMotor = 0x11
    /// Source address used by apps (this one).
    case app = 0x20
    case gps = 0xB0
    case wifi = 0xB5
    case unknown = 0xFF

    /// The device with an address.
    /// - Parameter byte: The address on the bus; one that isn't known gives `unknown`.
    public init(byte: UInt8) { self = AUXDevice(rawValue: byte) ?? .unknown }

    public var name: String {
        switch self {
        case .mainBoard: "MAIN"
        case .handControl: "HC"
        case .nexstarHC: "NSHC"
        case .azimuthMotor: "AZM"
        case .altitudeMotor: "ALT"
        case .app: "APP"
        case .gps: "GPS"
        case .wifi: "WIFI"
        case .unknown: "?"
        }
    }
}

/// Motor-controller commands used by Collimation Buddy.
public enum AUXCommand: UInt8, Sendable {
    case getPosition = 0x01
    case gotoFast = 0x02
    case setPositiveGuideRate = 0x06
    case setNegativeGuideRate = 0x07
    case moveSwitchCheck = 0x13 // slew done
    case movePositive = 0x24
    case moveNegative = 0x25
    case getVersion = 0xFE

    public var name: String {
        switch self {
        case .getPosition: "GET_POSITION"
        case .gotoFast: "GOTO_FAST"
        case .setPositiveGuideRate: "SET_POS_GUIDERATE"
        case .setNegativeGuideRate: "SET_NEG_GUIDERATE"
        case .moveSwitchCheck: "SLEW_DONE"
        case .movePositive: "MOVE_POS"
        case .moveNegative: "MOVE_NEG"
        case .getVersion: "GET_VER"
        }
    }
}

/// `0x3B, len, src, dst, cmd, data…, checksum` where `len = 3 + data.count` and the checksum
/// is the two's complement of the sum of the bytes from `len` through the last data byte.
public struct AUXPacket: Sendable, Equatable {
    public var source: UInt8
    public var destination: UInt8
    public var command: UInt8
    public var data: [UInt8]

    /// The byte every packet starts with.
    public static let preamble: UInt8 = 0x3B

    /// A packet from raw values.
    /// - Parameters:
    ///   - source: Address of the sender.
    ///   - destination: Address of the receiver.
    ///   - command: The command's number.
    ///   - data: The bytes after the command.
    public init(source: UInt8, destination: UInt8, command: UInt8, data: [UInt8] = []) {
        self.source = source
        self.destination = destination
        self.command = command
        self.data = data
    }

    /// A packet from known devices and commands.
    /// - Parameters:
    ///   - from: The sender; normally this app.
    ///   - to: The receiver.
    ///   - command: The command.
    ///   - data: The bytes after the command.
    public init(from: AUXDevice = .app, to: AUXDevice, _ command: AUXCommand, _ data: [UInt8] = []) {
        self.init(source: from.rawValue, destination: to.rawValue, command: command.rawValue, data: data)
    }

    public var bytes: [UInt8] {
        let body = [UInt8(3 + data.count), source, destination, command] + data
        return [Self.preamble] + body + [Self.checksum(body)]
    }

    /// The checksum of a packet: the two's complement of the sum of its bytes.
    /// - Parameter body: Everything between the preamble and the checksum.
    /// - Returns: The checksum byte.
    static func checksum(_ body: [UInt8]) -> UInt8 {
        let sum = body.reduce(0) { $0 &+ Int($1) }
        return UInt8((-sum) & 0xFF)
    }

    /// "APP→AZM MOVE_POS [03]"
    public var summary: String {
        let cmd = AUXCommand(rawValue: command)?.name ?? String(format: "0x%02X", command)
        let d = data.isEmpty ? "" : " [" + data.map { String(format: "%02X", $0) }.joined(separator: " ") + "]"
        return "\(AUXDevice(byte: source).name)→\(AUXDevice(byte: destination).name) \(cmd)\(d)"
    }
}

/// Extracts packets from a byte stream, resynchronizing on garbage or bad checksums.
public struct AUXParser: Sendable {
    private var buffer: [UInt8] = []

    /// A parser with nothing received yet.
    public init() {}

    /// Takes newly received bytes and returns the packets they complete. Bytes that belong to no valid
    /// packet are skipped.
    /// - Parameter bytes: The next bytes of the stream, in any portions.
    /// - Returns: The complete packets, in order; empty when none is complete yet.
    public mutating func feed(_ bytes: some Sequence<UInt8>) -> [AUXPacket] {
        buffer.append(contentsOf: bytes)
        var out: [AUXPacket] = []
        while true {
            guard let start = buffer.firstIndex(of: AUXPacket.preamble) else {
                buffer.removeAll()
                break
            }
            if start > 0 { buffer.removeFirst(start) }
            guard buffer.count >= 2 else { break }
            if let packet = Self.packet(at: 0, in: buffer) {
                out.append(packet.packet)
                buffer.removeFirst(packet.length)
                continue
            }
            let len = Int(buffer[1])
            if (Self.lengthRange).contains(len), buffer.count < len + 3 {
                // Incomplete. A stray 0x3B can look like a long packet and stall the stream, so
                // skip ahead if a complete, valid packet starts further on.
                if let next = buffer.indices.dropFirst().first(where: {
                    buffer[$0] == AUXPacket.preamble && Self.packet(at: $0, in: buffer) != nil
                }) {
                    buffer.removeFirst(next)
                    continue
                }
                break
            }
            buffer.removeFirst() // not a real packet start; look for the next preamble
        }
        return out
    }

    /// AUX packets carry at most a few data bytes.
    static let lengthRange = 3...24

    /// A complete packet with a valid checksum starting at `i`.
    /// - Parameters:
    ///   - i: Where to look. Valid range: 0 up to the buffer's length.
    ///   - buffer: The bytes received.
    /// - Returns: The packet and its length in bytes, or nil when there is no complete, valid packet at
    ///   `i`.
    static func packet(at i: Int, in buffer: [UInt8]) -> (packet: AUXPacket, length: Int)? {
        guard buffer.count >= i + 2, buffer[i] == AUXPacket.preamble else { return nil }
        let len = Int(buffer[i + 1])
        guard lengthRange.contains(len) else { return nil }
        let total = len + 3
        guard buffer.count >= i + total else { return nil }
        let body = Array(buffer[(i + 1)..<(i + total - 1)])
        guard AUXPacket.checksum(body) == buffer[i + total - 1] else { return nil }
        return (AUXPacket(source: body[1], destination: body[2], command: body[3], data: Array(body[4...])), total)
    }
}

extension AUXDevice {
    /// The motor that turns an axis.
    /// - Parameter axis: The axis.
    public init(axis: MountAxis) {
        self = axis == .azimuth ? .azimuthMotor : .altitudeMotor
    }
}
