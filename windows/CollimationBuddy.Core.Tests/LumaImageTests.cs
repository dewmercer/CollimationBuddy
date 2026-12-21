// windows/CollimationBuddy.Core.Tests/LumaImageTests.cs
// Purpose:
//   Tests for LumaImage (construction, sampling, histogram, downscale) and the geometry helpers.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="LumaImage"/>, <see cref="Angles"/> and <see cref="Point2"/>.</summary>
public class LumaImageTests
{
    /// <summary>A pixel array whose length does not match width * height is rejected.</summary>
    [Fact]
    public void Constructor_RejectsWrongPixelCount()
    {
        Assert.Throws<ArgumentException>(() => new LumaImage(3, 2, new byte[5]));
    }

    /// <summary>Non-positive dimensions are rejected.</summary>
    [Fact]
    public void Constructor_RejectsNonPositiveSize()
    {
        Assert.Throws<ArgumentException>(() => new LumaImage(0, 2));
        Assert.Throws<ArgumentException>(() => new LumaImage(2, -1));
    }

    /// <summary>Sampling outside the image returns null.</summary>
    [Fact]
    public void Sample_ReturnsNullOutside()
    {
        var image = new LumaImage(4, 4);
        Assert.Null(image.Sample(-0.1, 0));
        Assert.Null(image.Sample(3.1, 0));
    }

    /// <summary>Bilinear interpolation of a 2x2 image.</summary>
    [Fact]
    public void Sample_InterpolatesBilinearly()
    {
        var image = new LumaImage(2, 2, new byte[] { 0, 100, 100, 200 });
        Assert.Equal(100.0, image.Sample(0.5, 0.5));
        Assert.Equal(100.0, image.Sample(1, 0));
    }

    /// <summary>A one-pixel-wide image can be sampled without indexing out of range.</summary>
    [Fact]
    public void Sample_HandlesSinglePixelImage()
    {
        var image = new LumaImage(1, 1, 42);
        Assert.Equal(42.0, image.Sample(0, 0));
    }

    /// <summary>Downscaling averages each box with integer division.</summary>
    [Fact]
    public void Downscaled_AveragesBoxes()
    {
        var image = new LumaImage(4, 2, new byte[] { 1, 2, 10, 20, 3, 4, 30, 41 });
        var small = image.Downscaled(2);
        Assert.Equal(2, small.Width);
        Assert.Equal(1, small.Height);
        Assert.Equal(new byte[] { 2, 25 }, small.Pixels);
    }

    /// <summary>A factor of 1 or less returns an equal image that shares no pixels with the original.</summary>
    /// <param name="factor">The factor: 1, 0 or negative (Swift returns the unchanged image for all of them).</param>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-3)]
    public void Downscaled_Factor1_ReturnsIndependentCopy(int factor)
    {
        var image = new LumaImage(3, 2, new byte[] { 1, 2, 3, 4, 5, 6 });
        var copy = image.Downscaled(factor);
        Assert.NotSame(image, copy);
        Assert.NotSame(image.Pixels, copy.Pixels);
        Assert.Equal(image.Width, copy.Width);
        Assert.Equal(image.Height, copy.Height);
        Assert.Equal(image.Pixels, copy.Pixels);
        copy[0, 0] = 99;
        Assert.Equal(1, image[0, 0]);
    }

    /// <summary>Row padding is dropped when copying a padded plane.</summary>
    [Fact]
    public void FromPadded_DropsRowPadding()
    {
        byte[] data = { 1, 2, 99, 99, 3, 4, 99, 99 };
        var image = LumaImage.FromPadded(2, 2, 4, data);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, image.Pixels);
        Assert.Throws<ArgumentException>(() => LumaImage.FromPadded(2, 2, 1, data));
        Assert.Throws<ArgumentException>(() => LumaImage.FromPadded(2, 2, 4, new byte[5]));
    }

    /// <summary>The histogram counts every pixel exactly once.</summary>
    [Fact]
    public void Histogram_CountsEveryPixel()
    {
        var image = new LumaImage(3, 2, new byte[] { 0, 0, 5, 255, 5, 5 });
        var h = image.Histogram();
        Assert.Equal(256, h.Length);
        Assert.Equal(6, h.Sum());
        Assert.Equal(3, h[5]);
    }

    /// <summary>The angle difference wraps into (-pi, pi].</summary>
    [Fact]
    public void Angle_Difference_WrapsToHalfOpenRange()
    {
        Assert.Equal(6.0 - 2 * Math.PI, Angles.Difference(3.0, -3.0), 1e-12);
        Assert.Equal(Math.PI, Angles.Difference(Math.PI, 0));
        Assert.Equal(Math.PI, Angles.Difference(-Math.PI, 0));
        Assert.Equal(0.0, Angles.Difference(Math.PI, -Math.PI)); // 2 pi wraps to 0, as in Swift
        Assert.Equal(-0.1, Angles.Difference(0.1, 0.2), 1e-12);
    }

    /// <summary>With y pointing down, positive y is a positive (clockwise on screen) angle.</summary>
    [Fact]
    public void Point2_AngleIsClockwiseOnScreen()
    {
        Assert.Equal(Math.PI / 2, new Point2(0, 1).Angle);
    }

    /// <summary>Median and MAD behave as in Swift.</summary>
    [Fact]
    public void Stats_MedianAndMad()
    {
        Assert.Equal(2.5, Stats.Median(new double[] { 4, 1, 3, 2 }));
        Assert.Equal(3.0, Stats.Median(new double[] { 5, 1, 3 }));
        Assert.Equal(1.0, Stats.Mad(new double[] { 1, 2, 3, 4, 100 }, 3));
        Assert.Throws<ArgumentException>(() => Stats.Median(Array.Empty<double>()));
    }
}
