// windows/CollimationBuddy.Core.Tests/BacklashTests.cs
// Purpose:
//   Tests for measuring the mount's backlash and making up for it: GearPlay, the saved calibration and
//   MountCoordinator with a simulated mount that has slack in its gears (ported from MountTests.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the backlash compensation.</summary>
public class BacklashTests
{
    /// <summary>The star must be within this many pixels of the center after a recenter (0.04 x 540 + 1).</summary>
    private const double Centered = 0.04 * 540 + 1;

    /// <summary>The way azimuth moves the simulated star: 200 degrees.</summary>
    private static readonly Point2 Azimuth = new(Math.Cos(200 * Math.PI / 180), Math.Sin(200 * Math.PI / 180));

    /// <summary>The slack of both axes.</summary>
    /// <param name="azimuth">Arcseconds, 0 or more.</param>
    /// <param name="altitude">Arcseconds, 0 or more.</param>
    /// <returns>The slack by axis.</returns>
    private static Dictionary<MountAxis, double> Slack(double azimuth, double altitude) =>
        new() { [MountAxis.Azimuth] = azimuth, [MountAxis.Altitude] = altitude };

    /// <summary>A rig in day mode (no tracking) whose mount was calibrated.</summary>
    /// <param name="backlash">The mount's slack.</param>
    /// <param name="compensates">Whether the coordinator measures it.</param>
    /// <returns>The rig; the caller disposes it.</returns>
    private static async Task<MountCoordinatorTests.Rig> Calibrated(Dictionary<MountAxis, double> backlash, bool compensates = true)
    {
        var rig = new MountCoordinatorTests.Rig(backlash: backlash);
        rig.Coordinator.CompensatesBacklash = compensates;
        await rig.Coordinator.ConnectAsync(rig.Mount, true, stopTracking: true);
        await rig.Calibrate();
        return rig;
    }

    /// <summary>Puts the star at a distance from the middle along azimuth and recenters it.</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="distance">Pixels; negative for the other side.</param>
    /// <returns>A task that ends when the star was recentered.</returns>
    private static async Task RecenterFrom(MountCoordinatorTests.Rig rig, double distance)
    {
        await rig.Mount.SyncAsync();
        rig.Field.Move(Azimuth * distance - rig.Field.Position);
        await rig.Coordinator.Recenter();
        await MountCoordinatorTests.WaitFor("recentering", () => !rig.Coordinator.IsAutomating);
    }

