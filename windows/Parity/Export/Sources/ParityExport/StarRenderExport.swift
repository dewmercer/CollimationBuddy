// windows/Parity/Export/Sources/ParityExport/StarRenderExport.swift
// Purpose:
//   Writes windows/Parity/starrender/: SplitMix64 sequences, small frames rendered by
//   StarRenderer for a spread of settings, and frame sequences from SyntheticFrameSource,
//   so the C# StarRenderer, SplitMix64 and SyntheticFrameSource can be held to Swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CollimationCore
import Foundation

/// A SplitMix64 case: the first values of each kind for one seed.
struct SplitMixFixture: Encodable {
    /// Always "splitmix".
    let kind = "splitmix"
    /// Case id (file-name stem).
    let id: String
    /// The seed as a decimal string (a UInt64 does not fit a JSON double).
    let seed: String
    /// The first `next()` values from a fresh generator, as decimal strings.
    let next: [String]
    /// The first `Double.random(in: 0..<1, using:)` values from a fresh generator; exact in [0, 1).
    let uniform: [Double]
    /// The first `nextGaussian()` values from a fresh generator.
    let gaussian: [Double]
}

/// Every field of StarRenderer.Defocused, so the C# test renders the same star.
struct DefocusedFixture: Encodable {
    /// Image width, pixels.
    let width: Int
    /// Image height, pixels.
    let height: Int
    /// Disk center.
    let center: Point2
    /// Outer radius, pixels.
    let outerRadius: Double
    /// Shadow radius, pixels.
    let innerRadius: Double
    /// Shadow center relative to the disk center.
    let shadowOffset: Point2
    /// Background level.
    let background: Double
    /// Ring brightness above background.
    let brightness: Double
    /// Edge softness, pixels.
    let edgeWidth: Double
    /// Thin-side brightening fraction.
    let thinSideBrightening: Double
    /// Read noise sigma.
    let noise: Double
    /// Noise seed as a decimal string.
    let seed: String

    /// Copies the settings.
    /// - Parameter s: The renderer settings.
    init(_ s: StarRenderer.Defocused) {
        width = s.width; height = s.height; center = s.center; outerRadius = s.outerRadius
        innerRadius = s.innerRadius; shadowOffset = s.shadowOffset; background = s.background
        brightness = s.brightness; edgeWidth = s.edgeWidth; thinSideBrightening = s.thinSideBrightening
        noise = s.noise; seed = String(s.seed)
    }
}

/// Every field of StarRenderer.NearFocus, so the C# test renders the same star.
struct NearFocusFixture: Encodable {
    /// Image width, pixels.
    let width: Int
    /// Image height, pixels.
    let height: Int
    /// Star center.
    let center: Point2
    /// Core Gaussian sigma, pixels.
    let coreSigma: Double
    /// Core peak above background.
    let coreBrightness: Double
    /// Ring radii, pixels.
    let ringRadii: [Double]
    /// Ring brightness.
    let ringBrightness: Double
    /// Ring Gaussian width, pixels.
    let ringWidth: Double
    /// Relative ring modulation.
    let asymmetry: Double
    /// Direction of the modulation, radians.
    let asymmetryAngle: Double
    /// Background level.
    let background: Double
    /// Read noise sigma.
    let noise: Double
    /// Noise seed as a decimal string.
    let seed: String

    /// Copies the settings.
    /// - Parameter s: The renderer settings.
    init(_ s: StarRenderer.NearFocus) {
        width = s.width; height = s.height; center = s.center; coreSigma = s.coreSigma
        coreBrightness = s.coreBrightness; ringRadii = s.ringRadii; ringBrightness = s.ringBrightness
        ringWidth = s.ringWidth; asymmetry = s.asymmetry; asymmetryAngle = s.asymmetryAngle
        background = s.background; noise = s.noise; seed = String(s.seed)
    }
}

/// A rendered-frame case: the settings and the PGM the Swift renderer produced.
struct RenderFixture: Encodable {
    /// "defocused" or "nearFocus".
    let kind: String
    /// Case id; the frame is `<id>.pgm`.
    let id: String
    /// Settings when kind is "defocused".
    let defocused: DefocusedFixture?
    /// Settings when kind is "nearFocus".
    let nearFocus: NearFocusFixture?
    /// The frame file name.
    let file: String
}

/// The synthetic scene fields a fixture sets (the screw responses keep their default).
struct SceneFixture: Encodable {
    /// Frame width, pixels.
    let width: Int
    /// Frame height, pixels.
    let height: Int
    /// Star offset from the frame center at zoom 1.
    let starOffset: Point2
    /// Shadow offset at zoom 1.
    let shadowOffset: Point2
    /// Outer radius at zoom 1.
    let outerRadius: Double
    /// Shadow radius at zoom 1.
    let innerRadius: Double
    /// RMS seeing motion, pixels.
    let seeingJitter: Double
    /// Read noise at ISO 400.
    let noise: Double
    /// Frame rate.
    let framesPerSecond: Double
}

