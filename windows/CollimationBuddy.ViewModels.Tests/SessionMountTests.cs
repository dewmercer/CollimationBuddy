// windows/CollimationBuddy.ViewModels.Tests/SessionMountTests.cs
// Purpose:
//   Tests of the session's mount control, of keeping each telescope's mount calibration, and of shutting down safely.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="ScopeSession"/>'s mount half.</summary>
public class SessionMountTests
{
    /// <summary>A usable calibration.</summary>
    internal static readonly MountCalibration Calibration = new(
        new Dictionary<MountAxis, Point2> { [MountAxis.Azimuth] = new(-28, -10), [MountAxis.Altitude] = new(-12, 27) }, 3, 1, CameraLens.Wide,
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    private static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    /// <summary>Changes the saved active profile before the session opens.</summary>
    /// <param name="f">The fixture.</param>
    /// <param name="change">The change.</param>
    internal static void Prepare(SessionFixture f, Func<SetupProfile, SetupProfile> change)
    {
        ProfileStore p = ProfileLoader.Load(f.Store).Profiles;
        p.Active = change(p.Active);
        Assert.True(ProfilePersistence.Save(p, f.Store));
    }

    /// <summary>Starts a session connected to a recording mount.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>The session and the mount.</returns>
    internal static async Task<(ScopeSession Session, FakeMount Mount)> Connect(SessionFixture f)
    {
        var mount = new FakeMount();
        f.Mount = () => mount;
        ScopeSession s = await f.StartAsync();
        s.ConnectMount();
        await WaitFor(() => s.Mount.Connection.IsConnected, "the mount");
        return (s, mount);
    }

    #region Sleep

    /// <summary>Connects a mount that keeps moving until it is stopped, although its clock runs as fast as it can.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>The session and its mount.</returns>
    private static async Task<(ScopeSession Session, FakeMount Mount)> ConnectForSleep(SessionFixture f)
    {
        var (s, mount) = await Connect(f);
        s.Coordinator.Tuning = s.Coordinator.Tuning with { JogTimeout = 1e12, SlewTimeout = 1e12, Heartbeat = null };
        return (s, mount);
    }

    /// <summary>
    /// Before the PC sleeps the motors are told to stop: once it sleeps, nothing can. The stop is on its way before the
    /// call returns, because Windows waits for no more than that.
    /// </summary>
    /// <param name="moving">jog, or slew.</param>
    [Theory]
    [InlineData("jog")]
    [InlineData("slew")]
    public Task SleepStopsTheMount(string moving) => Run(async f =>
    {
        Prepare(f, p => p with { MountCalibration = Calibration });
        var (s, mount) = await ConnectForSleep(f);
        mount.Arrives = false;
        s.SetKeepCentered(true);
        await WaitFor(() => s.Mount.KeepCentered);
        if (moving == "jog") s.Jog(JogDirection.Left);
        else _ = s.Coordinator.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor(() => mount.Calls.Contains(moving == "jog" ? "move" : "goto"));
        s.PrepareForSleep();
        Assert.Contains("stop all", mount.Calls);
        Assert.Equal(MountActivityKind.Idle, s.Mount.Activity.Kind);
        Assert.False(s.Mount.KeepCentered);
        await WaitFor(() => s.Mount.Message == "The PC went to sleep, so the mount was stopped and Keep Centered was turned off.");
        int moves = mount.Calls.Count(c => c is "move" or "goto");
        await Task.Delay(50);
        Assert.Equal(moves, mount.Calls.Count(c => c is "move" or "goto"));
    });

    /// <summary>A mount that isn't moving is left alone, also when nothing is connected; Keep Centered is still turned off.</summary>
    [Fact]
    public Task SleepLeavesAStillMountAlone() => Run(async f =>
    {
        Prepare(f, p => p with { MountCalibration = Calibration });
        Assert.True(new SessionPreferences { ObservingMode = ObservingMode.Night }.Save(f.Store)); // day mode shows a message about tracking
        var (s, mount) = await ConnectForSleep(f);
        s.PrepareForSleep();
        await Task.Delay(20);
        Assert.Null(s.Mount.Message);
        s.SetKeepCentered(true);
        await WaitFor(() => s.Mount.KeepCentered);
        s.PrepareForSleep();
        Assert.False(s.Mount.KeepCentered);
        Assert.Equal("The PC went to sleep, so Keep Centered was turned off.", s.Mount.Message);
        Assert.DoesNotContain("stop all", mount.Calls);
        s.DisconnectMount();
        await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Disconnected);
        s.PrepareForSleep();
    });

