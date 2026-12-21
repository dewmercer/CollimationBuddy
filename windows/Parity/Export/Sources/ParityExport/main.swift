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
        try pgm(c.image).write(to: inputs.appendingPathComponent("\(c.id).pgm"))
        let result = RingAnalyzer.analyze(c.image, mode: c.mode)
        try encoder.encode(result).write(to: expected.appendingPathComponent("\(c.id).json"))
        index.append(["id": c.id, "mode": c.mode.rawValue])
        print("\(c.id): quality=\(result.quality.rawValue) usable=\(result.isUsable)")
    }
    let indexData = try encoder.encode(index)
    try indexData.write(to: root.appendingPathComponent("cases.json"))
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
        try encoder.encode(file).write(to: dir.appendingPathComponent("\(c.id).json"))
        index.append(c.id)
        print("seeing \(c.id): \(c.samples.count) samples, readings \(Set(ratings).sorted())")
    }
    try encoder.encode(index).write(to: dir.appendingPathComponent("index.json"))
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

/// Writes every fixture under the given directory.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func export(to root: URL) throws {
    try exportAnalysis(to: root)
    try exportSeeing(to: root)
}

let args = CommandLine.arguments
guard args.count == 3, args[1] == "export" else {
    FileHandle.standardError.write(Data("usage: ParityExport export <output-dir>\n".utf8))
    exit(2)
}
do {
    try export(to: URL(fileURLWithPath: args[2], isDirectory: true))
} catch {
    FileHandle.standardError.write(Data("export failed: \(error)\n".utf8))
    exit(1)
}
