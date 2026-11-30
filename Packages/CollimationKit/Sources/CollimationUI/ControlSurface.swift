import CollimationCore
import Observation
import RemoteLink

/// Everything the session UI shows and can change. Implemented by the local session on the
/// scope-camera iPhone, and (in M4) by a remote session that mirrors it over the network,
/// so both use the same views.
@MainActor
public protocol ControlSurface: AnyObject, Observable {
    var latestImage: LumaImage? { get }
    var latestResult: AnalysisResult? { get }
    /// Seeing-smoothed measurement.
    var estimate: RollingEstimator.Estimate? { get }
    var analysisMode: AnalysisMode { get }
    /// Night sky or artificial star (day).
    var observingMode: ObservingMode { get }
    var cameraSettings: CameraSettings { get }
    var cameraCapabilities: CameraCapabilities? { get }
    var autoExposure: Bool { get }
    var usesSimulatedStar: Bool { get }
    var framesPerSecond: Double { get }
    /// An error or notice to show the user (e.g. camera unavailable).
    var statusMessage: String? { get }
    /// Remotes connected to the scope camera.
    var remoteViewers: Int { get }

    func setAnalysisMode(_ mode: AnalysisMode)
    func setObservingMode(_ mode: ObservingMode)
    func setCameraSettings(_ settings: CameraSettings)
    func setAutoExposure(_ enabled: Bool)
    func setUsesSimulatedStar(_ enabled: Bool)

    // MARK: Guidance (M3)

    /// Calibration wizard state, screw instructions and collimated state.
    var guidance: GuidanceState { get }
    /// Play a sound when the scope becomes collimated.
    var soundCues: Bool { get }

    func startScrewCalibration()
    /// The user finished turning the screw the wizard asked for.
    func confirmScrewTurned()
    func cancelScrewCalibration()
    /// Forgets the calibration for the current analysis mode.
    func clearScrewCalibration()
    func setSoundCues(_ enabled: Bool)
    /// Simulated star only: performs a screw turn on the simulated telescope.
    func simulateScrewTurn(_ instruction: ScrewInstruction)
}
