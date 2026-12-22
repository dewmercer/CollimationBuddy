// windows/CollimationBuddy.Core.Tests/ImageOrientationTests.cs
// Purpose:
//   Tests for ImageOrientation.cs: rotation, flip and orientation of images and vectors, orientation
//   changes, transformed calibrations and the Swift JSON shapes, and vectors measured on rendered
//   stars that follow the pixels (port of ImageOrientationTests.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the image rotation, vector transform and orientation port.</summary>
public class ImageOrientationTests
{
    /// <summary>Every rotation, in Swift's case order.</summary>
    private static readonly ImageRotation[] AllRotations =
        { ImageRotation.None, ImageRotation.Clockwise90, ImageRotation.UpsideDown, ImageRotation.Counterclockwise90 };

    /// <summary>All 16 orientations (rotation x flipHorizontal x flipVertical).</summary>
    private static readonly ImageOrientation[] AllOrientations =
        AllRotations.SelectMany(r => new[] { false, true }.SelectMany(h =>
            new[] { false, true }.Select(v => new ImageOrientation { Rotation = r, FlipHorizontal = h, FlipVertical = v }))).ToArray();

    /// <summary>A 3x2 image with distinct pixels: 0 1 2 / 3 4 5.</summary>
    /// <returns>A new image.</returns>
    private static LumaImage Small() => new(3, 2, new byte[] { 0, 1, 2, 3, 4, 5 });

    /// <summary>Asserts two images have the same size and pixels (LumaImage has no value equality).</summary>
    /// <param name="expected">The expected image.</param>
    /// <param name="actual">The actual image.</param>
    private static void AssertSame(LumaImage expected, LumaImage actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    /// <summary>Quarter turns move pixels clockwise.</summary>
    [Fact]
    public void RotatesPixelsClockwise()
    {
        var cw = Small().Rotated(ImageRotation.Clockwise90);
        Assert.Equal((2, 3), (cw.Width, cw.Height));
        Assert.Equal(new byte[] { 3, 0, 4, 1, 5, 2 }, cw.Pixels);
        Assert.Equal(new byte[] { 5, 4, 3, 2, 1, 0 }, Small().Rotated(ImageRotation.UpsideDown).Pixels);
        var ccw = Small().Rotated(ImageRotation.Counterclockwise90);
        Assert.Equal((2, 3), (ccw.Width, ccw.Height));
        Assert.Equal(new byte[] { 2, 5, 1, 4, 0, 3 }, ccw.Pixels);
        AssertSame(Small(), Small().Rotated(ImageRotation.None));
    }

    /// <summary>Rotating by None returns an independent copy, as Swift's value semantics do.</summary>
    [Fact]
    public void RotatedByNoneIsACopy()
    {
        var src = Small();
        var copy = src.Rotated(ImageRotation.None);
        copy.Pixels[0] = 99;
        Assert.Equal(0, src.Pixels[0]);
    }

    /// <summary>Four quarter turns, or a turn and its reverse, restore the image.</summary>
    [Fact]
    public void FourQuarterTurnsAreIdentity()
    {
        var img = Small();
        for (int i = 0; i < 4; i++) img = img.Rotated(ImageRotation.Clockwise90);
        AssertSame(Small(), img);
        AssertSame(Small(), Small().Rotated(ImageRotation.Clockwise90).Rotated(ImageRotation.Counterclockwise90));
    }

    /// <summary>Next, Relative and Rotate agree with Swift.</summary>
    [Fact]
    public void RelativeRotations()
    {
        Assert.Equal(ImageRotation.UpsideDown, ImageRotation.Clockwise90.Next());
        Assert.Equal(ImageRotation.None, ImageRotation.Counterclockwise90.Next());
        Assert.Equal(ImageRotation.Counterclockwise90, ImageRotation.None.Relative(ImageRotation.Clockwise90));
        Assert.Equal(ImageRotation.Clockwise90, ImageRotation.UpsideDown.Relative(ImageRotation.Clockwise90));
        var v = new Point2(3, -7);
        foreach (var r in AllRotations)
            foreach (var from in AllRotations)
                Assert.Equal(r.Rotate(v), r.Relative(from).Rotate(from.Rotate(v)));
    }

    /// <summary>Default rotation and titles.</summary>
    [Fact]
    public void DefaultAndTitle()
    {
        Assert.Equal(ImageRotation.Clockwise90, ImageRotationExtensions.Default);
        Assert.Equal("270\u00B0", ImageRotation.Counterclockwise90.Title());
        Assert.Equal(new VectorTransform(0, -1, 1, 0), ImageRotation.Clockwise90.Transform());
    }

    /// <summary>Calibrations turn their responses and do not change the source.</summary>
    [Fact]
    public void CalibrationsTurnTheirResponses()
    {
        var screw = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2>
            { [ScrewID.A] = new(1, 0), [ScrewID.B] = new(0, 2), [ScrewID.C] = new(-1, -1) });
        var turned = screw.RotatedBy(ImageRotation.Clockwise90);
        Assert.Equal(new Point2(0, 1), turned.Responses[ScrewID.A]);
        Assert.Equal(new Point2(-2, 0), turned.Responses[ScrewID.B]);
        Assert.Equal(new Point2(1, 0), screw.Responses[ScrewID.A]);
        Assert.Equal(screw.Date, turned.Date);
        Assert.Equal(screw.Mode, turned.Mode);

        var mount = new MountCalibration(new Dictionary<MountAxis, Point2>
            { [MountAxis.Azimuth] = new(5, 0), [MountAxis.Altitude] = new(0, -5) }, 3, 1, CameraLens.Wide);
        var m = mount.RotatedBy(ImageRotation.Counterclockwise90);
        Assert.Equal(new Point2(0, -5), m.Responses[MountAxis.Azimuth]);
        Assert.Equal(new Point2(5, 0), mount.Responses[MountAxis.Azimuth]);
        Assert.Equal(mount, m.RotatedBy(ImageRotation.Clockwise90));
    }

