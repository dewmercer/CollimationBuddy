// windows/CollimationBuddy.ViewModels.Tests/SessionGuidanceTests.cs
// Purpose:
//   Tests of the session's guidance: the screw wizard, instructions, the collimated state, focus and seeing.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="ScopeSession"/>'s guidance half.</summary>
public class SessionGuidanceTests
{
    /// <summary>How far a full turn of each screw moves the shadow, pixels.</summary>
    internal static readonly Dictionary<ScrewID, Point2> Responses = new()
    {
        [ScrewID.A] = new Point2(40, 0), [ScrewID.B] = new Point2(-20, 35), [ScrewID.C] = new Point2(-20, -35),
    };

    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    private static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    /// <summary>Takes the wizard from start to finish, turning the screws it asks for.</summary>
    /// <param name="f">The fixture.</param>
    /// <param name="s">The session, running.</param>
    /// <param name="shadow">Where the shadow is at the start.</param>
    /// <returns>Where the shadow is at the end.</returns>
    internal static async Task<Point2> CalibrateScrews(SessionFixture f, ScopeSession s, Point2 shadow)
    {
        s.StartScrewCalibration();
        for (int i = 0; i < 20 && s.Guidance.CalibrationPhase is { } phase; i++)
        {
            Assert.NotEqual(CalibrationPhaseKind.Failed, phase.Kind);
            if (phase.Kind == CalibrationPhaseKind.AwaitingTurn)
            {
                shadow += Responses[phase.Screw!.Value] * s.Guidance.CalibrationStep;
                s.ConfirmScrewTurned();
            }
            else await f.Feed(s, 10, shadow);
        }
        Assert.Null(s.Guidance.CalibrationPhase);
        return shadow;
    }

    /// <summary>The wizard asks for A, B and C in turn, measures ten samples each time, and saves the result.</summary>
    [Fact]
    public Task WizardCalibratesTheScrews() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.StartScrewCalibration();
        await f.Feed(s, 9, new Point2(3, -2));
        Assert.Equal(CalibrationPhase.MeasuringBaseline(ScrewID.A), s.Guidance.CalibrationPhase);
        Assert.Equal(0.9, s.Guidance.MeasurementProgress, 6);
        await f.Feed(s, 1, new Point2(3, -2));
        Assert.Equal(CalibrationPhase.AwaitingTurn(ScrewID.A), s.Guidance.CalibrationPhase);
        s.CancelScrewCalibration();
        Assert.Null(s.Guidance.CalibrationPhase);
        f.Feedback.Clear();

