// CollimationBuddy/Session/LocalSession.swift
//
// Purpose:
//   The scope camera's session: runs the camera and the analysis, guides the user, controls the
//   mount and serves the remotes.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CelestronAUX
import CollimationCore
import CollimationUI
import Foundation
import Observation
import RemoteLink
#if os(iOS)
import UIKit
#elseif os(macOS)
import AppKit
#endif

/// The scope-camera session: frames → analysis → smoothing → auto exposure → guidance,
/// shared with remotes (iPads, Macs, other iPhones) over the network.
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
    private(set) var screwPlacement: ScrewPlacement?
    private(set) var soundCues: Bool
    private(set) var remoteViewers = 0
    /// Remotes waiting to pair; their PINs are shown on screen.
    private(set) var pairingRequests: [PairingRequest] = []
    private(set) var pairedRemoteCount = PairingStore.pairedRemotes.pairedCount
    /// Remotes may also connect over Bluetooth LE.
    private(set) var allowsBluetoothRemotes = UserDefaults.standard.bool(forKey: Keys.bluetoothRemotes)
    /// Why Bluetooth remotes cannot connect (e.g. Bluetooth is off), or nil.
    private(set) var bluetoothProblem: String?
    private(set) var mount = MountState()
    private(set) var mountLog: [MountLogEntry] = []
    private(set) var tolerance: CollimationTolerance
    private(set) var recordedFrames: Int?
    private(set) var autoRecenter: Bool
    private(set) var compensatesBacklash = UserDefaults.standard.bool(forKey: Keys.compensatesBacklash)
    private(set) var focus: FocusReading?
    private(set) var seeing: SeeingReading?
    /// Stars to collimate on; see LocalSession+Stars.swift.
    var starGuide = StarGuideState()
    @ObservationIgnored var pointing = PointingModel()
    /// Raised each time the star syncs are forgotten, so a sync still being read from the mount can tell it is stale.
    @ObservationIgnored var syncEpoch = 0
    @ObservationIgnored var locator: Locator?
    @ObservationIgnored var starTask: Task<Void, Never>?
    /// Frames are turned and mirrored by this before analysis and display (saved; 90° suits an
    /// upright iPhone).
    private(set) var imageOrientation: ImageOrientation
    /// Telescope profiles; the active one holds calibrations, orientation, camera settings and
    /// the mount calibration.
    @ObservationIgnored private var profileStore: ProfileStore
    /// Lets the developer's other apps on this device read the calibrations.
    @ObservationIgnored private var sharing = CalibrationSharing(defaults: .standard, file: SharedCalibrations.file(),
                                                                 device: LocalSession.deviceModel)
    private(set) var profiles: [ProfileSummary] = []
    private(set) var activeProfileID: UUID?
    /// Collimation sessions per profile, kept on this iPhone.
    @ObservationIgnored private let history = HistoryStore.standard()
    @ObservationIgnored private var logger = SessionLogger()
    private(set) var historyRevision = 0

    @ObservationIgnored private var source: any FrameSource
    @ObservationIgnored private var runTask: Task<Void, Never>?
    /// On the Mac, the next attempt to start a camera that was missing or unplugged.
    @ObservationIgnored private var retryTask: Task<Void, Never>?
    /// `statusMessage` says why the camera isn't running; the first frame clears it.
    @ObservationIgnored private var statusIsCameraProblem = false
    /// Why the camera refused the last settings, until it takes some; nil when it did not.
    @ObservationIgnored private var settingsProblem: String?
    /// The source's last stop; the next run waits for it, so stop and start reach the source in order.
    @ObservationIgnored private var stopTask: Task<Void, Never>?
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
    /// Notices when a screw calibration may no longer fit.
    @ObservationIgnored private var calibrationMonitor = CalibrationMonitor()
    @ObservationIgnored private let feedback = FeedbackPlayer()
    // Remote control
    @ObservationIgnored private var remoteHost: RemoteHost?
    @ObservationIgnored private var remoteTask: Task<Void, Never>?
    // Mount
    @ObservationIgnored private(set) var coordinator: MountCoordinator!
    /// Frames taken from the source so far; star measurements wait for fresh ones.
    @ObservationIgnored private var framesDequeued = 0
    @ObservationIgnored private var lastStarFix: (frame: Int, fix: StarFix?) = (0, nil)
    @ObservationIgnored private var lastSavedMountCalibration: MountCalibration?
    @ObservationIgnored private var recorder: FrameRecorder?
    @ObservationIgnored private var focusTracker = FocusTracker()
    @ObservationIgnored private var seeingMonitor = SeeingMonitor()

    /// Smoothed samples needed for one calibration measurement.
    private static let calibrationSamples = 10
    /// While collimating with auto-recenter, recenter when the star is this far off center
    /// (fraction of the frame): off-axis stars show coma that biases the measurement.
    private static let collimatingRecenterBeyond = 0.06

    private enum Keys {
        /// The simulated star keeps its own camera settings, outside profiles: real-camera settings
        /// (say, a short daytime exposure on the telephoto lens) can leave it too dim to see, and
        /// its changes must not leak back.
        static let simulatedSettings = "simulatedCameraSettings"
        /// Whether automatic exposure is on.
        static let autoExposure = "autoExposure"
        /// Whether the simulated star is used.
        static let simulated = "useSimulatedStar"
        /// Night or day mode.
        static let observingMode = LocalSession.observingModeKey
        /// Whether remotes may connect over Bluetooth.
        static let bluetoothRemotes = "bluetoothRemotes"
        /// Whether sounds are on.
        static let soundCues = "soundCues"
        /// The speed of the arrows.
        static let jogRate = "mountJogRate"
        /// How strict "collimated" is.
        static let tolerance = "collimationTolerance"
        /// Whether the star is recentered while collimating.
        static let autoRecenter = "autoRecenter"
        /// Whether the mount's backlash is measured and made up for.
        static let compensatesBacklash = "compensatesBacklash"
    }

    /// Loads the saved settings and profiles; the camera isn't started yet.
    init() {
        let defaults = UserDefaults.standard
        #if targetEnvironment(simulator)
        let simulated = true // no camera in the Simulator
        #else
        let simulated = defaults.bool(forKey: Keys.simulated)
        #endif
        usesSimulatedStar = simulated
        observingMode = defaults.string(forKey: Keys.observingMode).flatMap(ObservingMode.init) ?? .day
        autoExposure = defaults.object(forKey: Keys.autoExposure) as? Bool ?? true
        let profileStore = ProfilePersistence.load(from: defaults, defaultOrientation: Self.defaultOrientation)
        self.profileStore = profileStore
        let profile = profileStore.active
        cameraSettings = simulated ? Self.savedSimulatedSettings() : profile.cameraSettings
        soundCues = defaults.object(forKey: Keys.soundCues) as? Bool ?? true
        tolerance = defaults.string(forKey: Keys.tolerance).flatMap(CollimationTolerance.init) ?? .standard
        autoRecenter = defaults.object(forKey: Keys.autoRecenter) as? Bool ?? true
        calibrations = Self.byMode(profile.calibrations)
        imageOrientation = profile.orientation
        screwPlacement = simulated ? .simulated(orientation: profile.orientation) : profile.screwPlacement
        let mountCalibration = profile.mountCalibration
        source = Self.makeSource(simulated: simulated)
        guidance = makeGuidance()
        watchForInterruptions()

        lastSavedMountCalibration = mountCalibration
        coordinator = MountCoordinator(
            calibration: mountCalibration,
            measureStar: { [weak self] in await self?.measureStar() },
            optics: { [weak self] in (self?.cameraSettings.zoom ?? 1, self?.cameraSettings.lens ?? .wide) }
        )
        if let rate = defaults.object(forKey: Keys.jogRate) as? Int { coordinator.setJogRate(rate) }
        coordinator.compensatesBacklash = compensatesBacklash
        coordinator.onChange = { [weak self] in self?.mountChanged() }
        mount = coordinator.state
        setUpStarGuide()
        publishProfiles()
        sharing.share(profileStore)
    }

    /// Makes the source of the frames.
    /// - Parameter simulated: Whether to simulate a star instead of using a camera.
    /// - Returns: The source.
    private static func makeSource(simulated: Bool) -> any FrameSource {
        #if os(iOS)
        simulated ? SyntheticFrameSource() : CameraService()
        #else
        simulated ? SyntheticFrameSource() : MacCameraSource()
        #endif
    }

    /// The iPhone's landscape sensor is turned upright; a camera on the Mac is shown as it is.
    private static var defaultOrientation: ImageOrientation {
        #if os(iOS)
        ImageOrientation()
        #else
        ImageOrientation(rotation: .none)
        #endif
    }

    /// Shown to remotes, e.g. "Dave's iPhone".
    static var deviceName: String {
        #if os(iOS)
        UIDevice.current.name
        #else
        Host.current().localizedName ?? "Mac"
        #endif
    }

    /// Saved in recordings, e.g. "iPhone".
    static var deviceModel: String {
        #if os(iOS)
        UIDevice.current.model
        #else
        "Mac"
        #endif
    }

    // MARK: Lifecycle

    /// Starts the camera and lets remotes connect (scope-camera screen visible).
    func activate() {
        startRemoteHost()
        start()
        logger.startSession(profileID: profileStore.activeID)
        FinishingWork.shared.whenQuitting(self) { self.deactivate() }
    }

    /// Stops the camera and disconnects remotes (screen gone, app in the background or quitting).
    func deactivate() {
        FinishingWork.shared.whenQuitting(self, do: nil)
        logger.endSession()
        setRecording(false)
        let coordinator = self.coordinator!
        let time = BackgroundTime("Stop the mount") // iOS may suspend the app before the stop is sent
        FinishingWork.shared.run {
            await coordinator.disconnect() // stops the motors
            time.end()
        }
        stop()
        FinishingWork.shared.run { [stopTask] in await stopTask?.value } // lets go of the camera
        stopRemoteHost()
    }

    /// Starts the camera and handles its frames, unless it is running.
    func start() {
        guard runTask == nil else { return }
        retryTask?.cancel()
        retryTask = nil
        // A retry keeps showing why the camera isn't running until frames arrive.
        if !statusIsCameraProblem { statusMessage = nil }
        let source = self.source
        let settings = cameraSettings
        let gen = generation
        let pendingStop = stopTask
        runTask = Task { [weak self] in
            await pendingStop?.value
            guard !Task.isCancelled else { return } // stopped again while waiting
            do {
                let started = try await source.start(settings: settings)
                guard let self, gen == self.generation else { return }
                self.cameraSettings = started.settings
                self.cameraCapabilities = started.capabilities
                for await frame in started.frames {
                    guard gen == self.generation else { break }
                    if self.statusIsCameraProblem {
                        self.statusIsCameraProblem = false
                        self.statusMessage = nil
                    }
                    await self.process(frame, generation: gen)
                }
                guard gen == self.generation else { return }
                if let error = (source as? any CameraErrorReporting)?.lastError {
                    self.cameraFailed(error, generation: gen)
                } else {
                    self.cameraFailed("The camera stopped sending frames.", retry: false, generation: gen)
                }
            } catch {
                guard let self, gen == self.generation else { return }
                self.cameraFailed(error, generation: gen)
            }
        }
    }

    /// Shows why the camera couldn't be started.
    /// - Parameters:
    ///   - error: What went wrong.
    ///   - gen: Which run of the camera it belongs to; an older one is ignored.
    private func cameraFailed(_ error: any Error, generation gen: Int) {
        let missing = (error as? ZWOCameraError)?.isCameraMissing ?? false
        cameraFailed(error.localizedDescription, retry: missing, generation: gen)
    }

    /// Shows why the camera stopped. On the Mac, a camera that is missing or unplugged
    /// (`retry`) is retried every few seconds, so plugging it in (or back in) starts it. After
    /// any other error the message stays until the camera is started again by hand.
    /// - Parameters:
    ///   - message: Why, for the user.
    ///   - retry: Whether to try again by itself.
    ///   - gen: Which run of the camera it belongs to; an older one is ignored.
    private func cameraFailed(_ message: String, retry: Bool, generation gen: Int) {
        statusMessage = message
        #if os(iOS)
        if !usesSimulatedStar { statusMessage = message + " To try again, switch to another app and back." }
        #else
        guard !usesSimulatedStar else { return }
        statusIsCameraProblem = true
        // Don't leave a frozen frame and a stale rate under the message.
        latestImage = nil
        latestResult = nil
        framesPerSecond = 0
        lastFrameTime = nil
        guard retry else {
            statusMessage = message + " To try again, turn Simulated Star on and off in Settings."
            publishState()
            return // runTask stays set, so nothing restarts the camera until it is stopped
        }
        runTask = nil
        publishState()
        retryTask?.cancel()
        retryTask = Task { [weak self] in
            try? await Task.sleep(for: .seconds(3))
            guard !Task.isCancelled, let self, gen == self.generation, !self.usesSimulatedStar else { return }
            self.retryTask = nil
            self.start()
        }
        #endif
    }

    /// Stops the source and clears everything it put on screen.
    func stop() {
        generation += 1
        runTask?.cancel()
        runTask = nil
        retryTask?.cancel()
        retryTask = nil
        pendingSettings = nil // the next start uses cameraSettings
        let applying = applyTask
        applyTask = nil
        statusIsCameraProblem = false // the next start clears the message
        latestImage = nil
        latestResult = nil
        estimator.reset()
        estimate = nil
        detector.reset()
        resetFocus()
        resetSeeing()
        framesPerSecond = 0
        lastFrameTime = nil
        guidance = makeGuidance()
        publishState()
        let source = self.source
        let previousStop = stopTask
        stopTask = Task {
            await previousStop?.value
            await applying?.value
            await source.stop()
        }
    }

    // MARK: Remote control

    /// How the message starts when remotes can't connect; it goes away when they can again.
    private static let remoteProblem = "Remote control unavailable"

    /// Starts accepting remotes, unless it already does.
    private func startRemoteHost() {
        guard remoteHost == nil else { return }
        let host = RemoteHost(deviceName: Self.deviceName)
        remoteHost = host
        let events = host.events
        host.setBluetoothEnabled(allowsBluetoothRemotes)
        host.start()
        remoteTask = Task { [weak self] in
            for await event in events {
                guard let self else { return }
                switch event {
                case .ready:
                    if self.statusMessage?.hasPrefix(Self.remoteProblem) == true { self.statusMessage = nil }
                case .viewersChanged(let n):
                    self.remoteViewers = n
                case .pairingRequested(let request):
                    self.pairingRequests.append(request)
                case .bluetoothProblem(let problem):
                    self.bluetoothProblem = problem
                case .pairingEnded(let id):
                    self.pairingRequests.removeAll { $0.id == id }
                    self.pairedRemoteCount = PairingStore.pairedRemotes.pairedCount
                case .command(.requestHistory(let id)):
                    self.remoteHost?.broadcast(.history(profileID: id, entries: self.history.entries(for: id)))
                case .command(.requestHistoryPicture(let id, let after)):
                    self.remoteHost?.broadcast(.historyPicture(entryID: id, after: after,
                                                               jpeg: self.history.picture(for: id, after: after)))
                case .command(let command):
                    self.perform(command)
                case .failed(let message):
                    self.statusMessage = "\(Self.remoteProblem): \(message)"
                }
                self.publishState()
            }
        }
    }

    /// Lets remotes connect over Bluetooth, or not, and remembers it.
    /// - Parameter enabled: Whether it is on.
    func setAllowsBluetoothRemotes(_ enabled: Bool) {
        allowsBluetoothRemotes = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.bluetoothRemotes)
        remoteHost?.setBluetoothEnabled(enabled)
        if !enabled { bluetoothProblem = nil }
    }

    /// Unpairs every iPad and Mac; connected ones are disconnected and must enter a new PIN.
    func forgetPairedRemotes() {
        if let remoteHost {
            remoteHost.forgetPairedRemotes()
        } else {
            PairingStore.pairedRemotes.removeAll()
        }
        pairedRemoteCount = 0
    }

    /// Stops accepting remotes and hangs up on them.
    private func stopRemoteHost() {
        remoteHost?.stop()
        remoteHost = nil
        remoteTask?.cancel()
        remoteTask = nil
        remoteViewers = 0
        pairingRequests = []
        bluetoothProblem = nil
    }

    /// Sends the session's state to the remotes.
    private func publishState() {
        remoteHost?.publish(state: sessionState(isCapturing: runTask != nil && latestImage != nil))
    }

    // MARK: ControlSurface

    /// Switches between coarse and fine analysis, starting the measurements afresh.
    /// - Parameter mode: The mode.
    func setAnalysisMode(_ mode: AnalysisMode) {
        guard mode != analysisMode else { return }
        analysisMode = mode
        estimator.reset()
        estimate = nil
        detector.reset()
        calibrator = nil // calibrations are per mode
        calibrationMonitor.restart()
        guidance = makeGuidance()
        resetFocus()
        resetSeeing()
    }

    /// Switches between night and day mode, and remembers it.
    /// - Parameter mode: The mode.
    func setObservingMode(_ mode: ObservingMode) {
        observingMode = mode
        UserDefaults.standard.set(mode.rawValue, forKey: Keys.observingMode)
        // The coordinator keeps the wish, so a reconnect follows the current mode; it sends
        // the command only while connected.
        let coordinator = self.coordinator!
        Task { await coordinator.setTracking(enabled: mode != .day) }
    }

    /// Changes the camera settings.
    /// - Parameter settings: The settings; limited to what the camera can do.
    func setCameraSettings(_ settings: CameraSettings) {
        let s = cameraCapabilities?.clamped(settings) ?? settings
        let opticsChanged = s.zoom != cameraSettings.zoom || s.lens != cameraSettings.lens
        if opticsChanged {
            estimator.reset() // pixel scale changed
            resetFocus()
            resetSeeing()
        }
        cameraSettings = s
        if opticsChanged { coordinator.refreshCalibrationState() }
        persistSettings()
        guard runTask != nil else { return } // the next start uses them
        pendingSettings = s
        guard applyTask == nil else { return } // the running task picks up the newest value
        let source = self.source
        let gen = generation // after a stop or a switch of source, the result belongs to the old source
        applyTask = Task { [weak self] in
            while gen == self?.generation, let next = self?.pendingSettings {
                self?.pendingSettings = nil
                do {
                    let (applied, caps) = try await source.apply(next)
                    guard let self, gen == self.generation else { return }
                    self.cameraCapabilities = caps
                    if let problem = self.settingsProblem, self.statusMessage == problem { self.statusMessage = nil }
                    self.settingsProblem = nil
                    if self.pendingSettings == nil {
                        self.cameraSettings = applied
                        self.persistSettings()
                    }
                } catch {
                    guard let self, gen == self.generation else { return }
                    self.settingsProblem = error.localizedDescription
                    self.statusMessage = self.settingsProblem
                }
            }
            if gen == self?.generation { self?.applyTask = nil }
        }
    }

    /// Turns automatic exposure on or off, and remembers it.
    /// - Parameter enabled: Whether it is on.
    func setAutoExposure(_ enabled: Bool) {
        autoExposure = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.autoExposure)
    }

    /// Switches between the camera and the simulated star, and restarts with it.
    /// - Parameter enabled: Whether it is on.
    func setUsesSimulatedStar(_ enabled: Bool) {
        guard enabled != usesSimulatedStar else { return }
        if mount.connection != .disconnected { // the mount kind follows the star
            let coordinator = self.coordinator!
            Task { await coordinator.disconnect() }
        }
        let wasRunning = runTask != nil || retryTask != nil
        stop()
        persistSettings() // under the source being left
        usesSimulatedStar = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.simulated)
        cameraSettings = enabled ? Self.savedSimulatedSettings() : profileStore.active.cameraSettings
        cameraCapabilities = nil
        coordinator.refreshCalibrationState() // zoom and lens may differ
        source = Self.makeSource(simulated: enabled)
        calibrationMonitor.doubtAll() // a calibration for the simulated star doesn't fit the real one
        loadScrewPlacement()
        guidance = makeGuidance()
        watchForInterruptions()
        if wasRunning { start() }
    }

    // MARK: Guidance

    /// Starts learning what the screws do in the present mode.
    func startScrewCalibration() {
        calibrator = ScrewCalibrator(mode: analysisMode)
        estimator.reset()
        estimate = nil
        detector.reset()
        guidance = makeGuidance()
        recenterForScrewStep() // measure the baseline with the star centered
    }

    /// The user has turned the screw: measures again.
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
        recenterForScrewStep() // a screw turn moves the star; measure it centered again
    }

    /// Auto-recenter: put the star back in the middle before a screw-calibration measurement.
    /// Frames taken while the mount moves are not measured, so the measurement waits for it.
    private func recenterForScrewStep() {
        guard autoRecenter, coordinator.canRecenter else { return }
        coordinator.recenter()
    }

    /// Turns recentering while collimating on or off, and remembers it.
    /// - Parameter enabled: Whether it is on.
    func setAutoRecenter(_ enabled: Bool) {
        autoRecenter = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.autoRecenter)
    }

    /// Starts the focus measurement afresh.
    func resetFocus() {
        focusTracker.reset()
        focus = nil
    }

    /// Starts the seeing measurement afresh.
    private func resetSeeing() {
        seeingMonitor.reset()
        seeing = nil
    }

    /// Collimating with screw guidance (the wizard, or calibrated instructions), not yet done.
    private var isCollimating: Bool {
        calibrator != nil || (calibrations[analysisMode] != nil && !detector.isCollimated)
    }

    /// Stops the screw calibration without saving it.
    func cancelScrewCalibration() {
        calibrator = nil
        guidance = makeGuidance()
    }

    /// Goes on with the calibration that `GuidanceState.calibrationDoubt` is about.
    func keepScrewCalibration() {
        calibrationMonitor.keep(analysisMode, of: calibrations.values)
        guidance = makeGuidance()
    }

    /// Forgets the screw calibration of the present mode.
    func clearScrewCalibration() {
        calibrations[analysisMode] = nil
        persistCalibrations()
        guidance = makeGuidance()
    }

    /// Turns the sounds on or off, and remembers it.
    /// - Parameter enabled: Whether it is on.
    func setSoundCues(_ enabled: Bool) {
        soundCues = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.soundCues)
    }

    /// Turns a screw of the simulated telescope; does nothing with a real camera.
    /// - Parameter instruction: The turn.
    func simulateScrewTurn(_ instruction: ScrewInstruction) {
        guard let synthetic = source as? SyntheticFrameSource else { return }
        Task { await synthetic.turnScrew(instruction.screw, turns: instruction.turns) }
        estimator.reset() // the pattern just changed
        estimate = nil
    }

    /// Advances the calibration wizard and the collimation detector after each frame.
    /// - Parameter measured: Whether the frame could be measured (its star was found).
    private func updateGuidance(measured: Bool) {
        if var cal = calibrator, cal.phase.isMeasuring, let e = estimate,
           e.sampleCount >= Self.calibrationSamples, e.confidence >= 0.35 {
            cal.record(GuidanceSolver.errorVector(e))
            estimator.reset()
            estimate = nil
            if let result = cal.result {
                calibrations[result.mode] = result
                persistCalibrations()
                calibrator = nil
                calibrationMonitor.calibrated(result.mode)
                moveScrews(to: result)
                feedback.calibrationFinished()
            } else {
                calibrator = cal
                feedback.step()
            }
        }
        var became = false
        if calibrator == nil {
            became = detector.update(
                estimate: estimate,
                threshold: CollimationThresholds.threshold(for: analysisMode, tolerance: tolerance),
                time: ProcessInfo.processInfo.systemUptime,
                measured: measured
            )
            if became { feedback.collimated(withSound: soundCues) }
            calibrationMonitor.observe(estimate, measured: measured, isCalibrated: calibrations[analysisMode] != nil,
                                       isCollimated: detector.isCollimated, time: Date().timeIntervalSinceReferenceDate)
        }
        logHistory()
        guidance = makeGuidance()
    }

    // MARK: History

    /// Logs the readings that belong in the history.
    private func logHistory() {
        let actions = logger.observe(
            estimate: estimate, seeing: seeing?.rating, isCollimated: calibrator == nil && detector.isCollimated,
            canLog: !usesSimulatedStar && calibrator == nil && mount.activity == .idle, now: Date()
        )
        for action in actions {
            let (entry, after) = switch action {
            case .began(let e): (e, false)
            case .collimated(let e): (e, true)
            }
            history.save(entry)
            if let image = latestImage, let jpeg = ImageCodec.encodeJPEG(image, quality: 0.7, maxDimension: 480) {
                history.setPicture(jpeg, for: entry.id, after: after)
            }
            historyRevision += 1
        }
    }

    /// A telescope's past sessions.
    /// - Parameter profileID: The telescope profile.
    /// - Returns: The sessions, newest first.
    func history(for profileID: UUID) async -> [SessionLogEntry]? {
        history.entries(for: profileID)
    }

    /// A picture from the history.
    /// - Parameters:
    ///   - entryID: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    /// - Returns: The JPEG data, or nil when there is none.
    func historyPicture(_ entryID: UUID, after: Bool) async -> Data? {
        history.picture(for: entryID, after: after)
    }

    /// Deletes an entry from the history.
    /// - Parameter id: Its identifier.
    func deleteHistoryEntry(_ id: UUID) {
        logger.discard(entryID: id) // deleting the session in progress: don't log it again
        history.delete(id)
        historyRevision += 1
        publishState()
    }

    /// Works out what to show the user now.
    /// - Returns: The guidance.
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
        g.pictureIsMirrored = trustedCalibration(for: analysisMode).flatMap(ScrewPlacement.isMirrored(in:))
        if !g.isCollimated, g.isCalibrated { g.calibrationDoubt = calibrationMonitor.doubt(for: analysisMode) }
        if !g.isCollimated, g.calibrationDoubt == nil, let c = calibrations[analysisMode], let e = estimate, e.mode == analysisMode, e.sampleCount >= 5 {
            g.instructions = GuidanceSolver.solve(error: GuidanceSolver.errorVector(e), calibration: c)
        }
        return g
    }

    /// Saves the screw calibrations in the active profile.
    private func persistCalibrations() {
        let values = calibrations.values.sorted { $0.mode.rawValue < $1.mode.rawValue }
        updateActiveProfile { $0.calibrations = values }
    }

    /// Sorts calibrations by their mode.
    /// - Parameter list: The calibrations; of two for one mode the last counts.
    /// - Returns: The calibration of each mode.
    private static func byMode(_ list: [ScrewCalibration]) -> [AnalysisMode: ScrewCalibration] {
        Dictionary(list.map { ($0.mode, $0) }, uniquingKeysWith: { $1 })
    }

    // MARK: Profiles

    /// Shows the profiles as they are now.
    private func publishProfiles() {
        profiles = profileStore.summaries
        activeProfileID = profileStore.activeID
    }

    /// Switches to another telescope profile.
    /// - Parameter id: Its identifier.
    func selectProfile(_ id: UUID) {
        changeProfiles { $0.select(id) }
    }

    /// Adds a telescope profile and switches to it.
    /// - Parameter name: Its name.
    func createProfile(named name: String) {
        changeProfiles { try $0.create(name: name, orientation: Self.defaultOrientation) }
    }

    /// Deletes a telescope profile and its history; the last one stays.
    /// - Parameter id: Its identifier.
    func deleteProfile(_ id: UUID) {
        let existed = profileStore.profiles.contains { $0.id == id } && profileStore.profiles.count > 1
        changeProfiles { try $0.delete(id) }
        if existed {
            history.deleteAll(profileID: id)
            historyRevision += 1
            publishState()
        }
    }

    /// Changes the profiles, saves them, and takes over the active one's settings when it has changed.
    /// - Parameter change: Makes the change; an error it throws is shown.
    private func changeProfiles(_ change: (inout ProfileStore) throws -> Void) {
        let before = profileStore.activeID
        do {
            try change(&profileStore)
        } catch {
            statusMessage = error.localizedDescription
            publishState()
            return
        }
        saveProfiles()
        publishProfiles()
        if profileStore.activeID != before { loadActiveProfile() }
        publishState()
    }

    /// Puts the active profile's telescope setup in place of the previous one's.
    private func loadActiveProfile() {
        let profile = profileStore.active
        logger.startSession(profileID: profile.id) // a new telescope: a new history entry
        calibrator = nil
        calibrationMonitor.doubtAll() // the camera goes from one telescope to another
        calibrations = Self.byMode(profile.calibrations)
        imageOrientation = profile.orientation
        loadScrewPlacement()
        // Camera first: whether the mount calibration is usable depends on the zoom and lens.
        if !usesSimulatedStar { setCameraSettings(profile.cameraSettings) }
        lastSavedMountCalibration = profile.mountCalibration
        coordinator.setCalibration(profile.mountCalibration) // also stops motion and Keep Centered
        mount = coordinator.state
        estimator.reset()
        estimate = nil
        detector.reset()
        resetFocus()
        resetSeeing()
        guidance = makeGuidance()
    }

    // MARK: Tuning

    /// Turns the image a further 90° clockwise.
    func rotateImage() {
        var o = imageOrientation
        o.rotation = o.rotation.next
        setImageOrientation(o)
    }

    /// Mirrors the image left to right, or not.
    /// - Parameter on: Whether to mirror it.
    func setFlipHorizontal(_ on: Bool) {
        var o = imageOrientation
        o.flipHorizontal = on
        setImageOrientation(o)
    }

    /// Mirrors the image top to bottom, or not.
    /// - Parameter on: Whether to mirror it.
    func setFlipVertical(_ on: Bool) {
        var o = imageOrientation
        o.flipVertical = on
        setImageOrientation(o)
    }

    /// Turns and mirrors the image, taking the calibrations along.
    /// - Parameter orientation: The new orientation.
    func setImageOrientation(_ orientation: ImageOrientation) {
        guard orientation != imageOrientation else { return }
        let delta = orientation.change(from: imageOrientation)
        imageOrientation = orientation
        // Calibrations are directions in the image: turn and mirror them with it.
        calibrations = calibrations.mapValues { $0.transformed(by: delta) }
        screwPlacement = screwPlacement?.transformed(by: delta)
        updateActiveProfile {
            $0.orientation = orientation
            $0.screwPlacement = $0.screwPlacement?.transformed(by: delta)
        }
        persistCalibrations()
        coordinator.transformCalibration(by: delta)
        // Measurements in the old orientation no longer apply.
        if mount.activity != .idle { coordinator.stop() }
        calibrator = nil
        calibrationMonitor.restart()
        estimator.reset()
        estimate = nil
        detector.reset()
        guidance = makeGuidance()
        publishState()
    }

    /// Sets how strict "collimated" is, and remembers it.
    /// - Parameter tolerance: The tolerance.
    func setTolerance(_ tolerance: CollimationTolerance) {
        self.tolerance = tolerance
        UserDefaults.standard.set(tolerance.rawValue, forKey: Keys.tolerance)
        detector.reset() // judge again against the new threshold
        guidance = makeGuidance()
    }

    /// Starts or stops recording frames.
    /// - Parameter enabled: Whether it is on.
    func setRecording(_ enabled: Bool) {
        if enabled {
            guard recorder == nil else { return }
            do {
                let docs = try FileManager.default.url(for: .documentDirectory, in: .userDomainMask, appropriateFor: nil, create: true)
                let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
                recorder = try FrameRecorder(
                    parent: docs.appendingPathComponent("Recordings", isDirectory: true),
                    info: RecordingInfo(appVersion: version, device: Self.deviceModel,
                                        observingMode: observingMode, usesSimulatedStar: usesSimulatedStar)
                )
                recordedFrames = 0
            } catch {
                statusMessage = "Could not start recording: \(error.localizedDescription)"
            }
        } else if let recorder {
            self.recorder = nil
            recordedFrames = nil
            FinishingWork.shared.run { await recorder.finish() }
        }
        publishState()
    }

    /// Records a frame when recording is on and the mount is still.
    /// - Parameters:
    ///   - image: The frame.
    ///   - result: Its analysis.
    private func record(_ image: LumaImage, _ result: AnalysisResult) {
        guard let recorder, mount.activity == .idle else { return } // skip frames smeared by moves
        if recorder.add(image, result: result, mode: analysisMode, settings: cameraSettings) {
            recordedFrames = recorder.frameCount
        }
        if recorder.isFull { setRecording(false) }
    }

    // MARK: Mount

    /// Connects to the mount: the simulated one with the simulated star, SkyPortal otherwise.
    func connectMount() {
        let simulated = usesSimulatedStar
        let controller: any MountController
        if simulated, let synthetic = source as? SyntheticFrameSource {
            controller = SimulatedMount { delta in await synthetic.moveStar(by: delta) }
        } else {
            controller = AUXMount()
        }
        let coordinator = self.coordinator!
        let day = observingMode == .day
        forgetStarSyncs() // a new connection may be to a mount that was switched off since
        Task { await coordinator.connect(controller, simulated: simulated, stopTracking: day) }
    }

    /// Disconnects the mount and forgets the synced stars.
    func disconnectMount() {
        forgetStarSyncs()
        let coordinator = self.coordinator!
        Task { await coordinator.disconnect() }
    }

    /// Reads the mount's positions into the log.
    func probeMount() {
        let coordinator = self.coordinator!
        Task { await coordinator.probe() }
    }

    /// Takes over the mount's state, and starts measuring afresh when it moved.
    private func mountChanged() {
        let wasMoving = mount.activity != .idle
        let wasConnected = mount.connection.isConnected
        mount = coordinator.state
        if wasConnected, !mount.connection.isConnected {
            // The mount may come back switched off and on again, with its axis positions reset.
            let hadSyncs = !pointing.syncs.isEmpty
            forgetStarSyncs()
            if hadSyncs {
                starGuide.message = "The connection to the mount was lost, so sync on a star again before slewing."
            }
        }
        mountLog = coordinator.log
        if wasMoving, mount.activity == .idle {
            estimator.reset() // measure only frames taken after the move
            estimate = nil
        }
        if coordinator.calibration != lastSavedMountCalibration {
            let calibration = coordinator.calibration
            lastSavedMountCalibration = calibration
            updateActiveProfile { $0.mountCalibration = calibration }
        }
        publishState()
    }

    /// The star position in a frame taken after this call (the camera pipeline holds a frame or
    /// two, so wait for the third new one). Nil if no star is found within a few seconds.
    /// - Returns: Where the star is, or nil.
    private func measureStar() async -> StarFix? {
        let start = framesDequeued
        let timeout = ContinuousClock.now + .seconds(3 + 4 * cameraSettings.exposureDuration)
        while ContinuousClock.now < timeout {
            try? await Task.sleep(for: .milliseconds(30))
            if Task.isCancelled { return nil }
            if lastStarFix.frame >= start + 3, let fix = lastStarFix.fix { return fix }
        }
        return nil
    }

    // MARK: Processing

    /// Analyzes a frame and updates everything that depends on it.
    /// - Parameters:
    ///   - frame: The frame.
    ///   - gen: Which run of the camera it belongs to; an older one is ignored.
    private func process(_ frame: CapturedFrame, generation gen: Int) async {
        framesDequeued += 1
        let frameNumber = framesDequeued
        let mode = analysisMode
        let orientation = imageOrientation
        let raw = frame.image
        let (image, result) = await Task.detached(priority: .userInitiated) {
            let image = raw.oriented(orientation)
            return (image, RingAnalyzer.analyze(image, mode: mode))
        }.value
        // Discard if the source was stopped/switched, or the mode or orientation changed during analysis.
        guard gen == generation, mode == analysisMode, orientation == imageOrientation else { return }

        latestImage = image
        latestResult = result
        let fix = result.starOffsetFromFrameCenter.map {
            StarFix(offset: $0, frameWidth: result.imageWidth, frameHeight: result.imageHeight)
        }
        lastStarFix = (frameNumber, fix)
        if mount.activity == .idle {
            estimator.add(result)
            estimate = estimator.estimate
        } else {
            // The scope is moving: frames are smeared and the star is moving.
            estimator.reset()
            estimate = nil
        }
        coordinator.observe(fix, recenterBeyond: autoRecenter && isCollimating ? Self.collimatingRecenterBeyond : nil)
        if mode == .fine, mount.activity == .idle, let hfr = result.halfFluxRadius {
            focusTracker.add(hfr)
            focus = focusTracker.reading
        }
        if mount.activity == .idle { // a moving scope smears the pattern
            seeingMonitor.add(result, time: frame.timestamp)
        }
        seeing = seeingMonitor.reading(threshold: CollimationThresholds.threshold(for: mode, tolerance: tolerance))
        record(image, result)

        let now = Date()
        if let last = lastFrameTime {
            let fps = 1 / max(now.timeIntervalSince(last), 0.001)
            framesPerSecond = framesPerSecond == 0 ? fps : 0.9 * framesPerSecond + 0.1 * fps
        }
        lastFrameTime = now

        updateGuidance(measured: result.isUsable)
        runAutoExposure(result, now: now)
        publishState()
        if remoteViewers > 0 {
            remoteHost?.publish(frame: image, result: result)
        }
    }

    /// Saves the camera settings: the simulated star's on their own, the camera's in the profile.
    private func persistSettings() {
        if usesSimulatedStar {
            if let data = try? JSONEncoder().encode(cameraSettings) {
                UserDefaults.standard.set(data, forKey: Keys.simulatedSettings)
            }
        } else {
            let settings = cameraSettings
            updateActiveProfile { $0.cameraSettings = settings }
        }
    }

    /// The camera settings saved for the simulated star.
    /// - Returns: The settings, or the default ones.
    private static func savedSimulatedSettings() -> CameraSettings {
        UserDefaults.standard.data(forKey: Keys.simulatedSettings)
            .flatMap { try? JSONDecoder().decode(CameraSettings.self, from: $0) } ?? .default
    }
}

