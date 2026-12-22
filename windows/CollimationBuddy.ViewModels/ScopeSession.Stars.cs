// windows/CollimationBuddy.ViewModels/ScopeSession.Stars.cs
// Purpose:
//   The star guide: suggests stars to collimate on from the PC's location and the time, and slews to them once the
//   motors have been synced on a star (port of LocalSession+Stars.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>Finding a star.</content>
public sealed partial class ScopeSession
{
    /// <summary>Seconds between updates of the suggestions; the sky moves slowly.</summary>
    private const double StarRefreshSeconds = 30;

    /// <summary>What is said when the location is missing.</summary>
    private const string NeedsLocation = "The star positions need this PC's location.";

    /// <summary>Ties the motor positions to the sky.</summary>
    private readonly PointingModel pointing = new();

    /// <summary>Ends the regular updates.</summary>
    private readonly CancellationTokenSource starsCancel = new();

    /// <summary>Goes up when the syncs are forgotten, so one still being made for the old connection is dropped.</summary>
    private int syncEpoch;

    /// <summary>The location request in progress, or null.</summary>
    private Task? locating;

    /// <summary>Backs <see cref="StarGuide"/>.</summary>
    private StarGuideState starGuide = new();

    /// <summary>Backs <see cref="StarTime"/>.</summary>
    private DateTimeOffset starTime;

    /// <summary>The suggested stars, the limits, the location and the syncs. Replaced on every change; do not modify it.</summary>
    public StarGuideState StarGuide { get => starGuide; private set => SetProperty(ref starGuide, value); }

    /// <summary>The moment the star guide was last worked out for, by the PC's clock.</summary>
    public DateTimeOffset StarTime { get => starTime; private set => SetProperty(ref starTime, value); }

    /// <summary>Sets the altitudes between which stars are suggested and slewed to. Ignored when they leave no room.</summary>
    /// <param name="min">The lowest, degrees; brought within 0 to 85.</param>
    /// <param name="max">The highest, degrees; brought within 5 to 90.</param>
    public void SetStarAltitudes(double min, double max)
    {
        services.Ui.VerifyAccess();
        double lo = Math.Clamp(min, 0, 85), hi = Math.Clamp(max, 5, 90);
        if (!(lo < hi)) return;
        UpdatePreferences(p => p with { StarMinAltitude = lo, StarMaxAltitude = hi });
        RefreshStars();
    }

    /// <summary>Asks Windows where the PC is. A failure keeps the last location. Never faults.</summary>
    /// <returns>A task that completes when the answer is shown.</returns>
    public Task UpdateLocationAsync()
    {
        services.Ui.VerifyAccess();
        if (locating is { IsCompleted: false }) return locating;
        return locating = LocateAsync();
    }

    /// <summary>The named star is in the camera's view: ties the motor positions to where it is now. Never faults.</summary>
    /// <param name="name">The star.</param>
    /// <returns>A task that completes when the result is shown.</returns>
    public async Task SyncOnStarAsync(string name)
    {
        services.Ui.VerifyAccess();
        if (!Mount.Connection.IsConnected) { Tell("Connect to the mount first."); return; }
        if (StarGuide.Location is not { } location) { Tell(NeedsLocation); return; }
        int epoch = syncEpoch;
        IReadOnlyDictionary<MountAxis, double>? axes = await coordinator.AxisPositionsAsync();
        if (epoch != syncEpoch || IsClosing) return; // the mount was let go meanwhile
        if (axes is null || !axes.TryGetValue(MountAxis.Azimuth, out double az) || !axes.TryGetValue(MountAxis.Altitude, out double alt))
        {
            Tell("Could not read the mount's position. Try again.");
            return;
        }
        if (StarFinder.PositionOf(name, services.Time.GetUtcNow(), location) is not { } sky) return;
        pointing.Add(new SyncPoint(name, sky, az * 360, alt * 360));
        ShowSyncs();
        Tell(pointing.DirectionsConfirmed || pointing.Syncs.Count > 1
            ? $"Synced on {name}."
            : $"Synced on {name}. Slews to stars nearby should land close; sync on a second star in another part of the sky to make the rest reliable.");
    }

