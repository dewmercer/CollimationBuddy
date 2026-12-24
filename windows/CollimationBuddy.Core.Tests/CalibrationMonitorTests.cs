// windows/CollimationBuddy.Core.Tests/CalibrationMonitorTests.cs
// Purpose:
//   Tests for CalibrationMonitor.cs: the ported CalibrationMonitorTests.swift cases in virtual time.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="CalibrationMonitor"/>.</summary>
public class CalibrationMonitorTests
{
    /// <summary>When the calibrations of these tests were made.</summary>
    private static readonly DateTimeOffset Made = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    /// <summary>The monitor under test.</summary>
    private readonly CalibrationMonitor monitor = new();

    /// <summary>The time of the last frame, seconds.</summary>
    private double time;

    /// <summary>A calibration; what the screws do doesn't matter here.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="days">Days after <see cref="Made"/> it was made.</param>
    /// <returns>The calibration.</returns>
    private static ScrewCalibration Calibration(AnalysisMode mode, double days = 0) =>
        new(mode, new Dictionary<ScrewID, Point2> { [ScrewID.A] = new(1, 0), [ScrewID.B] = new(0, 1), [ScrewID.C] = new(-1, -1) }, Made.AddDays(days));

    /// <summary>Feeds the same reading ten times a second.</summary>
    /// <param name="x">The horizontal error, as a fraction of the radius.</param>
    /// <param name="y">The vertical error.</param>
    /// <param name="seconds">For how long.</param>
    /// <param name="collimated">Whether the scope counts as collimated.</param>
    /// <param name="samples">Samples behind each estimate.</param>
    /// <param name="measured">Whether the frames could be measured.</param>
    private void Feed(double x, double y = 0, double seconds = 3, bool collimated = false, int samples = 15, bool measured = true)
    {
        var v = new Point2(x, y);
        var e = new RollingEstimator.Estimate(AnalysisMode.Coarse, v * 100, v.Length, 100, 0.9, samples);
        for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
        {
            time += 0.1;
            monitor.Observe(e, measured, isCalibrated: true, collimated, time);
        }
    }

    /// <summary>What the monitor doubts in coarse mode.</summary>
    private CalibrationDoubt? Doubt => monitor.Doubt(AnalysisMode.Coarse);

    /// <summary>A saved calibration is doubted until the user says nothing moved.</summary>
    [Fact]
    public void ASavedCalibrationIsAskedAbout()
    {
        Assert.Equal(CalibrationDoubt.MayHaveMoved, Doubt);
        monitor.Keep(AnalysisMode.Coarse, new[] { Calibration(AnalysisMode.Coarse) });
        Assert.Null(Doubt);
        monitor.DoubtAll();
        Assert.Equal(CalibrationDoubt.MayHaveMoved, Doubt);
    }

    /// <summary>A calibration just made needs no question, and says nothing about the other mode's.</summary>
    [Fact]
    public void AFreshCalibrationIsTrusted()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Assert.Null(Doubt);
        Assert.Equal(CalibrationDoubt.MayHaveMoved, monitor.Doubt(AnalysisMode.Fine));
    }

    /// <summary>Not having moved since one calibration vouches for later ones, not for earlier ones.</summary>
    /// <param name="fineDays">Days from the coarse to the fine calibration.</param>
    /// <param name="trusted">Whether the fine one is trusted too.</param>
    [Theory]
    [InlineData(0.01, true)]
    [InlineData(-5, false)]
    public void OneAnswerCoversLaterCalibrations(double fineDays, bool trusted)
    {
        monitor.Keep(AnalysisMode.Coarse, new[] { Calibration(AnalysisMode.Coarse), Calibration(AnalysisMode.Fine, fineDays) });
        Assert.Null(Doubt);
        Assert.Equal(trusted, monitor.Doubt(AnalysisMode.Fine) is null);
    }

    /// <summary>Without a star for ten minutes, the camera may have been taken off.</summary>
    /// <param name="minutes">How long there was no star.</param>
    /// <param name="asks">Whether to ask again.</param>
    [Theory]
    [InlineData(9, false)]
    [InlineData(11, true)]
    public void ALongBreakAsksAgain(double minutes, bool asks)
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        Feed(0.1, seconds: 30, measured: false); // frames without a star don't count
        time += minutes * 60 - 30;
        Feed(0.1, seconds: 0.1);
        Assert.Equal(asks, Doubt == CalibrationDoubt.MayHaveMoved);
    }

    /// <summary>A turn that makes the reading clearly worse casts doubt, until the user keeps or replaces the calibration.</summary>
    [Fact]
    public void AWorseReadingCastsDoubt()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        Feed(0.15);
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
        Feed(0.1); // turning it back doesn't make the calibration right
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
        monitor.Keep(AnalysisMode.Coarse, new[] { Calibration(AnalysisMode.Coarse) });
        Assert.Null(Doubt);
        Feed(0.1);
        Assert.Null(Doubt);
        Feed(0.15);
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.15);
        Assert.Null(Doubt);
    }

    /// <summary>Only the size of the error counts: a turn may swing it to another side.</summary>
    [Fact]
    public void ABetterOrSimilarReadingIsFine()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        Feed(0, 0.11); // the second screw first: a little worse is normal
        Assert.Null(Doubt);
        Feed(-0.05);
        Feed(0.02);
        Assert.Null(Doubt);
        Feed(0.026); // well above by ratio, but within the noise
        Assert.Null(Doubt);
    }

    /// <summary>Several turns that each make it a little worse add up.</summary>
    [Fact]
    public void SmallStepsTheWrongWayAddUp()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        Feed(0.11);
        Assert.Null(Doubt);
        Feed(0.125);
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
    }

    /// <summary>A reading counts only once it has settled, with enough samples.</summary>
    [Fact]
    public void AnUnsettledReadingIsIgnored()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        Feed(0.2, seconds: 1.5); // a hand in the light, say
        Feed(0.1);
        Feed(0.2, samples: 5);
        Assert.Null(Doubt);
    }

    /// <summary>The mount recentres the star after a turn; the readings before and after are still compared.</summary>
    [Fact]
    public void AGapBetweenReadingsIsBridged()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        monitor.Observe(null, true, true, false, time += 5);
        Feed(0.15);
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
    }

    /// <summary>Once collimated, no turn is expected, so a change (refocusing, say) says nothing.</summary>
    [Fact]
    public void AfterCollimatedComparingStartsOver()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.01);
        Feed(0.01, seconds: 1, collimated: true);
        Feed(0.05);
        Assert.Null(Doubt);
        Feed(0.1);
        Assert.Equal(CalibrationDoubt.GotWorse, Doubt);
        Feed(0.01, seconds: 1, collimated: true);
        Assert.Null(Doubt);
    }

    /// <summary>After a restart (another mode or orientation), earlier readings are not compared.</summary>
    [Fact]
    public void RestartForgetsTheReadings()
    {
        monitor.Calibrated(AnalysisMode.Coarse);
        Feed(0.1);
        monitor.Restart();
        Feed(0.2);
        Assert.Null(Doubt);
    }
}
