// windows/Parity/Export/Sources/ParityExport/AuxAutomationExport.swift
// Purpose:
//   Writes windows/Parity/mount/search/ (the star search places, from a verbatim copy of the internal
//   MountCoordinator.searchPlaces) and windows/Parity/mount/calibration/ (scripted calibrations,
//   recenters, searches and slews run through the real Swift MountCoordinator and SimulatedMount on a
//   VirtualMountClock with a deterministic star model), so the C# MountCoordinator can be held to the
//   Swift one: same commands in the same order at the same virtual times, same measurements, same
//   calibration and messages.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CelestronAUX
import CollimationCore
import Foundation

// MARK: Search places

/// Where to look, as view positions relative to the starting view. This is a verbatim copy of the internal
/// `MountCoordinator.searchPlaces(lastSeen:step:rings:nearEdge:)` (MountCoordinator.swift), which the exporter
/// cannot call; the C# `SearchPlaces` is tested against it. This copy is kept by hand: when Swift's
/// `searchPlaces` changes, update it here too (the calibration fixtures below, which run the real search
/// through the public API, would then show the difference).
/// - Parameters:
///   - lastSeen: The last sighting.
///   - step: Spacing of the places, pixels.
///   - rings: Square rings around the first guess.
///   - nearEdge: Whether the star was last seen near an edge.
/// - Returns: The places in the order to try.
func auxSearchPlaces(lastSeen: StarFix, step: Double, rings: Int, nearEdge: Bool) -> [Point2] {
    let minDimension = Double(min(lastSeen.frameWidth, lastSeen.frameHeight))
    let first = nearEdge && lastSeen.offset.length > 0
        ? lastSeen.offset + lastSeen.offset * (0.25 * minDimension / lastSeen.offset.length)
        : Point2.zero
    var places = nearEdge ? [first] : []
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

/// One search-places case.
struct AuxSearchFixture: Encodable {
    /// Always "search".
    let kind = "search"
    /// Case name (also the file name).
    let id: String
    /// The last sighting: offset x, y and frame width, height.
    let offsetX: Double
    /// See `offsetX`.
    let offsetY: Double
    /// Frame width in pixels.
    let width: Int
    /// Frame height in pixels.
    let height: Int
    /// Spacing in pixels.
    let step: Double
    /// Rings.
    let rings: Int
    /// Near an edge.
    let nearEdge: Bool
    /// The places as [x, y] pairs.
    let places: [[Double]]
}

/// The search-places cases: (id, offset, frame, step, rings, nearEdge).
let auxSearchCases: [(id: String, x: Double, y: Double, w: Int, h: Int, step: Double, rings: Int, nearEdge: Bool)] = [
    ("right-edge", 400, 0, 960, 540, 100, 2, true),
    ("right-middle", 400, 0, 960, 540, 100, 2, false),
    ("corner", -420, 250, 960, 540, 324, 2, true),
    ("center-edge", 0, 0, 960, 540, 324, 2, true),
    ("one-ring", 10, -260, 1280, 720, 432, 1, true),
    ("three-rings", -300, 100, 640, 480, 50.5, 3, false),
    ("no-rings", 470, 260, 960, 540, 100, 0, true),
]

// MARK: Scripted automation

/// The star the simulated mount moves, with Swift's test noise. Used on the main actor only.
@MainActor
final class AuxStarField {
    /// The star offset without noise.
    var position: Point2
    /// Counts fixes for the noise.
    private var step = 0

    /// Creates a field.
    /// - Parameter start: The starting offset.
    init(_ start: Point2) { position = start }

    /// Moves the star (the simulated mount's moveStar).
    /// - Parameter delta: The offset to add.
    func move(_ delta: Point2) { position = position + delta }

    /// Where the star is, seen or not, with noise (MountTests.swift `StarField.fix`).
    /// - Returns: The fix in a 960 x 540 frame.
    func fix() -> StarFix {
        step += 1
        let wobble = Point2(sin(Double(step) * 2.1), cos(Double(step) * 1.3)) * 0.5
        return StarFix(offset: position + wobble, frameWidth: 960, frameHeight: 540)
    }

    /// What the camera sees: nothing outside the 960 x 540 frame.
    /// - Returns: The fix, or nil.
    func visibleFix() -> StarFix? {
        guard abs(position.x) < 480, abs(position.y) < 270 else { return nil }
        return fix()
    }
}

/// Wraps the simulated mount and records every call the coordinator makes, with its virtual time.
final class AuxCommandRecorder: MountController, @unchecked Sendable {
    /// The real mount.
    private let inner: SimulatedMount
    /// The clock, for the times.
    private let clock: VirtualMountClock
    /// Guards `calls` and `times`.
    private let lock = NSLock()
    /// The calls in order.
    private var calls: [String] = []
    /// The virtual time of each call.
    private var times: [Double] = []

    /// Wraps a mount.
    /// - Parameters:
    ///   - inner: The mount.
    ///   - clock: Its clock.
    init(_ inner: SimulatedMount, clock: VirtualMountClock) {
        self.inner = inner
        self.clock = clock
    }

    /// The calls and their times so far.
    var recorded: (calls: [String], times: [Double]) { lock.withLock { (calls, times) } }

    /// Records a call.
    /// - Parameter text: The call.
    private func note(_ text: String) { lock.withLock { calls.append(text); times.append(clock.now) } }

    var log: AsyncStream<MountLogEntry> { inner.log }
    var connectionLost: AsyncStream<String> { inner.connectionLost }
    /// Notes the call and passes it on.
    /// - Returns: The simulated mount's description.
    /// - Throws: Whatever the simulated mount throws.
    func connect() async throws -> String { note("connect"); return try await inner.connect() }
    /// Notes the call and passes it on.
    func disconnect() async { note("disconnect"); await inner.disconnect() }
    /// Notes the call and passes it on.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - direction: Which way.
    ///   - rate: Hand-control rate. Valid range: 0 (stop) to 9.
    /// - Throws: Whatever the simulated mount throws.
    func move(_ axis: MountAxis, _ direction: MoveDirection, rate: Int) async throws {
        note("move \(axis.rawValue) \(direction.rawValue) \(rate)")
        try await inner.move(axis, direction, rate: rate)
    }
    /// Notes the call and passes it on.
    /// - Parameter axis: The axis.
    /// - Throws: Whatever the simulated mount throws.
    func stop(_ axis: MountAxis) async throws { note("stop \(axis.rawValue)"); try await inner.stop(axis) }
    /// Notes the call and passes it on.
    func stopAll() async { note("stopAll"); await inner.stopAll() }
    /// Notes the call and passes it on.
    /// - Throws: Whatever the simulated mount throws.
    func stopTracking() async throws { note("stopTracking"); try await inner.stopTracking() }
    /// Notes the call and passes it on.
    /// - Returns: The positions as fractions of a turn.
    /// - Throws: Whatever the simulated mount throws.
    func positions() async throws -> [MountAxis: Double] { note("positions"); return try await inner.positions() }
    /// Notes the call and passes it on.
    /// - Parameters:
    ///   - axis: The axis.
    ///   - position: The target as a fraction of a turn.
    /// - Throws: Whatever the simulated mount throws.
    func goto(_ axis: MountAxis, position: Double) async throws {
        note("goto \(axis.rawValue) \(String(format: "%.6f", position))")
        try await inner.goto(axis, position: position)
    }
    /// Notes the call and passes it on.
    /// - Parameter axis: The axis.
    /// - Returns: Whether the axis has stopped slewing.
    /// - Throws: Whatever the simulated mount throws.
    func isSlewDone(_ axis: MountAxis) async throws -> Bool { note("isSlewDone \(axis.rawValue)"); return try await inner.isSlewDone(axis) }
    /// Notes the call and passes it on.
    /// - Throws: Whatever the simulated mount throws.
    func ping() async throws { note("ping"); try await inner.ping() }
}

/// One measurement the coordinator made.
struct AuxMeasurement: Encodable {
    /// Virtual time of the measurement.
    let time: Double
    /// Offset x, absent when the star was not found.
    let x: Double?
    /// Offset y, absent when the star was not found.
    let y: Double?
}

/// A scripted automation run and everything observed.
struct AuxCalibrationFixture: Encodable {
    /// Always "calibration".
    let kind = "calibration"
    /// Script name (also the file name).
    let id: String
    /// Direction of the altitude axis in the image, degrees (azimuth is 200).
    let altitudeAngle: Double
    /// The script (see `runAuxScript` for the operations).
    let script: [String]
    /// Every controller call in order.
    let commands: [String]
    /// The virtual time of each call.
    let commandTimes: [Double]
    /// Every star measurement in order.
    let measurements: [AuxMeasurement]
    /// The calibration at the end: [azimuth x, y, altitude x, y], or absent.
    let responses: [Double]?
    /// The simulated mount's backlash in arcseconds as [azimuth, altitude]; absent when it has none and the
    /// coordinator doesn't compensate.
    let backlash: [Double]?
    /// The measured backlash in arcseconds as [azimuth, altitude], or absent.
    let measuredBacklash: [Double]?
    /// The calibration rate, or absent.
    let rate: Int?
    /// `state.isCalibrated` at the end.
    let isCalibrated: Bool
    /// `state.message` after each script operation (null when none).
    let messages: [String?]
    /// Coordinator log lines that the coordinator itself wrote ("Found the star…", "Arrived at…").
    let activityLog: [String]
    /// The star offset at the end, without noise.
    let finalStar: [Double]
}

/// The scripts: operations are `connect`, `connect-day` (with tracking turned off), `disconnect`, `calibrate`, `recenter`, `observe` (feeds what the
/// camera sees to `observe`), `move dx dy` (moves the star), `place x y` (moves the star so a fix reads x, y)
/// and `slew az alt name`. With a backlash (azimuth and altitude, arcseconds) the simulated mount has it and the
/// coordinator compensates for it.
let auxCalibrationScripts: [(id: String, altitudeAngle: Double, script: [String], backlash: [Double]?)] = [
    ("calibrate", 115, ["connect", "calibrate", "disconnect"], nil),
    ("calibrate-recenter", 115, ["connect", "calibrate", "move -180 90", "recenter", "disconnect"], nil),
    ("search-edge", 115, ["connect", "calibrate", "place 400 0", "observe", "move 300 50", "recenter", "disconnect"], nil),
    ("search-no-clue", 115, ["connect", "calibrate", "observe", "place -330 330", "recenter", "disconnect"], nil),
    ("search-gives-up", 115, ["connect", "calibrate", "place 420 0", "observe", "move 5000 5000", "recenter", "disconnect"], nil),
    ("parallel", 200, ["connect", "calibrate", "disconnect"], nil),
    ("slew", 115, ["connect", "slew 0.1 0.95 Vega", "disconnect"], nil),
    ("slew-calibrated", 115, ["connect", "calibrate", "slew 0.02 0.01 Altair", "disconnect"], nil),
    ("backlash", 115, ["connect-day", "calibrate", "move -180 90", "recenter", "move 60 -40", "recenter", "disconnect"], [300, 180]),
    ("backlash-long", 115, ["connect-day", "calibrate", "move 50 30", "recenter", "disconnect"], [900, 0]),
    ("backlash-tracking", 115, ["connect", "calibrate", "place 400 0", "observe", "move 300 50", "recenter", "disconnect"], [240, 240]),
    ("backlash-slew", 115, ["connect-day", "calibrate", "slew 0.02 0.01 Altair", "move 40 -30", "recenter", "disconnect"], [300, 300]),
]

/// Waits in real time until the coordinator is idle (virtual time is not touched).
/// - Parameter coordinator: The coordinator.
/// - Throws: When it takes longer than 20 s.
@MainActor
func auxWaitIdle(_ coordinator: MountCoordinator) async throws {
    for _ in 0..<20_000 where coordinator.isAutomating {
        try await Task.sleep(for: .milliseconds(1))
    }
    guard !coordinator.isAutomating else { throw CocoaError(.executableLoad) }
}

/// Runs one script through the real coordinator and simulated mount.
/// - Parameters:
///   - id: Script name.
///   - altitudeAngle: Altitude axis direction, degrees.
///   - script: The operations.
///   - backlash: The mount's backlash as [azimuth, altitude] in arcseconds, or nil for none and no compensation.
/// - Returns: The fixture.
/// - Throws: When an operation hangs.
@MainActor
func runAuxScript(_ id: String, altitudeAngle: Double, _ script: [String], backlash: [Double]?) async throws -> AuxCalibrationFixture {
    let clock = VirtualMountClock()
    let field = AuxStarField(Point2(150, -80))
    let mount = SimulatedMount(azimuthAngle: 200 * .pi / 180, altitudeAngle: altitudeAngle * .pi / 180,
                               backlash: backlash.map { [.azimuth: $0[0], .altitude: $0[1]] } ?? [:],
                               clock: clock, tickInterval: nil) { delta in await field.move(delta) }
    let recorder = AuxCommandRecorder(mount, clock: clock)
    var measurements: [AuxMeasurement] = []
    let coordinator = MountCoordinator(
        calibration: nil,
        measureStar: {
            await mount.sync()
            let fix = field.visibleFix()
            measurements.append(AuxMeasurement(time: clock.now, x: fix?.offset.x, y: fix?.offset.y))
            return fix
        },
        optics: { (1, .wide) },
        clock: clock
    )
    coordinator.tuning.heartbeat = nil
    coordinator.compensatesBacklash = backlash != nil
    var messages: [String?] = []
    for op in script {
        let parts = op.split(separator: " ").map(String.init)
        switch parts[0] {
        case "connect": await coordinator.connect(recorder, simulated: true, stopTracking: false)
        case "connect-day": await coordinator.connect(recorder, simulated: true, stopTracking: true)
        case "disconnect": await coordinator.disconnect()
        case "calibrate": coordinator.calibrate()
        case "recenter": coordinator.recenter()
        case "observe":
            await mount.sync()
            coordinator.observe(field.visibleFix())
        case "move": field.position = field.position + Point2(Double(parts[1]) ?? 0, Double(parts[2]) ?? 0)
        case "place":
            await mount.sync()
            field.position = field.position + (Point2(Double(parts[1]) ?? 0, Double(parts[2]) ?? 0) - field.fix().offset)
        case "slew":
            coordinator.slew(to: [.azimuth: Double(parts[1]) ?? 0, .altitude: Double(parts[2]) ?? 0], name: parts[3])
        default: fatalError("unknown automation op \(op)")
        }
        try await auxWaitIdle(coordinator)
        messages.append(coordinator.state.message)
    }
    await mount.sync()
    let responses = coordinator.calibration.map { c -> [Double] in
        let az = c.responses[.azimuth] ?? .zero, alt = c.responses[.altitude] ?? .zero
        return [az.x, az.y, alt.x, alt.y]
    }
    let own = coordinator.log.map(\.text).filter { $0.hasPrefix("Found the star") || $0.hasPrefix("Arrived at") }
    let recorded = recorder.recorded
    return AuxCalibrationFixture(id: id, altitudeAngle: altitudeAngle, script: script, commands: recorded.calls,
                                 commandTimes: recorded.times, measurements: measurements, responses: responses,
                                 backlash: backlash,
                                 measuredBacklash: coordinator.calibration?.backlash.map { b in MountAxis.allCases.compactMap { b[$0] } },
                                 rate: coordinator.calibration?.rate, isCalibrated: coordinator.state.isCalibrated,
                                 messages: messages, activityLog: own, finalStar: [field.position.x, field.position.y])
}

/// Writes `windows/Parity/mount/search/` and `windows/Parity/mount/calibration/`. Runs after `exportAux`, which
/// recreates `mount/`.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system, encoding or script errors.
@MainActor
func exportAuxAutomation(to root: URL) async throws {
    let encoder = fixtureEncoder()
    let searchDir = root.appendingPathComponent("mount/search")
    try? FileManager.default.removeItem(at: searchDir)
    try FileManager.default.createDirectory(at: searchDir, withIntermediateDirectories: true)
    var index: [String] = []
    for c in auxSearchCases {
        let fix = StarFix(offset: Point2(c.x, c.y), frameWidth: c.w, frameHeight: c.h)
        let places = auxSearchPlaces(lastSeen: fix, step: c.step, rings: c.rings, nearEdge: c.nearEdge)
        let fixture = AuxSearchFixture(id: c.id, offsetX: c.x, offsetY: c.y, width: c.w, height: c.h, step: c.step,
                                       rings: c.rings, nearEdge: c.nearEdge, places: places.map { [$0.x, $0.y] })
        try encoder.encode(fixture).fixtureWrite(to: searchDir.appendingPathComponent("\(c.id).json"))
        index.append(c.id)
    }
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: searchDir.appendingPathComponent("index.json"))
    print("mount/search: \(index.count) cases")

    let calibrationDir = root.appendingPathComponent("mount/calibration")
    try? FileManager.default.removeItem(at: calibrationDir)
    try FileManager.default.createDirectory(at: calibrationDir, withIntermediateDirectories: true)
    index = []
    for s in auxCalibrationScripts {
        let fixture = try await runAuxScript(s.id, altitudeAngle: s.altitudeAngle, s.script, backlash: s.backlash)
        try encoder.encode(fixture).fixtureWrite(to: calibrationDir.appendingPathComponent("\(s.id).json"))
        index.append(s.id)
    }
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: calibrationDir.appendingPathComponent("index.json"))
    print("mount/calibration: \(index.count) cases")
}