    /// <summary>Points the telescope at a star, or says why it will not.</summary>
    /// <param name="name">The star.</param>
    public void SlewToStar(string name)
    {
        services.Ui.VerifyAccess();
        if (IsClosing) return;
        if (!Mount.Connection.IsConnected) { Tell("Connect to the mount first."); return; }
        if (StarGuide.Location is not { } location) { Tell(NeedsLocation); return; }
        if (!pointing.IsUsable)
        {
            Tell("Sync first: centre one of these stars (the hand control's GOTO is quickest), then tap Sync on it.");
            return;
        }
        DateTimeOffset now = services.Time.GetUtcNow();
        // A real telescope never swings around in daylight: it could point near the Sun. Looked up now, because the PC
        // may have slept since the last refresh. A Sun that cannot be placed counts as up.
        if (!Mount.IsSimulated && !(SkyMath.SunPosition(now, location).Altitude <= StarGuideState.SunLimit))
        {
            Tell("Slewing is off until the Sun is well below the horizon.");
            return;
        }
        if (StarFinder.PositionOf(name, now, location) is not { } sky) return;
        if (!(sky.Altitude >= StarGuide.MinAltitude && sky.Altitude <= StarGuide.MaxAltitude))
        {
            Tell(string.Create(CultureInfo.InvariantCulture, $"{name} is at {sky.Altitude:F0}°, outside your altitude limits."));
            return;
        }
        if (pointing.AxisPositions(sky) is not { } axes) return;
        Tell(null);
        _ = coordinator.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = axes.Azimuth, [MountAxis.Altitude] = axes.Altitude }, name);
    }

    /// <summary>Forgets the syncs and the last message.</summary>
    public void ClearStarSyncs()
    {
        services.Ui.VerifyAccess();
        ForgetStarSyncs();
        Tell(null);
    }

    /// <summary>Forgets the syncs: a new connection may be to a mount that was switched off since.</summary>
    private void ForgetStarSyncs()
    {
        syncEpoch++;
        pointing.Clear();
        ShowSyncs();
    }

    /// <summary>
    /// The link dropped. The mount may be back with its positions reset, because its power was off, and a slew by the
    /// old syncs would then go somewhere else.
    /// </summary>
    private void LoseStarSyncs()
    {
        bool hadSyncs = pointing.Syncs.Count > 0;
        ForgetStarSyncs();
        if (hadSyncs) Tell("The connection to the mount was lost, so sync on a star again before slewing.");
    }

    /// <summary>Updates the suggestions now and every 30 seconds until the session closes. Never faults.</summary>
    /// <returns>A task that completes when the session closes.</returns>
    private async Task KeepStarsFreshAsync()
    {
        try
        {
            while (true)
            {
                RefreshStars();
                await Task.Delay(TimeSpan.FromSeconds(StarRefreshSeconds), services.Time, starsCancel.Token);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Works out the suggestions and the Sun for now.</summary>
    private void RefreshStars()
    {
        DateTimeOffset now = services.Time.GetUtcNow();
        StarTime = now;
        ChangeStarGuide(g =>
        {
            g.MinAltitude = preferences.StarMinAltitude;
            g.MaxAltitude = preferences.StarMaxAltitude;
            g.Location = preferences.Location;
            g.SunAltitude = g.Location is { } place ? SkyMath.SunPosition(now, place).Altitude : null;
            g.Suggestions = g.Location is { } here ? StarFinder.Suggestions(now, here, g.MinAltitude, g.MaxAltitude).ToList() : new List<StarSuggestion>();
        });
    }

    /// <summary>One location request. Never faults.</summary>
    /// <returns>A task that completes when the answer is shown.</returns>
    private async Task LocateAsync()
    {
        GeoLocation? location = null;
        string? problem;
        try { (location, problem) = await services.Location.RequestAsync(starsCancel.Token); }
        catch (Exception e) when (e is not OutOfMemoryException) { problem = $"Could not find this PC's location: {e.Message}"; }
        if (IsClosing) return;
        if (location is { } found) UpdatePreferences(p => p with { Location = found });
        ChangeStarGuide(g => g.LocationProblem = problem);
        RefreshStars();
    }

    /// <summary>Shows the syncs as they are now.</summary>
    private void ShowSyncs() => ChangeStarGuide(g =>
    {
        g.SyncedStars = pointing.Syncs.Select(p => p.Name).ToList();
        g.DirectionsConfirmed = pointing.DirectionsConfirmed;
        g.ModelProblem = pointing.Problem;
    });

    /// <summary>Shows a message in the star guide.</summary>
    /// <param name="message">The message, or null for none.</param>
    private void Tell(string? message) => ChangeStarGuide(g => g.Message = message);

    /// <summary>Replaces the star guide with a changed copy.</summary>
    /// <param name="change">Changes the copy.</param>
    private void ChangeStarGuide(Action<StarGuideState> change)
    {
        StarGuideState copy = StarGuide.Clone();
        change(copy);
        StarGuide = copy;
    }
}
