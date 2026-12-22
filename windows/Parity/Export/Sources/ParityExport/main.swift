// windows/Parity/Export/Sources/ParityExport/main.swift
// Purpose:
//   Renders deterministic star frames with StarRenderer, analyses them with RingAnalyzer
//   and writes cases.json, inputs/<id>.pgm and expected/<id>.json for the C# parity tests.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CollimationCore
import Foundation

/// One parity case: its id, analysis mode and the frame to analyse.
struct ParityCase {
    /// File-name stem and case id.
    let id: String
    /// Analysis mode used for the case.
    let mode: AnalysisMode
    /// The rendered input frame.
    let image: LumaImage
}

/// Builds a coarse-mode Defocused setup at the compact 320x240 size.
/// - Parameter tweak: Closure adjusting the settings further.
/// - Returns: The rendered frame.
func coarse(_ tweak: (inout StarRenderer.Defocused) -> Void = { _ in }) -> LumaImage {
    var s = StarRenderer.Defocused()
    s.width = 320
    s.height = 240
    s.center = Point2(159.5, 119.5)
    s.outerRadius = 60
    s.innerRadius = 22
    tweak(&s)
    return StarRenderer.render(s)
}

/// Builds a fine-mode NearFocus setup.
/// - Parameter tweak: Closure adjusting the settings.
/// - Returns: The rendered frame.
func fine(_ tweak: (inout StarRenderer.NearFocus) -> Void = { _ in }) -> LumaImage {
    var s = StarRenderer.NearFocus()
    tweak(&s)
    return StarRenderer.render(s)
}

/// All cases to export, in a fixed order.
let cases: [ParityCase] = [
    ParityCase(id: "coarse-collimated", mode: .coarse, image: coarse()),
    ParityCase(id: "coarse-offset-right", mode: .coarse, image: coarse { $0.shadowOffset = Point2(5, 0) }),
    ParityCase(id: "coarse-offset-diagonal", mode: .coarse, image: coarse {
        $0.shadowOffset = Point2(-4, 4)
        $0.thinSideBrightening = 0.3
    }),
    ParityCase(id: "coarse-noisy", mode: .coarse, image: coarse {
        $0.noise = 12
        $0.seed = 7
    }),
    ParityCase(id: "coarse-downscaled", mode: .coarse, image: StarRenderer.render(StarRenderer.Defocused()).downscaled(by: 2)),
    ParityCase(id: "coarse-saturated", mode: .coarse, image: coarse {
        $0.background = 12
        $0.brightness = 255
        $0.noise = 20
    }),
    ParityCase(id: "coarse-no-star", mode: .coarse, image: coarse { $0.brightness = 0 }),
    ParityCase(id: "coarse-near-edge", mode: .coarse, image: coarse { $0.center = Point2(40, 119.5) }),
    ParityCase(id: "fine-symmetric", mode: .fine, image: fine()),
    ParityCase(id: "fine-asymmetric", mode: .fine, image: fine {
        $0.asymmetry = 0.4
        $0.asymmetryAngle = 1.0
    }),
    ParityCase(id: "fine-no-star", mode: .fine, image: fine {
        $0.coreBrightness = 0
        $0.ringBrightness = 0
    })
]

/// Encodes an image as binary PGM (P5).
/// - Parameter image: Frame to encode.
/// - Returns: The file bytes.
func pgm(_ image: LumaImage) -> Data {
    var data = Data("P5\n\(image.width) \(image.height)\n255\n".utf8)
    data.append(contentsOf: image.pixels)
    return data
}

/// Writes the analyser fixtures (cases.json, inputs/, expected/) under the given directory.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportAnalysis(to root: URL) throws {
    let fm = FileManager.default
    let inputs = root.appendingPathComponent("inputs")
    let expected = root.appendingPathComponent("expected")
    try fm.createDirectory(at: inputs, withIntermediateDirectories: true)
    try fm.createDirectory(at: expected, withIntermediateDirectories: true)
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.sortedKeys, .prettyPrinted]
    var index: [[String: String]] = []
    for c in cases {
        try pgm(c.image).fixtureWrite(to: inputs.appendingPathComponent("\(c.id).pgm"))
        let result = RingAnalyzer.analyze(c.image, mode: c.mode)
        try encoder.encode(result).fixtureWrite(to: expected.appendingPathComponent("\(c.id).json"))
        index.append(["id": c.id, "mode": c.mode.rawValue])
        print("\(c.id): quality=\(result.quality.rawValue) usable=\(result.isUsable)")
    }
    let indexData = try encoder.encode(index)
    try indexData.fixtureWrite(to: root.appendingPathComponent("cases.json"))
}

// MARK: - Seeing

/// A JSON encoder with stable output for fixtures: sorted keys, pretty printed.
/// - Returns: The encoder.
func fixtureEncoder() -> JSONEncoder {
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.sortedKeys, .prettyPrinted]
    return encoder
}

/// Builds a fine-mode AnalysisResult whose error vector is `v` (asymmetry = |v|, angle = atan2).
///
/// AnalysisResult has no public initialiser, so the result is decoded from JSON.
/// - Parameters:
///   - v: Error vector in asymmetry units.
///   - quality: Quality flag raw value (0 = none, 16 = poorFit).
/// - Returns: The decoded result.
func seeingFine(_ v: Point2, quality: Int = 0) -> AnalysisResult {
    let json = """
    {"mode":"fine","quality":\(quality),"imageWidth":100,"imageHeight":100,"background":10,"peak":200,
     "starCenter":{"x":50,"y":50},"starRadius":5,"saturatedFraction":0,
     "fine":{"coreCenter":{"x":50,"y":50},"coreRadius":3,"annulusInner":5,"annulusOuter":15,
             "asymmetry":\(v.length),"asymmetryAngle":\(atan2(v.y, v.x)),"sectorProfile":[]}}
    """
    // Force-try is fine: the literal above is always valid JSON for AnalysisResult.
    // swiftlint:disable:next force_try
    return try! JSONDecoder().decode(AnalysisResult.self, from: Data(json.utf8))
}

/// One sample of a seeing sequence.
struct SeeingSample {
    /// Frame time in seconds.
    let time: Double
    /// The frame's analysis result.
    let result: AnalysisResult
}

/// Feeds fine frames at 10 fps: `base` plus Gaussian scatter per axis.
/// - Parameters:
///   - count: Number of frames.
///   - sigma: Scatter for frame i (per axis, in asymmetry units).
///   - seed: SplitMix64 seed.
/// - Returns: The samples.
func seeingFrames(count: Int, seed: UInt64, sigma: (Int) -> Double) -> [SeeingSample] {
    var rng = SplitMix64(seed: seed)
    return (0..<count).map { i in
        let s = sigma(i)
        let v = Point2(0.03, 0.01) + Point2(rng.nextGaussian(), rng.nextGaussian()) * s
        return SeeingSample(time: Double(i) / 10, result: seeingFine(v))
    }
}

/// A named seeing sequence and the monitor settings it runs with.
struct SeeingCase {
    /// File-name stem and case id.
    let id: String
    /// Monitor capacity.
    let capacity: Int
    /// Monitor minimum samples.
    let minimumSamples: Int
    /// Monitor maximum gap in seconds.
    let maxGap: Double
    /// Threshold passed to `reading(threshold:)` after each sample.
    let threshold: Double
    /// The frames in order.
    let samples: [SeeingSample]
}