    /// <summary>A mount that doesn't answer holds up the PC for less than the two seconds Windows gives, once, and is not called stopped.</summary>
    [Fact]
    public Task SleepDoesNotWaitLongForASilentMount() => Run(async f =>
    {
        var (s, mount) = await ConnectForSleep(f);
        s.Jog(JogDirection.Left);
        await WaitFor(() => mount.Calls.Contains("move"));
        mount.NeverAnswers = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s.PrepareForSleep();
        s.PrepareForSleep(); // Windows may tell a window twice
        Assert.InRange(watch.ElapsedMilliseconds, 1000, 1900);
        Assert.Equal(1, mount.Calls.Count(c => c == "stop all"));
        Assert.Equal(MountCoordinator.MayBeMoving, s.Mount.Message);
    });

    /// <summary>The answer to the stop may need the network thread only, never the window's, which is waiting.</summary>
    [Fact]
    public Task SleepWaitsForTheAnswer() => Run(async f =>
    {
        var (s, mount) = await ConnectForSleep(f);
        s.Jog(JogDirection.Left);
        await WaitFor(() => mount.Calls.Contains("move"));
        mount.AnswerDelay = TimeSpan.FromMilliseconds(100);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        s.PrepareForSleep();
        Assert.InRange(watch.ElapsedMilliseconds, 90, 900);
        await WaitFor(() => s.Mount.Message == "The PC went to sleep, so the mount was stopped.");
    });

    #endregion

    #region Moving

