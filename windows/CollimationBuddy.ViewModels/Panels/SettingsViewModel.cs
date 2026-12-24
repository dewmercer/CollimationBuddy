// windows/CollimationBuddy.ViewModels/Panels/SettingsViewModel.cs
// Purpose:
//   The settings: telescope profiles, observing mode, collimation, recording and display.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>The settings panel.</summary>
public sealed class SettingsViewModel : PanelViewModel
{
    /// <summary>Explains profiles.</summary>
    public const string ProfileText = "Calibrations, image orientation, camera and mount calibration are saved separately for each profile.";

    /// <summary>Asks for a new profile's name.</summary>
    public const string NewProfileText = "Name the telescope. The new profile starts uncalibrated.";

    /// <summary>Warns before deleting a profile.</summary>
    public const string DeleteText = "Its calibrations and history will be lost.";

    /// <summary>Explains the mount settings.</summary>
    public const string MountText = "Backlash is slack in the mount's gears: after a change of direction, the motor turns a little before the telescope follows. With this on, Calibrate Mount measures it, and the app's own moves make up for it. Calibrate the mount again after turning this on. The arrows are not changed.";

    /// <summary>Explains the picture settings.</summary>
    public const string DisplayText = "Rotate and flip the camera image to match what you see at the eyepiece (a star diagonal mirrors it). Calibrations follow. Zoomed Star shows an enlarged view of the star in the corner of the image.";

    /// <summary>Explains the simulated star.</summary>
    public const string SimulatedText = "A computer-generated star with adjustable \"screws\" and a simulated mount, for trying the app indoors.";

