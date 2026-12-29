// Packages/CollimationKit/Sources/CollimationUI/RemoteSession.swift
//
// Purpose:
//   A session on a remote: mirrors the state of the scope camera and sends it the user's commands.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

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
    public private(set) var observingMode: ObservingMode = .day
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
    public private(set) var compensatesBacklash = false
    public private(set) var focus: FocusReading?
    public private(set) var seeing: SeeingReading?
    public private(set) var starGuide = StarGuideState()
    public private(set) var profiles: [ProfileSummary] = []
    public private(set) var activeProfileID: UUID?
    public private(set) var historyRevision = 0
    public private(set) var screwPlacement: ScrewPlacement?

    struct PictureKey: Hashable {
        let entryID: UUID
        let after: Bool
    }
    /// How long to wait for an answer about the history.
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

    /// A session with a scope camera; not connected yet.
    /// - Parameters:
    ///   - host: The scope camera.
    ///   - deviceName: This device's name, shown on the scope camera.
    public init(host: DiscoveredHost, deviceName: String) {
        hostName = host.name
        isBluetooth = host.isBluetooth
        client = RemoteClient(host: host, deviceName: deviceName)
        statusMessage = "Connecting to \(host.name)…"
    }

    /// Connects, once.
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

    /// Disconnects.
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
    /// - Parameter pin: What the user typed.
    public func submitPIN(_ pin: String) {
        client.submitPIN(pin) // stays on the PIN screen until welcomed or told it was wrong
    }

    /// Handles what the connection reports.
    /// - Parameter event: What happened.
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

    /// Takes over the scope camera's state. Settings the user has just changed here are kept for a moment,
    /// so that they don't jump back.
    /// - Parameter s: The state.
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
        compensatesBacklash = s.compensatesBacklash ?? false
        focus = s.focus
        seeing = s.seeing
        starGuide = s.starGuide
        profiles = s.profiles
        activeProfileID = s.activeProfileID
        historyRevision = s.historyRevision
        screwPlacement = s.screwPlacement
        if !s.isCapturing {
            latestImage = nil
            latestResult = nil
        }
    }

    // MARK: ControlSurface (optimistic local update + command)

    /// Asks the scope camera for coarse or fine analysis.
    /// - Parameter mode: The mode.
    public func setAnalysisMode(_ mode: AnalysisMode) {
        analysisMode = mode
        client.send(.setAnalysisMode(mode))
    }

    /// Asks the scope camera for night or day mode.
    /// - Parameter mode: The mode.
    public func setObservingMode(_ mode: ObservingMode) {
        observingMode = mode
        client.send(.setObservingMode(mode))
    }

    /// Sends new camera settings.
    /// - Parameter settings: The settings; limited to what the camera can do.
    public func setCameraSettings(_ settings: CameraSettings) {
        cameraSettings = cameraCapabilities?.clamped(settings) ?? settings
        lastLocalCameraChange = Date()
        client.send(.setCameraSettings(cameraSettings))
    }

    /// Turns automatic exposure on or off on the scope camera.
    /// - Parameter enabled: Whether it is on.
    public func setAutoExposure(_ enabled: Bool) {
        autoExposure = enabled
        client.send(.setAutoExposure(enabled))
    }

    /// Switches the scope camera between its camera and the simulated star.
    /// - Parameter enabled: Whether it is on.
    public func setUsesSimulatedStar(_ enabled: Bool) {
        usesSimulatedStar = enabled
        client.send(.setUsesSimulatedStar(enabled))
    }

    /// Asks the scope camera to start the screw calibration.
    public func startScrewCalibration() { client.send(.startScrewCalibration) }
    /// Tells the scope camera that the screw has been turned.
    public func confirmScrewTurned() { client.send(.confirmScrewTurned) }
    /// Asks the scope camera to stop the screw calibration.
    public func cancelScrewCalibration() { client.send(.cancelScrewCalibration) }
    /// Asks the scope camera to forget the screw calibration.
    public func clearScrewCalibration() { client.send(.clearScrewCalibration) }
    /// Tells the scope camera that the calibration still fits.
    public func keepScrewCalibration() { client.send(.keepScrewCalibration) }

    /// Tells the scope camera where the screws are on the picture.
    /// - Parameter placement: Where they are, or nil to stop marking them.
    public func setScrewPlacement(_ placement: ScrewPlacement?) {
        screwPlacement = placement
        client.send(.setScrewPlacement(placement))
    }

    /// Turns the scope camera's sounds on or off.
    /// - Parameter enabled: Whether it is on.
    public func setSoundCues(_ enabled: Bool) {
        soundCues = enabled
        client.send(.setSoundCues(enabled))
    }

    /// Asks for a screw turn on the simulated telescope.
    /// - Parameter instruction: The turn.
    public func simulateScrewTurn(_ instruction: ScrewInstruction) {
        client.send(.simulateScrewTurn(instruction))
    }

    /// Asks the scope camera to connect to the mount.
    public func connectMount() { client.send(.connectMount) }
    /// Asks the scope camera to disconnect the mount.
    public func disconnectMount() { client.send(.disconnectMount) }
    /// Moves the star with the mount while called repeatedly.
    /// - Parameter direction: Where the star should go on the screen, or nil to stop.
    public func jog(_ direction: JogDirection?) { client.send(.jog(direction)) }

    /// Sets the speed of the arrows.
    /// - Parameter rate: Hand-control rate. Valid range: 1 to 9.
    public func setJogRate(_ rate: Int) {
        mount.jogRate = rate
        client.send(.setJogRate(rate))
    }

    /// Asks the scope camera to stop the mount.
    public func stopMount() { client.send(.stopMount) }
    /// Asks the scope camera to calibrate the mount.
    public func calibrateMount() { client.send(.calibrateMount) }
    /// Asks the scope camera to forget the mount calibration.
    public func clearMountCalibration() { client.send(.clearMountCalibration) }
    /// Asks the scope camera to recenter the star.
    public func recenter() { client.send(.recenter) }

    /// Turns keeping the star centered on or off.
    /// - Parameter enabled: Whether it is on.
    public func setKeepCentered(_ enabled: Bool) {
        mount.keepCentered = enabled
        client.send(.setKeepCentered(enabled))
    }

    /// Asks the scope camera to test the connection to the mount.
    public func probeMount() { client.send(.probeMount) }

    /// Sets how strict "collimated" is.
    /// - Parameter tolerance: The tolerance.
    public func setTolerance(_ tolerance: CollimationTolerance) {
        self.tolerance = tolerance
        client.send(.setTolerance(tolerance))
    }

    /// Turns recording frames on the scope camera on or off.
    /// - Parameter enabled: Whether it is on.
    public func setRecording(_ enabled: Bool) { client.send(.setRecording(enabled)) }

    /// Turns recentering while collimating on or off.
    /// - Parameter enabled: Whether it is on.
    public func setAutoRecenter(_ enabled: Bool) {
        autoRecenter = enabled
        client.send(.setAutoRecenter(enabled))
    }

    /// Turns measuring the mount's backlash and making up for it on or off.
    /// - Parameter enabled: Whether it is on.
    public func setCompensatesBacklash(_ enabled: Bool) {
        compensatesBacklash = enabled
        client.send(.setCompensatesBacklash(enabled))
    }

    /// Asks the scope camera to start the focus measurement afresh.
    public func resetFocus() { client.send(.resetFocus) }

    /// Sets between which altitudes stars are suggested.
    /// - Parameters:
    ///   - min: The lowest altitude in degrees. Valid range: 0 to 90.
    ///   - max: The highest altitude in degrees. Valid range: `min` to 90.
    public func setStarAltitudes(min: Double, max: Double) {
        starGuide.minAltitude = min // show the change at once; the scope camera confirms it
        starGuide.maxAltitude = max
        client.send(.setStarAltitudes(min: min, max: max))
    }
    /// Tells the scope camera which star is in view.
    /// - Parameter name: Its name.
    public func syncOnStar(_ name: String) { client.send(.syncOnStar(name)) }
    /// Asks the scope camera to turn the telescope to a star.
    /// - Parameter name: Its name.
    public func slewToStar(_ name: String) { client.send(.slewToStar(name)) }
    /// Asks the scope camera to forget the synced stars.
    public func clearStarSyncs() { client.send(.clearStarSyncs) }
    /// Asks the scope camera to look up its location.
    public func updateLocation() { client.send(.updateLocation) }

    /// Switches to another telescope profile.
    /// - Parameter id: Its identifier.
    public func selectProfile(_ id: UUID) {
        activeProfileID = id
        client.send(.selectProfile(id))
    }
    /// Asks for a new telescope profile, which becomes the active one.
    /// - Parameter name: Its name.
    public func createProfile(named name: String) { client.send(.createProfile(name)) }
    /// Asks the scope camera to delete a telescope profile.
    /// - Parameter id: Its identifier.
    public func deleteProfile(_ id: UUID) { client.send(.deleteProfile(id)) }

    /// Asks the scope camera for a telescope's history.
    /// - Parameter profileID: The telescope profile.
    /// - Returns: The sessions, or nil when no answer came in time.
    public func history(for profileID: UUID) async -> [SessionLogEntry]? {
        client.send(.requestHistory(profileID: profileID))
        return await historyReplies.wait(for: profileID, timeout: Self.replyTimeout, default: nil)
    }

    /// Asks the scope camera for a picture from the history.
    /// - Parameters:
    ///   - entryID: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    /// - Returns: The JPEG data, or nil when there is none or no answer came in time.
    public func historyPicture(_ entryID: UUID, after: Bool) async -> Data? {
        client.send(.requestHistoryPicture(entryID: entryID, after: after))
        return await pictureReplies.wait(for: PictureKey(entryID: entryID, after: after), timeout: Self.replyTimeout, default: nil)
    }

    /// Asks the scope camera to delete an entry from the history.
    /// - Parameter id: Its identifier.
    public func deleteHistoryEntry(_ id: UUID) { client.send(.deleteHistoryEntry(id)) }
}

extension ControlSurface {
    /// Applies a command received from a remote to this (local) session.
    /// - Parameter command: The command.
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
        case .keepScrewCalibration: keepScrewCalibration()
        case .setScrewPlacement(let p): setScrewPlacement(p)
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
        case .setCompensatesBacklash(let on): setCompensatesBacklash(on)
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
    /// - Parameter isCapturing: Whether the camera is running.
    /// - Returns: The state.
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
            historyRevision: historyRevision, compensatesBacklash: compensatesBacklash,
            screwPlacement: screwPlacement
        )
    }
}
