// windows/CollimationBuddy.Core.Tests/ScrewPlacementTests.cs
// Purpose:
//   Tests where the screws are marked on the picture, and which one is pointed out (port of ScrewPlacementTests.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests of <see cref="ScrewPlacement"/>.</summary>
public class ScrewPlacementTests
{
    /// <summary>A calibration whose screws go around in steps of 120 degrees.</summary>
    /// <param name="a">The direction in which screw A moves the pattern, in degrees.</param>
    /// <param name="mirrored">Whether B and C follow clockwise on the screen.</param>
    /// <param name="mode">The mode.</param>
    /// <returns>The calibration.</returns>
    private static ScrewCalibration Calibration(double a, bool mirrored, AnalysisMode mode = AnalysisMode.Coarse) =>
        new(mode, Enum.GetValues<ScrewID>().ToDictionary(s => s, s =>
        {
            double angle = (a + (mirrored ? 120 : -120) * (int)s) * Math.PI / 180;
            return new Point2(Math.Cos(angle), Math.Sin(angle)) * 0.2;
        }));

    /// <summary>Checks an angle, whole turns aside.</summary>
    /// <param name="degrees">The expected angle in degrees.</param>
    /// <param name="angle">The angle in radians.</param>
    private static void AssertAt(double degrees, double angle)
    {
        double d = angle - degrees * Math.PI / 180;
        Assert.Equal(0, Math.Atan2(Math.Sin(d), Math.Cos(d)), 9);
    }

    /// <summary>B and C follow clockwise in a mirrored picture and counterclockwise in an unmirrored one.</summary>
    /// <param name="mirrored">Whether it is mirrored.</param>
    /// <param name="b">Where B is, in degrees.</param>
    [Theory]
    [InlineData(true, 120)]
    [InlineData(false, -120)]
    public void MirroringDecidesTheOrder(bool mirrored, double b)
    {
        var p = new ScrewPlacement(0, mirrored);
        AssertAt(0, p.AngleOf(ScrewID.A));
        AssertAt(b, p.AngleOf(ScrewID.B));
        AssertAt(2 * b, p.AngleOf(ScrewID.C));
        Assert.Equal(mirrored, ScrewPlacement.IsMirroredIn(Calibration(40, mirrored)));
    }