/// The seeing sequences to export, in a fixed order.
/// - Returns: The cases (steady good, steady poor, oscillating, too few, and a mixed one).
func seeingCases() -> [SeeingCase] {
    let fine = 0.05 // Fine-mode collimation threshold.
    // Scatter that alternates between a ratio below and above the good/fair boundary.
    let oscillating = seeingFrames(count: 120, seed: 11) { i in (i / 20).isMultiple(of: 2) ? 0.47 * fine : 0.62 * fine }
    // Hand-built mix: a gap, an unusable frame and a rendered coarse frame that restarts the monitor.
    var mixed = seeingFrames(count: 30, seed: 5) { _ in 0.3 * fine }
    mixed.append(SeeingSample(time: 3.05, result: seeingFine(Point2(1, 1), quality: 16)))
    mixed.append(contentsOf: seeingFrames(count: 15, seed: 6) { _ in 0.3 * fine }.map {
        SeeingSample(time: $0.time + 9, result: $0.result) // after a gap longer than maxGap
    })
    for i in 0..<15 {
        let shifted = coarse { $0.shadowOffset = Point2(Double(i % 3), 0) }
        mixed.append(SeeingSample(time: 20 + Double(i) / 10, result: RingAnalyzer.analyze(shifted, mode: .coarse)))
    }
    return [
        SeeingCase(id: "steady-good", capacity: 40, minimumSamples: 12, maxGap: 1.5, threshold: fine,
                   samples: seeingFrames(count: 60, seed: 7) { _ in 0.2 * fine }),
        SeeingCase(id: "steady-poor", capacity: 40, minimumSamples: 12, maxGap: 1.5, threshold: fine,
                   samples: seeingFrames(count: 60, seed: 8) { _ in 2.0 * fine }),
        SeeingCase(id: "oscillating", capacity: 12, minimumSamples: 6, maxGap: 1.5, threshold: fine, samples: oscillating),
        SeeingCase(id: "too-few-samples", capacity: 40, minimumSamples: 12, maxGap: 1.5, threshold: fine,
                   samples: seeingFrames(count: 8, seed: 9) { _ in 0.2 * fine }),
        SeeingCase(id: "mixed", capacity: 40, minimumSamples: 12, maxGap: 1.5, threshold: fine, samples: mixed)
    ]
}

/// Writes windows/Parity/seeing/index.json and one <id>.json per case. Each case file holds the monitor
/// settings, every sample (time and AnalysisResult) and the Swift reading after each sample (null until enough data).
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportSeeing(to root: URL) throws {
    let dir = root.appendingPathComponent("seeing")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var index: [String] = []
    for c in seeingCases() {
        var monitor = SeeingMonitor(capacity: c.capacity, minimumSamples: c.minimumSamples, maxGap: c.maxGap)
        var samples: [[String: AnyEncodable]] = []
        var ratings: [String] = []
        for s in c.samples {
            monitor.add(s.result, time: s.time)
            let reading = monitor.reading(threshold: c.threshold)
            samples.append(["time": AnyEncodable(s.time), "result": AnyEncodable(s.result),
                            "reading": AnyEncodable(reading)])
            if let reading { ratings.append(reading.rating.rawValue) }
        }
        let file: [String: AnyEncodable] = [
            "id": AnyEncodable(c.id), "capacity": AnyEncodable(c.capacity),
            "minimumSamples": AnyEncodable(c.minimumSamples), "maxGap": AnyEncodable(c.maxGap),
            "threshold": AnyEncodable(c.threshold), "samples": AnyEncodable(samples)
        ]
        try encoder.encode(file).fixtureWrite(to: dir.appendingPathComponent("\(c.id).json"))
        index.append(c.id)
        print("seeing \(c.id): \(c.samples.count) samples, readings \(Set(ratings).sorted())")
    }
    try encoder.encode(index).fixtureWrite(to: dir.appendingPathComponent("index.json"))
}

/// Type-erased Encodable so heterogeneous fixture dictionaries can be encoded; nil encodes as nothing (key omitted).
struct AnyEncodable: Encodable {
    /// The wrapped encoding closure.
    private let encodeValue: (Encoder) throws -> Void

    /// Wraps a value.
    /// - Parameter value: The value to encode.
    init<T: Encodable>(_ value: T) { encodeValue = { try value.encode(to: $0) } }

    /// Wraps an optional value; nil encodes as JSON null.
    /// - Parameter value: The optional value.
    init<T: Encodable>(_ value: T?) {
        encodeValue = { encoder in
            if let value { try value.encode(to: encoder) } else {
                var c = encoder.singleValueContainer()
                try c.encodeNil()
            }
        }
    }

    /// Encodes the wrapped value.
    /// - Parameter encoder: The encoder.
    /// - Throws: Whatever the wrapped value throws.
    func encode(to encoder: Encoder) throws { try encodeValue(encoder) }
}

// MARK: - Guidance

/// A ScrewCalibration encoded with its responses in screw order, so the fixture is deterministic.
/// Swift's own encoding writes the flat array in hash order, which changes from run to run; the shape
/// (`{"date", "mode", "responses": [k1, v1, ...]}`) is the same.
struct SortedCalibration: Encodable {
    /// The calibration to encode.
    let calibration: ScrewCalibration
    /// When false, the date is left out (calibrator results are dated "now", which is not deterministic).
    var includeDate = true

    /// Coding keys of ScrewCalibration.
    enum CodingKeys: String, CodingKey { case mode, responses, date }

    /// Encodes mode, responses (sorted by screw) and, if wanted, the date.
    /// - Parameter encoder: The encoder.
    /// - Throws: Encoding errors.
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(calibration.mode, forKey: .mode)
        if includeDate { try c.encode(calibration.date, forKey: .date) }
        var r = c.nestedUnkeyedContainer(forKey: .responses)
        for id in ScrewID.allCases {
            guard let v = calibration.responses[id] else { continue }
            try r.encode(id)
            try r.encode(v)
        }
    }
}

/// One guidance fixture file: its id and its JSON body.
typealias GuidanceFixture = (id: String, body: [String: AnyEncodable])

/// The fixed date used for fixture calibrations (the Swift reference date).
let guidanceDate = Date(timeIntervalSinceReferenceDate: 0)

/// Responses 120 degrees apart (like GuidanceTests.calibration), rotated by `rotationDeg`.
/// - Parameters:
///   - mode: Analysis mode of the calibration.
///   - rotationDeg: Direction of screw A's response, degrees.
///   - magnitude: Response length per full turn.
/// - Returns: The calibration, dated at the reference date.
func ringCalibration(_ mode: AnalysisMode = .coarse, rotationDeg: Double = 30, magnitude: Double = 0.25) -> ScrewCalibration {
    var r: [ScrewID: Point2] = [:]
    for (k, id) in ScrewID.allCases.enumerated() {
        let a = (rotationDeg + Double(k) * 120) * .pi / 180
        r[id] = Point2(cos(a), sin(a)) * magnitude
    }
    return ScrewCalibration(mode: mode, responses: r, date: guidanceDate)
}

/// Builds a RollingEstimator.Estimate (its initialiser is internal, so it is decoded from JSON).
/// - Parameters:
///   - error: Error metric.
///   - sampleCount: Samples behind the estimate.
///   - vector: Median vector.
///   - mode: Analysis mode.
/// - Returns: The estimate.
func estimate(_ error: Double, sampleCount: Int = 10, vector: Point2 = .zero, mode: AnalysisMode = .coarse) -> RollingEstimator.Estimate {
    let json = """
    {"mode":"\(mode.rawValue)","vector":{"x":\(vector.x),"y":\(vector.y)},"error":\(error),"radius":100,"confidence":1,"sampleCount":\(sampleCount)}
    """
    // Force-try is fine: the literal above is always valid JSON for Estimate.
    // swiftlint:disable:next force_try
    return try! JSONDecoder().decode(RollingEstimator.Estimate.self, from: Data(json.utf8))
}

/// A coarse frame series analysed with RingAnalyzer: one rendered frame per (offset, seed).
/// - Parameters:
///   - offsets: Shadow offset of each frame, pixels.
///   - firstSeed: Noise seed of the first frame; later frames count up.
///   - tweak: Extra renderer settings.
/// - Returns: The analysis results in order.
func coarseResults(_ offsets: [Point2], firstSeed: UInt64 = 1,
                   _ tweak: (inout StarRenderer.Defocused) -> Void = { _ in }) -> [AnalysisResult] {
    offsets.enumerated().map { i, o in
        RingAnalyzer.analyze(coarse {
            $0.shadowOffset = o
            $0.seed = firstSeed + UInt64(i)
            tweak(&$0)
        }, mode: .coarse)
    }
}

