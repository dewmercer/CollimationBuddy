// windows/Parity/Export/Sources/ParityExport/SimExport.swift
// Purpose:
//   Writes windows/Parity/sim/: scripted sessions run through the real Swift SimulatedMount on a
//   VirtualMountClock (no ticker, recording moveStar), recording after each step the cumulative star
//   offset, the axis positions, the goto-done flags and the new log texts, so the C# SimulatedMount can
//   be held to the Swift one.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CelestronAUX
import CollimationCore
import Foundation

/// One scripted action. Only the fields an action uses are set.
struct SimStep: Encodable {
    /// connect, disconnect, move, stop, stopAll, goto, advance, sync, setGotoSpeed.
    let op: String
    /// "azimuth" or "altitude" for move, stop and goto.
    var axis: String?
    /// 1 or -1 for move.
    var direction: Int?
    /// Hand-control rate 0...9 for move.
    var rate: Int?
    /// Fraction of a turn for goto.
    var position: Double?
    /// Seconds for advance, or arcsec/s for setGotoSpeed.
    var value: Double?
}

/// What was observed after one step.
struct SimObservation: Encodable {
    /// The step just run.
    let step: SimStep
    /// Cumulative star offset passed to moveStar, x.
    let starX: Double
    /// Cumulative star offset passed to moveStar, y.
    let starY: Double
    /// How many times moveStar has been called so far.
    let calls: Int
    /// `positions()` as [azimuth, altitude] after a command step while connected, else absent.
    let positions: [Double]?
    /// `isSlewDone` as [azimuth, altitude] while connected, else absent.
    let slewDone: [Bool]?
    /// The log texts the step added, in order.
    let log: [String]
}

/// One script and everything observed.
struct SimFixture: Encodable {
    /// Always "sim".
    let kind = "sim"
    /// Script name (also the file name).
    let id: String
    /// The backlash of both axes in arcseconds, absent when there is none.
    let backlash: Double?
    /// The observations, one per step.
    let observations: [SimObservation]
}

/// Collects what moveStar was given.
actor SimStarRecorder {
    /// Sum of the offsets, x.
    private(set) var x = 0.0
    /// Sum of the offsets, y.
    private(set) var y = 0.0
    /// Number of calls.
    private(set) var calls = 0

    /// Adds an offset.
    /// - Parameter delta: The offset passed to moveStar.
    func add(_ delta: Point2) {
        x += delta.x
        y += delta.y
        calls += 1
    }
}

/// Builds a step.
/// - Parameters:
///   - op: The action.
///   - axis: Axis name, if any.
///   - dir: Direction: 1 or -1, if any.
///   - rate: Rate, if any.
///   - pos: Goto target as a fraction of a turn, if any. Valid range: 0 up to 1.
///   - value: Seconds or speed, if any.
/// - Returns: The step.
func simStep(_ op: String, _ axis: String? = nil, dir: Int? = nil, rate: Int? = nil, pos: Double? = nil, value: Double? = nil) -> SimStep {
    SimStep(op: op, axis: axis, direction: dir, rate: rate, position: pos, value: value)
}

/// The scripts, in a fixed order.
let simScripts: [(id: String, steps: [SimStep])] = [
    ("jog-az-plus", [simStep("connect"), simStep("move", "azimuth", dir: 1, rate: 5), simStep("advance", value: 2),
                     simStep("stop", "azimuth"), simStep("advance", value: 1), simStep("sync")]),
    ("jog-alt-minus", [simStep("connect"), simStep("move", "altitude", dir: -1, rate: 3), simStep("advance", value: 1.5),
                       simStep("stop", "altitude"), simStep("disconnect")]),
    ("reverse", [simStep("connect"), simStep("move", "azimuth", dir: 1, rate: 4), simStep("advance", value: 1),
                 simStep("move", "azimuth", dir: -1, rate: 4), simStep("advance", value: 2.5),
                 simStep("stop", "azimuth"), simStep("advance", value: 1), simStep("sync")]),
    ("negative-wrap", [simStep("connect"), simStep("move", "azimuth", dir: -1, rate: 9), simStep("advance", value: 0.25),
                       simStep("stop", "azimuth"), simStep("move", "altitude", dir: -1, rate: 8), simStep("advance", value: 7),
                       simStep("stopAll")]),
    ("goto-across-boundary", [simStep("connect"), simStep("goto", "azimuth", pos: 0.98), simStep("advance", value: 1),
                              simStep("advance", value: 1), simStep("goto", "azimuth", pos: 0.02), simStep("advance", value: 1),
                              simStep("advance", value: 2), simStep("goto", "altitude", pos: 0.5), simStep("advance", value: 30),
                              simStep("advance", value: 40), simStep("sync")]),
    ("partial-goto-stop", [simStep("connect"), simStep("setGotoSpeed", value: 1000), simStep("goto", "altitude", pos: 0.25),
                           simStep("advance", value: 100), simStep("stopAll"), simStep("advance", value: 100), simStep("sync")]),
    ("mixed", [simStep("connect"), simStep("move", "azimuth", dir: 1, rate: 6), simStep("advance", value: 0.5),
               simStep("move", "altitude", dir: -1, rate: 7), simStep("advance", value: 0.75),
               simStep("goto", "azimuth", pos: 0.1), simStep("advance", value: 1),
               simStep("move", "azimuth", dir: -1, rate: 2), simStep("advance", value: 3),
               simStep("stop", "altitude"), simStep("advance", value: 0.1), simStep("stopAll"), simStep("disconnect")]),
    ("backlash", [simStep("connect"), simStep("move", "azimuth", dir: 1, rate: 3), simStep("advance", value: 1),
                  simStep("sync"), simStep("advance", value: 4), simStep("move", "azimuth", dir: -1, rate: 3),
                  simStep("advance", value: 2), simStep("stop", "azimuth"), simStep("goto", "altitude", pos: 0.001),
                  simStep("advance", value: 1), simStep("move", "azimuth", dir: -1, rate: 3), simStep("advance", value: 1),
                  simStep("stopAll"), simStep("sync")]),
]

