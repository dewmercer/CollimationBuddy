import CollimationCore
import Foundation
import Observation
import RemoteLink

/// A `ControlSurface` that mirrors a scope camera over the network and forwards actions to it.
@MainActor
@Observable
public final class RemoteSession: ControlSurface {
    public enum Connection: Equatable {
        case connecting
        /// First connection to this scope camera: the user must enter the PIN it shows.
        case needsPIN(attemptsLeft: Int)
        case connected
        case disconnected(String?)
    }

    public let hostName: String
    /// Connected over Bluetooth LE rather than the network.
    public let isBluetooth: Bool
    /// WiFi, or which Bluetooth path; nil until connected.
    public private(set) var linkKind: LinkKind?
    public private(set) var connection: Connection = .connecting

    public private(set) var latestImage: LumaImage?
    public private(set) var latestResult: AnalysisResult?
    public private(set) var estimate: RollingEstimator.Estimate?
    public private(set) var analysisMode: AnalysisMode = .coarse
    public private(set) var observingMode: ObservingMode = .night
    public private(set) var cameraSettings: CameraSettings = .default
    public private(set) var cameraCapabilities: CameraCapabilities?
    public private(set) var autoExposure = true
    public private(set) var usesSimulatedStar = false
    public private(set) var framesPerSecond: Double = 0
    public private(set) var statusMessage: String?
    public private(set) var guidance = GuidanceState()
    public private(set) var soundCues = true
    public private(set) var remoteViewers = 0
    public private(set) var mount = MountState()
    public private(set) var mountLog: [MountLogEntry] = []
    public private(set) var tolerance: CollimationTolerance = .standard
    public private(set) var recordedFrames: Int?
    public private(set) var autoRecenter = true
    public private(set) var focus: FocusReading?
    public private(set) var seeing: SeeingReading?
    public private(set) var starGuide = StarGuideState()
    public private(set) var profiles: [ProfileSummary] = []
    public private(set) var activeProfileID: UUID?
    public private(set) var historyRevision = 0

    struct PictureKey: Hashable {
        let entryID: UUID
        let after: Bool
    }
    @ObservationIgnored private let historyReplies = PendingReplies<UUID, [SessionLogEntry]?>()
    @ObservationIgnored private let pictureReplies = PendingReplies<PictureKey, Data?>()
    static let replyTimeout = Duration.seconds(5)

    /// Called once when the connection ends.
    @ObservationIgnored public var onDisconnected: ((String?) -> Void)?
    /// Called when the scope camera accepts the connection.
    @ObservationIgnored public var onConnected: (() -> Void)?

    @ObservationIgnored private let client: RemoteClient
    @ObservationIgnored private var eventTask: Task<Void, Never>?
    /// Ignore echoed camera settings briefly after a local change, so sliders don't jump back.
    @ObservationIgnored private var lastLocalCameraChange = Date.distantPast

    public init(host: DiscoveredHost, deviceName: String) {
        hostName = host.name
        isBluetooth = host.isBluetooth
        client = RemoteClient(host: host, deviceName: deviceName)
        statusMessage = "Connecting to \(host.name)…"
    }

    public func connect() {
        guard eventTask == nil else { return }
        let events = client.events
        client.start()
        eventTask = Task { [weak self] in
            for await event in events {
                self?.handle(event)
            }
        }
    }

    public func disconnect() {
        client.cancel()
    }

    /// The scope camera's name, plus how it is reached when that is Bluetooth
    /// ("iPhone (Bluetooth · L2CAP)" or "… GATT").
    public var connectionLabel: String {
        guard isBluetooth else { return hostName }
        return "\(hostName) (\(linkKind?.title ?? "Bluetooth"))"
    }

    /// Sends the PIN shown on the scope camera.
    public func submitPIN(_ pin: String) {
        client.submitPIN(pin) // stays on the PIN screen until welcomed or told it was wrong
    }

    private func handle(_ event: RemoteClient.Event) {
        switch event {
        case .pinRequired(let attemptsLeft):
            connection = .needsPIN(attemptsLeft: attemptsLeft)
            statusMessage = nil
        case .connected(_, let kind):
            linkKind = kind
            connection = .connected
            statusMessage = nil
            onConnected?()
        case .state(let s):
            apply(s)
        case .frame(let image, let header):
            latestImage = image
            latestResult = header.result
        case .history(let profileID, let entries):
            historyReplies.resolve(profileID, with: entries)
        case .historyPicture(let id, let after, let jpeg):
            pictureReplies.resolve(PictureKey(entryID: id, after: after), with: jpeg)
        case .disconnected(let reason):
            connection = .disconnected(reason)
            eventTask = nil
            onDisconnected?(reason)
            onDisconnected = nil
        }
    }