// MARK: - Automatic exposure

extension LocalSession {
    /// Adjusts the exposure when automatic exposure is on and the frame is too dark or too bright.
    /// - Parameters:
    ///   - result: The frame's analysis.
    ///   - now: The time.
    private func runAutoExposure(_ result: AnalysisResult, now: Date) {
        // Fine mode deliberately overexposes the core to show the rings; leave it manual.
        guard autoExposure, analysisMode == .coarse, applyTask == nil,
              now.timeIntervalSince(lastExposureChange) > 0.7,
              let caps = cameraCapabilities, caps.manualExposure,
              let next = ExposureAssistant.suggest(current: cameraSettings, capabilities: caps, result: result)
        else { return }
        lastExposureChange = now
        setCameraSettings(next)
    }
}

// MARK: - Screws on the picture

extension LocalSession {
    /// Marks the screws on the picture and remembers where they are, except for the simulated star.
    /// - Parameter placement: Where they are, or nil to stop marking them.
    func setScrewPlacement(_ placement: ScrewPlacement?) {
        var placement = placement
        for mode in AnalysisMode.allCases {
            if let calibration = trustedCalibration(for: mode) { placement?.learn(from: calibration) }
        }
        keepScrewPlacement(placement)
        publishState()
    }

    /// Moves the marks to where a new calibration shows the screws.
    /// - Parameter calibration: The calibration.
    private func moveScrews(to calibration: ScrewCalibration) {
        guard var placement = screwPlacement else { return }
        placement.follow(calibration)
        keepScrewPlacement(placement)
    }