/// Camera settings as the fixture writes them.
struct SettingsFixture: Encodable {
    /// "wide" or "telephoto".
    let lens: String
    /// Exposure, seconds.
    let exposureDuration: Double
    /// ISO.
    let iso: Double
    /// Zoom factor.
    let zoom: Double
    /// Focus, 0...1.
    let lensPosition: Double
}

/// One action on the synthetic source, done after a frame arrived and before the next.
struct SyntheticAction: Encodable {
    /// "turnScrew", "moveStar" or "moveShadow".
    let action: String
    /// The screw for turnScrew ("a", "b" or "c").
    let screw: String?
    /// Turns for turnScrew.
    let turns: Double?
    /// The vector for moveStar and moveShadow.
    let delta: Point2?
}

/// One frame of a synthetic case.
struct SyntheticFrameFixture: Encodable {
    /// The frame file name.
    let file: String
    /// The frame timestamp, seconds.
    let timestamp: Double
    /// Actions done after this frame arrived (before the next frame is read).
    let actionsAfter: [SyntheticAction]
}

/// A synthetic-source case: the scene, the requested settings and every frame in order.
struct SyntheticFixture: Encodable {
    /// Always "synthetic".
    let kind = "synthetic"
    /// Case id.
    let id: String
    /// The scene the source starts with.
    let scene: SceneFixture
    /// The settings passed to start (the source clamps them).
    let settings: SettingsFixture
    /// The settings the source reported it applied.
    let appliedSettings: SettingsFixture
    /// The frames, in order, with no frame skipped.
    let frames: [SyntheticFrameFixture]
}

/// Seeds for the SplitMix64 sequences: zero, small, the generator's increment and the largest UInt64.
let splitMixSeeds: [UInt64] = [0, 1, 7, 42, 0x9E37_79B9_7F4A_7C15, .max]

/// Builds the SplitMix64 fixture for one seed (8 values of each kind, each from a fresh generator).
/// - Parameter seed: The seed; any value.
/// - Returns: The fixture.
func splitMixFixture(seed: UInt64) -> SplitMixFixture {
    var a = SplitMix64(seed: seed)
    var b = SplitMix64(seed: seed)
    var c = SplitMix64(seed: seed)
    return SplitMixFixture(
        id: "splitmix-\(seed)", seed: String(seed),
        next: (0..<8).map { _ in String(a.next()) },
        uniform: (0..<8).map { _ in Double.random(in: 0..<1, using: &b) },
        gaussian: (0..<8).map { _ in c.nextGaussian() })
}

/// A small Defocused star (96x80) used as the base of the render cases.
/// - Parameter tweak: Closure adjusting the settings further.
/// - Returns: The settings.
func smallDefocused(_ tweak: (inout StarRenderer.Defocused) -> Void = { _ in }) -> StarRenderer.Defocused {
    var s = StarRenderer.Defocused()
    s.width = 96
    s.height = 80
    s.center = Point2(47.5, 39.5)
    s.outerRadius = 30
    s.innerRadius = 11
    tweak(&s)
    return s
}

/// A small NearFocus star (64x64) used as the base of the render cases.
/// - Parameter tweak: Closure adjusting the settings further.
/// - Returns: The settings.
func smallNearFocus(_ tweak: (inout StarRenderer.NearFocus) -> Void = { _ in }) -> StarRenderer.NearFocus {
    var s = StarRenderer.NearFocus()
    s.width = 64
    s.height = 64
    s.center = Point2(31.5, 31.5)
    s.ringRadii = [6, 10, 14]
    tweak(&s)
    return s
}

/// The Defocused render cases, in a fixed order.
let defocusedCases: [(String, StarRenderer.Defocused)] = [
    ("defocused-collimated", smallDefocused()),
    ("defocused-offset", smallDefocused { $0.shadowOffset = Point2(4, -2); $0.thinSideBrightening = 0.25 }),
    ("defocused-noisy", smallDefocused { $0.noise = 15; $0.seed = 99 }),
    ("defocused-saturated", smallDefocused { $0.brightness = 300; $0.noise = 20; $0.seed = 5 }),
    ("defocused-soft-offcenter", smallDefocused { $0.edgeWidth = 6; $0.center = Point2(30.25, 50.75) }),
    ("defocused-partial-left", smallDefocused { $0.center = Point2(-10, 40) }),
    ("defocused-far-left", smallDefocused { $0.center = Point2(-200, 40) }),
    ("defocused-past-right", smallDefocused { $0.center = Point2(400, 40) }),
    ("defocused-past-bottom", smallDefocused { $0.center = Point2(40, 400) }),
    ("defocused-bottom-right", smallDefocused { $0.center = Point2(90, 75); $0.shadowOffset = Point2(-3, -3) }),
    ("defocused-blank", smallDefocused { $0.brightness = 0 }),
    ("defocused-half-levels", smallDefocused { $0.background = 12.5; $0.brightness = 100; $0.noise = 0 }),
    ("defocused-max-seed", smallDefocused { $0.seed = .max; $0.shadowOffset = Point2(-2.5, 1.25) })
]

