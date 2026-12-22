// windows/CollimationBuddy.Cameras.Tests/ZwoFrameTests.cs
// Purpose:
//   Regions and frame conversion of ZWO cameras, as in ZWOTests.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>Regions and frame conversion.</summary>
public class ZwoFrameTests
{
    /// <summary>Sensor sizes of real cameras.</summary>
    private static readonly (int Width, int Height)[] Sensors = { (3840, 2160), (4144, 2822), (1936, 1096), (3008, 3008) };

    /// <summary>1× uses the whole sensor, 2× its middle.</summary>
    [Fact]
    public void Regions()
    {
        Assert.Equal(new ZwoRegion(0, 0, 3840, 2160, 4), ZwoRegion.Centered(3840, 2160, 1));
        Assert.Equal(new ZwoRegion(960, 540, 1920, 1080, 2), ZwoRegion.Centered(3840, 2160, 2));
    }

    /// <summary>Only 1× and 2× exist.</summary>
    /// <param name="zoom">The zoom asked for.</param>
    /// <param name="used">The zoom used.</param>
    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(1.49, 1)]
    [InlineData(1.5, 2)]
    [InlineData(4, 2)]
    [InlineData(double.NaN, 1)]
    public void ZoomSnaps(double zoom, double used)
    {
        Assert.Equal(used, ZwoRegion.SnappedZoom(zoom));
        Assert.Equal(ZwoRegion.Centered(3840, 2160, used), ZwoRegion.Centered(3840, 2160, zoom));
    }

    /// <summary>Every region is one the SDK accepts: width a multiple of 8, height and corner even, inside the sensor.</summary>
    [Fact]
    public void RegionsAreAccepted()
    {
        foreach (var (sw, sh) in Sensors.Append((3096, 2078)).Append((1283, 965)))
            for (int i = 0; i <= 30; i++)
            {
                ZwoRegion r = ZwoRegion.Centered(sw, sh, 1 + i * 0.1);
                Assert.True(r.X % 2 == 0 && r.Y % 2 == 0 && r.Width % 8 == 0 && r.Height % 2 == 0, r.ToString());
                Assert.True(r.X >= 0 && r.Y >= 0 && r.X + r.Width <= sw && r.Y + r.Height <= sh, r.ToString());
                Assert.True(r.Width > 0 && r.Height > 0);
            }
    }

    /// <summary>Mount calibration scales with zoom, so 2× shows half the sensor in a picture of the same size.</summary>
    [Fact]
    public void TheFrameKeepsItsSize()
    {
        foreach (var (sw, sh) in Sensors)
        {
            ZwoRegion one = ZwoRegion.Centered(sw, sh, 1), two = ZwoRegion.Centered(sw, sh, 2);
            Assert.Equal((4, 2), (one.Downscale, two.Downscale));
            Assert.Equal((sw, sw), (one.Width, two.Width * 2));
            Assert.Equal(one.Width / one.Downscale, two.Width / two.Downscale);
            Assert.Equal(one.Height / one.Downscale, two.Height / two.Downscale);
        }
    }

    /// <summary>Blocks are averaged and reduced to 8 bits.</summary>
    [Fact]
    public void BlocksAreAveraged()
    {
        LumaImage image = ZwoFrameConverter.Luma(Enumerable.Repeat((ushort)0x8000, 32).ToArray(), 8, 4, 4);
        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal(new byte[] { 128, 128 }, image.Pixels);
        var half = new ushort[16];
        Array.Fill(half, (ushort)0xFFFF, 0, 8);
        Assert.Equal(new byte[] { 127 }, ZwoFrameConverter.Luma(half, 4, 4, 4).Pixels);
        Assert.Equal(new byte[] { 255 }, ZwoFrameConverter.Luma(Enumerable.Repeat((ushort)0xFFFF, 16).ToArray(), 4, 4, 4).Pixels);
    }

    /// <summary>Rows stay straight, and what does not fill a block is left out.</summary>
    [Fact]
    public void RowsStayStraight()
    {
        var raw = new ushort[10 * 6];
        for (int y = 0; y < 6; y++) raw[y * 10 + 4] = raw[y * 10 + 5] = 0xFF00; // a bright line down columns 4 and 5
        LumaImage image = ZwoFrameConverter.Luma(raw, 10, 6, 2);
        Assert.Equal((5, 3), (image.Width, image.Height));
        for (int y = 0; y < 3; y++) Assert.Equal(new byte[] { 0, 0, 255, 0, 0 }, image.Pixels.Skip(y * 5).Take(5));
        Assert.Equal((2, 1), (ZwoFrameConverter.Luma(raw, 10, 6, 4).Width, ZwoFrameConverter.Luma(raw, 10, 6, 4).Height));
    }

    /// <summary>A color sensor's 2 × 2 pattern gives an even gray, at both zooms.</summary>
    [Fact]
    public void ColorSensorsGiveGray()
    {
        var raw = new ushort[16 * 16];
        for (int i = 0; i < raw.Length; i++) raw[i] = (i / 16 % 2, i % 2) switch { (0, 0) => 40 << 8, (1, 1) => 80 << 8, _ => 100 << 8 };
        foreach (int downscale in new[] { 2, 4 }) Assert.All(ZwoFrameConverter.Luma(raw, 16, 16, downscale).Pixels, p => Assert.Equal(80, p));
    }

    /// <summary>A buffer smaller than the frame is refused.</summary>
    [Fact]
    public void AShortBufferIsRefused() => Assert.Throws<ArgumentException>(() => ZwoFrameConverter.Luma(new ushort[31], 8, 4, 4));
}
