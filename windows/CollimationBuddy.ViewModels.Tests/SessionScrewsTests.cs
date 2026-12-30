// windows/CollimationBuddy.ViewModels.Tests/SessionScrewsTests.cs
// Purpose:
//   Tests of marking the screws on the picture: in the session, the panel and the drawing.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using CollimationBuddy.ViewModels.Panels;
using static CollimationBuddy.ViewModels.Tests.UiThread;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of the marked screws.</summary>
public class SessionScrewsTests
{
    /// <summary>Runs a test with a fixture on the UI thread.</summary>
    /// <param name="body">The test.</param>
    /// <returns>The running test.</returns>
    private static Task Run(Func<SessionFixture, Task> body) => RunAsync(async ui =>
    {
        using var f = new SessionFixture(ui);
        await body(f);
    });

    /// <summary>A placement is kept with its telescope, turns with the picture and can be removed.</summary>
    [Fact]
    public Task BelongsToTheTelescope() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        Assert.Null(s.ScrewPlacement);
        s.SetScrewPlacement(new ScrewPlacement(0, true));
        s.RotateImage();
        Assert.Equal(Math.PI / 2, s.ScrewPlacement!.Angle, 9);
        await s.FlushAsync();

        s = await f.CreateAsync();
        Assert.Equal(Math.PI / 2, s.ScrewPlacement!.Angle, 9);
        s.CreateProfile("Other");
        Assert.Null(s.ScrewPlacement);
        s.SelectProfile(s.Profiles[0].Id);
        Assert.NotNull(s.ScrewPlacement);
        s.SetScrewPlacement(null);
        Assert.Null(s.ScrewPlacement);
    });

    /// <summary>The simulated star has its own marks, and leaves the telescope's alone.</summary>
    [Fact]
    public Task SimulatedStarHasItsOwn() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        s.SetScrewPlacement(new ScrewPlacement(1, false));
        s.SetUsesSimulatedStar(true);
        Assert.Equal(ScrewPlacement.Simulated(s.ImageOrientation), s.ScrewPlacement);
        s.SetScrewPlacement(new ScrewPlacement(2, true));
        s.RotateImage();
        s.SetUsesSimulatedStar(false);
        Assert.Equal(1 + Math.PI / 2, s.ScrewPlacement!.Angle, 9);
        Assert.False(s.ScrewPlacement.IsMirrored);
    });

    /// <summary>Calibrating shows how the picture is flipped, corrects the marks and points out the screws to turn.</summary>
    [Fact]
    public Task CalibrationCorrectsTheMarks() => Run(async f =>
    {
        ScopeSession s = await f.StartAsync();
        var panel = new ScrewPlacementViewModel(s);
        bool truth = ScrewPlacement.IsMirroredIn(new ScrewCalibration(AnalysisMode.Coarse, SessionGuidanceTests.Responses))!.Value;
        panel.IsMirrored = !truth;
        panel.Place(1);
        Assert.True(panel.CanChooseMirrored && panel.IsMirrored == !truth);
        Assert.True(panel.RemoveCommand.CanExecute(null));

        Point2 shadow = await SessionGuidanceTests.CalibrateScrews(f, s, new Point2(5, 0));
        Assert.Equal(truth, s.Guidance.PictureIsMirrored);
        Assert.Equal((1.0, truth), (s.ScrewPlacement!.Angle, s.ScrewPlacement.IsMirrored));
        Assert.NotNull(s.ScrewPlacement.CoarseOffset);
        Assert.False(panel.CanChooseMirrored);
        Assert.Contains(truth ? "is mirrored" : "is not mirrored", panel.MirroredText);

        await f.Feed(s, 6, shadow);
        Assert.Equal(s.Guidance.Instructions.Select(i => i.Screw).Order(), s.ScrewPlacement.Marks(s.Guidance).Where(m => m.Turns is not null).Select(m => m.Screw));
        s.Stop();
    });

    /// <summary>Changing the mirroring by hand leaves screw A in place.</summary>
    [Fact]
    public Task MirroringKeepsScrewA() => Run(async f =>
    {
        ScopeSession s = await f.CreateAsync();
        var panel = new ScrewPlacementViewModel(s);
        Assert.False(panel.IsMirrored);
        panel.Place(2);
        panel.IsMirrored = true;
        Assert.Equal(new ScrewPlacement(2, true), s.ScrewPlacement);
    });

    /// <summary>The marks stand around the star, and a click gives the direction it is in.</summary>
    [Fact]
    public void DrawsAroundTheStar()
    {
        PictureLayout layout = PictureLayout.Fit(400, 200, 400, 400)!.Value; // 100 units down
        var outline = new Circle(new Point2(199.5, 99.5), 40);
        IReadOnlyList<ScrewFigure> screws = ScrewScene.Build(new ScrewPlacement(0, true).Marks(new GuidanceState()), outline, layout);
        Assert.Equal(new Point2(200 + 40 + 2 * ScrewScene.Radius, 200), screws[0].Center);
        Assert.True(screws[1].Center.Y > 200 && screws[1].TextCenter.Y > screws[1].Center.Y);
        Assert.True(screws[2].Center.Y < 200 && screws[2].TextCenter.Y < screws[2].Center.Y);
        Assert.Equal(Math.PI / 2, ScrewScene.AngleAt(new Point2(200, 260), outline, layout)!.Value, 9);
        Assert.Null(ScrewScene.AngleAt(new Point2(203, 200), outline, layout));
        Assert.Empty(ScrewScene.Build(new ScrewPlacement(0, true).Marks(new GuidanceState()), new Circle(new Point2(double.NaN, 0), 40), layout));
    }
}