    /// <summary>Backs <see cref="NewProfileName"/>.</summary>
    private string newProfileName = "";

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public SettingsViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.Profiles), nameof(ScopeSession.ActiveProfileId), nameof(ScopeSession.ObservingMode),
            nameof(ScopeSession.AnalysisMode), nameof(ScopeSession.Tolerance), nameof(ScopeSession.Guidance), nameof(ScopeSession.SoundCues),
            nameof(ScopeSession.RecordedFrames), nameof(ScopeSession.ImageOrientation), nameof(ScopeSession.ShowStarInset),
            nameof(ScopeSession.UsesSimulatedStar), nameof(ScopeSession.CompensatesBacklash))
    {
        CreateProfileCommand = Command(CreateProfile, () => IsUsable(NewProfileName));
        DeleteProfileCommand = Command(() => session.DeleteProfile(session.ActiveProfileId), () => Profiles.Count > 1);
        CalibrateCommand = Command(session.StartScrewCalibration);
        ClearCalibrationCommand = Command(session.ClearScrewCalibration, () => session.Guidance.IsCalibrated);
        RotateCommand = Command(session.RotateImage);
    }

    /// <summary>The telescopes.</summary>
    public IReadOnlyList<ProfileSummary> Profiles => Session.Profiles;

    /// <summary>The telescope in use. Setting null, as a list being refilled does, changes nothing.</summary>
    public ProfileSummary? SelectedProfile
    {
        get => Profiles.FirstOrDefault(p => p.Id == Session.ActiveProfileId);
        set { if (value is not null && value.Id != Session.ActiveProfileId) Session.SelectProfile(value.Id); }
    }

    /// <summary>The name typed for a new telescope.</summary>
    public string NewProfileName
    {
        get => newProfileName;
        set { if (SetProperty(ref newProfileName, value ?? "")) CreateProfileCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>The question before deleting.</summary>
    public string DeleteQuestion => $"Delete “{SelectedProfile?.Name}”?";

    /// <summary>Night or day.</summary>
    public ObservingMode ObservingMode
    {
        get => Session.ObservingMode;
        set { if (value != Session.ObservingMode) Session.SetObservingMode(value); }
    }

    /// <summary>Explains the observing mode.</summary>
    public string ObservingText => ObservingMode.Summary();

    /// <summary>"Collimation (Coarse)".</summary>
    public string CollimationTitle => $"Collimation ({HistoryRow.TitleOf(Session.AnalysisMode)})";

    /// <summary>How close counts as collimated.</summary>
    public CollimationTolerance Tolerance
    {
        get => Session.Tolerance;
        set { if (value != Session.Tolerance) Session.SetTolerance(value); }
    }

    /// <summary>Explains the tolerance.</summary>
    public string ToleranceText
    {
        get
        {
            string what = Session.AnalysisMode == AnalysisMode.Coarse ? "shadow offset" : "ring asymmetry";
            string limit = Display.Percent(CollimationThresholds.Threshold(Session.AnalysisMode, Tolerance));
            return $"Collimated when the {what} stays under {limit} for 3 seconds. Strict asks for more; Relaxed suits poor seeing.";
        }
    }

    /// <summary>The calibrate button's title.</summary>
    public string CalibrateTitle => Session.Guidance.IsCalibrated ? "Recalibrate Screws" : "Calibrate Screws";

    /// <summary>Whether a sound plays when collimated.</summary>
    public bool SoundCues
    {
        get => Session.SoundCues;
        set => Session.SetSoundCues(value);
    }

    /// <summary>Whether the mount's backlash is measured and made up for.</summary>
    public bool CompensatesBacklash
    {
        get => Session.CompensatesBacklash;
        set => Session.SetCompensatesBacklash(value);
    }

    /// <summary>Whether frames are being saved. Turns itself back off when recording cannot start.</summary>
    public bool IsRecording
    {
        get => Session.RecordedFrames is not null;
        set => _ = RecordAsync(value);
    }

    /// <summary>"12 of 600 frames", or null when not recording.</summary>
    public string? Saved => Session.RecordedFrames is { } n ? $"{n} of {FrameRecorder.MaxFrames} frames" : null;

    /// <summary>Explains recording.</summary>
    public string RecordingText => $"Saves what the camera sees, about 3 frames a second, in {Session.RecordingsDirectory}. A minute of a real star in Coarse and in Fine mode helps tune when the app says \"Collimated\".";

    /// <summary>How far the picture is turned.</summary>
    public string Rotation => Session.ImageOrientation.Rotation.Title();

    /// <summary>Whether the picture is mirrored left to right.</summary>
    public bool FlipHorizontal
    {
        get => Session.ImageOrientation.FlipHorizontal;
        set => Session.SetFlipHorizontal(value);
    }

    /// <summary>Whether the picture is mirrored top to bottom.</summary>
    public bool FlipVertical
    {
        get => Session.ImageOrientation.FlipVertical;
        set => Session.SetFlipVertical(value);
    }

    /// <summary>Whether the enlarged star is shown.</summary>
    public bool ShowStarInset
    {
        get => Session.ShowStarInset;
        set => Session.SetShowStarInset(value);
    }

    /// <summary>Whether the simulated star replaces the camera.</summary>
    public bool UsesSimulatedStar
    {
        get => Session.UsesSimulatedStar;
        set { if (value != Session.UsesSimulatedStar) Session.SetUsesSimulatedStar(value); }
    }

    /// <summary>The app and its version.</summary>
    public string Version => $"Collimation Buddy {Session.AppVersion}";

    /// <summary>Adds the telescope named in <see cref="NewProfileName"/> and switches to it.</summary>
    public IRelayCommand CreateProfileCommand { get; }

    /// <summary>Deletes the telescope in use; ask <see cref="DeleteQuestion"/> first.</summary>
    public IRelayCommand DeleteProfileCommand { get; }

    /// <summary>Starts the screw wizard.</summary>
    public IRelayCommand CalibrateCommand { get; }

    /// <summary>Forgets the screw calibration of the mode on screen.</summary>
    public IRelayCommand ClearCalibrationCommand { get; }

    /// <summary>Turns the picture a further 90 degrees.</summary>
    public IRelayCommand RotateCommand { get; }

    /// <summary>Whether a new telescope may have a name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>False when it is empty or in use, ignoring case.</returns>
    private bool IsUsable(string name)
    {
        string trimmed = name.Trim();
        return trimmed.Length > 0 && !Profiles.Any(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds the named telescope.</summary>
    private void CreateProfile()
    {
        Session.CreateProfile(NewProfileName.Trim());
        NewProfileName = "";
    }

    /// <summary>Starts or ends a recording, then shows what came of it. Never faults.</summary>
    /// <param name="enabled">Whether to record.</param>
    /// <returns>A task that completes when done.</returns>
    private async Task RecordAsync(bool enabled)
    {
        await Session.SetRecordingAsync(enabled);
        Refresh();
    }
}
