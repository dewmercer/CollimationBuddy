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

/// Writes every fixture under the given directory.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func export(to root: URL) throws {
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