/// One guidance pipeline: frames in, guidance out after each frame (as LocalSession's updateGuidance and
/// makeGuidance compose RollingEstimator, CollimationDetector and GuidanceSolver outside calibration).
struct PipelineCase {
    /// File-name stem and case id.
    let id: String
    /// Analysis mode.
    let mode: AnalysisMode
    /// Collimation tolerance.
    let tolerance: CollimationTolerance
    /// Calibration for `mode`; nil when not calibrated.
    let calibration: ScrewCalibration?
    /// Analysis results in order.
    let results: [AnalysisResult]
    /// Seconds between frames.
    var interval = 0.5
    /// Estimator capacity.
    var capacity = 15
    /// Detector hold time, seconds.
    var holdSeconds = 3.0
    /// Detector release factor.
    var releaseFactor = 1.3
}

/// The pipeline cases, in a fixed order.
/// - Returns: Collimated (then released), each screw direction, each tolerance, fine, saturated, no star, star lost and uncalibrated.
func pipelineCases() -> [PipelineCase] {
    let cal = ringCalibration()
    let radius = 60.0 // outerRadius of the coarse frames
    // Collimated for 12 frames, then pushed well out so the detector releases.
    let collimated = Array(repeating: Point2.zero, count: 12) + Array(repeating: Point2(3, 0), count: 12)
    var cases = [PipelineCase(id: "pipeline-collimated-then-released", mode: .coarse, tolerance: .standard, calibration: cal,
                              results: coarseResults(collimated))]
    // An error that one screw alone cancels: -response * 0.3 turns, in pixels.
    for (k, id) in ScrewID.allCases.enumerated() {
        let offset = cal.responses[id]! * (-0.3 * radius)
        cases.append(PipelineCase(id: "pipeline-offset-screw-\(id.rawValue)", mode: .coarse, tolerance: .standard, calibration: cal,
                                  results: coarseResults(Array(repeating: offset, count: 10), firstSeed: 20 + UInt64(k) * 10)))
    }
    // A small error between the strict and standard thresholds.
    let small = coarseResults(Array(repeating: Point2(0.6, 0.45), count: 14), firstSeed: 60)
    for t in CollimationTolerance.allCases {
        cases.append(PipelineCase(id: "pipeline-tolerance-\(t.rawValue)", mode: .coarse, tolerance: t, calibration: cal, results: small))
    }
    let fineResults = (0..<12).map { i in
        RingAnalyzer.analyze(fine {
            $0.asymmetry = 0.3
            $0.asymmetryAngle = 2.0
            $0.seed = 80 + UInt64(i)
        }, mode: .fine)
    }
    cases.append(PipelineCase(id: "pipeline-fine", mode: .fine, tolerance: .relaxed,
                              calibration: ringCalibration(.fine, rotationDeg: 10, magnitude: 0.8), results: fineResults))
    cases.append(PipelineCase(id: "pipeline-saturated", mode: .coarse, tolerance: .standard, calibration: cal,
                              results: coarseResults(Array(repeating: .zero, count: 8), firstSeed: 100) {
                                  $0.background = 12
                                  $0.brightness = 255
                                  $0.noise = 20
                              }))
    cases.append(PipelineCase(id: "pipeline-no-star", mode: .coarse, tolerance: .standard, calibration: cal,
                              results: coarseResults(Array(repeating: .zero, count: 8), firstSeed: 110) { $0.brightness = 0 }))
    // Collimated for 2.5 s, then the star is gone: the old reading must not count for the rest of the hold time.
    cases.append(PipelineCase(id: "pipeline-star-lost", mode: .coarse, tolerance: .standard, calibration: cal,
                              results: coarseResults(Array(repeating: .zero, count: 6), firstSeed: 130)
                                  + coarseResults(Array(repeating: .zero, count: 17), firstSeed: 140) { $0.brightness = 0 }))
    cases.append(PipelineCase(id: "pipeline-uncalibrated", mode: .coarse, tolerance: .standard, calibration: nil,
                              results: coarseResults(Array(repeating: Point2(4, -2), count: 8), firstSeed: 120)))
    return cases
}

/// Runs one pipeline and returns its fixture.
/// - Parameter c: The case.
/// - Returns: Inputs and, after each frame, the estimate, error vector, threshold, detector output, instructions with
///   their texts, and the GuidanceState.
func runPipeline(_ c: PipelineCase) -> GuidanceFixture {
    var est = RollingEstimator(capacity: c.capacity)
    var det = CollimationDetector(holdSeconds: c.holdSeconds, releaseFactor: c.releaseFactor)
    let threshold = CollimationThresholds.threshold(for: c.mode, tolerance: c.tolerance)
    var steps: [[String: AnyEncodable]] = []
    var summary: [String] = []
    for (i, result) in c.results.enumerated() {
        let time = Double(i) * c.interval
        est.add(result)
        let e = est.estimate
        let became = det.update(estimate: e, threshold: threshold, time: time, measured: result.isUsable)
        var g = GuidanceState(mode: c.mode, isCalibrated: c.calibration != nil, calibrationStep: ScrewCalibrator.step(for: c.mode))
        g.isCollimated = det.isCollimated
        if !g.isCollimated, let cal = c.calibration, let e, e.mode == c.mode, e.sampleCount >= 5 {
            g.instructions = GuidanceSolver.solve(error: GuidanceSolver.errorVector(e), calibration: cal)
        }
        steps.append([
            "time": AnyEncodable(time), "result": AnyEncodable(result), "estimate": AnyEncodable(e),
            "errorVector": AnyEncodable(e.map(GuidanceSolver.errorVector)), "became": AnyEncodable(became),
            "isCollimated": AnyEncodable(det.isCollimated), "instructions": AnyEncodable(g.instructions),
            "amountTexts": AnyEncodable(g.instructions.map(\.amountText)),
            "spokenTexts": AnyEncodable(g.instructions.map { ScrewInstruction.spokenTurns($0.turns) }),
            "state": AnyEncodable(g)
        ])
        summary.append(g.isCollimated ? "C" : g.instructions.map { "\($0.screw.rawValue)\($0.amountText)" }.joined(separator: "+"))
    }
    print("guidance \(c.id): \(summary.joined(separator: " "))")
    return (c.id, [
        "id": AnyEncodable(c.id), "kind": AnyEncodable("pipeline"), "mode": AnyEncodable(c.mode),
        "tolerance": AnyEncodable(c.tolerance), "calibration": AnyEncodable(c.calibration.map { SortedCalibration(calibration: $0) }),
        "capacity": AnyEncodable(c.capacity), "holdSeconds": AnyEncodable(c.holdSeconds),
        "releaseFactor": AnyEncodable(c.releaseFactor), "threshold": AnyEncodable(threshold), "steps": AnyEncodable(steps)
    ])
}

/// One calibration wizard action.
enum CalibrationAction {
    /// Record a stable measurement of the error vector.
    case record(Point2)
    /// Record the error vector of the estimate from these frames (fed to a fresh estimator).
    case recordFrames([AnalysisResult])
    /// The user confirms the turn.
    case confirm
}