    /// Shows the placement of the star in use: the profile's, or the simulated star's own.
    private func loadScrewPlacement() {
        screwPlacement = usesSimulatedStar ? .simulated(orientation: imageOrientation) : profileStore.active.screwPlacement
    }

    /// Takes over a placement, and saves it unless it is the simulated star's.
    /// - Parameter placement: The placement, or nil.
    private func keepScrewPlacement(_ placement: ScrewPlacement?) {
        screwPlacement = placement
        if !usesSimulatedStar { updateActiveProfile { $0.screwPlacement = placement } }
    }

    /// The calibration of a mode, if it fits as far as is known.
    /// - Parameter mode: The mode.
    /// - Returns: The calibration, or nil.
    private func trustedCalibration(for mode: AnalysisMode) -> ScrewCalibration? {
        calibrationMonitor.doubt(for: mode) == nil ? calibrations[mode] : nil
    }
}

// MARK: - Mount controls

extension LocalSession {
    /// Moves the star with the mount while called repeatedly.
    /// - Parameter direction: Where the star should go on the screen, or nil to stop.
    func jog(_ direction: JogDirection?) { coordinator.jog(direction) }

    /// Sets the speed of the arrows, and remembers it.
    /// - Parameter rate: Hand-control rate. Valid range: 1 to 9; other values are clamped.
    func setJogRate(_ rate: Int) {
        coordinator.setJogRate(rate)
        UserDefaults.standard.set(coordinator.state.jogRate, forKey: Keys.jogRate)
    }