    /// <summary>Flips mirror the pixels.</summary>
    [Fact]
    public void FlipsPixels()
    {
        Assert.Equal(new byte[] { 2, 1, 0, 5, 4, 3 }, Small().Flipped(true, false).Pixels);
        Assert.Equal(new byte[] { 3, 4, 5, 0, 1, 2 }, Small().Flipped(false, true).Pixels);
        AssertSame(Small().Rotated(ImageRotation.UpsideDown), Small().Flipped(true, true));
        AssertSame(Small(), Small().Flipped(false, false));
    }

    /// <summary>Rotation comes first, then the flips.</summary>
    [Fact]
    public void RotatesThenFlips()
    {
        var o = new ImageOrientation { Rotation = ImageRotation.Clockwise90, FlipHorizontal = true };
        Assert.Equal(new byte[] { 0, 3, 1, 4, 2, 5 }, Small().Oriented(o).Pixels);
    }

    /// <summary>Orientation changes compose for every pair.</summary>
    [Fact]
    public void ChangesBetweenOrientationsCompose()
    {
        var v = new Point2(3, -7);
        foreach (var old in AllOrientations)
            foreach (var @new in AllOrientations)
                Assert.Equal(@new.Transform.Apply(v), @new.Change(old).Apply(old.Transform.Apply(v)));
        var o = new ImageOrientation { Rotation = ImageRotation.None, FlipHorizontal = true };
        Assert.Equal(VectorTransform.FlipHorizontal, o.Change(new ImageOrientation { Rotation = ImageRotation.None }));
    }

    /// <summary>Vector transform algebra.</summary>
    [Fact]
    public void VectorTransformAlgebra()
    {
        var t = ImageRotation.Clockwise90.Transform();
        Assert.Equal(VectorTransform.Identity, t.After(t.Inverse));
        Assert.Equal(ImageRotation.UpsideDown.Transform(), t.After(t));
        Assert.Equal(new Point2(-3, 2), VectorTransform.FlipHorizontal.Apply(new Point2(3, 2)));
        Assert.Equal(new Point2(3, -2), VectorTransform.FlipVertical.Apply(new Point2(3, 2)));
    }

    /// <summary>Default orientation is 90 degrees, no flips (Swift's init defaults).</summary>
    [Fact]
    public void DefaultOrientation()
    {
        var o = new ImageOrientation();
        Assert.Equal(ImageRotation.Clockwise90, o.Rotation);
        Assert.False(o.FlipHorizontal);
        Assert.False(o.FlipVertical);
    }