    /// <summary>Calibrating measures the slack of each axis, also when it is longer than the first move back.</summary>
    /// <param name="azimuth">Slack in arcseconds.</param>
    /// <param name="altitude">Slack in arcseconds.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(300, 180)]
    [InlineData(900, 60)]
    [InlineData(0, 0)]
    [InlineData(0, 420)]
    public async Task CalibratingMeasuresTheSlack(double azimuth, double altitude)
    {
        await using MountCoordinatorTests.Rig rig = await Calibrated(Slack(azimuth, altitude));
        IReadOnlyDictionary<MountAxis, double> measured = rig.Coordinator.Calibration!.Backlash!;
        // 6 arcseconds move the star 1.5 pixels, about the error of the measured star.
        Assert.InRange(measured[MountAxis.Azimuth], azimuth * 0.95 - 6, azimuth * 1.05 + 6);
        Assert.InRange(measured[MountAxis.Altitude], altitude * 0.95 - 6, altitude * 1.05 + 6);
        Assert.StartsWith("Mount calibrated. Backlash: azimuth ", rig.Coordinator.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
    }

    /// <summary>Switched off, calibrating doesn't measure the backlash.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task OffMeasuresNothing()
    {
        await using MountCoordinatorTests.Rig rig = await Calibrated(Slack(300, 300), compensates: false);
        Assert.Null(rig.Coordinator.Calibration!.Backlash);
        Assert.Equal("Mount calibrated.", rig.Coordinator.State.Message);
    }

    /// <summary>With the backlash made up for, a small correction the other way takes one move; without, it needs more.</summary>
    /// <param name="compensates">Whether it is made up for.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReversalTakesOneMove(bool compensates)
    {
        await using MountCoordinatorTests.Rig rig = await Calibrated(Slack(480, 480));
        MountCoordinator c = rig.Coordinator;
        c.CompensatesBacklash = compensates;
        int most = 0;
        c.OnChange += () => { if (c.State.Activity.Kind == MountActivityKind.Recentering) most = Math.Max(most, c.State.Activity.Number); };
        // There and back, so that the second correction reverses.
        await RecenterFrom(rig, 60);
        await RecenterFrom(rig, -60);
        if (!compensates)
        {
            Assert.True(most > 2, $"{most}");
            return;
        }
        Assert.Equal(2, most); // the last look, which finds the star centered, counts too
        Assert.Null(c.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
    }

    /// <summary>The arrows are followed too: recentering after one makes up for the reversal at once.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task FollowsTheArrows()
    {
        await using MountCoordinatorTests.Rig rig = await Calibrated(Slack(300, 300));
        MountCoordinator c = rig.Coordinator;
        await c.SetJogRate(6);
        int most = 0;
        c.OnChange += () => { if (c.State.Activity.Kind == MountActivityKind.Recentering) most = Math.Max(most, c.State.Activity.Number); };
        await c.Jog(JogDirection.Left);
        await MountCoordinatorTests.WaitFor("the jog to time out", () => c.State.Activity.Kind == MountActivityKind.Idle, rig.Clock);
        await RecenterFrom(rig, 60); // left was positive, so this reverses
        Assert.Equal(2, most);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
    }

    /// <summary>After connecting, nobody knows where the gears stand: the app keeps pushing until the star follows.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task RecentersWithUnknownGears()
    {
        await using MountCoordinatorTests.Rig rig = await Calibrated(Slack(600, 600));
        MountCoordinator c = rig.Coordinator;
        await c.DisconnectAsync();
        await c.ConnectAsync(rig.Mount, true, stopTracking: true);
        await RecenterFrom(rig, -35);
        Assert.Null(c.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
    }

    /// <summary>Nothing is made up for until a move was long enough to cross the slack; then each reversal is.</summary>
    [Fact]
    public void GearsFollowTheMoves()
    {
        var g = new GearPlay(300, 0);
        Assert.True(g.IsUncertain);
        Assert.Equal((0, 0), (g.Slack(MoveDirection.Positive), g.Slack(MoveDirection.Negative)));
        g.Drive(120, 0, false);
        g.Drive(0, 1, false);
        Assert.Equal(120, g.Slack(MoveDirection.Negative)); // at least what it just turned
        g.Drive(120, 1, false);
        g.Drive(0, 5, false);
        Assert.False(g.IsUncertain);
        Assert.Equal((0, 300), (g.Slack(MoveDirection.Positive), g.Slack(MoveDirection.Negative)));
        g.Engage(MoveDirection.Negative);
        Assert.Equal((300, 0), (g.Slack(MoveDirection.Positive), g.Slack(MoveDirection.Negative)));
    }

    /// <summary>While the mount tracks, the place is slowly forgotten, because tracking turns the gears too.</summary>
    [Fact]
    public void TrackingMakesThePlaceUncertain()
    {
        var g = new GearPlay(300, 0);
        g.Engage(MoveDirection.Positive);
        g.Drive(0, 2, true);
        Assert.InRange(g.Slack(MoveDirection.Negative), 269, 271);
        g.Drive(0, 60, true);
        Assert.True(g.IsUncertain);
        Assert.Equal(0, g.Slack(MoveDirection.Negative));
    }

    /// <summary>A damaged width counts as no slack.</summary>
    /// <param name="width">The width.</param>
    [Theory]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void DamagedWidthIsNone(double width)
    {
        var g = new GearPlay(width, 0);
        g.Drive(120, 1, true);
        Assert.Equal((0, 0), (g.Slack(MoveDirection.Positive), g.Slack(MoveDirection.Negative)));
    }

    /// <summary>Calibrations saved before the backlash was measured can still be read, and a measured one is kept.</summary>
    [Fact]
    public void CalibrationKeepsTheBacklash()
    {
        // Saves and loads a calibration.
        static MountCalibration Saved(MountCalibration c) =>
            JsonSerializer.Deserialize<MountCalibration>(JsonSerializer.Serialize(c, SwiftJson.Options), SwiftJson.Options)!;
        var old = new MountCalibration(new() { [MountAxis.Azimuth] = new(5, 0), [MountAxis.Altitude] = new(0, -5) }, 3, 1, CameraLens.Wide,
            SwiftDateJsonConverter.ReferenceDate);
        Assert.DoesNotContain("backlash", JsonSerializer.Serialize(old, SwiftJson.Options));
        Assert.Equal(old, Saved(old));
        MountCalibration measured = old with { Backlash = Slack(300, 0) };
        Assert.NotEqual(old, measured);
        Assert.Contains("\"backlash\":[\"azimuth\",300,\"altitude\",0]", JsonSerializer.Serialize(measured, SwiftJson.Options));
        Assert.Equal(measured, Saved(measured));
        Assert.Equal(measured.Backlash, measured.Transformed(ImageRotation.Clockwise90.Transform()).Backlash);
    }
}