    /// Stops all movement of the mount.
    func stopMount() { coordinator.stop() }
    #if os(macOS)
    /// Stops the mount before the Mac sleeps; returns when the mount has confirmed or doesn't answer.
    func prepareForSleep() async { await coordinator.prepareForSleep() }
    /// Lets the mount move again after the Mac woke up.
    func wake() { coordinator.wake() }
    #endif
    /// Learns how the mount moves the star.
    func calibrateMount() { coordinator.calibrate() }
    /// Forgets how the mount moves the star.
    func clearMountCalibration() { coordinator.clearCalibration() }
    /// Moves the star to the middle with the mount.
    func recenter() { coordinator.recenter() }
    /// Turns keeping the star centered on or off.
    /// - Parameter enabled: Whether it is on.
    func setKeepCentered(_ enabled: Bool) { coordinator.setKeepCentered(enabled) }
    /// Turns measuring the mount's backlash and making up for it on or off, and remembers it.
    /// - Parameter enabled: Whether it is on.
    func setCompensatesBacklash(_ enabled: Bool) {
        compensatesBacklash = enabled
        coordinator.compensatesBacklash = enabled
        UserDefaults.standard.set(enabled, forKey: Keys.compensatesBacklash)
    }
}

// MARK: - Camera interruptions

extension LocalSession {
    /// Hears from an iPhone camera that the system takes away.
    private func watchForInterruptions() {
        #if os(iOS)
        (source as? CameraService)?.onInterruption = { [weak self] message in
            Task { @MainActor in self?.cameraInterrupted(message) }
        }
        #endif
    }

