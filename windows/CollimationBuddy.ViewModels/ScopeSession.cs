// windows/CollimationBuddy.ViewModels/ScopeSession.cs
// Purpose:
//   The scope-camera session: frames, analysis, smoothing, auto exposure and guidance (port of LocalSession.swift).
//   This file holds its construction, saving and overall life; the other parts are in ScopeSession.*.cs.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CollimationBuddy.ViewModels;

/// <summary>
/// Everything the app shows and can change. Lives on the UI thread: call and read it only there; every
/// <see cref="ObservableObject.PropertyChanged"/> is raised there. Analysis, camera calls and file work run elsewhere.
/// Remotes, spoken guidance and voice commands of the Swift session are not ported.
/// </summary>
public sealed partial class ScopeSession : ObservableObject
{
    /// <summary>Shown when changes could not be written.</summary>
    private const string SaveProblem = "Your last changes could not be saved. The app will try again.";

    /// <summary>What the app provides.</summary>
    private readonly SessionServices services;

    /// <summary>Does the file work, in order.</summary>
    private readonly BackgroundSaver saver;

    /// <summary>False when <see cref="profileStore"/> is a stand-in that must not replace the real file.</summary>
    private readonly bool canSaveProfiles;

    /// <summary>False when <see cref="preferences"/> began as a stand-in that must not replace the real file.</summary>
    private readonly bool canSavePreferences;

    /// <summary>The time all measured intervals count from.</summary>
    private readonly long origin;

    /// <summary>The telescope profiles; the active one holds calibrations, orientation and camera settings.</summary>
    private readonly ProfileStore profileStore;

    /// <summary>The settings that belong to this PC.</summary>
    private SessionPreferences preferences;

    /// <summary>Backs <see cref="StatusMessage"/>.</summary>
    private string? statusMessage;

    /// <summary>Creates a session from loaded data. Call on the UI thread.</summary>
    /// <param name="services">What the app provides.</param>
    /// <param name="loaded">What was read from disk.</param>
    private ScopeSession(SessionServices services, LoadedData loaded)
    {
        this.services = services;
        saver = new BackgroundSaver { SaveFailed = () => services.Ui.Post(ShowSaveProblem) };
        origin = services.Time.GetTimestamp();
        profileStore = loaded.Profiles;
        canSaveProfiles = loaded.CanSaveProfiles;
        preferences = loaded.Preferences;
        canSavePreferences = loaded.CanSavePreferences;
        history = loaded.History;
        profileStore.Select(profileStore.Active.Id); // a file can name an active profile that is gone
        usesSimulatedStar = preferences.UsesSimulatedStar ?? services.SimulatedByDefault;
        cameraSettings = usesSimulatedStar ? preferences.SimulatedCamera : profileStore.Active.CameraSettings;
        source = MakeSource();
        LoadCalibrations();
        LoadScrewPlacement();
        PublishProfiles();
        savedMountCalibration = profileStore.Active.MountCalibration;
        coordinator = new MountCoordinator(savedMountCalibration, MeasureStarAsync, () => (CameraSettings.Zoom, CameraSettings.Lens),
            services.MountClock, services.Ui.Scheduler);
        coordinator.CompensatesBacklash = preferences.CompensatesBacklash;
        coordinator.OnChange += MountChanged;
        mount = coordinator.State;
        _ = coordinator.SetJogRate(preferences.JogRate);
        _ = KeepStarsFreshAsync();
        RefreshGuidance();
        ClearStatus();
    }

    /// <summary>What <see cref="CreateAsync"/> reads from disk.</summary>
    /// <param name="Profiles">The telescope profiles.</param>
    /// <param name="CanSaveProfiles">Whether they may be saved.</param>
    /// <param name="Preferences">The preferences.</param>
    /// <param name="CanSavePreferences">Whether they may be saved.</param>
    /// <param name="History">The collimation history.</param>
    private sealed record LoadedData(ProfileStore Profiles, bool CanSaveProfiles, SessionPreferences Preferences, bool CanSavePreferences,
        HistoryStore History);