    /// <summary>The JSON is the Swift shape: rotation as an integer raw value.</summary>
    [Fact]
    public void JsonMatchesSwiftShape()
    {
        // An orientation as Swift writes it.
        const string swift = "{\"flipHorizontal\":true,\"flipVertical\":false,\"rotation\":90}";
        var o = JsonSerializer.Deserialize<ImageOrientation>(swift, SwiftJson.Options)!;
        Assert.Equal(new ImageOrientation { Rotation = ImageRotation.Clockwise90, FlipHorizontal = true }, o);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(o, SwiftJson.Options));
        Assert.Equal(90, doc.RootElement.GetProperty("rotation").GetInt32());
        Assert.True(doc.RootElement.GetProperty("flipHorizontal").GetBoolean());
        Assert.Equal(180, JsonSerializer.Deserialize<ImageRotation>("180", SwiftJson.Options) == ImageRotation.UpsideDown ? 180 : 0);
        Assert.Equal("270", JsonSerializer.Serialize(ImageRotation.Counterclockwise90, SwiftJson.Options));
    }

    /// <summary>A rotation raw value that Swift would reject fails to read.</summary>
    [Fact]
    public void UnknownRotationValueIsRejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ImageRotation>("45", SwiftJson.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ImageRotation>("\"none\"", SwiftJson.Options));
    }

    /// <summary>ToString on a transform and an orientation must not recurse through Inverse (it overflowed the stack in failure messages).</summary>
    [Fact]
    public void ToString_DoesNotRecurse()
    {
        Assert.Equal("VectorTransform { A = 0, B = -1, C = 1, D = 0 }", new VectorTransform(0, -1, 1, 0).ToString());
        Assert.Contains("VectorTransform", new ImageOrientation().ToString());
    }

    /// <summary>Two rendered stars, 480x270, centered at (200, 100) and (260, 150).</summary>
    /// <returns>The two frames.</returns>
    private static (LumaImage A, LumaImage B) TwoStars()
    {
        var s = new StarRenderer.Defocused { Width = 480, Height = 270, Center = new Point2(200, 100) };
        var a = StarRenderer.Render(s);
        var b = StarRenderer.Render(s with { Center = new Point2(260, 150) });
        return (a, b);
    }

    /// <summary>The star center of a frame; fails the test when there is none.</summary>
    /// <param name="image">The frame.</param>
    /// <returns>The center.</returns>
    private static Point2 StarCenter(LumaImage image)
    {
        var c = RingAnalyzer.Analyze(image).StarCenter;
        Assert.NotNull(c);
        return c!.Value;
    }

    /// <summary>
    /// Port of Swift vectorsTurnLikePixels: the vector between two stars, measured after rotating the image, equals
    /// the rotated vector measured before. This is what keeps rotated calibrations valid.
    /// </summary>
    /// <param name="rotation">The rotation.</param>
    [Theory]
    [InlineData(ImageRotation.None)]
    [InlineData(ImageRotation.Clockwise90)]
    [InlineData(ImageRotation.UpsideDown)]
    [InlineData(ImageRotation.Counterclockwise90)]
    public void VectorsTurnLikePixels(ImageRotation rotation)
    {
        var (a, b) = TwoStars();
        var before = StarCenter(b) - StarCenter(a);
        var after = StarCenter(b.Rotated(rotation)) - StarCenter(a.Rotated(rotation));
        Assert.True((after - rotation.Rotate(before)).Length < 0.5, $"{rotation}: {after} vs {rotation.Rotate(before)}");
    }

    /// <summary>Port of Swift vectorsFollowPixelsForEveryOrientation: the same for all 16 orientations.</summary>
    [Fact]
    public void VectorsFollowPixelsForEveryOrientation()
    {
        var (a, b) = TwoStars();
        var before = StarCenter(b) - StarCenter(a);
        foreach (var o in AllOrientations)
        {
            var after = StarCenter(b.Oriented(o)) - StarCenter(a.Oriented(o));
            Assert.True((after - o.Transform.Apply(before)).Length < 0.5, $"{o}");
        }
    }
}