/// Runs the calibration wizard over a list of actions.
/// - Parameters:
///   - id: Case id.
///   - mode: Calibration mode.
///   - actions: The actions in order.
/// - Returns: The fixture: the actions and, after each, the phase, the result (mode and responses) and the GuidanceState.
func runCalibration(id: String, mode: AnalysisMode, actions: [CalibrationAction]) -> GuidanceFixture {
    var cal = ScrewCalibrator(mode: mode)
    var steps: [[String: AnyEncodable]] = []
    for action in actions {
        var step: [String: AnyEncodable] = [:]
        switch action {
        case .record(let v):
            step["action"] = AnyEncodable("record")
            step["vector"] = AnyEncodable(v)
            cal.record(v)
        case .recordFrames(let results):
            var est = RollingEstimator(capacity: results.count)
            results.forEach { est.add($0) }
            // A frame series that gives no estimate records nothing (as LocalSession waits).
            let v = est.estimate.map(GuidanceSolver.errorVector)
            step["action"] = AnyEncodable("recordFrames")
            step["results"] = AnyEncodable(results)
            step["vector"] = AnyEncodable(v)
            if let v { cal.record(v) }
        case .confirm:
            step["action"] = AnyEncodable("confirm")
            cal.confirmTurn()
        }
        var g = GuidanceState(mode: mode, isCalibrated: cal.result != nil, calibrationStep: ScrewCalibrator.step(for: mode))
        g.calibrationPhase = cal.phase
        step["phase"] = AnyEncodable(cal.phase)
        step["result"] = AnyEncodable(cal.result.map { SortedCalibration(calibration: $0, includeDate: false) })
        step["state"] = AnyEncodable(g)
        steps.append(step)
    }
    print("guidance \(id): \(cal.phase) result=\(cal.result != nil)")
    return (id, ["id": AnyEncodable(id), "kind": AnyEncodable("calibrate"), "mode": AnyEncodable(mode), "steps": AnyEncodable(steps)])
}

/// Wizard actions that turn each screw by one step of `truth` (vectors given directly).
/// - Parameters:
///   - start: Error vector before calibration.
///   - deltas: The change of the error vector produced by each screw's step, in screw order.
/// - Returns: Baseline record, then confirm and record per screw.
func calibrationActions(start: Point2, deltas: [Point2]) -> [CalibrationAction] {
    var v = start
    var actions: [CalibrationAction] = [.record(v)]
    for d in deltas {
        v = v + d
        actions += [.confirm, .record(v)]
    }
    return actions
}

/// The calibration wizard cases, in a fixed order.
/// - Returns: Coarse and fine successes (with ignored out-of-phase calls), no change, parallel and rendered frames.
func calibrationCases() -> [GuidanceFixture] {
    let coarseTruth = ringCalibration(rotationDeg: 75, magnitude: 0.2)
    let coarseStep = ScrewCalibrator.step(for: .coarse)
    var coarseActions: [CalibrationAction] = [.confirm] // ignored: not awaiting a turn
    coarseActions += calibrationActions(start: Point2(0.06, -0.02),
                                        deltas: ScrewID.allCases.map { coarseTruth.responses[$0]! * coarseStep })
    coarseActions.insert(.record(Point2(9, 9)), at: 2) // ignored: awaiting a turn
    coarseActions.append(.record(Point2(1, 1)))        // ignored: finished
    let fineTruth = ringCalibration(.fine, rotationDeg: 10, magnitude: 0.8)
    let fineStep = ScrewCalibrator.step(for: .fine)
    let fineActions = calibrationActions(start: Point2(-0.1, 0.05),
                                         deltas: ScrewID.allCases.map { fineTruth.responses[$0]! * fineStep })
    // Screw B moves the pattern less than the minimum; later actions are ignored.
    let noChange = calibrationActions(start: Point2(0.05, 0), deltas: [Point2(0.01, 0), Point2(0.003, 0.002), Point2(0, 0.01)])
    let parallel = calibrationActions(start: .zero, deltas: [Point2(1, 0), Point2(2, 0), Point2(0.5, 0)].map { $0 * coarseStep })
    // Rendered frames: each screw step moves the shadow by response * step * outer radius pixels.
    let renderTruth = ringCalibration()
    var offset = Point2(4, 2)
    var seed: UInt64 = 200
    /// Eight frames' results with the present offset, each time with new noise.
    func frames() -> [AnalysisResult] {
        defer { seed += 8 }
        return coarseResults(Array(repeating: offset, count: 8), firstSeed: seed)
    }
    var rendered: [CalibrationAction] = [.recordFrames(frames())]
    for id in ScrewID.allCases {
        offset = offset + renderTruth.responses[id]! * (coarseStep * 60)
        rendered += [.confirm, .recordFrames(frames())]
    }
    return [
        runCalibration(id: "calibrate-coarse", mode: .coarse, actions: coarseActions),
        runCalibration(id: "calibrate-fine", mode: .fine, actions: fineActions),
        runCalibration(id: "calibrate-no-change", mode: .coarse, actions: noChange),
        runCalibration(id: "calibrate-parallel", mode: .coarse, actions: parallel),
        runCalibration(id: "calibrate-rendered", mode: .coarse, actions: rendered)
    ]
}

/// One detector input: an estimate (or none) at a time, or a reset.
struct DetectorStep {
    /// Time, seconds.
    let time: Double
    /// The estimate; nil when there is none.
    let estimate: RollingEstimator.Estimate?
    /// When true, reset() is called instead of update.
    var reset = false
}

/// Runs the detector over a list of steps.
/// - Parameters:
///   - id: Case id.
///   - holdSeconds: Detector hold time.
///   - releaseFactor: Detector release factor.
///   - threshold: Threshold passed to every update.
///   - steps: The inputs.
/// - Returns: The fixture: inputs and, after each, the update's return value and isCollimated.
func runDetector(id: String, holdSeconds: Double = 3, releaseFactor: Double = 1.3, threshold: Double = 0.015,
                 steps: [DetectorStep]) -> GuidanceFixture {
    var d = CollimationDetector(holdSeconds: holdSeconds, releaseFactor: releaseFactor)
    var out: [[String: AnyEncodable]] = []
    for s in steps {
        var became = false
        if s.reset { d.reset() } else { became = d.update(estimate: s.estimate, threshold: threshold, time: s.time) }
        out.append(["time": AnyEncodable(s.time), "estimate": AnyEncodable(s.estimate), "reset": AnyEncodable(s.reset),
                    "became": AnyEncodable(became), "isCollimated": AnyEncodable(d.isCollimated)])
    }
    print("guidance \(id): \(out.count) steps, collimated=\(d.isCollimated)")
    return (id, ["id": AnyEncodable(id), "kind": AnyEncodable("detect"), "holdSeconds": AnyEncodable(holdSeconds),
                 "releaseFactor": AnyEncodable(releaseFactor), "threshold": AnyEncodable(threshold), "steps": AnyEncodable(out)])
}

/// The detector cases, in a fixed order.
/// - Returns: Hold and release (with missing estimates, too few samples and boundary values), interruption, and instant hold.
func detectorCases() -> [GuidanceFixture] {
    let holdRelease: [DetectorStep] = [
        DetectorStep(time: 0, estimate: nil),
        DetectorStep(time: 0.5, estimate: estimate(0.01, sampleCount: 4)),
        DetectorStep(time: 1, estimate: estimate(0.01)),
        DetectorStep(time: 2, estimate: estimate(0.015)),        // equal to the threshold: not below
        DetectorStep(time: 2.5, estimate: estimate(0.0149)),
        DetectorStep(time: 4, estimate: estimate(0.01)),
        DetectorStep(time: 5.5, estimate: estimate(0.01)),       // held 3 s
        DetectorStep(time: 6, estimate: estimate(0.0195)),       // exactly threshold * releaseFactor: kept
        DetectorStep(time: 7, estimate: estimate(0.017)),
        DetectorStep(time: 8, estimate: estimate(0.0196)),       // released
        DetectorStep(time: 9, estimate: estimate(0.01)),
        DetectorStep(time: 12.5, estimate: estimate(0.01)),
        DetectorStep(time: 13, estimate: estimate(0.01, sampleCount: 3)), // too few samples: reset
        DetectorStep(time: 14, estimate: estimate(0.01)),
        DetectorStep(time: 17, estimate: estimate(0.01))
    ]
    let interruption: [DetectorStep] = [
        DetectorStep(time: 0, estimate: estimate(0.01)),
        DetectorStep(time: 2, estimate: estimate(0.02)),
        DetectorStep(time: 3.5, estimate: estimate(0.01)),
        DetectorStep(time: 6.6, estimate: estimate(0.01)),
        DetectorStep(time: 7, estimate: nil, reset: true),
        DetectorStep(time: 8, estimate: estimate(0.01)),
        DetectorStep(time: 10.9, estimate: estimate(0.01)),
        DetectorStep(time: 11, estimate: estimate(0.01))
    ]
    let instant: [DetectorStep] = [
        DetectorStep(time: 0, estimate: estimate(0.04, mode: .fine)),
        DetectorStep(time: 0.1, estimate: estimate(0.06, mode: .fine)),
        DetectorStep(time: 0.2, estimate: estimate(0.04, mode: .fine)),
        DetectorStep(time: 0.3, estimate: estimate(0.0500001, mode: .fine))
    ]
    return [
        runDetector(id: "detect-hold-release", steps: holdRelease),
        runDetector(id: "detect-interruption", steps: interruption),
        runDetector(id: "detect-instant", holdSeconds: 0, releaseFactor: 1, threshold: 0.05, steps: instant)
    ]
}