    /// <summary>An error or notice for the user, or null.</summary>
    public string? StatusMessage { get => statusMessage; private set => SetProperty(ref statusMessage, value); }

    /// <summary>Whether the enlarged star is shown over the picture.</summary>
    public bool ShowStarInset => preferences.ShowStarInset;

    /// <summary>The app's version.</summary>
    internal string AppVersion => services.AppVersion;

    /// <summary>The folder recordings are saved in.</summary>
    internal string RecordingsDirectory => services.RecordingsDirectory;

    /// <summary>The session's clock.</summary>
    internal TimeProvider Time => services.Time;

    /// <summary>Seconds since the session was created; never goes back.</summary>
    private double Elapsed => services.Time.GetElapsedTime(origin).TotalSeconds;

    /// <summary>Loads the saved setup and creates a session. Call on the UI thread; the files are read elsewhere.</summary>
    /// <param name="services">What the app provides.</param>
    /// <returns>The session, with the camera off until <see cref="Activate"/>.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="services"/> is null.</exception>
    /// <exception cref="InvalidOperationException">When called from another thread.</exception>
    public static async Task<ScopeSession> CreateAsync(SessionServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Ui.VerifyAccess();
        LoadedData loaded = await Task.Run(() =>
        {
            var (profiles, canSave) = ProfileLoader.Load(services.Store);
            SessionPreferences loadedPreferences = SessionPreferences.Load(services.Store, out bool canSavePreferences);
            return new LoadedData(profiles, canSave, loadedPreferences, canSavePreferences, new HistoryStore(services.HistoryDirectory));
        });
        return new ScopeSession(services, loaded);
    }

    /// <summary>The window is on screen: starts the camera and a history session.</summary>
    public void Activate()
    {
        services.Ui.VerifyAccess();
        if (IsClosing) return;
        Start();
        logger.StartSession(profileStore.ActiveID);
    }

    /// <summary>Shows or hides the enlarged star.</summary>
    /// <param name="on">Whether to show it.</param>
    public void SetShowStarInset(bool on)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { ShowStarInset = on });
        OnPropertyChanged(nameof(ShowStarInset));
    }

    /// <summary>Waits until everything saved so far is on disk.</summary>
    /// <returns>A task that completes then: false when something could not be written.</returns>
    internal Task<bool> FlushAsync() => saver.FlushAsync();

    /// <summary>Removes the last message, back to any standing notice.</summary>
    private void ClearStatus()
    {
        string? unread = (canSaveProfiles, canSavePreferences) switch
        {
            (true, true) => null,
            (false, true) => "telescope profiles",
            (true, false) => "settings",
            (false, false) => "telescope profiles and settings",
        };
        StatusMessage = unread is null ? null
            : $"Your {unread} could not be read, so changes will not be saved. Close other copies of the app and start it again.";
    }

    /// <summary>Tells the user that changes could not be written.</summary>
    private void ShowSaveProblem()
    {
        if (!IsClosing) StatusMessage = SaveProblem;
    }

    /// <summary>Changes the active profile and saves.</summary>
    /// <param name="change">Makes the new profile from the current one.</param>
    private void UpdateActiveProfile(Func<SetupProfile, SetupProfile> change)
    {
        SetupProfile before = profileStore.Active;
        SetupProfile after = change(before);
        if (after == before) return;
        profileStore.Active = after;
        SaveProfiles();
    }

    /// <summary>Saves the profiles as they are now.</summary>
    private void SaveProfiles()
    {
        if (!canSaveProfiles) return;
        ProfileStore copy = profileStore.Clone();
        saver.Enqueue("profiles", () => ProfilePersistence.Save(copy, services.Store));
    }

    /// <summary>Changes the preferences and saves.</summary>
    /// <param name="change">Makes the new preferences from the current ones.</param>
    private void UpdatePreferences(Func<SessionPreferences, SessionPreferences> change)
    {
        SessionPreferences after = change(preferences);
        if (after == preferences) return;
        preferences = after;
        if (!canSavePreferences) return;
        saver.Enqueue("preferences", () => after.Save(services.Store));
    }
}
