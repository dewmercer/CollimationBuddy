import Foundation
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

    // MARK: Mount (M5)

    var mount: MountState { get }
    /// SkyPortal protocol log (diagnostics).
    var mountLog: [MountLogEntry] { get }

    /// Connects to SkyPortal (or the simulated mount when the simulated star is on).
    func connectMount()
    func disconnectMount()
    /// Moves the star on screen while held: call repeatedly (~every 0.25 s); nil stops.
    /// The mount stops by itself if the calls stop arriving.
    func jog(_ direction: JogDirection?)
    func setJogRate(_ rate: Int)
    /// Stops all motion and automation.
    func stopMount()
    /// Learns how each axis moves the star, then recenters.
    func calibrateMount()
    func clearMountCalibration()
    func recenter()
    func setKeepCentered(_ enabled: Bool)
    /// Reads the axis positions into the log (protocol check).
    func probeMount()

    // MARK: Tuning (M6)

    /// How close counts as collimated.
    var tolerance: CollimationTolerance { get }
    func setTolerance(_ tolerance: CollimationTolerance)
    /// Frames saved so far while recording on the scope camera, nil when not recording.
    var recordedFrames: Int? { get }
    /// Saves camera frames on the scope camera for tuning (Files › Collimation Buddy › Recordings).
    func setRecording(_ enabled: Bool)

    // MARK: Assists

    /// With a calibrated mount: recenter before and after each screw step, and whenever the
    /// star wanders off center while collimating.
    var autoRecenter: Bool { get }
    func setAutoRecenter(_ enabled: Bool)
    /// Fine mode: star size now and the best seen, for focusing.
    var focus: FocusReading? { get }
    /// Forgets the best focus (e.g. after the seeing changed).
    func resetFocus()
    /// How steady the air is, rated against the current threshold; nil until measured.
    var seeing: SeeingReading? { get }

    // MARK: Star guide

    /// Stars to collimate on (from the scope camera's location and the time) and the syncs.
    var starGuide: StarGuideState { get }
    /// Only stars between these altitudes (degrees) are suggested or slewed to.
    func setStarAltitudes(min: Double, max: Double)
    /// The named star is in the camera's view now: learn where the motors point.
    func syncOnStar(_ name: String)
    func slewToStar(_ name: String)
    func clearStarSyncs()
    /// Asks the scope camera for its location again.
    func updateLocation()

    // MARK: Profiles

    /// Telescope profiles (calibrations, image orientation, camera and mount calibration).
    var profiles: [ProfileSummary] { get }
    var activeProfileID: UUID? { get }
    func selectProfile(_ id: UUID)
    /// Adds a fresh profile and switches to it.
    func createProfile(named name: String)
    func deleteProfile(_ id: UUID)

    // MARK: History

    /// Goes up whenever the collimation history changes.
    var historyRevision: Int { get }
    /// The telescope's collimation sessions, newest first; nil when a remote got no answer.
    func history(for profileID: UUID) async -> [SessionLogEntry]?
    /// JPEG of an entry's before (or after) picture.
    func historyPicture(_ entryID: UUID, after: Bool) async -> Data?
    func deleteHistoryEntry(_ id: UUID)
}