    private func apply(_ s: SessionState) {
        analysisMode = s.analysisMode
        observingMode = s.observingMode
        if Date().timeIntervalSince(lastLocalCameraChange) > 0.6 {
            cameraSettings = s.cameraSettings
        }
        cameraCapabilities = s.cameraCapabilities
        autoExposure = s.autoExposure
        usesSimulatedStar = s.usesSimulatedStar
        framesPerSecond = s.framesPerSecond
        statusMessage = s.statusMessage
        estimate = s.estimate
        guidance = s.guidance
        soundCues = s.soundCues
        remoteViewers = s.remoteViewers
        mount = s.mount
        mountLog = s.mountLog
        tolerance = s.tolerance
        recordedFrames = s.recordedFrames
        autoRecenter = s.autoRecenter
        focus = s.focus
        seeing = s.seeing
        starGuide = s.starGuide
        profiles = s.profiles
        activeProfileID = s.activeProfileID
        historyRevision = s.historyRevision
        if !s.isCapturing {
            latestImage = nil
            latestResult = nil
        }
    }

    // MARK: ControlSurface (optimistic local update + command)

    public func setAnalysisMode(_ mode: AnalysisMode) {
        analysisMode = mode
        client.send(.setAnalysisMode(mode))
    }

    public func setObservingMode(_ mode: ObservingMode) {
        observingMode = mode
        client.send(.setObservingMode(mode))
    }

    public func setCameraSettings(_ settings: CameraSettings) {
        cameraSettings = cameraCapabilities?.clamped(settings) ?? settings
        lastLocalCameraChange = Date()
        client.send(.setCameraSettings(cameraSettings))
    }

    public func setAutoExposure(_ enabled: Bool) {
        autoExposure = enabled
        client.send(.setAutoExposure(enabled))
    }

    public func setUsesSimulatedStar(_ enabled: Bool) {
        usesSimulatedStar = enabled
        client.send(.setUsesSimulatedStar(enabled))
    }

    public func startScrewCalibration() { client.send(.startScrewCalibration) }
    public func confirmScrewTurned() { client.send(.confirmScrewTurned) }
    public func cancelScrewCalibration() { client.send(.cancelScrewCalibration) }
    public func clearScrewCalibration() { client.send(.clearScrewCalibration) }

    public func setSoundCues(_ enabled: Bool) {
        soundCues = enabled
        client.send(.setSoundCues(enabled))
    }

    public func simulateScrewTurn(_ instruction: ScrewInstruction) {
        client.send(.simulateScrewTurn(instruction))
    }

    public func connectMount() { client.send(.connectMount) }
    public func disconnectMount() { client.send(.disconnectMount) }
    public func jog(_ direction: JogDirection?) { client.send(.jog(direction)) }

    public func setJogRate(_ rate: Int) {
        mount.jogRate = rate
        client.send(.setJogRate(rate))
    }

    public func stopMount() { client.send(.stopMount) }
    public func calibrateMount() { client.send(.calibrateMount) }
    public func clearMountCalibration() { client.send(.clearMountCalibration) }
    public func recenter() { client.send(.recenter) }

    public func setKeepCentered(_ enabled: Bool) {
        mount.keepCentered = enabled
        client.send(.setKeepCentered(enabled))
    }

    public func probeMount() { client.send(.probeMount) }

    public func setTolerance(_ tolerance: CollimationTolerance) {
        self.tolerance = tolerance
        client.send(.setTolerance(tolerance))
    }

    public func setRecording(_ enabled: Bool) { client.send(.setRecording(enabled)) }

    public func setAutoRecenter(_ enabled: Bool) {
        autoRecenter = enabled
        client.send(.setAutoRecenter(enabled))
    }

    public func resetFocus() { client.send(.resetFocus) }