    /// Shows why the camera is not sending frames for now (another app uses it, say). The system
    /// starts it again by itself, and the next frame clears the message.
    /// - Parameter message: Why, for the user.
    private func cameraInterrupted(_ message: String) {
        guard runTask != nil, !usesSimulatedStar else { return }
        statusMessage = message
        statusIsCameraProblem = true
        // Don't leave a frozen frame and a stale rate under the message.
        latestImage = nil
        latestResult = nil
        framesPerSecond = 0
        lastFrameTime = nil
        publishState()
    }
}

extension LocalSession {
    /// Where the mode is saved; the role choice reads it too, for its colors.
    nonisolated static let observingModeKey = "observingMode"
}

// MARK: - Saving profiles

extension LocalSession {
    /// Changes the active profile and saves it.
    /// - Parameter change: Makes the change.
    private func updateActiveProfile(_ change: (inout SetupProfile) -> Void) {
        let before = profileStore.active
        change(&profileStore.active)
        if usesSimulatedStar { sharing.noteSimulated(from: before, to: profileStore.active) }
        saveProfiles()
    }

    /// Saves the profiles, and shares their calibrations with the developer's other apps.
    private func saveProfiles() {
        ProfilePersistence.save(profileStore, to: .standard)
        sharing.share(profileStore)
    }
}
