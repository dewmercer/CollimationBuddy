import CollimationCore
import Foundation

/// Exchanged first in both directions; connections with a different protocol version are closed.
public struct HelloInfo: Codable, Sendable, Equatable {
    public var protocolVersion: Int
    public var deviceName: String

    public init(protocolVersion: Int = RemoteLink.protocolVersion, deviceName: String) {
        self.protocolVersion = protocolVersion
        self.deviceName = deviceName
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
    /// Fine mode focus helper.
    public var focus: FocusReading?

    public init(
        analysisMode: AnalysisMode, observingMode: ObservingMode, cameraSettings: CameraSettings,
        cameraCapabilities: CameraCapabilities?, autoExposure: Bool, usesSimulatedStar: Bool,
        framesPerSecond: Double, statusMessage: String?, estimate: RollingEstimator.Estimate?,
        guidance: GuidanceState, soundCues: Bool, isCapturing: Bool, remoteViewers: Int,
        mount: MountState = MountState(), mountLog: [MountLogEntry] = [],
        tolerance: CollimationTolerance = .standard, recordedFrames: Int? = nil,
        autoRecenter: Bool = true, focus: FocusReading? = nil
    ) {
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
    case state(SessionState)
}

/// Remote → scope camera. Mirrors the `ControlSurface` actions.
public enum RemoteCommand: Codable, Sendable, Equatable {
    case hello(HelloInfo)
    case setAnalysisMode(AnalysisMode)
    case setObservingMode(ObservingMode)
    case setCameraSettings(CameraSettings)
    case setAutoExposure(Bool)
    case setUsesSimulatedStar(Bool)
    case startScrewCalibration
    case confirmScrewTurned
    case cancelScrewCalibration
    case clearScrewCalibration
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
    case resetFocus
}

/// Metadata sent with each JPEG frame.
public struct FrameHeader: Codable, Sendable, Equatable {
    public var frameID: UInt64
    public var width: Int
    public var height: Int
    public var result: AnalysisResult?

    public init(frameID: UInt64, width: Int, height: Int, result: AnalysisResult?) {
        self.frameID = frameID
        self.width = width
        self.height = height
        self.result = result
    }
}
