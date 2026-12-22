// windows/CollimationBuddy.ViewModels.Tests/NightPaletteTests.cs
// Purpose:
//   Tests of the red colours used at night.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Tests of <see cref="NightPalette"/>.</summary>
public class NightPaletteTests
{
    /// <summary>White becomes the brightest red, black stays black, and a color keeps its brightness so it stays visible.</summary>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <param name="red">The red expected.</param>
    [Theory]
    [InlineData(255, 255, 255, 255)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 255, 0, 255)]
    [InlineData(0, 120, 215, 215)]
    [InlineData(255, 200, 0, 255)]
    public void KeepsTheBrightness(byte r, byte g, byte b, byte red) => Assert.Equal(red, NightPalette.Tint(new Rgba(r, g, b)).R);

    /// <summary>No color has more than 12% of its red as green or blue, and transparency is kept.</summary>
    [Fact]
    public void LetsNoOtherLightThrough()
    {
        for (int v = 0; v < 256; v++)
            foreach (Rgba color in new Rgba[] { new((byte)v, 0, 0, 7), new(0, (byte)v, 0, 7), new(0, 0, (byte)v, 7), new((byte)v, (byte)v, (byte)v, 7) })
            {
                Rgba night = NightPalette.Tint(color);
                Assert.True(night.G <= 0.12 * night.R && night.B <= 0.12 * night.R, $"{color} gave {night}");
                Assert.Equal(7, night.A);
            }
    }
}
