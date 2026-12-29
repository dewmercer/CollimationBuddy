// Packages/CollimationKit/Sources/RemoteLink/Messages.swift
//
// Purpose:
//   The messages between the scope camera and its remotes: greetings, commands, the session's state
//   and frames.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import Foundation

/// Exchanged first in both directions, unencrypted; connections with a different protocol
/// version are closed. The scope camera speaks first with a nonce and its key share; the remote
/// answers with its key share and, when it has paired with this scope camera before, a proof of
/// its pairing token. Everything after the scope camera's `welcome` is encrypted.
public struct HelloInfo: Codable, Sendable, Equatable {
    public var protocolVersion: Int
    public var deviceName: String
    /// Stable pairing identity of the sender (see `PairingStore.localID`).
    public var deviceID: String?
    /// Scope camera only: fresh random bytes the remote's proofs are computed over.
    public var nonce: Data?
    /// Remote only: proof of its pairing token over the handshake transcript, when already paired.
    public var proof: Data?
    /// The sender's one-time X25519 public key for this connection (see `LinkSecurity`).
    public var keyShare: Data?

    /// How a device introduces itself.
    /// - Parameters:
    ///   - protocolVersion: The version of the messages it speaks.
    ///   - deviceName: Its name, for the user.
    ///   - deviceID: Its pairing ID.
    ///   - nonce: Random bytes for this connection; from the scope camera only.
    ///   - proof: Proof that it knows the pairing token; from a paired remote only.
    ///   - keyShare: Its public key for this connection.
    public init(protocolVersion: Int = RemoteLink.protocolVersion, deviceName: String,
                deviceID: String? = nil, nonce: Data? = nil, proof: Data? = nil, keyShare: Data? = nil) {
        self.protocolVersion = protocolVersion
        self.deviceName = deviceName
        self.deviceID = deviceID
        self.nonce = nonce
        self.proof = proof
        self.keyShare = keyShare
    }
}

/// Everything a remote shows except the image, mirrored from the scope camera.
public struct SessionState: Codable, Sendable, Equatable {
    public var analysisMode: AnalysisMode
    public var observingMode: ObservingMode
    public var cameraSettings: CameraSettings
    public var cameraCapabilities: CameraCapabilities?
    public var autoExposure: Bool
    public var usesSimulatedStar: Bool
    public var framesPerSecond: Double
    public var statusMessage: String?
    public var estimate: RollingEstimator.Estimate?
    public var guidance: GuidanceState
    public var soundCues: Bool
    /// False when the camera is stopped; remotes clear their last image.
    public var isCapturing: Bool
    /// Number of remotes connected to the scope camera.
    public var remoteViewers: Int
    public var mount: MountState
    /// The most recent SkyPortal protocol log lines (diagnostics).
    public var mountLog: [MountLogEntry]
    public var tolerance: CollimationTolerance
    /// Frames saved so far while recording on the scope camera, nil when not recording.
    public var recordedFrames: Int?
    /// Recenter automatically around screw steps when the mount is calibrated.
    public var autoRecenter: Bool
    /// Measure the mount's backlash and make up for it; nil from a scope camera that can't.
    public var compensatesBacklash: Bool?
    /// Fine mode focus helper.
    public var focus: FocusReading?
    /// How steady the air is, from the frame-to-frame wobble of the measurement.
    public var seeing: SeeingReading?
    /// Stars to collimate on, and going to them.
    public var starGuide: StarGuideState
    /// Telescope profiles on the scope camera, and the one in use.
    public var profiles: [ProfileSummary]
    public var activeProfileID: UUID?
    /// Goes up whenever the collimation history changes, so an open History screen reloads.
    public var historyRevision: Int
    /// Where the screws are on the picture; nil until the user has shown it.
    public var screwPlacement: ScrewPlacement?