/// The NearFocus render cases, in a fixed order.
let nearFocusCases: [(String, StarRenderer.NearFocus)] = [
    ("nearfocus-symmetric", smallNearFocus()),
    ("nearfocus-asymmetric", smallNearFocus { $0.asymmetry = 0.5; $0.asymmetryAngle = 2.0 }),
    ("nearfocus-bright", smallNearFocus { $0.coreBrightness = 400; $0.noise = 5; $0.seed = 3 }),
    ("nearfocus-no-rings", smallNearFocus { $0.ringRadii = []; $0.noise = 0 }),
    ("nearfocus-negative-asymmetry", smallNearFocus {
        $0.asymmetry = -0.3; $0.asymmetryAngle = -1; $0.center = Point2(20.25, 40.5)
    })
]

/// The small scene the synthetic cases start from (96x64, fast frames).
/// - Parameter tweak: Closure adjusting the scene further.
/// - Returns: The scene.
func smallScene(_ tweak: (inout SyntheticFrameSource.Scene) -> Void = { _ in }) -> SyntheticFrameSource.Scene {
    var scene = SyntheticFrameSource.Scene()
    scene.width = 96
    scene.height = 64
    scene.outerRadius = 14
    scene.innerRadius = 5
    scene.shadowOffset = Point2(3, -1.5)
    scene.framesPerSecond = 5
    tweak(&scene)
    return scene
}

/// Builds camera settings.
/// - Parameters:
///   - lens: The lens.
///   - exposure: Exposure, seconds.
///   - iso: ISO.
///   - zoom: Zoom factor.
///   - lensPosition: Focus, 0...1.
/// - Returns: The settings.
func cameraSettings(lens: CameraLens = .wide, exposure: Double = 1.0 / 30, iso: Double = 400, zoom: Double = 1,
                    lensPosition: Double = 1) -> CameraSettings {
    var s = CameraSettings()
    s.lens = lens; s.exposureDuration = exposure; s.iso = iso; s.zoom = zoom; s.lensPosition = lensPosition
    return s
}

/// Converts camera settings for the fixture.
/// - Parameter s: The settings.
/// - Returns: The fixture form.
func settingsFixture(_ s: CameraSettings) -> SettingsFixture {
    SettingsFixture(lens: s.lens.rawValue, exposureDuration: s.exposureDuration, iso: s.iso, zoom: s.zoom,
                    lensPosition: s.lensPosition)
}

/// A synthetic case before it runs: scene, settings, frame count and the actions after each frame.
struct SyntheticPlan {
    /// Case id.
    let id: String
    /// Starting scene.
    let scene: SyntheticFrameSource.Scene
    /// Settings passed to start.
    let settings: CameraSettings
    /// Actions after each frame; its count is the number of frames.
    let actions: [[SyntheticAction]]
}

/// The synthetic cases, in a fixed order.
let syntheticPlans: [SyntheticPlan] = [
    SyntheticPlan(id: "synthetic-default", scene: smallScene(), settings: cameraSettings(), actions: [[], [], []]),
    SyntheticPlan(id: "synthetic-telephoto-defocused", scene: smallScene {
        $0.outerRadius = 8; $0.innerRadius = 3; $0.noise = 4
    }, settings: cameraSettings(lens: .telephoto, exposure: 0.01, iso: 800, zoom: 1.2, lensPosition: 0.9),
                  actions: [[], []]),
    SyntheticPlan(id: "synthetic-actions", scene: smallScene { $0.seeingJitter = 0.3 }, settings: cameraSettings(), actions: [
        [SyntheticAction(action: "turnScrew", screw: "a", turns: 0.5, delta: nil),
         SyntheticAction(action: "moveStar", screw: nil, turns: nil, delta: Point2(4, -2)),
         SyntheticAction(action: "moveShadow", screw: nil, turns: nil, delta: Point2(-1, 1))],
        [SyntheticAction(action: "turnScrew", screw: "c", turns: -0.25, delta: nil)],
        []
    ]),
    SyntheticPlan(id: "synthetic-clamped", scene: smallScene { $0.starOffset = Point2(-10, 5) },
                  settings: cameraSettings(exposure: 0.0001, iso: 10_000, zoom: 0.5, lensPosition: 1.5), actions: [[], []])
]

