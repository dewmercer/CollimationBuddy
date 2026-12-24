// windows/CollimationBuddy.ViewModels.Tests/PanelMountTests.cs
// Purpose:
//   Tests of the mount, star guide, settings and history panels.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using static CollimationBuddy.ViewModels.Tests.PanelTests;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of the panels that open over the picture.</summary>
public class PanelMountTests
{
    #region Mount

    /// <summary>Each connection state has its title and detail.</summary>
    [Fact]
    public void ConnectionTexts()
    {
        // The title and the detail shown for a connection state.
        static (string, string?) Texts(MountConnection c, bool simulated = false)
        {
            var state = new MountState { Connection = c, IsSimulated = simulated };
            return (MountViewModel.TitleOf(state), MountViewModel.DetailOf(state));
        }
        Assert.Equal(("Not connected", null), Texts(MountConnection.Disconnected));
        Assert.Equal(("Connecting…", null), Texts(MountConnection.Connecting));
        Assert.Equal(("Reconnecting…", "gone"), Texts(MountConnection.Reconnecting("gone")));
        Assert.Equal(("SkyPortal connected", "Motors AZM 1"), Texts(MountConnection.Connected("AZM 1")));
        Assert.Equal(("Simulated mount", null), Texts(MountConnection.Connected("Simulated"), simulated: true));
        Assert.Equal(("Connection failed", "no"), Texts(MountConnection.Failed("no")));
    }

    /// <summary>Each activity has its text.</summary>
    [Fact]
    public void ActivityTexts()
    {
        Assert.Equal("", MountViewModel.TextOf(MountActivity.Idle));
        Assert.Equal("Moving…", MountViewModel.TextOf(MountActivity.Jogging));
        Assert.Equal("Calibrating: AZ", MountViewModel.TextOf(MountActivity.Calibrating("AZ")));
        Assert.Equal("Recentering (move 2)…", MountViewModel.TextOf(MountActivity.Recentering(2)));
        Assert.Equal("Searching for the star (3 of 24)…", MountViewModel.TextOf(MountActivity.Searching(3, 24)));
        Assert.Equal("Going to Vega…", MountViewModel.TextOf(MountActivity.Slewing("Vega")));
    }

    /// <summary>Buttons are on only when they can do something.</summary>
    [Fact]
    public Task MountCommands() => Run(async f =>
    {
        SessionMountTests.Prepare(f, p => p with { MountCalibration = SessionMountTests.Calibration });
        f.MountClock = new SystemMountClock();
        var mount = new FakeMount { Arrives = false };
        f.Mount = () => mount;
        ScopeSession s = await f.StartAsync();
        using var vm = new MountViewModel(s);
        Assert.True(vm.ConnectCommand.CanExecute(null));
        Assert.False(vm.DisconnectCommand.CanExecute(null));
        Assert.False(vm.CalibrateCommand.CanExecute(null));
        Assert.False(vm.RecenterCommand.CanExecute(null));
        Assert.False(vm.ProbeCommand.CanExecute(null));

        int changed = 0;
        vm.RecenterCommand.CanExecuteChanged += (_, _) => changed++;
        vm.ConnectCommand.Execute(null);
        await WaitFor(() => vm.IsConnected);
        Assert.True(changed > 0);
        Assert.False(vm.ConnectCommand.CanExecute(null));
        Assert.True(vm.DisconnectCommand.CanExecute(null));
        Assert.True(vm.RecenterCommand.CanExecute(null));
        Assert.Equal("Recalibrate Mount", vm.CalibrateTitle);
        Assert.Equal("Hold an arrow to move the star that way on screen.", vm.MoveHint);
        s.Jog(JogDirection.Left);
        await WaitFor(() => vm.IsJogging);
        Assert.Equal("Moving…", vm.Activity);
        Assert.False(vm.IsAutomating);
        s.StopMount();
        await WaitFor(() => !vm.IsMoving);
        Assert.False(vm.IsJogging);
        vm.KeepCentered = true;
        await WaitFor(() => s.Mount.KeepCentered);
        vm.AutoRecenter = false;
        Assert.False(s.AutoRecenter);
        vm.JogRate = 5;
        await WaitFor(() => vm.JogRate == 5);

        _ = s.Coordinator.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.5 }, "Vega");
        await WaitFor(() => vm.Activity == "Going to Vega…");
        Assert.True(vm.IsMoving);
        Assert.True(vm.IsAutomating);
        Assert.False(vm.RecenterCommand.CanExecute(null));
        Assert.False(vm.CalibrateCommand.CanExecute(null));
        Assert.False(vm.ClearCalibrationCommand.CanExecute(null));
        Assert.Equal("Stop", vm.RecenterOrStopTitle);
        vm.RecenterOrStopCommand.Execute(null);
        await WaitFor(() => !vm.IsMoving);
        Assert.Equal("Recenter", vm.RecenterOrStopTitle);