    public func setStarAltitudes(min: Double, max: Double) {
        starGuide.minAltitude = min // show the change at once; the scope camera confirms it
        starGuide.maxAltitude = max
        client.send(.setStarAltitudes(min: min, max: max))
    }
    public func syncOnStar(_ name: String) { client.send(.syncOnStar(name)) }
    public func slewToStar(_ name: String) { client.send(.slewToStar(name)) }
    public func clearStarSyncs() { client.send(.clearStarSyncs) }
    public func updateLocation() { client.send(.updateLocation) }

    public func selectProfile(_ id: UUID) {
        activeProfileID = id
        client.send(.selectProfile(id))
    }
    public func createProfile(named name: String) { client.send(.createProfile(name)) }
    public func deleteProfile(_ id: UUID) { client.send(.deleteProfile(id)) }

    public func history(for profileID: UUID) async -> [SessionLogEntry]? {
        client.send(.requestHistory(profileID: profileID))
        return await historyReplies.wait(for: profileID, timeout: Self.replyTimeout, default: nil)
    }

    public func historyPicture(_ entryID: UUID, after: Bool) async -> Data? {
        client.send(.requestHistoryPicture(entryID: entryID, after: after))
        return await pictureReplies.wait(for: PictureKey(entryID: entryID, after: after), timeout: Self.replyTimeout, default: nil)
    }

    public func deleteHistoryEntry(_ id: UUID) { client.send(.deleteHistoryEntry(id)) }
}

extension ControlSurface {
    /// Applies a command received from a remote to this (local) session.
    public func perform(_ command: RemoteCommand) {
        switch command {
        case .hello, .pairingPIN: break
        case .setAnalysisMode(let m): setAnalysisMode(m)
        case .setObservingMode(let m): setObservingMode(m)
        case .setCameraSettings(let s): setCameraSettings(s)
        case .setAutoExposure(let on): setAutoExposure(on)
        case .setUsesSimulatedStar(let on): setUsesSimulatedStar(on)
        case .startScrewCalibration: startScrewCalibration()
        case .confirmScrewTurned: confirmScrewTurned()
        case .cancelScrewCalibration: cancelScrewCalibration()
        case .clearScrewCalibration: clearScrewCalibration()
        case .setSoundCues(let on): setSoundCues(on)
        case .simulateScrewTurn(let i): simulateScrewTurn(i)
        case .connectMount: connectMount()
        case .disconnectMount: disconnectMount()
        case .jog(let d): jog(d)
        case .setJogRate(let r): setJogRate(r)
        case .stopMount: stopMount()
        case .calibrateMount: calibrateMount()
        case .clearMountCalibration: clearMountCalibration()
        case .recenter: recenter()
        case .setKeepCentered(let on): setKeepCentered(on)
        case .probeMount: probeMount()
        case .setTolerance(let t): setTolerance(t)
        case .setRecording(let on): setRecording(on)
        case .setAutoRecenter(let on): setAutoRecenter(on)
        case .resetFocus: resetFocus()
        case .setStarAltitudes(let lo, let hi): setStarAltitudes(min: lo, max: hi)
        case .syncOnStar(let name): syncOnStar(name)
        case .slewToStar(let name): slewToStar(name)
        case .clearStarSyncs: clearStarSyncs()
        case .updateLocation: updateLocation()
        case .selectProfile(let id): selectProfile(id)
        case .createProfile(let name): createProfile(named: name)
        case .deleteProfile(let id): deleteProfile(id)
        case .requestHistory, .requestHistoryPicture: break // answered by the scope camera's session
        case .deleteHistoryEntry(let id): deleteHistoryEntry(id)
        }
    }

    /// The state a remote mirrors.
    public func sessionState(isCapturing: Bool) -> SessionState {
        SessionState(
            analysisMode: analysisMode, observingMode: observingMode, cameraSettings: cameraSettings,
            cameraCapabilities: cameraCapabilities, autoExposure: autoExposure, usesSimulatedStar: usesSimulatedStar,
            framesPerSecond: framesPerSecond, statusMessage: statusMessage, estimate: estimate,
            guidance: guidance, soundCues: soundCues, isCapturing: isCapturing, remoteViewers: remoteViewers,
            mount: mount, mountLog: Array(mountLog.suffix(40)),
            tolerance: tolerance, recordedFrames: recordedFrames,
            autoRecenter: autoRecenter, focus: focus, starGuide: starGuide,
            seeing: seeing, profiles: profiles, activeProfileID: activeProfileID,
            historyRevision: historyRevision
        )
    }
}