/// Runs one synthetic case on a fresh source, writes its frames and returns the fixture.
///
/// Each frame is the first of a new stream: the source is stopped after a frame arrives, the actions are done, and it
/// is started again (start renders a frame at once and resets neither the generator nor the frame count). So every
/// action lands before the next frame, and a frame rendered but not received shows up as a gap in the timestamps.
/// - Parameters:
///   - plan: The case.
///   - dir: Output directory.
/// - Returns: The fixture.
/// - Throws: File errors, or CocoaError when a frame is missing or one was skipped (timestamps not consecutive).
func runSynthetic(_ plan: SyntheticPlan, to dir: URL) async throws -> SyntheticFixture {
    let source = SyntheticFrameSource(scene: plan.scene)
    var applied = plan.settings
    var frames: [SyntheticFrameFixture] = []
    for (i, actions) in plan.actions.enumerated() {
        let start = try await source.start(settings: plan.settings)
        applied = start.settings
        var it = start.frames.makeAsyncIterator()
        guard let frame = await it.next() else { throw CocoaError(.fileReadUnknown) }
        await source.stop()
        // Frames must be consecutive, or one was rendered unseen and the fixture would depend on timing.
        guard frame.timestamp == Double(i + 1) / plan.scene.framesPerSecond else { throw CocoaError(.fileReadCorruptFile) }
        for a in actions {
            switch a.action {
            case "turnScrew": await source.turnScrew(ScrewID(rawValue: a.screw ?? "")!, turns: a.turns ?? 0)
            case "moveStar": await source.moveStar(by: a.delta ?? .zero)
            default: await source.moveShadow(by: a.delta ?? .zero)
            }
        }
        let file = "\(plan.id)-\(i).pgm"
        try pgm(frame.image).fixtureWrite(to: dir.appendingPathComponent(file))
        frames.append(SyntheticFrameFixture(file: file, timestamp: frame.timestamp, actionsAfter: actions))
    }
    let s = plan.scene
    return SyntheticFixture(
        id: plan.id,
        scene: SceneFixture(width: s.width, height: s.height, starOffset: s.starOffset, shadowOffset: s.shadowOffset,
                            outerRadius: s.outerRadius, innerRadius: s.innerRadius, seeingJitter: s.seeingJitter,
                            noise: s.noise, framesPerSecond: s.framesPerSecond),
        settings: settingsFixture(plan.settings), appliedSettings: settingsFixture(applied), frames: frames)
}

/// Writes windows/Parity/starrender/: `index.json` listing the case ids, and per case `<id>.json` (kind "splitmix",
/// "defocused", "nearFocus" or "synthetic") plus the frames it names as binary PGM. Synthetic cases read the real
/// SyntheticFrameSource stream, one stream per frame, and fail when a frame is skipped, so the output does not depend on timing.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors, or a skipped synthetic frame.
func exportStarRender(to root: URL) async throws {
    let dir = root.appendingPathComponent("starrender")
    try? FileManager.default.removeItem(at: dir)
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var index: [String] = []
    for seed in splitMixSeeds {
        let f = splitMixFixture(seed: seed)
        try encoder.encode(f).fixtureWrite(to: dir.appendingPathComponent("\(f.id).json"))
        index.append(f.id)
    }
    for (id, s) in defocusedCases {
        try pgm(StarRenderer.render(s)).fixtureWrite(to: dir.appendingPathComponent("\(id).pgm"))
        let f = RenderFixture(kind: "defocused", id: id, defocused: DefocusedFixture(s), nearFocus: nil, file: "\(id).pgm")
        try encoder.encode(f).fixtureWrite(to: dir.appendingPathComponent("\(id).json"))
        index.append(id)
    }
    for (id, s) in nearFocusCases {
        try pgm(StarRenderer.render(s)).fixtureWrite(to: dir.appendingPathComponent("\(id).pgm"))
        let f = RenderFixture(kind: "nearFocus", id: id, defocused: nil, nearFocus: NearFocusFixture(s), file: "\(id).pgm")
        try encoder.encode(f).fixtureWrite(to: dir.appendingPathComponent("\(id).json"))
        index.append(id)
    }
    for plan in syntheticPlans {
        let f = try await runSynthetic(plan, to: dir)
        try encoder.encode(f).fixtureWrite(to: dir.appendingPathComponent("\(f.id).json"))
        index.append(f.id)
    }
    try encoder.encode(index).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("starrender: \(index.count) cases")
}