/// Solves a grid of errors with one calibration.
/// - Parameters:
///   - id: Case id.
///   - calibration: The calibration.
///   - magnitudes: Error lengths to try.
/// - Returns: The fixture: the calibration, tighteningCoversAllDirections and, per error and minimum turn, the instructions.
func runSolve(id: String, calibration: ScrewCalibration, magnitudes: [Double] = [0.001, 0.02, 0.05, 0.2]) -> GuidanceFixture {
    var solves: [[String: AnyEncodable]] = []
    for m in magnitudes {
        for k in 0..<12 {
            let a = Double(k) * 30 * .pi / 180 + 0.1
            let error = Point2(cos(a), sin(a)) * m
            for minimumTurn in [1.0 / 32, 0] {
                let steps = GuidanceSolver.solve(error: error, calibration: calibration, minimumTurn: minimumTurn)
                solves.append(["error": AnyEncodable(error), "minimumTurn": AnyEncodable(minimumTurn), "instructions": AnyEncodable(steps)])
            }
        }
    }
    print("guidance \(id): \(solves.count) solves")
    return (id, ["id": AnyEncodable(id), "kind": AnyEncodable("solve"),
                 "calibration": AnyEncodable(SortedCalibration(calibration: calibration)),
                 "tighteningCoversAllDirections": AnyEncodable(calibration.tighteningCoversAllDirections), "solves": AnyEncodable(solves)])
}

/// The solver cases, in a fixed order.
/// - Returns: Surrounding responses, one-sided responses (loosening needed), two screws only, and parallel responses.
func solveCases() -> [GuidanceFixture] {
    let oneSided = ScrewCalibration(mode: .coarse, responses: [.a: Point2(0.25, 0), .b: Point2(0.19, 0.16), .c: Point2(0.04, 0.24)],
                                    date: guidanceDate)
    let twoScrews = ScrewCalibration(mode: .fine, responses: [.a: Point2(0.8, 0.1), .c: Point2(-0.2, 0.7)], date: guidanceDate)
    let parallel = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(2, 0), .c: Point2(0.5, 0)], date: guidanceDate)
    return [
        runSolve(id: "solve-surrounding", calibration: ringCalibration()),
        runSolve(id: "solve-one-sided", calibration: oneSided),
        runSolve(id: "solve-two-screws", calibration: twoScrews),
        runSolve(id: "solve-parallel", calibration: parallel)
    ]
}

/// The turn texts for a range of amounts.
/// - Returns: The fixture: per amount, formatTurns and spokenTurns.
func textCase() -> GuidanceFixture {
    var values = (0...40).map { Double($0) / 32 }
    values += [-0.5, -0.19, 0.19, 0.3, 0.97, 1.03, 1.2, 2.33, 3.5, 5, 15.75, 16, 17.1, 31.97]
    let rows: [[String: AnyEncodable]] = values.map {
        ["turns": AnyEncodable($0), "formatted": AnyEncodable(ScrewInstruction.formatTurns($0)),
         "spoken": AnyEncodable(ScrewInstruction.spokenTurns($0))]
    }
    print("guidance text-turns: \(rows.count) values")
    return ("text-turns", ["id": AnyEncodable("text-turns"), "kind": AnyEncodable("text"), "values": AnyEncodable(rows)])
}

/// Writes windows/Parity/guidance/index.json and one <id>.json per case. Each case file has a `kind`
/// (pipeline, calibrate, detect, solve or text), its inputs and the Swift outputs after each step.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportGuidance(to root: URL) throws {
    let dir = root.appendingPathComponent("guidance")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var files = pipelineCases().map(runPipeline)
    files += calibrationCases()
    files += detectorCases()
    files += solveCases()
    files.append(textCase())
    var index: [String] = []
    for file in files {
        try encoder.encode(file.body).fixtureWrite(to: dir.appendingPathComponent("\(file.id).json"))
        index.append(file.id)
    }
    try encoder.encode(index).fixtureWrite(to: dir.appendingPathComponent("index.json"))
}

// MARK: - Orientation

/// A VectorTransform encoded as its four entries (VectorTransform itself is not Codable).
struct EncodedTransform: Encodable {
    /// Top-left entry.
    let a: Int
    /// Top-right entry.
    let b: Int
    /// Bottom-left entry.
    let c: Int
    /// Bottom-right entry.
    let d: Int

    /// Wraps a transform.
    /// - Parameter t: The transform.
    init(_ t: VectorTransform) { (a, b, c, d) = (t.a, t.b, t.c, t.d) }
}

/// A LumaImage encoded as width, height and its pixel array (LumaImage itself is not Codable).
struct EncodedImage: Encodable {
    /// Width in pixels.
    let width: Int
    /// Height in pixels.
    let height: Int
    /// Row-major pixels.
    let pixels: [UInt8]

    /// Wraps an image.
    /// - Parameter image: The image.
    init(_ image: LumaImage) { (width, height, pixels) = (image.width, image.height, image.pixels) }
}

/// A MountCalibration encoded with its responses in axis order, so the fixture is deterministic.
/// The shape matches Swift's own encoding (`responses` is a flat `[axis, point, ...]` array).
struct SortedMountCalibration: Encodable {
    /// The calibration to encode.
    let calibration: MountCalibration

    /// Coding keys of MountCalibration.
    enum CodingKeys: String, CodingKey { case responses, rate, zoom, lens, date }

    /// Encodes every field, responses in axis order.
    /// - Parameter encoder: The encoder.
    /// - Throws: Encoding errors.
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(calibration.rate, forKey: .rate)
        try c.encode(calibration.zoom, forKey: .zoom)
        try c.encode(calibration.lens, forKey: .lens)
        try c.encode(calibration.date, forKey: .date)
        var r = c.nestedUnkeyedContainer(forKey: .responses)
        for axis in MountAxis.allCases {
            guard let v = calibration.responses[axis] else { continue }
            try r.encode(axis)
            try r.encode(v)
        }
    }
}

/// A 5x3 image whose pixels are all different and whose turns and mirrors are all distinguishable.
let orientationImage = LumaImage(width: 5, height: 3, pixels: [1, 2, 3, 4, 5, 20, 30, 40, 50, 60, 101, 102, 103, 104, 255])

/// Every rotation with both flips on and off, in a fixed order (16 orientations).
let allOrientations: [ImageOrientation] = ImageRotation.allCases.flatMap { r in
    [false, true].flatMap { h in [false, true].map { v in ImageOrientation(rotation: r, flipHorizontal: h, flipVertical: v) } }
}

/// The file-name stem of an orientation, for example `r90-h1-v0`.
/// - Parameter o: The orientation.
/// - Returns: The stem.
func orientationName(_ o: ImageOrientation) -> String {
    "r\(o.rotation.rawValue)-h\(o.flipHorizontal ? 1 : 0)-v\(o.flipVertical ? 1 : 0)"
}