/// The backlash of both axes in arcseconds for the scripts that have one, by script name.
let simBacklash: [String: Double] = ["backlash": 300]

/// Runs one script through the real SimulatedMount.
/// - Parameters:
///   - id: Script name.
///   - steps: The actions.
/// - Returns: The observations.
/// - Throws: A mount error (a script bug).
func runSimScript(_ id: String, _ steps: [SimStep]) async throws -> SimFixture {
    let clock = VirtualMountClock()
    let recorder = SimStarRecorder()
    let slack = simBacklash[id]
    let mount = SimulatedMount(backlash: slack.map { [.azimuth: $0, .altitude: $0] } ?? [:], clock: clock, tickInterval: nil) { delta in await recorder.add(delta) }
    var logIterator = mount.log.makeAsyncIterator()
    var connected = false
    var out: [SimObservation] = []
    for step in steps {
        let axis: MountAxis = step.axis == "altitude" ? .altitude : .azimuth
        var logCount = 0
        switch step.op {
        case "connect": _ = try await mount.connect(); connected = true; logCount = 1
        case "disconnect": await mount.disconnect(); connected = false; logCount = 1
        case "move":
            try await mount.move(axis, step.direction == -1 ? .negative : .positive, rate: step.rate ?? 0); logCount = 1
        case "stop": try await mount.stop(axis); logCount = 1
        case "stopAll": await mount.stopAll(); logCount = 1
        case "goto": try await mount.goto(axis, position: step.position ?? 0); logCount = 1
        case "advance": clock.advance(step.value ?? 0)
        case "sync": await mount.sync()
        case "setGotoSpeed": await mount.setGotoSpeed(step.value ?? 0)
        default: fatalError("unknown sim op \(step.op)")
        }
        var texts: [String] = []
        for _ in 0..<logCount {
            guard let entry = await logIterator.next() else { fatalError("log ended") }
            texts.append(entry.text)
        }
        let star = (x: await recorder.x, y: await recorder.y, calls: await recorder.calls)
        var positions: [Double]?
        var done: [Bool]?
        // Time-only steps are not queried: positions() and isSlewDone() would sync, and the next command
        // must be the one that integrates the elapsed time.
        if connected && step.op != "advance" {
            let p = try await mount.positions()
            positions = [p[.azimuth] ?? 0, p[.altitude] ?? 0]
            done = [try await mount.isSlewDone(.azimuth), try await mount.isSlewDone(.altitude)]
        }
        out.append(SimObservation(step: step, starX: star.x, starY: star.y, calls: star.calls,
                                  positions: positions, slewDone: done, log: texts))
    }
    return SimFixture(id: id, backlash: slack, observations: out)
}

/// Writes `windows/Parity/sim/`.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system, encoding or script errors.
func exportSim(to root: URL) async throws {
    let dir = root.appendingPathComponent("sim")
    try? FileManager.default.removeItem(at: dir)
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var index: [String] = []
    for script in simScripts {
        let fixture = try await runSimScript(script.id, script.steps)
        try encoder.encode(fixture).fixtureWrite(to: dir.appendingPathComponent("\(script.id).json"))
        index.append(script.id)
    }
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("sim: \(index.count) cases")
}
