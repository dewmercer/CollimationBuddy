// windows/Parity/Export/Sources/ParityExport/AuxExport.swift
// Purpose:
//   Writes windows/Parity/mount/: AUX packet encodings and summaries, parser runs over split, corrupted and
//   interleaved streams, and the 24-bit motor position encoding, so the C# AuxPacket, AuxParser and
//   AuxPositions can be held to the Swift CelestronAUX code.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CelestronAUX
import Foundation

/// One packet as fixtures record it.
struct AuxPacketRow: Encodable {
    /// Source address, 0...255.
    let source: Int
    /// Destination address, 0...255.
    let destination: Int
    /// Command byte, 0...255.
    let command: Int
    /// Data bytes, each 0...255.
    let data: [Int]
    /// `AUXPacket.bytes`.
    let bytes: [Int]
    /// `AUXPacket.summary`.
    let summary: String

    /// Records a packet.
    /// - Parameter p: The packet.
    init(_ p: AUXPacket) {
        source = Int(p.source); destination = Int(p.destination); command = Int(p.command)
        data = p.data.map(Int.init); bytes = p.bytes.map(Int.init); summary = p.summary
    }
}

/// The `packets` fixture file.
struct AuxPacketsFixture: Encodable {
    /// Always "packets".
    let kind = "packets"
    /// `CelestronAUX.defaultHost`.
    let defaultHost = CelestronAUX.defaultHost
    /// `CelestronAUX.defaultPort`.
    let defaultPort = Int(CelestronAUX.defaultPort)
    /// Every device byte used with `AUXDevice(byte:)` and its name.
    let devices: [AuxDeviceRow]
    /// Every command and device combination plus unknown values.
    let rows: [AuxPacketRow]
}

/// A device byte and what `AUXDevice(byte:)` makes of it.
struct AuxDeviceRow: Encodable {
    /// The input byte.
    let byte: Int
    /// `AUXDevice(byte:).rawValue`.
    let resolved: Int
    /// `AUXDevice(byte:).name`.
    let name: String
}

/// One parser run: chunks fed in order and every packet that came out.
struct AuxParserRun: Encodable {
    /// Run name.
    let name: String
    /// The input chunks, in order; each byte 0...255.
    let chunks: [[Int]]
    /// Packets returned across all `feed` calls, in order.
    let packets: [AuxPacketRow]
}

/// The `parser` fixture file.
struct AuxParserFixture: Encodable {
    /// Always "parser".
    let kind = "parser"
    /// The runs.
    let runs: [AuxParserRun]
}

/// One `positionBytes` input and result.
struct AuxPositionRow: Encodable {
    /// The fraction of a turn (finite).
    let fraction: Double
    /// The three bytes.
    let bytes: [Int]
}

/// The `positions` fixture file.
struct AuxPositionsFixture: Encodable {
    /// Always "positions".
    let kind = "positions"
    /// One row per fraction.
    let rows: [AuxPositionRow]
}

/// A fraction of a turn as the motor's 24-bit position. This is a verbatim copy of the internal
/// `AUXMount.positionBytes` (AUXMount.swift), which the exporter cannot call; the C#
/// `AuxPositions.PositionBytes` is tested against it. Only finite fractions may be passed
/// (`Int(NaN)` traps in Swift).
/// - Parameter fraction: A finite fraction of a turn.
/// - Returns: Three bytes, most significant first.
func auxPositionBytes(_ fraction: Double) -> [UInt8] {
    var f = fraction.truncatingRemainder(dividingBy: 1)
    if f < 0 { f += 1 }
    let raw = Int((f * Double(1 << 24)).rounded()) & 0xFF_FFFF
    return [UInt8(raw >> 16), UInt8((raw >> 8) & 0xFF), UInt8(raw & 0xFF)]
}

/// Feeds chunks to a fresh parser and records the result.
/// - Parameters:
///   - name: Run name.
///   - chunks: The chunks to feed in order.
/// - Returns: The run.
func auxRun(_ name: String, _ chunks: [[UInt8]]) -> AuxParserRun {
    var parser = AUXParser()
    var out: [AUXPacket] = []
    for c in chunks { out += parser.feed(c) }
    return AuxParserRun(name: name, chunks: chunks.map { $0.map(Int.init) }, packets: out.map(AuxPacketRow.init))
}

