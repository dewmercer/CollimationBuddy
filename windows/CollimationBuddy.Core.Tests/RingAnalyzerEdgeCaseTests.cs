// windows/CollimationBuddy.Core.Tests/RingAnalyzerEdgeCaseTests.cs
// Purpose:
//   Edge cases of RingAnalyzer: frames without a star, tiny images, saturated frames and a star
//   at the frame edge must give flagged results, never exceptions.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using Xunit;

namespace CollimationBuddy.Core.Tests;

/// <summary>Edge-case tests for <see cref="RingAnalyzer"/>.</summary>
public class RingAnalyzerEdgeCaseTests
{
    /// <summary>Both analysis modes, as theory data.</summary>
    public static IEnumerable<object[]> Modes => new[]
    {
        new object[] { AnalysisMode.Coarse },
        new object[] { AnalysisMode.Fine },
    };

    /// <summary>A flat grey frame has no star in either mode.</summary>
    /// <param name="mode">The analysis mode.</param>
    [Theory]
    [MemberData(nameof(Modes))]
    public void FlatFrame_IsNoStar_BothModes(AnalysisMode mode)
    {
        var r = RingAnalyzer.Analyze(new LumaImage(64, 64, 12), mode);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.NoStar));
        Assert.False(r.IsUsable);
        Assert.Equal(mode, r.Mode);
    }

    /// <summary>An all-black frame has no star in either mode.</summary>
    /// <param name="mode">The analysis mode.</param>
    [Theory]
    [MemberData(nameof(Modes))]
    public void AllBlackFrame_IsNoStar(AnalysisMode mode)
    {
        var r = RingAnalyzer.Analyze(new LumaImage(64, 64, 0), mode);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.NoStar));
        Assert.False(r.IsUsable);
    }

    /// <summary>Very small images give a NoStar result without throwing, in both modes.</summary>
    /// <param name="width">Image width.</param>
    /// <param name="height">Image height.</param>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(5, 2)]
    public void TinyImages_DoNotThrow(int width, int height)
    {
        foreach (var mode in new[] { AnalysisMode.Coarse, AnalysisMode.Fine })
        {
            var r = RingAnalyzer.Analyze(new LumaImage(width, height, 12), mode);
            Assert.True(r.Quality.HasFlag(AnalysisQuality.NoStar), $"{width}x{height} {mode}");
            Assert.False(r.IsUsable);
        }
    }

    /// <summary>Tiny images with a bright pixel in the middle do not throw or index out of range.</summary>
    /// <param name="width">Image width.</param>
    /// <param name="height">Image height.</param>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(5, 2)]
    [InlineData(2, 5)]
    [InlineData(9, 9)]
    public void TinyImagesWithBrightPixel_DoNotThrow(int width, int height)
    {
        var img = new LumaImage(width, height, 0);
        img[width / 2, height / 2] = 255;
        foreach (var mode in new[] { AnalysisMode.Coarse, AnalysisMode.Fine })
        {
            var r = RingAnalyzer.Analyze(img, mode);
            Assert.False(r.IsUsable, $"{width}x{height} {mode}");
        }
    }

    /// <summary>
    /// A frame that is 255 everywhere has no contrast, so (like the Swift analyser) it is NoStar in
    /// both modes; it must not throw or divide by zero.
    /// </summary>
    /// <param name="mode">The analysis mode.</param>
    [Theory]
    [MemberData(nameof(Modes))]
    public void FullySaturatedFrame_IsNoStarWithoutThrowing(AnalysisMode mode)
    {
        var r = RingAnalyzer.Analyze(new LumaImage(64, 64, 255), mode);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.NoStar));
        Assert.True(double.IsFinite(r.SaturatedFraction));
        Assert.False(r.Quality.HasFlag(AnalysisQuality.Saturated));
        Assert.Equal(0, r.SaturatedFraction);
    }

    /// <summary>
    /// Single-row and single-column frames holding a 255 pixel are NoStar in both modes; this pins
    /// the Swift analyser's empty-border behaviour.
    /// </summary>
    /// <param name="width">Image width.</param>
    /// <param name="height">Image height.</param>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 5)]
    [InlineData(5, 1)]
    public void ThinFramesWithBrightPixel_AreNoStar(int width, int height)
    {
        var img = new LumaImage(width, height, 0);
        img[width / 2, height / 2] = 255;
        foreach (var mode in new[] { AnalysisMode.Coarse, AnalysisMode.Fine })
        {
            var r = RingAnalyzer.Analyze(img, mode);
            Assert.True(r.Quality.HasFlag(AnalysisQuality.NoStar), $"{width}x{height} {mode}");
        }
    }

    /// <summary>
    /// Otsu sums must be 64-bit as in Swift: a hand-built histogram of 3e9 counts overflows 32-bit
    /// totals but must still split between the two populated bins.
    /// </summary>
    [Fact]
    public void Threshold_HandlesHistogramTotalsBeyondInt32()
    {
        var hist = new int[256];
        hist[60] = 1_500_000_000;
        hist[150] = 1_500_000_000;
        double t = RingAnalyzer.Threshold(new RingAnalyzer.Levels(10, 200, hist));
        Assert.Equal(60.5, t);
    }

    /// <summary>A star whose whole disk is clipped at 255 is flagged Saturated in both modes.</summary>
    /// <param name="mode">The analysis mode.</param>
    [Theory]
    [MemberData(nameof(Modes))]
    public void FullySaturatedStar_FlagsSaturated(AnalysisMode mode)
    {
        var img = new LumaImage(64, 64, 12);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
                if ((x - 32) * (x - 32) + (y - 32) * (y - 32) <= 12 * 12) img[x, y] = 255;
        var r = RingAnalyzer.Analyze(img, mode);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.Saturated));
        Assert.Equal(1.0, r.SaturatedFraction);
    }

    /// <summary>The near-edge parity frame is flagged NearEdge and still measured.</summary>
    [Fact]
    public void StarAtEdge_FlagsNearEdge()
    {
        var img = Pgm.Load(Path.Combine(AppContext.BaseDirectory, "Parity", "inputs", "coarse-near-edge.pgm"));
        var r = RingAnalyzer.Analyze(img, AnalysisMode.Coarse);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.NearEdge));
        Assert.NotNull(r.Coarse);
    }

    /// <summary>
    /// A near-focus star whose centre is within 4 px of the border is flagged NearEdge and not usable,
    /// as the Swift fine analyser does (it needs more than 4 px of room around the core).
    /// </summary>
    [Fact]
    public void Analyze_FineMode_StarAtEdge_FlagsNearEdge()
    {
        var img = StarRenderer.Render(new StarRenderer.NearFocus { Center = new Point2(3, 160) });
        var r = RingAnalyzer.Analyze(img, AnalysisMode.Fine);
        Assert.True(r.Quality.HasFlag(AnalysisQuality.NearEdge));
        Assert.False(r.IsUsable);
        // This star is close enough to the border that the fine analyser's "maxR > 4" room check fails (the centroid is
        // pulled inward by the clipped Gaussian but stays within 4 px of the border). That check returns before any
        // measurement, so Fine stays null and PoorFit is not set; without it the analysis would go on and end in
        // PoorFit. The test pins that guard path, not the flag for a component that touches the edge.
        Assert.Null(r.Fine);
        Assert.False(r.Quality.HasFlag(AnalysisQuality.PoorFit));
        Assert.Equal(AnalysisMode.Fine, r.Mode);
    }
}
