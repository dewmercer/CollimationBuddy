import CollimationCore
import CollimationUI
import Foundation
import Observation
import RemoteLink
import UIKit

/// The scope-camera session: frames → analysis → smoothing → auto exposure → guidance,
/// shared with remote iPads and Macs over the network.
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
    private(set) var guidance = GuidanceState()
    private(set) var soundCues: Bool
    private(set) var remoteViewers = 0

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

    // Guidance
    @ObservationIgnored private var calibrations: [AnalysisMode: ScrewCalibration]
    @ObservationIgnored private var calibrator: ScrewCalibrator?
    @ObservationIgnored private var detector = CollimationDetector()
    @ObservationIgnored private let feedback = FeedbackPlayer()
    // Remote control
    @ObservationIgnored private var remoteHost: RemoteHost?
    @ObservationIgnored private var remoteTask: Task<Void, Never>?

    /// Smoothed samples needed for one calibration measurement.
    private static let calibrationSamples = 10

    private enum Keys {
        static let settings = "cameraSettings"
        static let autoExposure = "autoExposure"
        static let simulated = "useSimulatedStar"
        static let observingMode = "observingMode"
        static let calibrations = "screwCalibrations"
        static let soundCues = "soundCues"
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
        soundCues = defaults.object(forKey: Keys.soundCues) as? Bool ?? true
        let saved = defaults.data(forKey: Keys.calibrations)
            .flatMap { try? JSONDecoder().decode([ScrewCalibration].self, from: $0) } ?? []
        calibrations = Dictionary(saved.map { ($0.mode, $0) }, uniquingKeysWith: { $1 })
        source = Self.makeSource(simulated: simulated)
        guidance = makeGuidance()
    }

    private static func makeSource(simulated: Bool) -> any FrameSource {
        simulated ? SyntheticFrameSource() : CameraService()
    }

    // MARK: Lifecycle

    /// Starts the camera and lets remotes connect (scope-camera screen visible).
    func activate() {
        startRemoteHost()
        start()
    }

    /// Stops the camera and disconnects remotes (screen gone or app in the background).
    func deactivate() {
        stop()
        stopRemoteHost()
    }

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
        detector.reset()
        framesPerSecond = 0
        lastFrameTime = nil
        guidance = makeGuidance()
        publishState()
        let source = self.source
        Task { await source.stop() }
    }

    // MARK: Remote control

    private func startRemoteHost() {
        guard remoteHost == nil else { return }
        let host = RemoteHost(deviceName: UIDevice.current.name)
        remoteHost = host
        let events = host.events
        host.start()
        remoteTask = Task { [weak self] in
            for await event in events {
                guard let self else { return }
                switch event {
                case .ready:
                    break
                case .viewersChanged(let n):
                    self.remoteViewers = n
                case .command(let command):
                    self.perform(command)
                case .failed(let message):
                    self.statusMessage = "Remote control unavailable: \(message)"
                }
                self.publishState()
            }
        }
    }

    private func stopRemoteHost() {
        remoteHost?.stop()
        remoteHost = nil
        remoteTask?.cancel()
        remoteTask = nil
        remoteViewers = 0
    }

    private func publishState() {
        remoteHost?.publish(state: sessionState(isCapturing: runTask != nil && latestImage != nil))
    }

    // MARK: ControlSurface

    func setAnalysisMode(_ mode: AnalysisMode) {
        guard mode != analysisMode else { return }
        analysisMode = mode
        estimator.reset()
        estimate = nil
        detector.reset()
        calibrator = nil // calibrations are per mode
        guidance = makeGuidance()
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

    // MARK: Guidance

    func startScrewCalibration() {
        calibrator = ScrewCalibrator(mode: analysisMode)
        estimator.reset()
        estimate = nil
        detector.reset()
        guidance = makeGuidance()
    }

    func confirmScrewTurned() {
        guard var cal = calibrator, case .awaitingTurn(let screw) = cal.phase else { return }
        if let synthetic = source as? SyntheticFrameSource {
            let turns = cal.step
            Task { await synthetic.turnScrew(screw, turns: turns) }
        }
        cal.confirmTurn()
        calibrator = cal
        estimator.reset() // measure only frames taken after the turn
        estimate = nil
        guidance = makeGuidance()
    }

    func cancelScrewCalibration() {
        calibrator = nil
        guidance = makeGuidance()
    }

    func clearScrewCalibration() {
        calibrations[analysisMode] = nil
        persistCalibrations()
        guidance = makeGuidance()
    }

    func setSoundCues(_ enabled: Bool) {
        soundCues = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.soundCues)
    }

    func simulateScrewTurn(_ instruction: ScrewInstruction) {
        guard let synthetic = source as? SyntheticFrameSource else { return }
        Task { await synthetic.turnScrew(instruction.screw, turns: instruction.turns) }
        estimator.reset() // the pattern just changed
        estimate = nil
    }

    /// Advances the calibration wizard and the collimation detector after each frame.
    private func updateGuidance() {
        if var cal = calibrator, cal.phase.isMeasuring, let e = estimate,
           e.sampleCount >= Self.calibrationSamples, e.confidence >= 0.35 {
            cal.record(GuidanceSolver.errorVector(e))
            estimator.reset()
            estimate = nil
            if let result = cal.result {
                calibrations[result.mode] = result
                persistCalibrations()
                calibrator = nil
                feedback.calibrationFinished()
            } else {
                calibrator = cal
                feedback.step()
            }
        }
        if calibrator == nil {
            let became = detector.update(
                estimate: estimate,
                threshold: CollimationThresholds.threshold(for: analysisMode),
                time: ProcessInfo.processInfo.systemUptime
            )
            if became { feedback.collimated(withSound: soundCues) }
        }
        guidance = makeGuidance()
    }

    private func makeGuidance() -> GuidanceState {
        var g = GuidanceState(
            mode: analysisMode,
            isCalibrated: calibrations[analysisMode] != nil,
            calibrationStep: ScrewCalibrator.step(for: analysisMode)
        )
        if let cal = calibrator {
            g.calibrationPhase = cal.phase
            g.measurementProgress = min(1, Double(estimate?.sampleCount ?? 0) / Double(Self.calibrationSamples))
            return g
        }
        g.isCollimated = detector.isCollimated
        if !g.isCollimated, let c = calibrations[analysisMode], let e = estimate, e.mode == analysisMode, e.sampleCount >= 5 {
            g.instructions = GuidanceSolver.solve(error: GuidanceSolver.errorVector(e), calibration: c)
        }
        return g
    }

    private func persistCalibrations() {
        if let data = try? JSONEncoder().encode(Array(calibrations.values)) {
            UserDefaults.standard.set(data, forKey: Keys.calibrations)
        }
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

        updateGuidance()
        runAutoExposure(result, now: now)
        publishState()
        if remoteViewers > 0 {
            remoteHost?.publish(frame: image, result: result)
        }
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