/// Splits a stream into chunks of a fixed size.
/// - Parameters:
///   - stream: The bytes.
///   - size: Chunk size, at least 1.
/// - Returns: The chunks.
func auxChunks(_ stream: [UInt8], _ size: Int) -> [[UInt8]] {
    stride(from: 0, to: stream.count, by: size).map { Array(stream[$0..<min($0 + size, stream.count)]) }
}

/// Builds the packet rows.
/// - Returns: The fixture.
func auxPacketsFixture() -> AuxPacketsFixture {
    let devices: [AUXDevice] = AUXDevice.allCases
    let commands: [AUXCommand] = [.getPosition, .gotoFast, .setPositiveGuideRate, .setNegativeGuideRate,
                                  .moveSwitchCheck, .movePositive, .moveNegative, .getVersion]
    let payloads: [[UInt8]] = [[], [0x00], [0x03], [0xFF, 0x80], [0x01, 0x02, 0x03], [0x3B, 0x3B, 0x3B]]
    var rows: [AuxPacketRow] = []
    for d in devices {
        for c in commands {
            for p in payloads { rows.append(AuxPacketRow(AUXPacket(to: d, c, p))) }
        }
    }
    for from in devices {
        rows.append(AuxPacketRow(AUXPacket(from: from, to: .azimuthMotor, .getVersion)))
    }
    // Unknown commands and devices through the raw initialiser.
    rows.append(AuxPacketRow(AUXPacket(source: 0x99, destination: 0x42, command: 0x7F, data: [0x0A, 0xBC])))
    rows.append(AuxPacketRow(AUXPacket(source: 0x00, destination: 0xFF, command: 0x00)))
    rows.append(AuxPacketRow(AUXPacket(source: 0x10, destination: 0x20, command: 0xFE, data: [7, 11, 0x13, 0x88])))
    rows.append(AuxPacketRow(AUXPacket(source: 0xFF, destination: 0xFF, command: 0xFF, data: Array(repeating: 0xFF, count: 21))))
    let deviceRows = (0...255).map { b in
        let d = AUXDevice(byte: UInt8(b))
        return AuxDeviceRow(byte: b, resolved: Int(d.rawValue), name: d.name)
    }
    return AuxPacketsFixture(devices: deviceRows, rows: rows)
}