        await CalibrateScrews(f, s, new Point2(3, -2));
        Assert.Equal(new[] { "step", "step", "step", "calibrated" }, f.Feedback);
        Assert.True(s.Guidance.IsCalibrated);
        await s.FlushAsync();
        ScrewCalibration saved = Assert.Single(ProfileLoader.Load(f.Store).Profiles.Active.Calibrations);
        Assert.Equal(40 / 60.0, saved.Responses[ScrewID.A].X, 1);
        Assert.Equal(35 / 60.0, saved.Responses[ScrewID.B].Y, 1);
    });

    /// <summary>A turn that changed nothing fails the wizard with an explanation.</summary>
    [Fact]
    public Task WizardNoticesAnUnturnedScrew() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.StartScrewCalibration();
        await f.Feed(s, 10);
        s.ConfirmScrewTurned();
        await f.Feed(s, 10);
        Assert.Equal(CalibrationPhaseKind.Failed, s.Guidance.CalibrationPhase!.Kind);
        s.ConfirmScrewTurned(); // nothing to confirm
        Assert.Equal(CalibrationPhaseKind.Failed, s.Guidance.CalibrationPhase!.Kind);
    });

    /// <summary>Instructions appear after five samples and lead back to an even ring.</summary>
    [Fact]
    public Task InstructionsNeedFiveSamples() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        await CalibrateScrews(f, s, default);
        var shadow = new Point2(10, 0);
        s.SetTolerance(CollimationTolerance.Strict);
        s.Stop();
        s.Start();
        await WaitFor(() => f.Camera.Starts == 2 && f.Camera.IsRunning); // not the run being stopped
        await f.Feed(s, 4, shadow);
        Assert.Empty(s.Guidance.Instructions);
        await f.Feed(s, 1, shadow);
        Assert.NotEmpty(s.Guidance.Instructions);
        foreach (ScrewInstruction i in s.Guidance.Instructions) shadow += Responses[i.Screw] * i.Turns;
        Assert.True(shadow.Length < 1.5, $"left with {shadow}");
    });

    /// <summary>A star that is lost before the three seconds are over does not count as collimated.</summary>
    [Fact]
    public Task ALostStarIsNotCollimated() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        await f.Feed(s, 25);
        for (int i = 0; i < 40; i++)
        {
            f.Time.Advance(TimeSpan.FromSeconds(0.1));
            await f.FeedOne(s, SessionFixture.Dark());
            Assert.False(s.Guidance.IsCollimated);
        }
        Assert.Empty(f.Feedback);
        Assert.Null(s.Estimate);
    });

    /// <summary>Collimated is announced once, after three steady seconds, and judged again when the tolerance changes.</summary>
    /// <param name="sound">Whether sounds are wanted.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CollimatedIsAnnouncedOnce(bool sound) => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetSoundCues(sound);
        await f.Feed(s, 30);
        Assert.False(s.Guidance.IsCollimated);
        await f.Feed(s, 10);
        Assert.True(s.Guidance.IsCollimated);
        await f.Feed(s, 40);
        Assert.Equal(new[] { sound ? "collimated with sound" : "collimated" }, f.Feedback);
        s.SetTolerance(CollimationTolerance.Relaxed);
        Assert.False(s.Guidance.IsCollimated);
        Assert.Equal(CollimationTolerance.Relaxed, s.Tolerance);
        await f.Feed(s, 40);
        Assert.Equal(2, f.Feedback.Count);
    });

    /// <summary>Changing the mode starts every measurement over.</summary>
    [Fact]
    public Task ModeChangeStartsOver() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAnalysisMode(AnalysisMode.Fine);
        await f.Feed(s, 20, fine: true);
        Assert.NotNull(s.Focus);
        Assert.NotNull(s.Seeing);
        Assert.NotNull(s.Estimate);
        s.StartScrewCalibration();
        s.SetAnalysisMode(AnalysisMode.Coarse);
        Assert.Null(s.Estimate);
        Assert.Null(s.Focus);
        Assert.Null(s.Seeing);
        Assert.Equal(new GuidanceState { Mode = AnalysisMode.Coarse, CalibrationStep = 1.0 / 8 }, s.Guidance);
        await f.Feed(s, 20);
        Assert.Null(s.Focus); // Coarse has no focus meter
        Assert.Equal(AnalysisMode.Coarse, s.Seeing!.Mode);
    });

    /// <summary>A frame analysed for the mode just left is dropped.</summary>
    [Fact]
    public Task FrameForTheOldModeIsDropped() => Run(async f =>
    {
        using var gate = new SemaphoreSlim(0);
        f.Analyze = (image, _, mode) => { gate.Wait(); return (image, RingAnalyzer.Analyze(image, mode)); };
        ScopeSession s = await f.StartAsync();
        f.Camera.Push(SessionFixture.Coarse());
        await Task.Delay(20);
        s.SetAnalysisMode(AnalysisMode.Fine);
        f.Camera.Push(SessionFixture.Fine());
        gate.Release(2);
        await WaitFor(() => s.LatestResult is not null);
        Assert.Equal(AnalysisMode.Fine, s.LatestResult!.Mode);
    });

    /// <summary>The best focus can be forgotten.</summary>
    [Fact]
    public Task FocusCanBeReset() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        s.SetAnalysisMode(AnalysisMode.Fine);
        await f.Feed(s, 5, fine: true);
        s.ResetFocus();
        Assert.Null(s.Focus);
    });

    /// <summary>Clearing forgets the calibration of the current mode only.</summary>
    [Fact]
    public Task ClearingKeepsTheOtherMode() => Run(async f =>
    {
        ProfileStore profiles = ProfileLoader.Load(f.Store).Profiles;
        profiles.Active = profiles.Active with
        {
            Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, Responses), new ScrewCalibration(AnalysisMode.Fine, Responses) },
        };
        ProfilePersistence.Save(profiles, f.Store);
        ScopeSession s = await f.CreateAsync();
        Assert.True(s.Guidance.IsCalibrated);
        s.ClearScrewCalibration();
        Assert.False(s.Guidance.IsCalibrated);
        s.SetAnalysisMode(AnalysisMode.Fine);
        Assert.True(s.Guidance.IsCalibrated);
        await s.FlushAsync();
        Assert.Equal(AnalysisMode.Fine, Assert.Single(ProfileLoader.Load(f.Store).Profiles.Active.Calibrations).Mode);
    });

    /// <summary>With the simulated star the wizard and Apply turn the simulated screws.</summary>
    [Fact]
    public Task SimulatedScrewsTurn() => Run(async f =>
    {
        var star = new SyntheticFrameSource(new SyntheticFrameSource.SceneSettings { FramesPerSecond = 100, SeeingJitter = 0.1 });
        f.Star = star;
        ScopeSession s = await f.CreateAsync(simulated: true);
        s.Activate();
        s.StartScrewCalibration();
        await WaitFor(() => s.Guidance.CalibrationPhase?.Kind == CalibrationPhaseKind.AwaitingTurn, "the baseline");
        Point2 before = star.Scene.ShadowOffset;
        s.ConfirmScrewTurned();
        await WaitFor(() => star.Scene.ShadowOffset != before, "the simulated screw");
        before = star.Scene.ShadowOffset;
        s.SimulateScrewTurn(new ScrewInstruction(ScrewID.B, 0.25));
        await WaitFor(() => star.Scene.ShadowOffset != before, "the applied turn");
        s.Stop();
    });

    /// <summary>The guidance preferences are kept for the next start.</summary>
    [Fact]
    public Task PreferencesAreKept() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        Assert.Equal((true, true, CollimationTolerance.Standard), (s.SoundCues, s.AutoRecenter, s.Tolerance));
        s.SetSoundCues(false);
        s.SetAutoRecenter(false);
        s.SetTolerance(CollimationTolerance.Strict);
        await s.FlushAsync();
        s = await f.CreateAsync();
        Assert.Equal((false, false, CollimationTolerance.Strict), (s.SoundCues, s.AutoRecenter, s.Tolerance));
    });

    /// <summary>What the screws do, as a saved calibration has it: star radii per turn.</summary>
    /// <param name="factor">1 for the truth, -1 for a camera turned half around.</param>
    /// <returns>The responses.</returns>
    private static Dictionary<ScrewID, Point2> Saved(double factor = 1) => Responses.ToDictionary(r => r.Key, r => r.Value * (factor / 60));

    /// <summary>A saved calibration gives instructions only after the user says that the camera hasn't moved.</summary>
    [Fact]
    public Task ASavedCalibrationIsAskedAbout() => Run(async f =>
    {
        SessionMountTests.Prepare(f, p => p with { Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, Saved()) } });
        ScopeSession s = await f.StartAsync();
        Assert.Equal(CalibrationDoubt.MayHaveMoved, s.Guidance.CalibrationDoubt);
        await f.Feed(s, 6, new Point2(8, 0));
        Assert.Empty(s.Guidance.Instructions);

        s.StartScrewCalibration();
        Assert.Null(s.Guidance.CalibrationDoubt); // the wizard comes first
        s.CancelScrewCalibration();
        Assert.Equal(CalibrationDoubt.MayHaveMoved, s.Guidance.CalibrationDoubt);

        s.KeepScrewCalibration();
        Assert.Null(s.Guidance.CalibrationDoubt);
        await f.Feed(s, 6, new Point2(8, 0)); // the wizard started the measurement over
        Assert.NotEmpty(s.Guidance.Instructions);
        s.CreateProfile("Other");
        Assert.Null(s.Guidance.CalibrationDoubt); // nothing to doubt
        s.SelectProfile(s.Profiles[0].Id);
        Assert.Equal(CalibrationDoubt.MayHaveMoved, s.Guidance.CalibrationDoubt);
    });

    /// <summary>A calibration just made is used at once, also after a short stop, but not for another camera.</summary>
    [Fact]
    public Task AFreshCalibrationIsNotAskedAbout() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        Point2 shadow = await CalibrateScrews(f, s, new Point2(5, 0));
        Assert.Null(s.Guidance.CalibrationDoubt);
        s.RotateImage(); // the calibration turns with the picture
        Assert.Null(s.Guidance.CalibrationDoubt);
        s.SetUsesSimulatedStar(true);
        Assert.Equal(CalibrationDoubt.MayHaveMoved, s.Guidance.CalibrationDoubt);
    });

    /// <summary>Following a calibration that no longer fits makes the reading worse, and the app says so.</summary>
    [Fact]
    public Task AWorseReadingSuggestsRecalibrating() => Run(async f =>
    {
        SessionMountTests.Prepare(f, p => p with { Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, Saved(-1)) } });
        ScopeSession s = await f.StartAsync();
        s.KeepScrewCalibration();
        var shadow = new Point2(8, 0);
        await f.Feed(s, 45, shadow);
        ScrewInstruction first = s.Guidance.Instructions[0];
        shadow += Responses[first.Screw] * first.Turns;
        await f.Feed(s, 60, shadow);
        Assert.Equal(CalibrationDoubt.GotWorse, s.Guidance.CalibrationDoubt);
        Assert.Empty(s.Guidance.Instructions);
        s.KeepScrewCalibration();
        Assert.Null(s.Guidance.CalibrationDoubt);
        Assert.NotEmpty(s.Guidance.Instructions);
    });
}