        vm.ClearCalibrationCommand.Execute(null);
        await WaitFor(() => vm.CalibrateTitle == "Calibrate Mount");
        Assert.False(vm.RecenterCommand.CanExecute(null));
        Assert.Equal("Before the mount is calibrated, left/right drive azimuth and up/down drive altitude.", vm.MoveHint);
        for (int i = 0; i < 70; i++) mount.Lines.Publish(new MountLogEntry(i, MountLogEntry.LineKind.Info, $"line {i}"));
        await WaitFor(() => s.Coordinator.Log.Any(l => l.Text == "line 69"));
        f.Time.Advance(TimeSpan.FromSeconds(0.2)); // the log is shown at most every 100 ms
        await WaitFor(() => vm.LogLines.Count == 60, "the newest 60 lines");
        Assert.Equal("line 69", vm.LogLines[0].Text);
        Assert.Equal($"{s.MountLog.Count} messages", vm.LogTitle);
    });

    /// <summary>Holding an arrow repeats the jog every 250 ms; letting go, another arrow and closing end it.</summary>
    [Fact]
    public Task HeldArrowsRepeat() => Run(async f =>
    {
        var (s, mount) = await SessionMountTests.Connect(f);
        s.Coordinator.Tuning = s.Coordinator.Tuning with { Heartbeat = null };
        var vm = new MountViewModel(s);
        var asked = new List<JogDirection?>();
        vm.Jogging = direction =>
        {
            asked.Add(direction);
            s.Jog(direction);
        };
        // Lets this many seconds pass on the test's clock.
        async Task Pass(double seconds)
        {
            f.Time.Advance(TimeSpan.FromSeconds(seconds));
            await Task.Delay(5);
        }

        vm.EndJog(); // nothing held: must not stop a move of the mount's own
        Assert.Empty(asked);
        vm.BeginJog(JogDirection.Left);
        Assert.Equal(new JogDirection?[] { JogDirection.Left }, asked);
        await Pass(0.24);
        Assert.Single(asked);
        await Pass(0.02);
        Assert.Equal(2, asked.Count);

        vm.BeginJog(JogDirection.Up);
        await Pass(0.26);
        Assert.Equal(new JogDirection?[] { JogDirection.Left, JogDirection.Left, JogDirection.Up, JogDirection.Up }, asked);
        vm.EndJog();
        await Pass(1);
        Assert.Null(asked[^1]);
        Assert.Equal(5, asked.Count);

        vm.BeginJog(JogDirection.Down);
        vm.Dispose();
        await Pass(1);
        Assert.Equal(new JogDirection?[] { JogDirection.Down, null }, asked.Skip(5));
        vm.BeginJog(JogDirection.Down); // too late
        Assert.Equal(7, asked.Count);
        await WaitFor(() => mount.Calls.Contains("move"));
    });

    #endregion

    #region Star guide

    /// <summary>What stands in the way of slewing is said, and the buttons follow it.</summary>
    [Fact]
    public Task StarGuideTexts() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new StarGuideViewModel(s);
        Assert.Equal("Finding this PC's location…", vm.EmptyText);
        Assert.Equal("Unknown", vm.Location);
        Assert.Equal("Connect to the mount to sync and slew.", vm.SlewBlocker);
        await vm.OpenAsync();
        Assert.Null(vm.EmptyText);
        Assert.Equal(new GeoLocation(51.5, -0.1).Text, vm.Location);
        StarSuggestion star = s.StarGuide.Suggestions[0];
        Assert.Equal(star.Name, vm.Stars[0].Name);
        Assert.Matches(@"^[0-9]+° high · [NESW]+ · .+ · mag -?[0-9]+\.[0-9]$", vm.Stars[0].Detail);
        Assert.False(vm.SyncCommand.CanExecute(star.Name));
        Assert.Equal("Not synced yet.", vm.SyncStatus);

        var mount = new FakeMount { Arrives = false };
        f.Mount = () => mount;
        s.ConnectMount();
        await WaitFor(() => s.Mount.Connection.IsConnected);
        Assert.Equal("Sync on a star before slewing.", vm.SlewBlocker);
        Assert.True(vm.SyncCommand.CanExecute(star.Name));
        Assert.False(vm.GoCommand.CanExecute(star.Name));
        await vm.SyncCommand.ExecuteAsync(star.Name);
        Assert.Null(vm.SlewBlocker);
        Assert.Equal($"Synced on {star.Name}.", vm.SyncStatus);
        Assert.Equal("Motor directions assumed: sync on a second star in another part of the sky to confirm them.", vm.SyncDetail);
        Assert.StartsWith($"Synced on {star.Name}.", vm.Message);
        vm.ForgetSyncsCommand.Execute(null);
        Assert.False(vm.ForgetSyncsCommand.CanExecute(null));
    });

    /// <summary>
    /// Opening the guide asks where the PC is each time, because it may have moved since; the last place stays when that
    /// fails. The clock is shown, because the Sun check depends on it too.
    /// </summary>
    [Fact]
    public Task OpeningTheStarGuideUpdatesTheLocation() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new StarGuideViewModel(s);
        await vm.OpenAsync();
        f.Locate = () => Task.FromResult<(GeoLocation?, string?)>((new GeoLocation(-33.9, 151.2), null));
        await vm.OpenAsync();
        Assert.Equal(new GeoLocation(-33.9, 151.2).Text, vm.Location);
        f.Locate = () => Task.FromResult<(GeoLocation?, string?)>((null, "Location is off."));
        await vm.OpenAsync();
        Assert.Equal(new GeoLocation(-33.9, 151.2).Text, vm.Location);
        Assert.Equal("Location is off.", vm.LocationProblem);

        string before = vm.Time;
        DateTimeOffset local = f.Time.GetUtcNow().ToLocalTime();
        Assert.Equal($"{local:g} (UTC{local:zzz})", before);
        bool told = false;
        vm.PropertyChanged += (_, _) => told |= vm.Time != before;
        f.Time.Advance(TimeSpan.FromMinutes(1));
        await WaitFor(() => told, "the time to move on");
    });

    /// <summary>The altitude limits stay five degrees apart, and too narrow a range says so.</summary>
    [Fact]
    public Task StarAltitudes() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        using var vm = new StarGuideViewModel(s);
        await vm.OpenAsync();
        Assert.Equal((65.0, 25.0), (vm.HighestMinimum, vm.LowestMaximum));
        vm.MinAltitude = double.NaN; // an emptied number box
        vm.MinAltitude = 68;
        Assert.Equal(20, vm.MinAltitude);
        vm.MaxAltitude = 25;
        Assert.Equal(25, vm.MaxAltitude);
        s.SetStarAltitudes(89, 90);
        if (s.StarGuide.Suggestions.Count == 0)
            Assert.Equal("No bright stars between 85° and 90° right now. Widen the altitude range.", vm.EmptyText);
    });

    #endregion

    #region Settings

    /// <summary>A new telescope needs a name of its own.</summary>
    [Fact]
    public Task ProfileNames() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        using var vm = new SettingsViewModel(s);
        string first = s.Profiles[0].Name;
        Assert.False(vm.DeleteProfileCommand.CanExecute(null));
        foreach (string bad in new[] { "", "   ", first, $" {first.ToUpperInvariant()} " })
        {
            vm.NewProfileName = bad;
            Assert.False(vm.CreateProfileCommand.CanExecute(null), $"'{bad}'");
        }
        vm.NewProfileName = " C8 ";
        vm.CreateProfileCommand.Execute(null);
        Assert.Equal("C8", vm.SelectedProfile!.Name);
        Assert.Equal("", vm.NewProfileName);
        Assert.Equal("Delete “C8”?", vm.DeleteQuestion);
        vm.SelectedProfile = null; // a list being refilled
        Assert.Equal("C8", vm.SelectedProfile!.Name);
        vm.SelectedProfile = vm.Profiles[0];
        Assert.Equal(first, vm.SelectedProfile!.Name);
        vm.DeleteProfileCommand.Execute(null);
        Assert.Equal("C8", Assert.Single(vm.Profiles).Name);
    });

    /// <summary>The switches change the session and show its state.</summary>
    [Fact]
    public Task SettingsSwitches() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new SettingsViewModel(s);
        Assert.Equal("Collimation (Coarse)", vm.CollimationTitle);
        Assert.Equal($"Collimated when the shadow offset stays under {Display.Percent(CollimationThresholds.Threshold(AnalysisMode.Coarse))} for 3 seconds. Strict asks for more; Relaxed suits poor seeing.", vm.ToleranceText);
        vm.Tolerance = CollimationTolerance.Strict;
        Assert.Contains(Display.Percent(CollimationThresholds.Threshold(AnalysisMode.Coarse, CollimationTolerance.Strict)), vm.ToleranceText);
        vm.SoundCues = false;
        Assert.False(vm.CompensatesBacklash);
        vm.CompensatesBacklash = true;
        Assert.True(s.CompensatesBacklash && s.Coordinator.CompensatesBacklash);
        vm.ObservingMode = ObservingMode.Day;
        Assert.Equal(ObservingMode.Day.Summary(), vm.ObservingText);
        vm.RotateCommand.Execute(null);
        Assert.Equal("90°", vm.Rotation);
        vm.FlipHorizontal = true;
        vm.FlipVertical = true;
        Assert.True(s.ImageOrientation.FlipHorizontal && s.ImageOrientation.FlipVertical);
        Assert.True(vm.ShowStarInset);
        vm.ShowStarInset = false;
        Assert.False(s.ShowStarInset);
        Assert.Equal("Calibrate Screws", vm.CalibrateTitle);
        Assert.False(vm.ClearCalibrationCommand.CanExecute(null));
        Assert.Equal("Collimation Buddy 1.2", vm.Version);
        Assert.Contains(f.RecordingsDirectory, vm.RecordingText);

        vm.IsRecording = true;
        await WaitFor(() => vm.IsRecording);
        Assert.Equal("0 of 600 frames", vm.Saved);
        vm.IsRecording = false;
        Assert.False(vm.IsRecording);
        await s.FlushAsync();
        SessionPreferences saved = SessionPreferences.Load(f.Store);
        Assert.Equal((false, false, ObservingMode.Day, CollimationTolerance.Strict), (saved.SoundCues, saved.ShowStarInset, saved.ObservingMode, saved.Tolerance));
        Assert.True(saved.CompensatesBacklash);
        vm.UsesSimulatedStar = true;
        Assert.True(s.UsesSimulatedStar);
    });

    /// <summary>A recording that cannot start turns its switch back off.</summary>
    [Fact]
    public Task RecordingSwitchFallsBack() => Run(async f =>
    {
        f.RecordingsDirectory = Path.GetTempFileName(); // a file, so no folder can be made in it
        try
        {
            ScopeSession s = await f.StartAsync();
            using var vm = new SettingsViewModel(s);
            int raised = 0;
            vm.IsRecording = true;
            vm.PropertyChanged += (_, _) => raised++;
            await WaitFor(() => s.StatusMessage?.StartsWith("Could not start recording") == true);
            await WaitFor(() => raised > 0, "the switch to be told");
            Assert.False(vm.IsRecording);
        }
        finally { File.Delete(f.RecordingsDirectory); }
    });

    #endregion

    #region History

    /// <summary>Rows, status and chart of a telescope's sessions.</summary>
    [Fact]
    public void HistoryRows()
    {
        DateTimeOffset at = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);
        Guid scope = Guid.NewGuid();
        var done = new SessionLogEntry(Guid.NewGuid(), scope, at, new LoggedReading(AnalysisMode.Coarse, 0.123, SeeingRating.Fair),
            new LoggedReading(AnalysisMode.Coarse, 0.011, null), at.AddMinutes(14.4));
        var open = new SessionLogEntry(Guid.NewGuid(), scope, at.AddDays(1), new LoggedReading(AnalysisMode.Coarse, 0.05, null));
        var fine = new SessionLogEntry(Guid.NewGuid(), scope, at.AddDays(2), new LoggedReading(AnalysisMode.Fine, 0.02, null));
        var row = new HistoryRow(done);
        Assert.Equal(("Coarse 12.3% → 1.1%", "✓ 14 min", "Seeing fair"), (row.Readings, row.Status, row.Seeing));
        Assert.Equal(at.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture), row.Date);
        Assert.Equal(("Coarse 5.0%", "not collimated", null), (new HistoryRow(open).Readings, new HistoryRow(open).Status, new HistoryRow(open).Seeing));

        Assert.Equal(new[] { new HistoryPoint(at, 12.3), new HistoryPoint(at.AddDays(1), 5) }, HistoryViewModel.ChartOf(new[] { fine, open, done }));
        Assert.Empty(HistoryViewModel.ChartOf(new[] { fine, done })); // one coarse point is no line
    }

    /// <summary>The page follows new sessions, deletions and the chosen telescope.</summary>
    [Fact]
    public Task HistoryReloads() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new HistoryViewModel(s);
        await WaitFor(() => vm.Message is not null);
        Assert.Equal("No sessions yet. Each time you collimate this telescope, the app records how far off it was when you started.", vm.Message);
        await f.Feed(s, 12, new Point2(8, 0));
        await WaitFor(() => vm.Rows.Count == 1, "the new session");
        Assert.Null(vm.Message);
        Assert.NotNull(await vm.PictureAsync(vm.Rows[0], after: false));
        Assert.Null(await vm.PictureAsync(vm.Rows[0], after: true));

        Guid first = s.ActiveProfileId;
        s.CreateProfile("C8");
        await WaitFor(() => vm.Rows.Count == 0 && vm.Message is not null);
        Assert.Equal("C8", vm.ProfileName);
        s.SelectProfile(first);
        await WaitFor(() => vm.Rows.Count == 1);
        vm.DeleteCommand.Execute(vm.Rows[0]);
        await WaitFor(() => vm.Rows.Count == 0);
        Assert.Empty(await s.HistoryAsync(first));
    });

    #endregion
}