/// Builds the parser runs.
/// - Returns: The fixture.
func auxParserFixture() -> AuxParserFixture {
    let a = AUXPacket(source: 0x10, destination: 0x20, command: 0xFE, data: [7, 11, 0x13, 0x88])
    let b = AUXPacket(to: .altitudeMotor, .moveNegative, [9])
    let c = AUXPacket(to: .azimuthMotor, .getPosition)
    var corrupt = c.bytes
    corrupt[corrupt.count - 1] ^= 0xFF
    let swiftTest: [UInt8] = [0x00, 0x3B] + corrupt + a.bytes + [0x55] + b.bytes
    var runs: [AuxParserRun] = []
    runs.append(auxRun("swift-test-stream-by-3", auxChunks(swiftTest, 3)))
    runs.append(auxRun("swift-test-stream-whole", [swiftTest]))
    runs.append(auxRun("swift-test-stream-by-1", auxChunks(swiftTest, 1)))
    runs.append(auxRun("empty", [[]]))
    runs.append(auxRun("no-chunks", []))
    runs.append(auxRun("garbage-only", [[0x00, 0x01, 0x02, 0xFF, 0x55]]))
    runs.append(auxRun("lone-preamble", [[0x3B]]))
    runs.append(auxRun("repeated-preamble", [[0x3B, 0x3B, 0x3B, 0x3B]]))
    runs.append(auxRun("half-packet", [Array(a.bytes.dropLast(3))]))
    runs.append(auxRun("half-packet-completed", [Array(a.bytes.prefix(4)), Array(a.bytes.dropFirst(4))]))
    runs.append(auxRun("length-0", [[0x3B, 0x00, 0x00, 0x00]] + [b.bytes]))
    runs.append(auxRun("length-255", [[0x3B, 0xFF, 0x20, 0x10, 0x01]] + [b.bytes]))
    runs.append(auxRun("length-2", [[0x3B, 0x02, 0x20, 0x10]] + [b.bytes]))
    runs.append(auxRun("length-25", [[0x3B, 0x19] + Array(repeating: 0, count: 30)] + [b.bytes]))
    runs.append(auxRun("length-24-valid", [AUXPacket(source: 1, destination: 2, command: 3, data: Array(repeating: 0x11, count: 21)).bytes]))
    runs.append(auxRun("wrong-checksum", [corrupt, b.bytes]))
    runs.append(auxRun("stray-preamble-before-valid", [[0x3B, 0x10] + b.bytes + a.bytes]))
    runs.append(auxRun("stray-preamble-stalls-then-skips", [[0x3B, 0x18], b.bytes, a.bytes]))
    runs.append(auxRun("stray-preamble-incomplete-waits", [[0x3B, 0x18, 0x01, 0x02]]))
    runs.append(auxRun("back-to-back", [a.bytes + b.bytes + c.bytes]))
    runs.append(auxRun("interleaved-garbage", [[0x3B] + b.bytes + [0x00, 0x3B, 0x3B] + c.bytes + [0x3B, 0x04] + a.bytes]))
    runs.append(auxRun("interleaved-split-by-2", auxChunks([0x3B, 0x3B] + b.bytes + [0xAA] + a.bytes + [0x3B] + c.bytes, 2)))
    runs.append(auxRun("embedded-preamble-in-data", [AUXPacket(to: .azimuthMotor, .gotoFast, [0x3B, 0x3B, 0x3B]).bytes]))
    runs.append(auxRun("truncated-then-new-packet", [Array(a.bytes.prefix(6)), b.bytes, c.bytes]))
    return AuxParserFixture(runs: runs)
}

/// Builds the position encodings.
/// - Returns: The fixture.
func auxPositionsFixture() -> AuxPositionsFixture {
    let fractions: [Double] = [
        0, 0.5, 0.25, 0.75, 1, 1.0 / 3, 2.0 / 3, 0.123456789, 0.999999, 0.99999997, 0.999999970,
        1 - 1.0 / Double(1 << 25), 1 - 1.0 / Double(1 << 24), 1 - 0.5 / Double(1 << 24),
        1 - 0.4 / Double(1 << 24), 1.0 / Double(1 << 24), 0.5 / Double(1 << 24), 0.4 / Double(1 << 24),
        1.5, 2, 2.25, 17.125, 1234.5678, -0.25, -0.5, -1, -1.75, -0.000000001, -0.0, -1e-9, -1e-12,
        -0.99999999, -123.456, 1e-9, 1e6 + 0.3
    ]
    return AuxPositionsFixture(rows: fractions.map { AuxPositionRow(fraction: $0, bytes: auxPositionBytes($0).map(Int.init)) })
}

/// Writes `windows/Parity/mount/`.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportAux(to root: URL) throws {
    let dir = root.appendingPathComponent("mount")
    // Only the top-level mount/*.json files are this exporter's: mount/search and mount/calibration belong to
    // exportAuxAutomation, and removeStaleFixtures sweeps stale files out of those subfolders.
    let fm = FileManager.default
    for name in (try? fm.contentsOfDirectory(atPath: dir.path)) ?? [] where name.hasSuffix(".json") {
        try fm.removeItem(at: dir.appendingPathComponent(name))
    }
    try fm.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var index: [String] = []
    /// Writes a fixture and adds it to the index.
    func write<T: Encodable>(_ id: String, _ value: T) throws {
        try encoder.encode(value).fixtureWrite(to: dir.appendingPathComponent("\(id).json"))
        index.append(id)
    }
    try write("packets", auxPacketsFixture())
    try write("parser", auxParserFixture())
    try write("positions", auxPositionsFixture())
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("mount: \(index.count) cases")
}