    /// The state of the session on the scope camera.
    /// - Parameters:
    ///   - analysisMode: Coarse or fine.
    ///   - observingMode: Night or day mode.
    ///   - cameraSettings: The camera settings in use.
    ///   - cameraCapabilities: What the camera can do, or nil before it has started.
    ///   - autoExposure: Whether the app sets the exposure.
    ///   - usesSimulatedStar: Whether the simulated star is shown.
    ///   - framesPerSecond: How many frames are analyzed per second.
    ///   - statusMessage: A message for the user, or nil.
    ///   - estimate: The smoothed error, or nil when there is none.
    ///   - guidance: The guidance shown.
    ///   - soundCues: Whether sounds are on.
    ///   - isCapturing: Whether the camera is running.
    ///   - remoteViewers: How many remotes are connected.
    ///   - mount: The mount's state.
    ///   - mountLog: The newest lines of the mount's log.
    ///   - tolerance: How strict "collimated" is.
    ///   - recordedFrames: Frames recorded so far, or nil when not recording.
    ///   - autoRecenter: Whether the star is recentered while collimating.
    ///   - focus: The focus reading, or nil.
    ///   - starGuide: The suggested stars.
    ///   - seeing: The seeing, or nil when unknown.
    ///   - profiles: The telescope profiles.
    ///   - activeProfileID: The profile in use.
    ///   - historyRevision: Changes whenever the history does.
    ///   - compensatesBacklash: Whether the mount's backlash is measured and made up for.
    ///   - screwPlacement: Where the screws are on the picture, or nil.
    public init(
        analysisMode: AnalysisMode, observingMode: ObservingMode, cameraSettings: CameraSettings,
        cameraCapabilities: CameraCapabilities?, autoExposure: Bool, usesSimulatedStar: Bool,
        framesPerSecond: Double, statusMessage: String?, estimate: RollingEstimator.Estimate?,
        guidance: GuidanceState, soundCues: Bool, isCapturing: Bool, remoteViewers: Int,
        mount: MountState = MountState(), mountLog: [MountLogEntry] = [],
        tolerance: CollimationTolerance = .standard, recordedFrames: Int? = nil,
        autoRecenter: Bool = true, focus: FocusReading? = nil, starGuide: StarGuideState = StarGuideState(),
        seeing: SeeingReading? = nil, profiles: [ProfileSummary] = [], activeProfileID: UUID? = nil,
        historyRevision: Int = 0, compensatesBacklash: Bool? = nil,
        screwPlacement: ScrewPlacement? = nil
    ) {
        self.screwPlacement = screwPlacement
        self.compensatesBacklash = compensatesBacklash
        self.historyRevision = historyRevision
        self.profiles = profiles
        self.activeProfileID = activeProfileID
        self.seeing = seeing
        self.starGuide = starGuide
        self.autoRecenter = autoRecenter
        self.focus = focus
        self.tolerance = tolerance
        self.recordedFrames = recordedFrames
        self.analysisMode = analysisMode
        self.observingMode = observingMode
        self.cameraSettings = cameraSettings
        self.cameraCapabilities = cameraCapabilities
        self.autoExposure = autoExposure
        self.usesSimulatedStar = usesSimulatedStar
        self.framesPerSecond = framesPerSecond
        self.statusMessage = statusMessage
        self.estimate = estimate
        self.guidance = guidance
        self.soundCues = soundCues
        self.isCapturing = isCapturing
        self.remoteViewers = remoteViewers
        self.mount = mount
        self.mountLog = mountLog
    }
}

/// Scope camera → remote (JSON messages; frames travel separately).
public enum HostMessage: Codable, Sendable, Equatable {
    case hello(HelloInfo)
    /// The remote is not paired (or its PIN was wrong): it must send `pairingPIN`.
    case pinRequired(attemptsLeft: Int)
    /// The remote is admitted (the first encrypted message). `token` is set when it has just
    /// paired and must be saved.
    case welcome(token: Data?)
    case state(SessionState)
    /// Answers to history requests; sent to every remote (each takes only what it asked for).
    case history(profileID: UUID, entries: [SessionLogEntry])
    case historyPicture(entryID: UUID, after: Bool, jpeg: Data?)
}

/// Remote → scope camera. Mirrors the `ControlSurface` actions.
public enum RemoteCommand: Codable, Sendable, Equatable {
    case hello(HelloInfo)
    /// Proof of the PIN shown on the scope camera, over the handshake transcript (see `LinkSecurity`).
    case pairingPIN(proof: Data)
    case setAnalysisMode(AnalysisMode)
    case setObservingMode(ObservingMode)
    case setCameraSettings(CameraSettings)
    case setAutoExposure(Bool)
    case setUsesSimulatedStar(Bool)
    case startScrewCalibration
    case confirmScrewTurned
    case cancelScrewCalibration
    case clearScrewCalibration
    /// The answer to `GuidanceState.calibrationDoubt`: go on with the calibration.
    case keepScrewCalibration
    /// Where the screws are on the picture; nil to stop marking them.
    case setScrewPlacement(ScrewPlacement?)
    case setSoundCues(Bool)
    case simulateScrewTurn(ScrewInstruction)
    // Mount (SkyPortal)
    case connectMount
    case disconnectMount
    /// Start or refresh a jog (repeat every ~0.25 s while held); nil stops.
    case jog(JogDirection?)
    case setJogRate(Int)
    case stopMount
    case calibrateMount
    case clearMountCalibration
    case recenter
    case setKeepCentered(Bool)
    case probeMount
    case setTolerance(CollimationTolerance)
    case setRecording(Bool)
    case setAutoRecenter(Bool)
    case setCompensatesBacklash(Bool)
    case resetFocus
    // Star guide
    case setStarAltitudes(min: Double, max: Double)
    case syncOnStar(String)
    case slewToStar(String)
    case clearStarSyncs
    case updateLocation
    case selectProfile(UUID)
    case createProfile(String)
    case deleteProfile(UUID)
    case requestHistory(profileID: UUID)
    case requestHistoryPicture(entryID: UUID, after: Bool)
    case deleteHistoryEntry(UUID)
}

/// Metadata sent with each JPEG frame.
public struct FrameHeader: Codable, Sendable, Equatable {
    public var frameID: UInt64
    public var width: Int
    public var height: Int
    public var result: AnalysisResult?

    /// What is sent ahead of a frame's picture.
    /// - Parameters:
    ///   - frameID: The frame's number.
    ///   - width: The frame's width in pixels.
    ///   - height: The frame's height in pixels.
    ///   - result: The frame's analysis, or nil.
    public init(frameID: UInt64, width: Int, height: Int, result: AnalysisResult?) {
        self.frameID = frameID
        self.width = width
        self.height = height
        self.result = result
    }
}
