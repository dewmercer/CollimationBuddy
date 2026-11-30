import CollimationCore
import Observation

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

    func setAnalysisMode(_ mode: AnalysisMode)
    func setObservingMode(_ mode: ObservingMode)
    func setCameraSettings(_ settings: CameraSettings)
    func setAutoExposure(_ enabled: Bool)
    func setUsesSimulatedStar(_ enabled: Bool)
}

/// Thresholds for calling the scope collimated (tuned on real data in M6).
public enum CollimationThresholds {
    /// Coarse mode: shadow offset / ring radius.
    public static let coarse = 0.015
    /// Fine mode: relative ring brightness asymmetry.
    public static let fine = 0.05

    public static func threshold(for mode: AnalysisMode) -> Double {
        mode == .coarse ? coarse : fine
    }
}