/// The fixture of one orientation: the image oriented, the transform and a vector transformed.
/// - Parameter o: The orientation.
/// - Returns: The fixture.
func orientationCase(_ o: ImageOrientation) -> GuidanceFixture {
    let vector = Point2(3, -7.5)
    let id = "orient-" + orientationName(o)
    return (id, ["id": AnyEncodable(id), "kind": AnyEncodable("orient"), "orientation": AnyEncodable(o),
                 "image": AnyEncodable(EncodedImage(orientationImage)),
                 "oriented": AnyEncodable(EncodedImage(orientationImage.oriented(o))),
                 "transform": AnyEncodable(EncodedTransform(o.transform)),
                 "vector": AnyEncodable(vector), "orientedVector": AnyEncodable(o.transform.apply(vector))])
}

/// The rotation helpers (title, next, relative, rotate, transform) for every rotation and pair.
/// - Returns: The fixture.
func rotationsCase() -> GuidanceFixture {
    let vector = Point2(3, -7.5)
    struct Row: Encodable {
        let rotation: ImageRotation
        let title: String
        let next: ImageRotation
        let transform: EncodedTransform
        let rotated: Point2
        let relative: [ImageRotation]
    }
    let rows = ImageRotation.allCases.map { r in
        Row(rotation: r, title: r.title, next: r.next, transform: EncodedTransform(r.transform), rotated: r.rotate(vector),
            relative: ImageRotation.allCases.map { r.relative(to: $0) })
    }
    return ("rotations", ["id": AnyEncodable("rotations"), "kind": AnyEncodable("rotations"), "defaultRotation": AnyEncodable(ImageRotation.default),
                          "vector": AnyEncodable(vector), "rows": AnyEncodable(rows)])
}

/// The change(from:) transform for every pair of orientations, with the transform products.
/// - Returns: The fixture.
func changesCase() -> GuidanceFixture {
    struct Row: Encodable {
        let from: ImageOrientation
        let to: ImageOrientation
        let change: EncodedTransform
        let after: EncodedTransform
        let inverse: EncodedTransform
    }
    var rows: [Row] = []
    for old in allOrientations {
        for new in allOrientations {
            rows.append(Row(from: old, to: new, change: EncodedTransform(new.change(from: old)),
                            after: EncodedTransform(new.transform.after(old.transform)),
                            inverse: EncodedTransform(old.transform.inverse)))
        }
    }
    return ("changes", ["id": AnyEncodable("changes"), "kind": AnyEncodable("changes"), "rows": AnyEncodable(rows)])
}

/// Screw and mount calibrations transformed by several VectorTransforms.
/// - Returns: The fixture.
func calibrationTransformCase() -> GuidanceFixture {
    let screw = ScrewCalibration(mode: .coarse, responses: [.a: Point2(0.25, 0.1), .b: Point2(-0.17, 0.2), .c: Point2(0.03, -0.31)],
                                 date: guidanceDate)
    let mount = MountCalibration(responses: [.azimuth: Point2(5.5, 0.25), .altitude: Point2(-0.5, -4.75)], rate: 3, zoom: 1.5, lens: .wide,
                                 date: guidanceDate)
    let transforms: [VectorTransform] = [.identity, .flipHorizontal, .flipVertical]
        + ImageRotation.allCases.map { $0.transform } + [VectorTransform(0, 1, 1, 0), VectorTransform(0, -1, -1, 0)]
    struct Row: Encodable {
        let transform: EncodedTransform
        let screw: SortedCalibration
        let mount: SortedMountCalibration
    }
    let rows = transforms.map { t in
        Row(transform: EncodedTransform(t), screw: SortedCalibration(calibration: screw.transformed(by: t)),
            mount: SortedMountCalibration(calibration: mount.transformed(by: t)))
    }
    return ("calibrations", ["id": AnyEncodable("calibrations"), "kind": AnyEncodable("calibrations"),
                             "screw": AnyEncodable(SortedCalibration(calibration: screw)),
                             "mount": AnyEncodable(SortedMountCalibration(calibration: mount)), "rows": AnyEncodable(rows)])
}

/// Writes windows/Parity/orientation/index.json and one <id>.json per case: the 16 orientations applied to a
/// 5x3 image and a vector, the rotation helpers, every orientation change and the transformed calibrations.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportOrientation(to root: URL) throws {
    let dir = root.appendingPathComponent("orientation")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var files = allOrientations.map(orientationCase)
    files += [rotationsCase(), changesCase(), calibrationTransformCase()]
    var index: [String] = []
    for file in files {
        try encoder.encode(file.body).fixtureWrite(to: dir.appendingPathComponent("\(file.id).json"))
        index.append(file.id)
    }
    try encoder.encode(index).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("orientation: \(files.count) cases")
}

// MARK: - Profiles

/// Rewrites JSON the way the fixtures need it: keys sorted, pretty printed, and every flat-array dictionary
/// under a `responses` key ordered by key (Swift writes those in hash order, which changes from run to run).
/// - Parameter data: JSON written by a Swift encoder.
/// - Returns: The canonical JSON, with the same content.
/// - Throws: Errors from JSONSerialization when the data is not JSON.
func canonicalJSON(_ data: Data) throws -> Data {
    /// Recursively orders the flat-array dictionaries in a parsed JSON value.
    /// - Parameter value: A value from JSONSerialization.
    /// - Returns: The value with each `responses` array sorted by its keys.
    func canonical(_ value: Any) -> Any {
        if let array = value as? [Any] { return array.map(canonical) }
        guard let object = value as? [String: Any] else { return value }
        var out: [String: Any] = [:]
        for (key, inner) in object {
            if key == "responses", let flat = inner as? [Any] {
                var pairs: [(String, Any)] = []
                var i = 0
                while i + 1 < flat.count {
                    pairs.append((flat[i] as? String ?? "", canonical(flat[i + 1])))
                    i += 2
                }
                out[key] = pairs.sorted { $0.0 < $1.0 }.flatMap { [$0.0 as Any, $0.1] }
            } else {
                out[key] = canonical(inner)
            }
        }
        return out
    }
    let parsed = try JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed])
    return try JSONSerialization.data(withJSONObject: canonical(parsed), options: [.sortedKeys, .prettyPrinted, .fragmentsAllowed])
}

/// Fixed identifiers for the profile fixtures (random UUIDs would change on every run).
enum ProfileIDs {
    /// First profile.
    static let first = UUID(uuidString: "11111111-2222-3333-4444-555555555555")!
    /// Second profile.
    static let second = UUID(uuidString: "66666666-7777-8888-9999-AAAAAAAAAAAA")!
}

/// A ProfileStore with two profiles: the first has two calibrations, a flipped and turned orientation,
/// changed camera settings and a mount calibration; the second is fresh. The second profile is active.
/// - Returns: The store, with fixed ids and dates.
/// - Throws: Errors from the store or from JSON.
func profileStoreFixture() throws -> ProfileStore {
    let coarse = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)],
                                  date: Date(timeIntervalSinceReferenceDate: 800_000_000.25))
    let fine = ScrewCalibration(mode: .fine, responses: [.a: Point2(0.25, 0.1), .b: Point2(-0.17, 0.2), .c: Point2(0.03, -0.31)],
                                date: Date(timeIntervalSinceReferenceDate: 800_000_100))
    let mount = MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 1.5, lens: .wide,
                                 date: Date(timeIntervalSinceReferenceDate: 800_000_200.5))
    var camera = CameraSettings()
    camera.zoom = 2
    camera.exposureDuration = 0.02
    var store = ProfileStore(first: SetupProfile(id: ProfileIDs.first, name: "My Telescope", calibrations: [coarse, fine],
                                                 orientation: ImageOrientation(rotation: .upsideDown, flipHorizontal: true),
                                                 cameraSettings: camera, mountCalibration: mount))
    let created = try store.create(name: "Edge HD", orientation: ImageOrientation(rotation: .none))
    let json = try String(decoding: JSONEncoder().encode(store), as: UTF8.self)
        .replacingOccurrences(of: created.id.uuidString, with: ProfileIDs.second.uuidString)
    return try JSONDecoder().decode(ProfileStore.self, from: Data(json.utf8))
}