    /// <summary>The simulated mount calibrates on the simulated star, centres it, and jogs it.</summary>
    [Fact]
    public Task SimulatedMountCalibratesAndRecenters() => Run(async f =>
    {
        var star = new SyntheticFrameSource(new SyntheticFrameSource.SceneSettings
        {
            Width = 480, Height = 270, OuterRadius = 35, InnerRadius = 13, FramesPerSecond = 100, StarOffset = new Point2(50, -30), SeeingJitter = 0.2,
        });
        f.Star = star;
        ScopeSession s = await f.CreateAsync(simulated: true);
        s.Coordinator.Tuning = s.Coordinator.Tuning with { Heartbeat = null }; // it would race the virtual clock ahead
        s.Activate();
        s.ConnectMount();
        await WaitFor(() => s.Mount.Connection.IsConnected);
        Assert.True(s.Mount.IsSimulated);
        await WaitFor(() => s.LatestResult?.StarCenter is not null);
        s.CalibrateMount();
        await WaitFor(() => s.Mount.IsCalibrated && s.Mount.Activity.Kind == MountActivityKind.Idle, "the calibration");
        Assert.True(star.Scene.StarOffset.Length < 0.05 * 270, $"{star.Scene.StarOffset} {s.Mount} {string.Join('|', s.Coordinator.Log.Select(l => l.Text))}");
        await s.FlushAsync();
        Assert.NotNull(ProfileLoader.Load(f.Store).Profiles.Active.MountCalibration);

        Point2 before = star.Scene.StarOffset;
        s.Jog(JogDirection.Right);
        await WaitFor(() => star.Scene.StarOffset.X > before.X + 5, "the jog");
        await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Idle, "the dead-man stop");
        Assert.Equal(ShutdownProblems.None, await s.ShutdownAsync());
    });

    /// <summary>A star measurement uses the third new frame, and gives up in time when no star shows.</summary>
    [Fact]
    public Task StarIsMeasuredOnFreshFrames() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAutoExposure(false);
        await f.Feed(s, 5, star: new Point2(10, 0));
        Task<StarFix?> fix = s.MeasureStarAsync();
        await f.Feed(s, 2, star: new Point2(10, 0));
        await Task.Delay(20);
        Assert.False(fix.IsCompleted);
        await f.Feed(s, 1, star: new Point2(30, 0));
        Assert.Equal(30, (await fix)!.Value.Offset.X, 0);

        Task<StarFix?> none = s.MeasureStarAsync();
        for (int i = 0; i < 5; i++) await f.FeedOne(s, SessionFixture.Dark());
        f.Time.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(20);
        Assert.False(none.IsCompleted); // 3 s plus 4 exposures of 1/30 s
        f.Time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Null(await none);
    });

    /// <summary>Nothing is measured, recorded or logged while the scope moves; afterwards it starts over.</summary>
    [Fact]
    public Task MovingFramesAreNotMeasured() => Run(async f =>
    {
        f.MountClock = new SystemMountClock();
        var (s, mount) = await Connect(f);
        await s.SetRecordingAsync(true);
        await f.Feed(s, 8, interval: 0.5);
        Assert.Equal(8, s.Estimate!.SampleCount);
        s.Jog(JogDirection.Up);
        await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Jogging);
        await f.Feed(s, 2, interval: 0.5);
        Assert.Null(s.Estimate);
        Assert.Equal(8, s.RecordedFrames);
        s.Jog(null);
        await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Idle);
        await f.Feed(s, 1, interval: 0.5);
        Assert.Equal(1, s.Estimate!.SampleCount);
        Assert.Contains("stop", mount.Calls);
    });

    /// <summary>A flood of log lines reaches the screen at most every 100 ms, and the last line is not lost.</summary>
    [Fact]
    public Task LogUpdatesAreCoalesced() => Run(async f =>
    {
        var (s, mount) = await Connect(f);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(20);
        int changes = 0;
        s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ScopeSession.MountLog)) changes++; };
        for (int i = 0; i < 1000; i++) mount.Lines.Publish(new MountLogEntry(i, MountLogEntry.LineKind.Info, $"line {i}"));
        await WaitFor(() => s.Coordinator.Log.Any(l => l.Text == "line 999"));
        Assert.InRange(changes, 0, 1);
        f.Time.Advance(TimeSpan.FromSeconds(0.11));
        await WaitFor(() => s.MountLog.Any(l => l.Text == "line 999"));
        Assert.InRange(changes, 1, 2);
    });

    /// <summary>Day mode turns the mount's tracking off, now and on the next connect.</summary>
    [Fact]
    public Task DayModeStopsTracking() => Run(async f =>
    {
        Assert.True(new SessionPreferences { ObservingMode = ObservingMode.Night }.Save(f.Store));
        var (s, mount) = await Connect(f);
        Assert.DoesNotContain("stop tracking", mount.Calls);
        s.SetObservingMode(ObservingMode.Day);
        await WaitFor(() => mount.Calls.Contains("stop tracking"));
        s.DisconnectMount();
        await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Disconnected);
        s.ConnectMount();
        await WaitFor(() => mount.Calls.Count(c => c == "stop tracking") == 2);
        await s.FlushAsync();
        Assert.Equal(ObservingMode.Day, SessionPreferences.Load(f.Store).ObservingMode);
    });

    /// <summary>While collimating, a star 8 % off centre is brought back, unless the user turned that off.</summary>
    /// <param name="enabled">Whether recentering while collimating is on.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task DriftWhileCollimatingIsCorrected(bool enabled) => Run(async f =>
    {
        Prepare(f, p => p with
        {
            MountCalibration = Calibration,
            Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, SessionGuidanceTests.Responses) },
        });
        var (s, mount) = await Connect(f);
        Assert.True(s.Mount.IsCalibrated);
        s.SetAutoRecenter(enabled);
        for (int i = 0; i < 10; i++)
        {
            ((VirtualMountClock)f.MountClock).Advance(0.5);
            if (mount.Calls.Contains("move")) break;
            await f.Feed(s, 1, shadow: new Point2(8, 0), star: new Point2(20, 0));
            await Task.Delay(5);
        }
        Assert.Equal(enabled, mount.Calls.Contains("move"));
        await s.ShutdownAsync();
    });

    /// <summary>The wizard centres the star before it measures.</summary>
    [Fact]
    public Task WizardRecentersFirst() => Run(async f =>
    {
        Prepare(f, p => p with { MountCalibration = Calibration });
        var (s, _) = await Connect(f);
        s.StartScrewCalibration();
        await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Recentering);
        await s.ShutdownAsync();
    });

    /// <summary>The jog speed is kept in range and remembered.</summary>
    [Fact]
    public Task JogRateIsRemembered() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        s.SetJogRate(12);
        await WaitFor(() => s.Mount.JogRate == 9);
        await s.FlushAsync();
        s = await f.CreateAsync();
        await WaitFor(() => s.Mount.JogRate == 9);
    });

    /// <summary>Changing between the star and the camera lets the mount go, as its kind follows the star.</summary>
    [Fact]
    public Task SwitchingTheStarDisconnects() => Run(async f =>
    {
        var (s, mount) = await Connect(f);
        s.SetUsesSimulatedStar(true);
        await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Disconnected);
        Assert.Contains("stop all", mount.Calls);
    });

    #endregion

    #region Calibration per telescope

    /// <summary>
    /// Mount calls finish later than the session calls that made them. However they interleave, each telescope keeps
    /// its own mount calibration.
    /// </summary>
    [Fact]
    public Task SwitchingProfilesKeepsEachMountCalibration() => Run(async f =>
    {
        Prepare(f, p => p with { MountCalibration = Calibration });
        var (s, _) = await Connect(f);
        Guid first = s.ActiveProfileId;
        s.CreateProfile("C8");
        Guid second = s.ActiveProfileId;
        // Checked at every change, not only at the end: the app may be closed at any moment.
        var wrong = new List<string>();
        s.Coordinator.OnChange += () =>
        {
            if (s.ProfileMountCalibration != (s.ActiveProfileId == first ? Calibration : null)) wrong.Add($"{s.ProfileMountCalibration}");
        };
        for (int i = 0; i < 20; i++)
        {
            _ = s.Coordinator.SetJogRate(1 + i % 9); // raises a change just before the switch below reaches the coordinator
            if (i % 3 == 0) await Task.Yield();
            s.SelectProfile(i % 2 == 0 ? first : second);
        }
        await WaitFor(() => !s.Mount.IsCalibrated);
        Assert.Empty(wrong);
        await s.FlushAsync();
        ProfileStore saved = ProfileLoader.Load(f.Store).Profiles;
        Assert.Equal(Calibration, saved.Profiles.Single(p => p.Id == first).MountCalibration);
        Assert.Null(saved.Profiles.Single(p => p.Id == second).MountCalibration);
        s.SelectProfile(first);
        await WaitFor(() => s.Mount.IsCalibrated);
    });

    /// <summary>Turning the picture turns the mount calibration with it, even when the telescope changes right after.</summary>
    [Fact]
    public Task RotationReachesTheMountCalibration() => Run(async f =>
    {
        Prepare(f, p => p with { MountCalibration = Calibration });
        var (s, _) = await Connect(f);
        Guid first = s.ActiveProfileId;
        VectorTransform turn = ImageRotation.Clockwise90.Transform();
        s.RotateImage();
        s.CreateProfile("C8");
        await WaitFor(() => !s.Mount.IsCalibrated);
        s.SelectProfile(first);
        await WaitFor(() => s.Mount.IsCalibrated);
        Assert.Equal(Calibration.Transformed(turn), s.Coordinator.Calibration);
        await s.FlushAsync();
        Assert.Equal(Calibration.Transformed(turn), ProfileLoader.Load(f.Store).Profiles.Active.MountCalibration);
        s.ClearMountCalibration();
        await WaitFor(() => !s.Mount.IsCalibrated);
        await s.FlushAsync();
        Assert.Null(ProfileLoader.Load(f.Store).Profiles.Active.MountCalibration);
    });

    /// <summary>A calibration that finishes just as the picture is turned was measured in the old picture, so it turns too.</summary>
    [Fact]
    public Task RotationReachesACalibrationThatJustFinished() => Run(async f =>
    {
        var (s, _) = await Connect(f);
        Task finished = s.Coordinator.SetCalibration(Calibration); // on its way when the picture is turned
        s.RotateImage();
        await finished;
        MountCalibration turned = Calibration.Transformed(ImageRotation.Clockwise90.Transform());
        await WaitFor(() => s.Coordinator.Calibration == turned, "the turn");
        await WaitFor(() => s.ProfileMountCalibration == turned, "the profile");
    });

    /// <summary>A mount moving by the old directions is stopped when the picture is turned.</summary>
    [Fact]
    public Task RotationStopsTheMount() => Run(async f =>
    {
        f.MountClock = new SystemMountClock();
        var (s, mount) = await Connect(f);
        s.Jog(JogDirection.Left);
        await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Jogging);
        s.RotateImage();
        await WaitFor(() => mount.Calls.Contains("stop all"), "the stop"); // the dead-man timer sends a plain stop
        Assert.Equal(MountActivityKind.Idle, s.Mount.Activity.Kind);
    });

    #endregion

    #region Shutdown

    /// <summary>What the mount is doing when the app closes.</summary>
    public enum Doing
    {
        /// <summary>An arrow is held.</summary>
        Jogging,

        /// <summary>The mount calibration runs.</summary>
        Calibrating,

        /// <summary>A goto is on its way.</summary>
        Slewing,

        /// <summary>The connection dropped and is being made again.</summary>
        Reconnecting,

        /// <summary>The first connection is being made.</summary>
        Connecting,
    }

    /// <summary>Closing the app stops both motors before it lets the mount go, whatever is happening.</summary>
    /// <param name="doing">What is happening.</param>
    [Theory]
    [InlineData(Doing.Jogging)]
    [InlineData(Doing.Calibrating)]
    [InlineData(Doing.Slewing)]
    [InlineData(Doing.Reconnecting)]
    [InlineData(Doing.Connecting)]
    public Task ShutdownStopsTheMotors(Doing doing) => Run(async f =>
    {
        f.MountClock = new SystemMountClock();
        ScopeSession s;
        FakeMount mount;
        if (doing == Doing.Connecting)
        {
            mount = new FakeMount { ConnectGate = new TaskCompletionSource<string>() };
            f.Mount = () => mount;
            s = await f.StartAsync();
            s.ConnectMount();
            await WaitFor(() => mount.Calls.Contains("connect"));
        }
        else (s, mount) = await Connect(f);
        await s.SetRecordingAsync(true);
        await f.Feed(s, 1);
        switch (doing)
        {
            case Doing.Jogging:
                s.Jog(JogDirection.Left);
                await WaitFor(() => mount.Calls.Contains("move"));
                break;
            case Doing.Calibrating:
                s.CalibrateMount();
                await WaitFor(() => s.Mount.Activity.Kind == MountActivityKind.Calibrating);
                break;
            case Doing.Slewing:
                mount.Arrives = false;
                _ = s.Coordinator.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.5 }, "Vega");
                await WaitFor(() => mount.Calls.Contains("goto"));
                break;
            case Doing.Reconnecting:
                mount.Lost.Publish("The WiFi dropped.");
                await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Reconnecting);
                break;
        }
        s.SetSoundCues(false);

        Task<ShutdownProblems> closing = s.ShutdownAsync();
        Assert.Same(closing, s.ShutdownAsync());
        Assert.Equal(ShutdownProblems.None, await closing);
        List<string> calls = mount.Calls.ToList();
        // A cancelled goto may send one more stop after the disconnect; what matters is a stop between the last motion and it.
        int moved = Math.Max(calls.LastIndexOf("move"), calls.LastIndexOf("goto"));
        int left = calls.LastIndexOf("disconnect");
        Assert.True(left > moved && calls.Take(left).ToList().LastIndexOf("stop all") > moved, string.Join(", ", calls));
        Assert.False(f.Camera.IsRunning);
        Assert.Null(s.RecordedFrames);
        Assert.False(SessionPreferences.Load(f.Store).SoundCues);

        s.PropertyChanged += (_, e) => Assert.Fail($"{e.PropertyName} changed after shutdown");
        s.Start();
        s.ConnectMount();
        s.Jog(JogDirection.Left);
        await Task.Delay(50);
        Assert.DoesNotContain(mount.Calls.Skip(left), c => c is "move" or "goto" or "connect");
    });

    /// <summary>A mount that never answers cannot keep the app open, and the settings are saved all the same.</summary>
    [Fact]
    public Task ShutdownGivesUpOnASilentMount() => Run(async f =>
    {
        var (s, mount) = await Connect(f);
        mount.NeverAnswers = true;
        s.SetSoundCues(false);
        Task<ShutdownProblems> closing = s.ShutdownAsync();
        await WaitFor(() => mount.Calls.Contains("stop all"));
        await Task.Delay(20);
        Assert.Single(mount.Calls, "stop all"); // a second one would only hold up the queue of a slow link
        f.Time.Advance(TimeSpan.FromSeconds(4.9));
        await Task.Delay(50);
        Assert.False(closing.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.Equal(ShutdownProblems.Mount, await closing);
        Assert.False(SessionPreferences.Load(f.Store).SoundCues);
        Assert.False(f.Camera.IsRunning);
    });

    /// <summary>A disk that hangs cannot keep the app open either; the motors are stopped all the same.</summary>
    [Fact]
    public Task ShutdownGivesUpOnAStuckDisk() => Run(async f =>
    {
        var (s, mount) = await Connect(f);
        await s.FlushAsync();
        using var stuck = new ManualResetEventSlim();
        f.Store.BeforeSet = stuck.Wait;
        try
        {
            s.SetSoundCues(false);
            Task<ShutdownProblems> closing = s.ShutdownAsync();
            await WaitFor(() => mount.Calls.Contains("disconnect"));
            await Task.Delay(50);
            f.Time.Advance(TimeSpan.FromSeconds(5.1));
            Assert.Equal(ShutdownProblems.Saving, await closing.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { stuck.Set(); }
    });

    /// <summary>A screen that fails while the window closes keeps neither the motors nor the camera running.</summary>
    [Fact]
    public Task ShutdownSurvivesAFailingScreen() => Run(async f =>
    {
        f.MountClock = new SystemMountClock();
        var (s, mount) = await Connect(f);
        await s.SetRecordingAsync(true);
        await f.Feed(s, 1);
        s.Jog(JogDirection.Left);
        await WaitFor(() => mount.Calls.Contains("move"));
        s.PropertyChanged += (_, _) => throw new InvalidOperationException("The window is gone.");
        Assert.Equal(ShutdownProblems.None, await s.ShutdownAsync());
        Assert.Equal(new[] { "stop all", "disconnect" }, mount.Calls.TakeLast(2));
        Assert.False(f.Camera.IsRunning);
    });

    /// <summary>Whatever listens to the location request being cancelled cannot keep the motors running either.</summary>
    [Fact]
    public Task ShutdownSurvivesAFailingCancellation() => Run(async f =>
    {
        var (s, mount) = await Connect(f);
        f.OnLocate = token => token.Register(() => throw new InvalidOperationException("The sensor is gone."));
        await s.UpdateLocationAsync();
        Assert.Equal(ShutdownProblems.None, await s.ShutdownAsync());
        Assert.Equal(new[] { "stop all", "disconnect" }, mount.Calls.TakeLast(2));
        Assert.False(f.Camera.IsRunning);
    });

    /// <summary>When the link was lost while the mount moved, nobody can say that it stopped.</summary>
    /// <param name="moving">Whether an arrow was held.</param>
    /// <param name="expected">What is reported.</param>
    [Theory]
    [InlineData(true, ShutdownProblems.Mount)]
    [InlineData(false, ShutdownProblems.None)]
    public Task ShutdownReportsAMountItCannotReach(bool moving, ShutdownProblems expected) => Run(async f =>
    {
        f.MountClock = new SystemMountClock();
        var (s, mount) = await Connect(f);
        if (moving)
        {
            s.Jog(JogDirection.Left);
            await WaitFor(() => mount.Calls.Contains("move"));
        }
        mount.LinkDown = true;
        mount.Lost.Publish("The WiFi dropped.");
        await WaitFor(() => s.Mount.Connection.Kind == MountConnectionKind.Reconnecting);
        Assert.Equal(expected, await s.ShutdownAsync());
    });

    /// <summary>A camera that fails to stop is reported, and what stopping the mount changed is saved all the same.</summary>
    [Fact]
    public Task ShutdownSavesTheLastChangesAfterACameraFailure() => Run(async f =>
    {
        var (s, _) = await Connect(f);
        await s.FlushAsync();
        f.Camera.StopError = new IOException("unplugged");
        f.Store.BeforeSet = () => Thread.Sleep(100);
        s.Coordinator.OnChange += () =>
        {
            if (s.Coordinator.State.Connection.Kind == MountConnectionKind.Disconnected) s.SetSoundCues(false);
        };
        Assert.Equal(ShutdownProblems.Camera, await s.ShutdownAsync());
        Assert.False(SessionPreferences.Load(f.Store).SoundCues);
    });

    /// <summary>Changes that cannot be written are reported.</summary>
    [Fact]
    public Task ShutdownReportsUnsavedChanges() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Store.FailSet = _ => true;
        s.SetSoundCues(false);
        Assert.Equal(ShutdownProblems.Saving, await s.ShutdownAsync());
    });

    /// <summary>A recording turned off just before closing is written to the end.</summary>
    [Fact]
    public Task ShutdownWaitsForARecordingThatJustEnded() => Run(async f =>
    {
        AnalysisResult result = RingAnalyzer.Analyze(SessionFixture.Dark());
        f.Analyze = (image, _, _) => (image, result);
        ScopeSession s = await f.StartAsync();
        await s.SetRecordingAsync(true);
        var noise = new byte[2000 * 1500];
        new Random(1).NextBytes(noise);
        for (int i = 0; i < 10; i++)
        {
            f.Time.Advance(TimeSpan.FromSeconds(0.4));
            await f.FeedOne(s, new LumaImage(2000, 1500, noise));
        }
        Assert.Equal(10, s.RecordedFrames);
        _ = s.SetRecordingAsync(false);
        Assert.Equal(ShutdownProblems.None, await s.ShutdownAsync());
        Assert.Equal(10, FrameRecording.Load(Assert.Single(Directory.GetDirectories(f.RecordingsDirectory))).Frames.Count);
    });

    #endregion
}