    /// <summary>Directions that make no sense don't tell whether the picture is mirrored, and move nothing.</summary>
    [Fact]
    public void AnOddCalibrationTellsNothing()
    {
        var odd = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2>
        {
            [ScrewID.A] = new(1, 0), [ScrewID.B] = new(1, 0.1), [ScrewID.C] = new(1, 0.2),
        });
        Assert.Null(ScrewPlacement.IsMirroredIn(odd));
        var p = new ScrewPlacement(1, true);
        Assert.Equal(p, p.Follow(odd));
    }

    /// <summary>After the camera was turned, a new calibration turns the marks by as much.</summary>
    /// <param name="turn">How far, in degrees.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(35)]
    [InlineData(180)]
    [InlineData(260)]
    public void FollowsTheCamera(double turn)
    {
        // The pattern moves away from the screw here: the app must not assume that it moves toward it.
        ScrewPlacement p = new ScrewPlacement(10 * Math.PI / 180, true).Learn(Calibration(190, true)).Follow(Calibration(190 + turn, true));
        AssertAt(10 + turn, p.Angle);
        Assert.True(p.IsMirrored);
    }

    /// <summary>Taking the diagonal off is noticed too.</summary>
    [Fact]
    public void FollowsAChangeOfMirroring()
    {
        ScrewPlacement p = new ScrewPlacement(0, true).Learn(Calibration(180, true)).Follow(Calibration(90, false));
        Assert.False(p.IsMirrored);
        AssertAt(-90, p.AngleOf(ScrewID.A));
        AssertAt(-210, p.AngleOf(ScrewID.B));
    }

    /// <summary>The first calibration leaves the screws where the user put them, but corrects the mirroring.</summary>
    [Fact]
    public void FirstCalibrationKeepsThePlace()
    {
        ScrewPlacement p = new ScrewPlacement(1, true).Follow(Calibration(200, false));
        Assert.Equal((1.0, false), (p.Angle, p.IsMirrored));
        Assert.NotNull(p.CoarseOffset);
        Assert.Null(p.FineOffset);
    }

    /// <summary>Each mode keeps its own relation, as Fine points to the bright side and Coarse to the thin one.</summary>
    [Fact]
    public void ModesAreLearnedSeparately()
    {
        ScrewPlacement p = new ScrewPlacement(0, true).Learn(Calibration(0, true)).Learn(Calibration(180, true, AnalysisMode.Fine));
        p = p.Follow(Calibration(230, true, AnalysisMode.Fine));
        AssertAt(50, p.Angle);
        AssertAt(70, p.Follow(Calibration(70, true)).Angle);
    }

    /// <summary>Turning and flipping the image takes the marks along, and what was learned still holds.</summary>
    [Fact]
    public void TransformsWithTheImage()
    {
        ScrewCalibration c = Calibration(70, true);
        ScrewPlacement p = new ScrewPlacement(30 * Math.PI / 180, true).Learn(c);
        foreach (VectorTransform t in new[] { ImageRotation.Clockwise90.Transform(), VectorTransform.FlipHorizontal, VectorTransform.FlipVertical })
        {
            ScrewPlacement turned = p.Transformed(t);
            foreach (ScrewID s in Enum.GetValues<ScrewID>())
                AssertAt(t.Apply(new Point2(Math.Cos(p.AngleOf(s)), Math.Sin(p.AngleOf(s)))).Angle * 180 / Math.PI, turned.AngleOf(s));
            ScrewPlacement followed = turned.Follow(c.Transformed(t));
            AssertAt(turned.Angle * 180 / Math.PI, followed.Angle);
            Assert.Equal(turned.IsMirrored, followed.IsMirrored);
        }
    }

    /// <summary>The marks of the simulated star are where its screws pull the shadow.</summary>
    [Fact]
    public void SimulatedStarFits()
    {
        var orientation = new ImageOrientation { Rotation = ImageRotation.Clockwise90, FlipVertical = true };
        ScrewPlacement p = ScrewPlacement.Simulated(orientation);
        foreach (var (screw, v) in SyntheticFrameSource.SceneSettings.DefaultScrewResponses)
            AssertAt(orientation.Transform.Apply(v).Angle * 180 / Math.PI, p.AngleOf(screw));
    }

    /// <summary>The instructions show at their screws.</summary>
    [Fact]
    public void MarksInstructions()
    {
        var p = new ScrewPlacement(0, true);
        var g = new GuidanceState { IsCalibrated = true, Instructions = new[] { new ScrewInstruction(ScrewID.B, 0.25), new ScrewInstruction(ScrewID.C, -0.125) } };
        Assert.Equal(new[] { null, "Tighten 1/4 turn", "Loosen 1/8 turn" }, p.Marks(g).Select(m => m.Text));
        Assert.Equal(new[] { false, true, true }, p.Marks(g).Select(m => m.IsActive));
        Assert.All(p.Marks(g with { IsCollimated = true }), m => Assert.True(!m.IsActive && m.Turns is null));
        Assert.Empty(p.Marks(g with { CalibrationDoubt = CalibrationDoubt.MayHaveMoved }));
    }

    /// <summary>The calibration's steps show at their screw, unless the calibration may move the marks.</summary>
    [Fact]
    public void MarksCalibrationSteps()
    {
        var p = new ScrewPlacement(0, true);
        var g = new GuidanceState { CalibrationPhase = CalibrationPhase.AwaitingTurn(ScrewID.B) };
        Assert.Equal(new[] { null, "Tighten 1/8 turn", null }, p.Marks(g).Select(m => m.Text));
        g = g with { CalibrationPhase = CalibrationPhase.MeasuringResponse(ScrewID.B) };
        Assert.Equal(new[] { false, true, false }, p.Marks(g).Select(m => m.IsActive));
        Assert.All(p.Marks(g), m => Assert.Null(m.Text));
        Assert.Empty(p.Learn(Calibration(0, true)).Marks(g));
    }

    /// <summary>The marks stay on the picture.</summary>
    [Fact]
    public void MarksStayInside()
    {
        Assert.Equal(120, ScrewPlacement.MarkDistance(100, 300, 10));
        Assert.Equal(105, ScrewPlacement.MarkDistance(100, 115, 10));
        Assert.Equal(25, ScrewPlacement.MarkDistance(100, 5, 10));
    }

    /// <summary>A text beside the star ends at its mark, and one above or below the star is centered on it.</summary>
    [Fact]
    public void TextRunsAwayFromTheStar()
    {
        Assert.Equal(40, ScrewPlacement.TextShift(0, 100, 10));
        Assert.Equal(-40, ScrewPlacement.TextShift(Math.PI, 100, 10));
        Assert.Equal(0, ScrewPlacement.TextShift(Math.PI / 2, 100, 10), 9);
        Assert.Equal(0, ScrewPlacement.TextShift(0, 10, 10));
    }

    /// <summary>A profile without a placement is saved as before, and a placement survives saving, with Swift's names.</summary>
    [Fact]
    public void SavesInTheProfile()
    {
        var profile = new SetupProfile("A");
        Assert.DoesNotContain("screwPlacement", JsonSerializer.Serialize(profile, SwiftJson.Options));
        profile = profile with { ScrewPlacement = new ScrewPlacement(0.5, false).Learn(Calibration(10, false)) };
        string json = JsonSerializer.Serialize(profile, SwiftJson.Options);
        Assert.Contains("\"screwPlacement\":{\"angle\":0.5,\"isMirrored\":false,\"coarseOffset\":", json);
        Assert.Equal(profile, JsonSerializer.Deserialize<SetupProfile>(json, SwiftJson.Options));
    }
}