/// The session log entries of the profile fixtures, in a fixed order.
/// - Returns: Pairs of file id and entry: before only, collimated, and collimated with both pictures.
func sessionEntryFixtures() -> [(id: String, entry: SessionLogEntry)] {
    let t = Date(timeIntervalSinceReferenceDate: 800_000_000.25)
    let before = LoggedReading(mode: .coarse, error: 0.095, seeing: .fair)
    return [
        ("entry-before-only", SessionLogEntry(id: UUID(uuidString: "AAAAAAAA-0000-0000-0000-000000000001")!, profileID: ProfileIDs.first,
                                              started: t, before: before)),
        ("entry-collimated", SessionLogEntry(id: UUID(uuidString: "AAAAAAAA-0000-0000-0000-000000000002")!, profileID: ProfileIDs.first,
                                             started: t.addingTimeInterval(3600), before: before,
                                             after: LoggedReading(mode: .fine, error: 0.007, seeing: nil),
                                             collimatedAt: t.addingTimeInterval(4200))),
        ("entry-pictures", SessionLogEntry(id: UUID(uuidString: "AAAAAAAA-0000-0000-0000-000000000003")!, profileID: ProfileIDs.second,
                                           started: t.addingTimeInterval(7200), before: LoggedReading(mode: .fine, error: 0.04, seeing: .poor),
                                           after: LoggedReading(mode: .fine, error: 0.004, seeing: .good),
                                           collimatedAt: t.addingTimeInterval(7800), hasBeforePicture: true, hasAfterPicture: true))
    ]
}

/// Writes a small history directory with the Swift HistoryStore: three entries over two profiles, and a
/// before and after picture (not real JPEGs, just fixed bytes) for the last one. history.json is then
/// rewritten with sorted keys so the fixture is stable; its content is what Swift wrote.
/// - Parameter dir: The directory to fill (removed first).
/// - Returns: The picture bytes written, as (entry id, after, bytes).
/// - Throws: File system or JSON errors.
func writeHistoryFixture(to dir: URL) throws -> [(id: UUID, after: Bool, bytes: [UInt8])] {
    try? FileManager.default.removeItem(at: dir)
    let store = HistoryStore(directory: dir)
    var pictures: [(id: UUID, after: Bool, bytes: [UInt8])] = []
    for (_, entry) in sessionEntryFixtures() {
        var plain = entry
        plain.hasBeforePicture = false
        plain.hasAfterPicture = false
        store.save(plain)
        if entry.hasBeforePicture {
            let bytes: [UInt8] = [0xFF, 0xD8, 0x01, 0x02, 0x03]
            store.setPicture(Data(bytes), for: entry.id, after: false)
            pictures.append((entry.id, false, bytes))
        }
        if entry.hasAfterPicture {
            let bytes: [UInt8] = [0xFF, 0xD8, 0x04, 0x05, 0xFF, 0xD9]
            store.setPicture(Data(bytes), for: entry.id, after: true)
            pictures.append((entry.id, true, bytes))
        }
    }
    let file = dir.appendingPathComponent("history.json")
    try canonicalJSON(Data(contentsOf: file)).fixtureWrite(to: file)
    return pictures
}

/// Parses encoded JSON into a Foundation value for embedding in a fixture body.
/// - Parameter encodable: The value to encode with Swift's default JSONEncoder.
/// - Returns: The parsed JSON.
/// - Throws: Encoding or parsing errors.
func jsonValue<T: Encodable>(_ encodable: T) throws -> Any {
    try JSONSerialization.jsonObject(with: JSONEncoder().encode(encodable), options: [.fragmentsAllowed])
}

/// Writes windows/Parity/profiles/index.json, a `store-two-profiles.json` case, one `entry-*.json` per session
/// log entry, a `history.json` case describing the Swift-written directory, and that directory (profiles/history/).
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportProfiles(to root: URL) throws {
    let dir = root.appendingPathComponent("profiles")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    var index: [String] = []

    /// Writes one case file in canonical form and lists it in the index.
    func write(_ id: String, _ body: [String: Any]) throws {
        let data = try JSONSerialization.data(withJSONObject: body.merging(["id": id]) { a, _ in a })
        try canonicalJSON(data).fixtureWrite(to: dir.appendingPathComponent("\(id).json"))
        index.append(id)
    }

    try write("store-two-profiles", ["kind": "store", "store": jsonValue(profileStoreFixture())])
    for (id, entry) in sessionEntryFixtures() { try write(id, ["kind": "entry", "entry": jsonValue(entry)]) }

    let pictures = try writeHistoryFixture(to: dir.appendingPathComponent("history"))
    registerTree(dir.appendingPathComponent("history"))
    let history = HistoryStore(directory: dir.appendingPathComponent("history"))
    try write("history", [
        "kind": "history", "directory": "history",
        "firstProfileID": ProfileIDs.first.uuidString, "secondProfileID": ProfileIDs.second.uuidString,
        "firstEntries": jsonValue(history.entries(for: ProfileIDs.first)),
        "secondEntries": jsonValue(history.entries(for: ProfileIDs.second)),
        "pictures": pictures.map { ["id": $0.id.uuidString, "after": $0.after, "bytes": $0.bytes.map { Int($0) }] as [String: Any] }
    ])
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("profiles: \(index.count) cases")
}

// MARK: - Recording

/// Renders one coarse frame for the recording fixtures.
/// - Parameters:
///   - shadow: Offset of the secondary shadow, pixels.
///   - seed: Noise seed.
/// - Returns: A 120x90 defocused star frame.
func recordingCoarse(shadow: Point2, seed: UInt64) -> LumaImage {
    var s = StarRenderer.Defocused()
    s.width = 120
    s.height = 90
    s.center = Point2(59.5, 44.5)
    s.outerRadius = 30
    s.innerRadius = 11
    s.shadowOffset = shadow
    s.seed = seed
    return StarRenderer.render(s)
}

/// Renders the near-focus frame for the recording fixtures.
/// - Returns: A 120x90 near-focus star frame with an asymmetric ring.
func recordingFine() -> LumaImage {
    var s = StarRenderer.NearFocus()
    s.width = 120
    s.height = 90
    s.center = Point2(59.5, 44.5)
    s.ringRadii = [6, 9, 12]
    s.asymmetry = 0.3
    s.asymmetryAngle = 0.8
    return StarRenderer.render(s)
}

/// One frame of a recording fixture: what the app saw (the image), what it had measured (the result it recorded) and when.
struct RecordingFixtureFrame {
    /// The frame.
    let image: LumaImage
    /// The mode the app analysed it in.
    let mode: AnalysisMode
    /// Seconds since the recording started.
    let time: Double
    /// The image the app's recorded result was computed from (differs from `image` to give a nonzero change).
    let recordedFrom: LumaImage
}

/// The recording fixtures: id and frames. `three-frames` mixes both modes and records a result that differs from the
/// re-analysis; `collimated-run` is twelve well-collimated frames half a second apart, long enough to show Collimated.
/// - Returns: The cases in a fixed order.
func recordingFixtures() -> [(id: String, frames: [RecordingFixtureFrame])] {
    /// A frame whose recorded result comes from the same picture.
    func same(_ image: LumaImage, _ mode: AnalysisMode, _ time: Double) -> RecordingFixtureFrame {
        RecordingFixtureFrame(image: image, mode: mode, time: time, recordedFrom: image)
    }
    let two = recordingCoarse(shadow: Point2(1, 1), seed: 2)
    let three: [RecordingFixtureFrame] = [
        same(recordingCoarse(shadow: Point2(3, 0), seed: 1), .coarse, 0),
        RecordingFixtureFrame(image: two, mode: .coarse, time: 0.5, recordedFrom: recordingCoarse(shadow: Point2(2, 1), seed: 2)),
        same(recordingFine(), .fine, 1.25)
    ]
    let run = (0..<12).map { same(recordingCoarse(shadow: Point2(0.4, 0), seed: UInt64($0 + 1)), .coarse, Double($0) * 0.5) }
    return [("three-frames", three), ("collimated-run", run)]
}

