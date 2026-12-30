// Packages/CollimationKit/Sources/CollimationUI/ControlSurface.swift
//
// Purpose:
//   What the views need from a session. The scope camera's own session and a remote's session both
//   provide it.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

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

    /// Switches between coarse and fine analysis.
    /// - Parameter mode: The mode.
    func setAnalysisMode(_ mode: AnalysisMode)
    /// Switches between night and day mode.
    /// - Parameter mode: The mode.
    func setObservingMode(_ mode: ObservingMode)
    /// Changes the camera settings.
    /// - Parameter settings: The settings; limited to what the camera can do.
    func setCameraSettings(_ settings: CameraSettings)
    /// Turns automatic exposure on or off.
    /// - Parameter enabled: Whether it is on.
    func setAutoExposure(_ enabled: Bool)
    /// Switches between the camera and the simulated star.
    /// - Parameter enabled: Whether it is on.
    func setUsesSimulatedStar(_ enabled: Bool)

    // MARK: Guidance (M3)

    /// Calibration wizard state, screw instructions and collimated state.
    var guidance: GuidanceState { get }
    /// Play a sound when the scope becomes collimated.
    var soundCues: Bool { get }

    /// Starts learning what the screws do.
    func startScrewCalibration()
    /// The user finished turning the screw the wizard asked for.
    func confirmScrewTurned()
    /// Stops the screw calibration without saving it.
    func cancelScrewCalibration()
    /// Forgets the calibration for the current analysis mode.
    func clearScrewCalibration()
    /// Goes on with the calibration that `GuidanceState.calibrationDoubt` is about.
    func keepScrewCalibration()
    /// Where the screws are on the picture; nil until the user has shown it.
    var screwPlacement: ScrewPlacement? { get }
    /// Marks the screws on the picture.
    /// - Parameter placement: Where they are, or nil to stop marking them.
    func setScrewPlacement(_ placement: ScrewPlacement?)
    /// Turns the sounds on or off.
    /// - Parameter enabled: Whether it is on.
    func setSoundCues(_ enabled: Bool)
    /// Simulated star only: performs a screw turn on the simulated telescope.
    /// - Parameter instruction: The turn.
    func simulateScrewTurn(_ instruction: ScrewInstruction)

    // MARK: Mount (M5)

    var mount: MountState { get }
    /// SkyPortal protocol log (diagnostics).
    var mountLog: [MountLogEntry] { get }

    /// Connects to SkyPortal (or the simulated mount when the simulated star is on).
    func connectMount()
    /// Closes the connection to the mount.
    func disconnectMount()
    /// Moves the star on screen while held: call repeatedly (~every 0.25 s); nil stops.
    /// The mount stops by itself if the calls stop arriving.
    /// - Parameter direction: Where the star should go on the screen, or nil to stop.
    func jog(_ direction: JogDirection?)
    /// Sets the speed of the arrows.
    /// - Parameter rate: Hand-control rate. Valid range: 1 to 9.
    func setJogRate(_ rate: Int)
    /// Stops all motion and automation.
    func stopMount()
    /// Learns how each axis moves the star, then recenters.
    func calibrateMount()
    /// Forgets how the mount moves the star.
    func clearMountCalibration()
    /// Moves the star to the middle with the mount.
    func recenter()
    /// Turns keeping the star centered on or off.
    /// - Parameter enabled: Whether it is on.
    func setKeepCentered(_ enabled: Bool)
    /// Reads the axis positions into the log (protocol check).
    func probeMount()

    // MARK: Tuning (M6)

    /// How close counts as collimated.
    var tolerance: CollimationTolerance { get }
    /// Sets how strict "collimated" is.
    /// - Parameter tolerance: The tolerance.
    func setTolerance(_ tolerance: CollimationTolerance)
    /// Frames saved so far while recording on the scope camera, nil when not recording.
    var recordedFrames: Int? { get }
    /// Saves camera frames on the scope camera for tuning (Files › Collimation Buddy › Recordings).
    /// - Parameter enabled: Whether it is on.
    func setRecording(_ enabled: Bool)

    // MARK: Assists

    /// With a calibrated mount: recenter before and after each screw step, and whenever the
    /// star wanders off center while collimating.
    var autoRecenter: Bool { get }
    /// Turns recentering the star while collimating on or off.
    /// - Parameter enabled: Whether it is on.
    func setAutoRecenter(_ enabled: Bool)
    /// Calibrating the mount measures its backlash, and the app's own moves make up for it on each reversal.
    var compensatesBacklash: Bool { get }
    /// Turns measuring the mount's backlash and making up for it on or off.
    /// - Parameter enabled: Whether it is on.
    func setCompensatesBacklash(_ enabled: Bool)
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
    /// - Parameters:
    ///   - min: The lowest altitude. Valid range: 0 to 90.
    ///   - max: The highest altitude. Valid range: `min` to 90.
    func setStarAltitudes(min: Double, max: Double)
    /// The named star is in the camera's view now: learn where the motors point.
    /// - Parameter name: The star's name, as in the catalogue.
    func syncOnStar(_ name: String)
    /// Turns the telescope to a star.
    /// - Parameter name: The star's name, as in the catalogue.
    func slewToStar(_ name: String)
    /// Forgets the synced stars.
    func clearStarSyncs()
    /// Asks the scope camera for its location again.
    func updateLocation()

    // MARK: Profiles

    /// Telescope profiles (calibrations, image orientation, camera and mount calibration).
    var profiles: [ProfileSummary] { get }
    var activeProfileID: UUID? { get }
    /// Switches to another telescope profile.
    /// - Parameter id: Its identifier.
    func selectProfile(_ id: UUID)
    /// Adds a fresh profile and switches to it.
    /// - Parameter name: Its name.
    func createProfile(named name: String)
    /// Deletes a telescope profile; the last one stays.
    /// - Parameter id: Its identifier.
    func deleteProfile(_ id: UUID)

    // MARK: History

    /// Goes up whenever the collimation history changes.
    var historyRevision: Int { get }
    /// The telescope's collimation sessions, newest first; nil when a remote got no answer.
    /// - Parameter profileID: The telescope profile.
    /// - Returns: The sessions, or nil.
    func history(for profileID: UUID) async -> [SessionLogEntry]?
    /// JPEG of an entry's before (or after) picture.
    /// - Parameters:
    ///   - entryID: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    /// - Returns: The picture, or nil when there is none or no answer.
    func historyPicture(_ entryID: UUID, after: Bool) async -> Data?
    /// Deletes an entry from the history.
    /// - Parameter id: Its identifier.
    func deleteHistoryEntry(_ id: UUID)
}
