// windows/CollimationBuddy.ViewModels.Tests/SessionCameraTests.cs
// Purpose:
//   Tests of the session's camera pipeline: starting, stopping, failures, settings and auto exposure.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="ScopeSession"/>'s camera half.</summary>
public class SessionCameraTests
{
    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    private static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    /// <summary>Frames are analysed and shown, and every change is announced on the UI thread.</summary>
    [Fact]
    public Task FramesReachTheScreen() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        var changed = new HashSet<string>();
        s.PropertyChanged += (_, e) => { f.Ui.VerifyAccess(); changed.Add(e.PropertyName!); };
        s.Activate();
        await WaitFor(() => s.CameraCapabilities is not null);
        await f.Feed(s, 5, shadow: new Point2(6, 0));
        Assert.Equal(6, s.LatestResult!.Coarse!.Offset.X, 0);
        Assert.Equal(5, s.Estimate!.SampleCount);
        Assert.Equal(10, s.FramesPerSecond, 1);
        Assert.Null(s.StatusMessage);
        Assert.Superset(new HashSet<string> { "LatestImage", "LatestResult", "Estimate", "FramesPerSecond", "CameraCapabilities" }, changed);
    });

    /// <summary>Stopping clears the screen; starting again reaches the camera after the stop.</summary>
    [Fact]
    public Task StopClearsAndRestartIsInOrder() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        await f.Feed(s, 3);
        s.Stop();
        Assert.Null(s.LatestImage);
        Assert.Null(s.LatestResult);
        Assert.Null(s.Estimate);
        Assert.Equal(0, s.FramesPerSecond);
        s.Start();
        await WaitFor(() => f.Camera.Starts == 2);
        Assert.Equal(new[] { "start", "stop", "start" }, f.Camera.Calls.Where(c => !c.StartsWith("apply")));
        await f.Feed(s, 1);
        Assert.NotNull(s.LatestImage);
    });

    /// <summary>Stopping before the start got through still leaves the camera stopped.</summary>
    [Fact]
    public Task StopRightAfterStartLeavesTheCameraStopped() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        s.Start();
        s.Stop();
        await WaitFor(() => f.Camera.Calls.Contains("stop"));
        Assert.False(f.Camera.IsRunning);
    });

    /// <summary>A frame still being analysed when the camera stops never reaches the screen.</summary>
    [Fact]
    public Task FrameInAnalysisAtStopIsDropped() => Run(async f =>
    {
        using var entered = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        int finished = 0;
        f.Analyze = (image, _, mode) =>
        {
            entered.Set();
            gate.Wait();
            var r = RingAnalyzer.Analyze(image, mode);
            Interlocked.Increment(ref finished);
            return (image, r);
        };
        ScopeSession s = await f.StartAsync();
        f.Camera.Push(SessionFixture.Coarse());
        await WaitFor(() => entered.IsSet);
        s.Stop();
        gate.Set();
        await WaitFor(() => Volatile.Read(ref finished) == 1);
        for (int i = 0; i < 20; i++) await Task.Delay(1);
        Assert.Null(s.LatestImage);
        Assert.Null(s.Estimate);
    });

    /// <summary>Settings accepted by a camera that has since been switched away do not reach the new one.</summary>
    [Fact]
    public Task OldSourceSettingsDoNotReachTheNewSource() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAutoExposure(false);
        f.Camera.ApplyGate = new TaskCompletionSource();
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => f.Camera.Calls.Contains("apply 100"));
        s.SetCameraSettings(s.CameraSettings with { Iso = 200 });
        s.SetUsesSimulatedStar(true);
        CameraSettings simulated = s.CameraSettings;
        Assert.Equal(400, simulated.Iso);
        f.Camera.ApplyGate.SetResult();
        await WaitFor(() => f.ScriptedStar.IsRunning && s.CameraCapabilities is not null);
        Assert.Equal(simulated, s.CameraSettings);
        Assert.DoesNotContain("apply 200", f.Camera.Calls);
        // The new source takes settings as usual.
        s.SetCameraSettings(s.CameraSettings with { Iso = 300 });
        await WaitFor(() => f.ScriptedStar.Applied?.Iso == 300);
    });

    /// <summary>While one change is being applied, only the newest of the later ones is sent.</summary>
    [Fact]
    public Task OnlyTheNewestPendingSettingsAreApplied() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Camera.ApplyGate = new TaskCompletionSource();
        foreach (double iso in new[] { 100.0, 200, 300, 500 }) s.SetCameraSettings(s.CameraSettings with { Iso = iso });
        await WaitFor(() => f.Camera.Calls.Contains("apply 100"));
        f.Camera.ApplyGate.SetResult();
        await WaitFor(() => f.Camera.Applied!.Iso == 500);
        Assert.Equal(new[] { "start", "apply 100", "apply 500" }, f.Camera.Calls);
        Assert.Equal(500, s.CameraSettings.Iso);
    });

    /// <summary>A refused setting is reported and does not block later ones.</summary>
    [Fact]
    public Task RefusedSettingsAreReported() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Camera.ApplyError = new IOException("The camera refused the gain.");
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => s.StatusMessage == "The camera refused the gain.");
        f.Camera.ApplyError = null;
        s.SetCameraSettings(s.CameraSettings with { Iso = 150 });
        await WaitFor(() => f.Camera.Applied!.Iso == 150);
        await WaitFor(() => s.StatusMessage is null, "the message to go");
    });

    /// <summary>A setting that works leaves other messages alone.</summary>
    [Fact]
    public Task AnAcceptedSettingKeepsOtherMessages() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Store.FailSet = _ => true;
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => s.StatusMessage is not null);
        string? unsaved = s.StatusMessage;
        s.SetCameraSettings(s.CameraSettings with { Iso = 150 });
        await WaitFor(() => f.Camera.Applied!.Iso == 150);
        await s.FlushAsync();
        Assert.Equal(unsaved, s.StatusMessage);
    });

    /// <summary>A missing camera is tried again every 3 seconds, and the message stays until frames arrive.</summary>
    [Fact]
    public Task MissingCameraIsRetried() => Run(async f =>
    {
        f.Camera.StartError = new CameraMissingException("No camera found.");
        ScopeSession s = await f.CreateAsync();
        s.Activate();
        await WaitFor(() => s.StatusMessage == "No camera found.");
        f.Time.Advance(TimeSpan.FromSeconds(2.9));
        await Task.Delay(20);
        Assert.Equal(1, f.Camera.Starts);
        f.Time.Advance(TimeSpan.FromSeconds(0.2));
        await WaitFor(() => f.Camera.Starts == 2);
        f.Camera.StartError = null;
        await Task.Delay(20);
        f.Time.Advance(TimeSpan.FromSeconds(3.1));
        await WaitFor(() => f.Camera.IsRunning && s.CameraCapabilities is not null);
        Assert.Equal("No camera found.", s.StatusMessage);
        await f.Feed(s, 1);
        Assert.Null(s.StatusMessage);
    });

    /// <summary>Stopping ends the retries.</summary>
    [Fact]
    public Task StopEndsTheRetries() => Run(async f =>
    {
        f.Camera.StartError = new CameraMissingException("No camera found.");
        ScopeSession s = await f.CreateAsync();
        s.Activate();
        await WaitFor(() => s.StatusMessage is not null);
        s.Stop();
        f.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(20);
        Assert.Equal(1, f.Camera.Starts);
    });

    /// <summary>Unplugging the camera clears the frozen picture and starts the retries.</summary>
    [Fact]
    public Task UnpluggedCameraIsRetried() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        await f.Feed(s, 2);
        f.Camera.End(new CameraMissingException("The camera was unplugged."));
        await WaitFor(() => s.StatusMessage == "The camera was unplugged.");
        Assert.Null(s.LatestImage);
        Assert.Equal(0, s.FramesPerSecond);
        await Task.Delay(20);
        f.Time.Advance(TimeSpan.FromSeconds(3.1));
        await WaitFor(() => f.Camera.Starts == 2);
    });

    /// <summary>Any other failure waits for the user.</summary>
    /// <param name="reported">Whether the camera says why it stopped.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OtherFailuresAreNotRetried(bool reported) => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Camera.End(reported ? new IOException("The driver failed.") : null);
        string why = reported ? "The driver failed." : "The camera stopped sending frames.";
        await WaitFor(() => s.StatusMessage == why + " To try again, turn Simulated Star on and off in Settings.");
        f.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(20);
        Assert.Equal(1, f.Camera.Starts);
        s.SetUsesSimulatedStar(true);
        s.SetUsesSimulatedStar(false);
        await WaitFor(() => f.Camera.Starts == 2);
        Assert.Null(s.StatusMessage);
    });

    /// <summary>A failing analysis is shown instead of ending silently.</summary>
    [Fact]
    public Task AnalysisFailureIsShown() => Run(async f =>
    {
        f.Analyze = (_, _, _) => throw new InvalidOperationException("Bad frame.");
        ScopeSession s = await f.StartAsync();
        f.Camera.Push(SessionFixture.Coarse());
        await WaitFor(() => s.StatusMessage?.StartsWith("Bad frame.") == true);
    });

    /// <summary>Auto exposure brightens an empty view, no more often than every 0.7 seconds.</summary>
    [Fact]
    public Task AutoExposureIsPaced() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        double start = s.CameraSettings.ExposureDuration;
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.FeedOne(s, SessionFixture.Dark());
        await WaitFor(() => f.Camera.Applied!.ExposureDuration > start);
        double first = s.CameraSettings.ExposureDuration;
        f.Time.Advance(TimeSpan.FromSeconds(0.5));
        await f.FeedOne(s, SessionFixture.Dark());
        Assert.Equal(first, s.CameraSettings.ExposureDuration);
        f.Time.Advance(TimeSpan.FromSeconds(0.3));
        await f.FeedOne(s, SessionFixture.Dark());
        Assert.True(s.CameraSettings.ExposureDuration > first);
    });

    /// <summary>Auto exposure keeps out of the way when off, and while a change is being applied.</summary>
    /// <param name="enabled">Whether it is on (then a change is still being applied).</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AutoExposureHoldsBack(bool enabled) => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAutoExposure(enabled);
        if (enabled)
        {
            f.Camera.ApplyGate = new TaskCompletionSource();
            s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        }
        CameraSettings before = s.CameraSettings;
        f.Time.Advance(TimeSpan.FromSeconds(1));
        await f.FeedOne(s, SessionFixture.Dark());
        Assert.Equal(before, s.CameraSettings);
        f.Camera.ApplyGate?.SetResult();
    });

    /// <summary>The simulated star and the real camera keep their own settings, also after a restart.</summary>
    [Fact]
    public Task SimulatedSettingsStayOutOfTheProfile() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAutoExposure(false);
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => f.Camera.Applied!.Iso == 100);
        s.SetUsesSimulatedStar(true);
        Assert.Equal(400, s.CameraSettings.Iso);
        s.SetCameraSettings(s.CameraSettings with { Iso = 800 });
        s.SetUsesSimulatedStar(false);
        Assert.Equal(100, s.CameraSettings.Iso);
        await s.FlushAsync();
        Assert.Equal(100, ProfileLoader.Load(f.Store).Profiles.Active.CameraSettings.Iso);
        SessionPreferences saved = SessionPreferences.Load(f.Store);
        Assert.Equal((800.0, false, (bool?)false), (saved.SimulatedCamera.Iso, saved.AutoExposure, saved.UsesSimulatedStar));
        s.Stop();
        Assert.Equal(100, (await f.CreateAsync(simulated: true)).CameraSettings.Iso); // the saved choice beats the default
    });

    /// <summary>The first start follows the app's choice of star.</summary>
    /// <param name="simulated">The app's choice.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FirstStartFollowsTheApp(bool simulated) => Run(async f =>
        Assert.Equal(simulated, (await f.CreateAsync(simulated)).UsesSimulatedStar));

    /// <summary>Files that could not be read are never overwritten, and the user is told for as long as it is so.</summary>
    /// <param name="locked">The key that cannot be read; null for all.</param>
    /// <param name="what">What the notice names.</param>
    [Theory]
    [InlineData("setupProfiles", "telescope profiles")]
    [InlineData(SessionPreferences.Key, "settings")]
    [InlineData(null, "telescope profiles and settings")]
    public Task UnreadableFilesAreLeftAlone(string? locked, string what) => Run(async f =>
    {
        ProfileLoader.Load(f.Store);
        new SessionPreferences { JogRate = 7 }.Save(f.Store);
        var real = new Dictionary<string, byte[]>(f.Store.Values);
        f.Store.LockedKey = locked;
        f.Store.Locked = locked is null;
        ScopeSession s = await f.StartAsync();
        f.Store.LockedKey = null;
        f.Store.Locked = false;
        string notice = $"Your {what} could not be read, so changes will not be saved. Close other copies of the app and start it again.";
        Assert.Equal(notice, s.StatusMessage);
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        s.SetSoundCues(false);
        await f.Feed(s, 1);
        Assert.True(await s.FlushAsync());
        foreach (string key in locked is null ? real.Keys.ToArray() : new[] { locked }) Assert.Same(real[key], f.Store.Values[key]);
        Assert.Equal(notice, s.StatusMessage);
    });

    /// <summary>A change that cannot be written is reported and written later.</summary>
    [Fact]
    public Task AFailedSaveIsShownAndRepeated() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        await s.FlushAsync();
        f.Store.FailSet = key => key == SessionPreferences.Key;
        s.SetSoundCues(false);
        await WaitFor(() => s.StatusMessage == "Your last changes could not be saved. The app will try again.", "the message");
        f.Store.FailSet = null;
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 }); // saves the profile, and the settings with it
        await WaitFor(() => !SessionPreferences.Load(f.Store).SoundCues, "the settings");
        Assert.True(await s.FlushAsync());
    });

    /// <summary>A camera whose driver hangs does not keep the simulated star from starting.</summary>
    [Fact]
    public Task AHungCameraCanBeLeft() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Camera.IgnoresCancellation = true;
        f.Camera.ApplyGate = new TaskCompletionSource();
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => f.Camera.Calls.Contains("apply 100"));
        s.SetUsesSimulatedStar(true);
        f.Time.Advance(TimeSpan.FromSeconds(4.9));
        await Task.Delay(20);
        Assert.False(f.ScriptedStar.IsRunning); // it gets a fair chance to finish
        f.Time.Advance(TimeSpan.FromSeconds(0.2));
        await WaitFor(() => f.ScriptedStar.IsRunning, "the star");
        await f.Feed(s, 1);
    });

    /// <summary>Leaving a camera cancels settings it is still busy with.</summary>
    [Fact]
    public Task LeavingACameraCancelsItsSettings() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        f.Camera.ApplyGate = new TaskCompletionSource(); // never set
        s.SetCameraSettings(s.CameraSettings with { Iso = 100 });
        await WaitFor(() => f.Camera.Calls.Contains("apply 100"));
        s.SetUsesSimulatedStar(true);
        await WaitFor(() => f.ScriptedStar.IsRunning, "the star");
        Assert.Null(s.StatusMessage);
    });

    /// <summary>The real simulated star runs through the whole pipeline.</summary>
    [Fact]
    public Task SimulatedStarRunsEndToEnd() => Run(async f =>
    {
        f.Star = new SyntheticFrameSource(new SyntheticFrameSource.SceneSettings { FramesPerSecond = 50 });
        ScopeSession s = await f.CreateAsync(simulated: true);
        s.Activate();
        await WaitFor(() => s.Estimate?.SampleCount >= 5, "five measurements");
        Assert.InRange(s.Estimate!.Error, 0.05, 0.15);
        s.Stop();
    });
}