/// Writes a recording folder the way the Swift FrameRecorder does (same encoders, file names and settings), but with
/// fixed times so the output is the same on every run (the recorder stamps frames with the wall clock).
/// - Parameters:
///   - frames: The frames to write.
///   - folder: The folder to fill (created if needed; stale files are removed at the end of the export).
/// - Throws: File system or encoding errors.
func writeRecordingFolder(_ frames: [RecordingFixtureFrame], to folder: URL) throws {
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let infoEncoder = JSONEncoder()
    infoEncoder.dateEncodingStrategy = .iso8601
    infoEncoder.outputFormatting = [.prettyPrinted, .sortedKeys]
    let info = RecordingInfo(appVersion: "1.2.3", device: "iPhone Test", observingMode: .night, usesSimulatedStar: true,
                             started: Date(timeIntervalSinceReferenceDate: 800_000_000))
    try infoEncoder.encode(info).fixtureWrite(to: folder.appendingPathComponent(FrameRecording.infoFile))
    let lineEncoder = JSONEncoder()
    lineEncoder.outputFormatting = .sortedKeys
    var lines = Data()
    for (i, f) in frames.enumerated() {
        var settings = CameraSettings()
        settings.zoom = 1 + Double(i) / 4
        settings.exposureDuration = 0.02
        let record = RecordedFrame(index: i + 1, time: f.time, file: String(format: "frame-%05d.png", i + 1), analysisMode: f.mode,
                                   cameraSettings: settings, result: RingAnalyzer.analyze(f.recordedFrom, mode: f.mode))
        guard let png = FrameRecording.encodePNG(f.image) else { throw CocoaError(.fileWriteUnknown) }
        try writeFixturePNG(png, to: folder.appendingPathComponent(record.file))
        lines.append(try lineEncoder.encode(record))
        lines.append(0x0A)
    }
    try lines.fixtureWrite(to: folder.appendingPathComponent(FrameRecording.framesFile))
}

/// The numbers of a report as JSON-ready values, for the tolerance-based comparison.
/// - Parameter report: The report.
/// - Returns: A dictionary with `frames` and `summaries`; nil values are omitted.
func reportJSON(_ report: RecordingReport) -> [String: Any] {
    /// A dictionary without the pairs that have no value.
    func clean(_ pairs: [(String, Any?)]) -> [String: Any] {
        Dictionary(uniqueKeysWithValues: pairs.compactMap { k, v in v.map { (k, $0) } })
    }
    let frames = report.frames.map { f in
        clean([("index", f.index), ("time", f.time), ("mode", f.mode.rawValue), ("quality", f.quality.rawValue),
               ("error", f.error), ("recordedError", f.recordedError), ("smoothedError", f.smoothedError)])
    }
    let summaries = report.summaries.map { s in
        clean([("mode", s.mode.rawValue), ("frames", s.frames), ("usable", s.usable), ("qualityCounts", s.qualityCounts),
               ("median", s.median), ("p10", s.p10), ("p90", s.p90), ("spread", s.spread),
               ("underThreshold", Dictionary(uniqueKeysWithValues: s.underThreshold.map { ($0.key.rawValue, $0.value) })),
               ("wouldDeclareCollimated", Dictionary(uniqueKeysWithValues: s.wouldDeclareCollimated.map { ($0.key.rawValue, $0.value) })),
               ("maxChangeFromRecorded", s.maxChangeFromRecorded)])
    }
    return ["frames": frames, "summaries": summaries]
}

/// Writes windows/Parity/recording/: `index.json` listing the cases, and for each case `<id>/folder/` (a recording folder
/// written with the Swift encoders), `<id>/expected/` (the report text with and without per-frame lines, the report numbers,
/// and the pixels Swift decoded from each PNG as PGM). The `gradient-png` case holds PNGs written by Swift's ImageIO encoder
/// whose pixels the C# test regenerates from the formulas in its `case.json`.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportRecording(to root: URL) throws {
    let dir = root.appendingPathComponent("recording")
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    var index: [String] = []
    for (id, frames) in recordingFixtures() {
        let caseDir = dir.appendingPathComponent(id)
        let folder = caseDir.appendingPathComponent("folder")
        let expected = caseDir.appendingPathComponent("expected")
        try writeRecordingFolder(frames, to: folder)
        try FileManager.default.createDirectory(at: expected, withIntermediateDirectories: true)
        let (info, loaded) = try FrameRecording.load(folder)
        guard info != nil, loaded.count == frames.count else { throw CocoaError(.fileReadCorruptFile) }
        let report = RecordingReport.make(loaded)
        try Data(report.text(perFrame: false).utf8).fixtureWrite(to: expected.appendingPathComponent("report.txt"))
        try Data(report.text(perFrame: true).utf8).fixtureWrite(to: expected.appendingPathComponent("report-frames.txt"))
        try canonicalJSON(JSONSerialization.data(withJSONObject: reportJSON(report))).fixtureWrite(to: expected.appendingPathComponent("report.json"))
        for (record, image) in loaded {
            try pgm(image).fixtureWrite(to: expected.appendingPathComponent(record.file.replacingOccurrences(of: ".png", with: ".pgm")))
        }
        try canonicalJSON(JSONSerialization.data(withJSONObject: ["kind": "recording", "id": id, "frames": frames.count] as [String: Any]))
            .fixtureWrite(to: caseDir.appendingPathComponent("case.json"))
        index.append(id)
    }

    // PNGs written by ImageIO.
    let pngDir = dir.appendingPathComponent("gradient-png")
    try FileManager.default.createDirectory(at: pngDir, withIntermediateDirectories: true)
    let gradient = LumaImage(width: 256, height: 4, pixels: (0..<4).flatMap { _ in (0..<256).map { UInt8($0) } })
    let odd = LumaImage(width: 7, height: 5, pixels: (0..<5).flatMap { y in (0..<7).map { x in UInt8((x * 37 + y * 91) % 256) } })
    guard let g = FrameRecording.encodePNG(gradient), let o = FrameRecording.encodePNG(odd) else { throw CocoaError(.fileWriteUnknown) }
    try writeFixturePNG(g, to: pngDir.appendingPathComponent("gradient-256x4.png"))
    try writeFixturePNG(o, to: pngDir.appendingPathComponent("odd-7x5.png"))
    try canonicalJSON(JSONSerialization.data(withJSONObject: [
        "kind": "png", "id": "gradient-png",
        "images": [
            ["file": "gradient-256x4.png", "width": 256, "height": 4, "formula": "x"],
            ["file": "odd-7x5.png", "width": 7, "height": 5, "formula": "(x*37+y*91)%256"]
        ] as [[String: Any]]
    ] as [String: Any])).fixtureWrite(to: pngDir.appendingPathComponent("case.json"))
    index.append("gradient-png")
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("recording: \(index.count) cases")
}

/// Writes every fixture under the given directory.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func export(to root: URL) async throws {
    try exportAnalysis(to: root)
    try exportSeeing(to: root)
    try exportGuidance(to: root)
    try exportOrientation(to: root)
    try exportProfiles(to: root)
    try exportRecording(to: root)
    try await exportStarRender(to: root)
    try exportSky(to: root)
    try exportAux(to: root)
    try await exportSim(to: root)
    try await exportAuxAutomation(to: root)
    try removeStaleFixtures(in: root)
}

/// The program's name and its arguments.
let args = CommandLine.arguments
guard args.count == 3, args[1] == "export" else {
    FileHandle.standardError.write(Data("usage: ParityExport export <output-dir>\n".utf8))
    exit(2)
}
do {
    try await export(to: URL(fileURLWithPath: args[2], isDirectory: true))
} catch {
    FileHandle.standardError.write(Data("export failed: \(error)\n".utf8))
    exit(1)
}
