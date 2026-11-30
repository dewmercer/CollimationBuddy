import CollimationCore
import CollimationUI
import Foundation
import Observation

/// The scope-camera session: frames → analysis → smoothing → auto exposure.
@MainActor
@Observable
final class LocalSession: ControlSurface {
    private(set) var latestImage: LumaImage?
    private(set) var latestResult: AnalysisResult?
    private(set) var estimate: RollingEstimator.Estimate?
    private(set) var analysisMode: AnalysisMode = .coarse
    private(set) var observingMode: ObservingMode
    private(set) var cameraSettings: CameraSettings
    private(set) var cameraCapabilities: CameraCapabilities?
    private(set) var autoExposure: Bool
    private(set) var usesSimulatedStar: Bool
    private(set) var framesPerSecond: Double = 0
    private(set) var statusMessage: String?

    @ObservationIgnored private var source: any FrameSource
    @ObservationIgnored private var runTask: Task<Void, Never>?
    @ObservationIgnored private var applyTask: Task<Void, Never>?
    @ObservationIgnored private var pendingSettings: CameraSettings?
    @ObservationIgnored private var estimator = RollingEstimator()
    @ObservationIgnored private var lastExposureChange = Date.distantPast
    @ObservationIgnored private var lastFrameTime: Date?
    /// Incremented on every stop, so work from a previous source run (e.g. a frame still being
    /// analyzed when the source was switched) is discarded instead of reaching the screen.
    @ObservationIgnored private var generation = 0

    private enum Keys {
        static let settings = "cameraSettings"
        static let autoExposure = "autoExposure"
        static let simulated = "useSimulatedStar"
        static let observingMode = "observingMode"
    }

    init() {
        let defaults = UserDefaults.standard
        #if targetEnvironment(simulator)
        let simulated = true // no camera in the Simulator
        #else
        let simulated = defaults.bool(forKey: Keys.simulated)
        #endif
        usesSimulatedStar = simulated
        observingMode = defaults.string(forKey: Keys.observingMode).flatMap(ObservingMode.init) ?? .night
        autoExposure = defaults.object(forKey: Keys.autoExposure) as? Bool ?? true
        cameraSettings = defaults.data(forKey: Keys.settings)
            .flatMap { try? JSONDecoder().decode(CameraSettings.self, from: $0) } ?? .default
        source = Self.makeSource(simulated: simulated)
    }

    private static func makeSource(simulated: Bool) -> any FrameSource {
        simulated ? SyntheticFrameSource() : CameraService()
    }

    // MARK: Lifecycle

    func start() {
        guard runTask == nil else { return }
        statusMessage = nil
        let source = self.source
        let settings = cameraSettings
        let gen = generation
        runTask = Task { [weak self] in
            do {
                let started = try await source.start(settings: settings)
                guard let self, gen == self.generation else { return }
                self.cameraSettings = started.settings
                self.cameraCapabilities = started.capabilities
                for await frame in started.frames {
                    guard gen == self.generation else { break }
                    await self.process(frame, generation: gen)
                }
            } catch {
                guard let self, gen == self.generation else { return }
                self.statusMessage = error.localizedDescription
            }
        }
    }

    /// Stops the source and clears everything it put on screen.
    func stop() {
        generation += 1
        runTask?.cancel()
        runTask = nil
        latestImage = nil
        latestResult = nil
        estimator.reset()
        estimate = nil
        framesPerSecond = 0
        lastFrameTime = nil
        let source = self.source
        Task { await source.stop() }
    }

    // MARK: ControlSurface

    func setAnalysisMode(_ mode: AnalysisMode) {
        guard mode != analysisMode else { return }
        analysisMode = mode
        estimator.reset()
        estimate = nil
    }

    func setObservingMode(_ mode: ObservingMode) {
        observingMode = mode
        UserDefaults.standard.set(mode.rawValue, forKey: Keys.observingMode)
    }

    func setCameraSettings(_ settings: CameraSettings) {
        let s = cameraCapabilities?.clamped(settings) ?? settings
        if s.zoom != cameraSettings.zoom || s.lens != cameraSettings.lens {
            estimator.reset() // pixel scale changed
        }
        cameraSettings = s
        persistSettings()
        pendingSettings = s
        guard applyTask == nil else { return } // the running task picks up the newest value
        let source = self.source
        applyTask = Task { [weak self] in
            while let next = self?.pendingSettings {
                self?.pendingSettings = nil
                do {
                    let (applied, caps) = try await source.apply(next)
                    guard let self else { return }
                    self.cameraCapabilities = caps
                    if self.pendingSettings == nil {
                        self.cameraSettings = applied
                        self.persistSettings()
                    }
                } catch {
                    self?.statusMessage = error.localizedDescription
                }
            }
            self?.applyTask = nil
        }
    }

    func setAutoExposure(_ enabled: Bool) {
        autoExposure = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.autoExposure)
    }

    func setUsesSimulatedStar(_ enabled: Bool) {
        guard enabled != usesSimulatedStar else { return }
        let wasRunning = runTask != nil
        stop()
        usesSimulatedStar = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.simulated)
        source = Self.makeSource(simulated: enabled)
        if wasRunning { start() }
    }

    // MARK: Processing

    private func process(_ frame: CapturedFrame, generation gen: Int) async {
        let mode = analysisMode
        let image = frame.image
        let result = await Task.detached(priority: .userInitiated) {
            RingAnalyzer.analyze(image, mode: mode)
        }.value
        // Discard if the source was stopped/switched or the mode changed during analysis.
        guard gen == generation, mode == analysisMode else { return }

        latestImage = image
        latestResult = result
        estimator.add(result)
        estimate = estimator.estimate

        let now = Date()
        if let last = lastFrameTime {
            let fps = 1 / max(now.timeIntervalSince(last), 0.001)
            framesPerSecond = framesPerSecond == 0 ? fps : 0.9 * framesPerSecond + 0.1 * fps
        }
        lastFrameTime = now

        runAutoExposure(result, now: now)
    }

    private func runAutoExposure(_ result: AnalysisResult, now: Date) {
        // Fine mode deliberately overexposes the core to show the rings; leave it manual.
        guard autoExposure, analysisMode == .coarse, applyTask == nil,
              now.timeIntervalSince(lastExposureChange) > 0.7,
              let caps = cameraCapabilities,
              let next = ExposureAssistant.suggest(current: cameraSettings, capabilities: caps, result: result)
        else { return }
        lastExposureChange = now
        setCameraSettings(next)
    }

    private func persistSettings() {
        if let data = try? JSONEncoder().encode(cameraSettings) {
            UserDefaults.standard.set(data, forKey: Keys.settings)
        }
    }
}
