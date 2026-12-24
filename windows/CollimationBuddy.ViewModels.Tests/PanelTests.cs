// windows/CollimationBuddy.ViewModels.Tests/PanelTests.cs
// Purpose:
//   Tests of the texts, enabled states and commands of the status, guidance and camera panels.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Panels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of the panels beside the picture.</summary>
public class PanelTests
{
    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    internal static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    #region Display

    /// <summary>Numbers read as in the Apple apps, and a value that is not a number is a dash.</summary>
    [Fact]
    public void NumbersAreReadable()
    {
        Assert.Equal("3.4%", Display.Percent(0.0341));
        Assert.Equal("1/30 s", Display.Exposure(1 / 30.0));
        Assert.Equal("0.5 s", Display.Exposure(0.5));
        Assert.Equal("0.3 s", Display.Exposure(0.3));
        Assert.Equal("1 min", Display.Minutes(5));
        Assert.Equal("12 min", Display.Minutes(12.4 * 60));
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Equal("–", Display.Percent(bad));
            Assert.Equal("–", Display.Exposure(bad));
            Assert.Equal("–", Display.Minutes(bad));
            Assert.Equal("–", Display.Reading(AnalysisMode.Coarse, bad));
            Assert.Equal("–", Display.Reading(AnalysisMode.Fine, bad));
        }
        Assert.Equal("–", Display.Exposure(0));
        Assert.Equal("–", Display.Exposure(-1));
        Assert.Equal("–", Display.Exposure(double.Epsilon));
        Assert.Equal("0.034", Display.Reading(AnalysisMode.Fine, 0.0341));
    }

    /// <summary>A log line shows the local time, the direction and the text.</summary>
    /// <param name="kind">The kind of line.</param>
    /// <param name="mark">Its mark.</param>
    [Theory]
    [InlineData(MountLogEntry.LineKind.Sent, "→")]
    [InlineData(MountLogEntry.LineKind.Received, "←")]
    [InlineData(MountLogEntry.LineKind.Echo, "↺")]
    [InlineData(MountLogEntry.LineKind.Info, "•")]
    [InlineData(MountLogEntry.LineKind.Error, "!")]
    public void LogLinesAreMarked(MountLogEntry.LineKind kind, string mark)
    {
        var local = new DateTime(2026, 12, 21, 21, 5, 9, DateTimeKind.Local);
        Assert.Equal($"21:05:09 {mark} hello", Display.LogLine(new MountLogEntry(1, new DateTimeOffset(local), kind, "hello")));
    }

    #endregion

    #region Status

    /// <summary>From waiting to a reading to collimated.</summary>
    [Fact]
    public Task StatusFollowsTheReading() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new StatusViewModel(s);
        Assert.False(vm.HasReading);
        Assert.Equal("Waiting for frames…", vm.WaitingText);
        await f.FeedOne(s, SessionFixture.Dark());
        Assert.Equal("Looking for a star…", vm.WaitingText);
        Assert.Equal(new[] { "No star found. Center a bright star and defocus it." }, vm.Warnings);

        int raised = 0;
        vm.PropertyChanged += (_, _) => raised++;
        await f.Feed(s, 6, new Point2(8, 0));
        Assert.True(raised > 0);
        Assert.True(vm.HasReading);
        Assert.Equal("Shadow offset", vm.ReadingTitle);
        Assert.Equal(Display.Percent(s.Estimate!.Error), vm.Reading);
        Assert.False(vm.IsWithinTolerance);
        Assert.Null(vm.ReadingState);
        Assert.InRange(vm.Steadiness, 0, 1);
        Assert.Empty(vm.Warnings);

        await f.Feed(s, 16);
        Assert.True(vm.IsWithinTolerance);
        Assert.Equal("Almost there…", vm.ReadingState);
        await f.Feed(s, 40);
        Assert.Equal("Collimated", vm.ReadingState);
        Assert.Matches("^[0-9]+ fps$", vm.FramesPerSecond);

        Assert.Null(vm.Recording);
        await s.SetRecordingAsync(true);
        await f.Feed(s, 1);
        Assert.Equal("REC 1", vm.Recording);
    });

    /// <summary>Without a message, the panel says what the mount is doing, or that the star is simulated.</summary>
    [Fact]
    public Task StatusSaysWhatIsGoingOn() => Run(async f =>
    {
        Assert.Equal("Calibrating mount…", StatusViewModel.NoteFor(MountActivity.Calibrating("up"), true));
        Assert.Equal("Recentering…", StatusViewModel.NoteFor(MountActivity.Recentering(2), true));
        Assert.Equal("Searching for the star…", StatusViewModel.NoteFor(MountActivity.Searching(1, 8), false));
        Assert.Equal("Going to Vega…", StatusViewModel.NoteFor(MountActivity.Slewing("Vega"), false));
        Assert.Equal("Simulated star", StatusViewModel.NoteFor(MountActivity.Jogging, true));
        Assert.Null(StatusViewModel.NoteFor(MountActivity.Idle, false));

        ScopeSession s = await f.StartAsync(simulated: true);
        using var vm = new StatusViewModel(s);
        Assert.Equal("Simulated star", vm.Note);
        int raised = 0;
        vm.PropertyChanged += (_, _) => raised++;
        s.SetUsesSimulatedStar(false);
        Assert.Null(vm.Note);
        Assert.True(raised > 0);
    });

    /// <summary>Every problem in the picture has its warning, in the Apple apps' order.</summary>
    [Fact]
    public Task EveryQualityProblemIsExplained() => Run(async f =>
    {
        AnalysisQuality all = AnalysisQuality.NoStar | AnalysisQuality.Saturated | AnalysisQuality.NearEdge
            | AnalysisQuality.NoShadow | AnalysisQuality.RatioImplausible | AnalysisQuality.PoorFit;
        f.Analyze = (image, _, mode) => (image, new AnalysisResult(mode, all, image.Width, image.Height, 0, 0, null, null, 0, null, null, null));
        ScopeSession s = await f.StartAsync();
        using var vm = new StatusViewModel(s);
        await f.Feed(s, 1);
        Assert.Equal(new[]
        {
            "No star found. Center a bright star and defocus it.",
            "Overexposed. Lower the exposure or ISO.",
            "Star is near the edge. Recenter it.",
            "No central shadow. Defocus further, or use Fine mode near focus.",
            "This doesn't look like a defocused SCT star.",
            "Unsteady image (seeing or clouds).",
        }, vm.Warnings);
        IReadOnlyList<string> before = vm.Warnings;
        await f.Feed(s, 1);
        Assert.Same(before, vm.Warnings); // an unchanged list keeps its object, so the screen does not rebuild it
    });

    /// <summary>The seeing is shown only for the mode on screen.</summary>
    [Fact]
    public void SeeingBelongsToItsMode()
    {
        var poor = new SeeingReading(AnalysisMode.Coarse, SeeingRating.Poor, 0.1, 2);
        Assert.Same(poor, StatusViewModel.SeeingFor(AnalysisMode.Coarse, poor));
        Assert.Null(StatusViewModel.SeeingFor(AnalysisMode.Fine, poor));
        Assert.Null(StatusViewModel.SeeingFor(AnalysisMode.Fine, null));
    }

    /// <summary>In Fine mode the focus meter shows the star's size.</summary>
    [Fact]
    public Task FocusIsShownInFineMode() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new StatusViewModel(s);
        Assert.False(vm.HasFocus);
        Assert.Equal("–", vm.FocusSize);
        s.SetAnalysisMode(AnalysisMode.Fine);
        await f.Feed(s, 6, fine: true);
        Assert.True(vm.HasFocus);
        Assert.Matches(@"^[0-9]+\.[0-9] px$", vm.FocusSize);
        Assert.Matches(@"^best [0-9]+\.[0-9]$", vm.FocusBest);
        Assert.True(vm.IsAtBestFocus);
        Assert.NotEmpty(vm.FocusHistory);
        vm.ResetFocusCommand.Execute(null);
        Assert.False(vm.HasFocus);
    });

    /// <summary>A disposed panel stops listening.</summary>
    [Fact]
    public Task DisposedPanelsAreQuiet() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        var vm = new StatusViewModel(s);
        vm.PropertyChanged += (_, _) => Assert.Fail("disposed");
        vm.Dispose();
        vm.Dispose();
        await f.Feed(s, 1);
    });

    #endregion

    #region Guidance

    /// <summary>The wizard's texts and buttons, step by step.</summary>
    [Fact]
    public Task WizardTexts() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        using var vm = new GuidanceViewModel(s);
        Assert.Equal(GuidancePanel.Uncalibrated, vm.Panel);
        Assert.Equal("Screws not calibrated", vm.Title);
        Assert.Equal("The arrow points to the thin side of the ring. Calibrate to get screw-by-screw instructions.", vm.Hint);
        Assert.False(vm.DoneCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));

        vm.CalibrateCommand.Execute(null);
        Assert.Equal(GuidancePanel.Calibrating, vm.Panel);
        Assert.Equal("Calibrating screws", vm.Title);
        Assert.Equal("Hold steady while the pattern is measured.", vm.Text);
        Assert.Equal("Pick any secondary screw as A. B and C follow clockwise as you face the front of the scope.", vm.Hint);
        Assert.True(vm.IsMeasuring);
        await f.Feed(s, 5);
        Assert.Equal(0.5, vm.MeasurementProgress, 6);
        await f.Feed(s, 5);

        Assert.Equal("Tighten screw A by 1/8 turn (clockwise, facing the front).", vm.Text);
        Assert.Equal("If the star moves away from the center, recenter it, then tap Done.", vm.Hint);
        Assert.Equal(ScrewID.A, vm.Screw);
        Assert.False(vm.IsMeasuring);
        Assert.True(vm.DoneCommand.CanExecute(null));
        vm.DoneCommand.Execute(null);
        Assert.Equal("Measuring the effect of screw A…", vm.Text);
        Assert.Null(vm.Hint);
        Assert.False(vm.DoneCommand.CanExecute(null));

        await f.Feed(s, 10); // the screw was not turned
        Assert.True(vm.HasFailed);
        Assert.Equal("Try Again", vm.CalibrateLabel);
        Assert.Equal(s.Guidance.CalibrationPhase!.Message, vm.Text);
        vm.CalibrateCommand.Execute(null); // Try Again
        Assert.False(vm.HasFailed);
        vm.CancelCommand.Execute(null);
        Assert.Equal(GuidancePanel.Uncalibrated, vm.Panel);
        s.SetAnalysisMode(AnalysisMode.Fine);
        Assert.Equal("The arrow points to the bright side of the rings. Calibrate in Fine mode for instructions.", vm.Hint);
    });

    /// <summary>Calibrated: instructions, then the collimated message.</summary>
    [Fact]
    public Task InstructionsThenCollimated() => Run(async f =>
    {
        var responses = SessionGuidanceTests.Responses.ToDictionary(r => r.Key, r => r.Value * (1 / 60.0)); // pixels to star radii
        SessionMountTests.Prepare(f, p => p with { Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, responses) } });
        ScopeSession s = await f.StartAsync();
        using var vm = new GuidanceViewModel(s);
        Assert.Equal(GuidancePanel.Doubtful, vm.Panel);
        Assert.Equal("Has the camera moved?", vm.Title);
        Assert.Equal("The screws were calibrated earlier. If the camera has been taken off or turned since then, the app can name the wrong screw.", vm.Hint);
        Assert.Equal("Recalibrate", vm.CalibrateLabel);
        Assert.Equal("It Hasn't Moved", vm.KeepLabel);
        Assert.True(vm.KeepCommand.CanExecute(null));
        vm.KeepCommand.Execute(null);
        Assert.False(vm.KeepCommand.CanExecute(null));
        Assert.Equal(GuidancePanel.Instructions, vm.Panel);
        Assert.Equal("Measuring…", vm.Title);
        Assert.Empty(vm.Steps);
        await f.Feed(s, 6, new Point2(8, 0));
        Assert.Equal("Adjust the secondary", vm.Title);
        Assert.NotEmpty(vm.Steps);
        ScrewInstruction first = s.Guidance.Instructions[0];
        Assert.Equal($"Screw {first.Screw.Label()}", vm.Steps[0].Title);
        Assert.Equal($"{(first.Tighten ? "Tighten" : "Loosen")} {first.AmountText}", vm.Steps[0].Text);
        Assert.False(vm.ApplyCommand.CanExecute(vm.Steps[0])); // only the simulated star has screws the app can turn
        Assert.False(vm.CanApply);

        // A new reading changes the amounts, not the rows, so a button in a row keeps the focus and a click is not lost.
        ScrewStep row = vm.Steps[0];
        IReadOnlyList<ScrewStep> rows = vm.Steps;
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        await f.Feed(s, 6, new Point2(9, 0));
        Assert.NotEqual(first, s.Guidance.Instructions[0]);
        Assert.Same(rows, vm.Steps);
        Assert.Same(row, vm.Steps[0]);
        Assert.Equal(s.Guidance.Instructions[0], row.Instruction);
        Assert.Contains(string.Empty, changed);

        await f.Feed(s, 60);
        Assert.Equal(GuidancePanel.Collimated, vm.Panel);
        Assert.Equal("Collimated", vm.Title);
        Assert.Equal("Calibrate", vm.CalibrateLabel);
        Assert.Equal("For the final touch, focus close to the star and switch to Fine.", vm.Hint);
        vm.SwitchToFineCommand.Execute(null);
        Assert.Equal(AnalysisMode.Fine, s.AnalysisMode);
        Assert.False(vm.SwitchToFineCommand.CanExecute(null));
    });

    /// <summary>What the panel says when a turn made the reading worse.</summary>
    [Fact]
    public Task WorseReadingTexts() => Run(async f =>
    {
        var responses = SessionGuidanceTests.Responses.ToDictionary(r => r.Key, r => r.Value * (1 / 60.0));
        SessionMountTests.Prepare(f, p => p with { Calibrations = new[] { new ScrewCalibration(AnalysisMode.Coarse, responses) } });
        ScopeSession s = await f.StartAsync();
        using var vm = new GuidanceViewModel(s);
        vm.KeepCommand.Execute(null);
        await f.Feed(s, 45, new Point2(8, 0));
        await f.Feed(s, 60, new Point2(14, 0));
        Assert.Equal(GuidancePanel.Doubtful, vm.Panel);
        Assert.Equal("The reading got worse", vm.Title);
        Assert.Equal("If you turned the screw as shown, the calibration no longer fits. The camera may have turned.", vm.Hint);
        Assert.Equal("Keep Going", vm.KeepLabel);
        Assert.Empty(vm.Steps);
        vm.CalibrateCommand.Execute(null);
        Assert.Equal(GuidancePanel.Calibrating, vm.Panel);
    });

    /// <summary>A correction of more than half a turn is done in two goes.</summary>
    /// <param name="turns">The largest turn.</param>
    /// <param name="big">Whether it counts as big.</param>
    [Theory]
    [InlineData(0.5, false)]
    [InlineData(0.51, true)]
    [InlineData(-0.75, true)]
    public void BigCorrectionsAreHalved(double turns, bool big) => Assert.Equal(
        big ? "That is a big correction: do about half, then check again."
            : "Make the first adjustment, recenter the star if needed, and let the reading settle.",
        GuidanceViewModel.Advice(new[] { new ScrewInstruction(ScrewID.A, turns) }));

    /// <summary>The fine-mode collimated message.</summary>
    [Fact]
    public void FineIsTheEnd() => Assert.Equal("The rings are even. You're done.", GuidanceViewModel.CollimatedHint(AnalysisMode.Fine));

    #endregion

    #region Camera

    /// <summary>Sliders are logarithmic and off while exposure is automatic.</summary>
    [Fact]
    public Task CameraSliders() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        using var vm = new CameraViewModel(s);
        Assert.True(vm.ShowsAutoExposure);
        Assert.False(vm.ShowsExposure);
        Assert.False(vm.ShowsOptics);
        f.Camera.Capabilities = new CameraCapabilities(new[] { CameraLens.Wide, CameraLens.Telephoto }, new ClosedRange(0.001, 10),
            new ClosedRange(50, 3200), new ClosedRange(1, 5), supportsFocusLock: true);
        s.Activate();
        await WaitFor(() => vm.ShowsExposure);
        Assert.Equal((-3.0, 0.0), (vm.ExposureMinimum, vm.ExposureMaximum)); // at most 1 s
        Assert.True(vm.HasExposureSlider);
        Assert.Equal("1/30 s", vm.ExposureText);
        Assert.Equal(("ISO", "400"), (vm.SensitivityTitle, vm.SensitivityText));

        Assert.False(vm.CanSetExposure);
        vm.Exposure = -2;
        Assert.Equal(1 / 30.0, s.CameraSettings.ExposureDuration, 6);
        vm.AutoExposure = false;
        Assert.True(vm.CanSetExposure);
        vm.Exposure = -2;
        Assert.Equal(0.01, s.CameraSettings.ExposureDuration, 6);
        Assert.Equal("1/100 s", vm.ExposureText);
        vm.Sensitivity = Math.Log10(800);
        Assert.Equal("800", vm.SensitivityText);
        vm.Sensitivity = double.NaN;
        Assert.Equal("800", vm.SensitivityText);

        Assert.True(vm.ShowsLenses);
        Assert.Equal(new[] { "Wide (1×)", "Telephoto" }, vm.Lenses.Select(l => l.Title));
        Assert.True(vm.ShowsZoomSlider);
        Assert.False(vm.ShowsZoomChoice);
        vm.Zoom = 2.5;
        Assert.Equal("2.5×", vm.ZoomText);
        Assert.True(vm.ShowsFocus);
        vm.LensPosition = 0.5;
        Assert.Equal("0.50", vm.LensPositionText);
    });

    /// <summary>A USB camera shows its gain, and zooms by exactly 1× or 2×.</summary>
    [Fact]
    public Task GainCameras() => Run(async f =>
    {
        f.Camera.Capabilities = new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(0.001, 0.001), new ClosedRange(400, 400),
            new ClosedRange(1, 2), supportsFocusLock: false, Sensitivity.Gain);
        ScopeSession s = await f.StartAsync();
        using var vm = new CameraViewModel(s);
        Assert.Equal(("Gain", ZWOGain.Gain(s.CameraSettings.Iso).ToString()), (vm.SensitivityTitle, vm.SensitivityText));
        Assert.False(vm.HasSensitivitySlider);
        Assert.False(vm.HasExposureSlider);
        Assert.True(vm.ShowsZoomChoice);
        Assert.False(vm.ShowsZoomSlider);
        Assert.False(vm.ShowsLenses);
        Assert.False(vm.ShowsFocus);
        vm.Zoom = 2;
        Assert.Equal(2, s.CameraSettings.Zoom);
    });

    /// <summary>A camera that exposes by itself has no exposure controls, only an explanation.</summary>
    [Fact]
    public Task AutoOnlyCameras() => Run(async f =>
    {
        f.Camera.Capabilities = new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(0.001, 1), new ClosedRange(400, 400),
            new ClosedRange(1, 1), supportsFocusLock: false, Sensitivity.Gain, manualExposure: false);
        ScopeSession s = await f.StartAsync();
        using var vm = new CameraViewModel(s);
        Assert.False(vm.ShowsAutoExposure);
        Assert.False(vm.ShowsExposure);
        Assert.False(vm.ShowsZoomChoice);
        Assert.Equal("This camera sets its own exposure. For a camera whose exposure can be set, see Help.", CameraViewModel.AutoOnlyText);
    });

    #endregion
}
