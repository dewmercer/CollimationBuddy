// windows/CollimationBuddy.ViewModels/ScopeSession.Profiles.cs
// Purpose:
//   The session's telescope profiles and image orientation.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>Which telescope is in use, and how its picture is turned.</content>
public sealed partial class ScopeSession
{
    /// <summary>Backs <see cref="Profiles"/>.</summary>
    private IReadOnlyList<ProfileSummary> profiles = Array.Empty<ProfileSummary>();

    /// <summary>Backs <see cref="ActiveProfileId"/>.</summary>
    private Guid activeProfileId;

    /// <summary>The telescope profiles, in order; at least one.</summary>
    public IReadOnlyList<ProfileSummary> Profiles { get => profiles; private set => SetProperty(ref profiles, value); }

    /// <summary>The profile in use.</summary>
    public Guid ActiveProfileId { get => activeProfileId; private set => SetProperty(ref activeProfileId, value); }

    /// <summary>How frames are turned and mirrored before they are analysed and shown.</summary>
    public ImageOrientation ImageOrientation => profileStore.Active.Orientation;

    /// <summary>Switches to a telescope; an unknown id is ignored.</summary>
    /// <param name="id">The profile.</param>
    public void SelectProfile(Guid id) => ChangeProfiles(p => p.Select(id));

    /// <summary>Adds a fresh profile and switches to it. A refused name is shown in <see cref="StatusMessage"/>.</summary>
    /// <param name="name">The name; must not be empty or in use.</param>
    public void CreateProfile(string name) => ChangeProfiles(p => p.Create(name, ProfileLoader.DefaultOrientation));

    /// <summary>Deletes a profile and its history. Deleting the last one is refused in <see cref="StatusMessage"/>.</summary>
    /// <param name="id">The profile.</param>
    public void DeleteProfile(Guid id)
    {
        bool deleted = ChangeProfiles(p => p.Delete(id));
        if (deleted) _ = ChangeHistoryAsync(h => h.DeleteAll(id));
    }

    /// <summary>Turns the picture a further 90 degrees clockwise.</summary>
    public void RotateImage() => SetImageOrientation(ImageOrientation with { Rotation = ImageOrientation.Rotation.Next() });

    /// <summary>Mirrors the picture left to right.</summary>
    /// <param name="on">Whether to mirror it.</param>
    public void SetFlipHorizontal(bool on) => SetImageOrientation(ImageOrientation with { FlipHorizontal = on });

    /// <summary>Mirrors the picture top to bottom.</summary>
    /// <param name="on">Whether to mirror it.</param>
    public void SetFlipVertical(bool on) => SetImageOrientation(ImageOrientation with { FlipVertical = on });

    /// <summary>Turns the picture. Calibrations are directions in the picture, so they turn with it.</summary>
    /// <param name="orientation">The new orientation.</param>
    private void SetImageOrientation(ImageOrientation orientation)
    {
        services.Ui.VerifyAccess();
        if (orientation == ImageOrientation) return;
        VectorTransform delta = orientation.Change(ImageOrientation);
        foreach (AnalysisMode mode in calibrations.Keys.ToArray()) calibrations[mode] = calibrations[mode].Transformed(delta);
        ScrewPlacement? placement = ScrewPlacement?.Transformed(delta);
        UpdateActiveProfile(p => p with { Orientation = orientation, ScrewPlacement = p.ScrewPlacement?.Transformed(delta) });
        ScrewPlacement = placement;
        PersistCalibrations();
        OnPropertyChanged(nameof(ImageOrientation));
        if (!MountIsIdle) StopMount(); // it is moving by the old directions
        // Also without a saved calibration: one may be finishing right now, measured in the old picture.
        _ = ChangeMountCalibrationAsync(profileStore.Active.MountCalibration?.Transformed(delta), () => coordinator.TransformCalibration(delta));
        calibrator = null; // measurements in the old orientation no longer apply
        calibrationMonitor.Restart();
        ResetEstimate();
        detector.Reset();
        RefreshGuidance();
    }

    /// <summary>Changes the list or the choice of profiles, saves, and loads the active one if it is another.</summary>
    /// <param name="change">The change; may refuse with a <see cref="ProfileException"/>.</param>
    /// <returns>False when it was refused.</returns>
    private bool ChangeProfiles(Action<ProfileStore> change)
    {
        services.Ui.VerifyAccess();
        Guid before = profileStore.ActiveID;
        try { change(profileStore); }
        catch (ProfileException e)
        {
            StatusMessage = e.Message;
            return false;
        }
        SaveProfiles();
        PublishProfiles();
        if (profileStore.ActiveID != before) LoadActiveProfile();
        return true;
    }

    /// <summary>Shows the profiles as they are now.</summary>
    private void PublishProfiles()
    {
        Profiles = profileStore.Summaries;
        ActiveProfileId = profileStore.ActiveID;
    }

    /// <summary>Puts the active profile's setup in place of the previous one's.</summary>
    private void LoadActiveProfile()
    {
        logger.StartSession(profileStore.ActiveID); // a new telescope: a new history entry
        calibrator = null;
        calibrationMonitor.DoubtAll(); // the camera goes from one telescope to another
        LoadCalibrations();
        OnPropertyChanged(nameof(ImageOrientation));
        LoadScrewPlacement();
        if (!UsesSimulatedStar) SetCameraSettings(profileStore.Active.CameraSettings);
        MountCalibration? calibration = profileStore.Active.MountCalibration;
        _ = ChangeMountCalibrationAsync(calibration, () => coordinator.SetCalibration(calibration)); // also stops the mount
        ResetMeasurements();
    }
}
