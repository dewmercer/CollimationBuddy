// windows/CollimationBuddy.Core.Tests/ExposureAssistantTests.cs
// Purpose:
//   Tests for ExposureAssistant.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using Xunit;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="ExposureAssistant"/>.</summary>
public class ExposureAssistantTests
{
    /// <summary>Capabilities used by every test.</summary>
    private static readonly CameraCapabilities Caps = new(
        new[] { CameraLens.Wide }, new ClosedRange(0.001, 1), new ClosedRange(50, 3200), new ClosedRange(1, 5), true);

    /// <summary>Builds a result with the given peak and quality.</summary>
    /// <param name="peak">Peak level.</param>
    /// <param name="quality">Quality flags.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Result(double peak, AnalysisQuality quality = AnalysisQuality.None) =>
        new(AnalysisMode.Coarse, quality, 10, 10, 10, peak, null, null, 0, null, null, null);

    /// <summary>A peak at the target changes nothing.</summary>
    [Fact]
    public void LeavesGoodExposureAlone() =>
        Assert.Null(ExposureAssistant.Suggest(CameraSettings.Default, Caps, Result(200)));

    /// <summary>A dim star gets a longer exposure before more ISO.</summary>
    [Fact]
    public void DimStarLengthensExposureBeforeIso()
    {
        var s = ExposureAssistant.Suggest(CameraSettings.Default, Caps, Result(60))!;
        Assert.True(s.ExposureDuration > CameraSettings.Default.ExposureDuration);
        Assert.Equal(CameraSettings.Default.Iso, s.Iso);
    }

    /// <summary>At the longest exposure the assistant raises ISO.</summary>
    [Fact]
    public void DimStarRaisesIsoAtMaxExposure()
    {
        var cur = CameraSettings.Default with { ExposureDuration = 0.25 };
        var s = ExposureAssistant.Suggest(cur, Caps, Result(60))!;
        Assert.Equal(0.25, s.ExposureDuration);
        Assert.True(s.Iso > cur.Iso);
    }

    /// <summary>A saturated star lowers ISO first.</summary>
    [Fact]
    public void SaturatedStarLowersIsoFirst()
    {
        var cur = CameraSettings.Default with { Iso = 1600 };
        var s = ExposureAssistant.Suggest(cur, Caps, Result(255, AnalysisQuality.Saturated))!;
        Assert.True(s.Iso < 1600);
        Assert.Equal(cur.ExposureDuration, s.ExposureDuration);
    }

    /// <summary>No star brightens by 1.5 (exposure first).</summary>
    [Fact]
    public void NoStarBrightensGradually()
    {
        var s = ExposureAssistant.Suggest(CameraSettings.Default, Caps, Result(0, AnalysisQuality.NoStar))!;
        Assert.Equal(CameraSettings.Default.ExposureDuration * 1.5, s.ExposureDuration, 12);
    }

    /// <summary>A change that clamps back to the current settings yields null.</summary>
    [Fact]
    public void ReturnsNullWhenClampingUndoesTheChange()
    {
        var cur = CameraSettings.Default with { ExposureDuration = 0.25, Iso = 3200 };
        Assert.Null(ExposureAssistant.Suggest(cur, Caps, Result(0, AnalysisQuality.NoStar)));
    }

    /// <summary>The default configuration matches Swift.</summary>
    [Fact]
    public void ConfigurationDefaults()
    {
        var c = new ExposureAssistant.Configuration();
        Assert.Equal(200, c.TargetPeak);
        Assert.Equal(0.15, c.Deadband);
        Assert.Equal(0.25, c.MaxExposure);
        Assert.Equal(200, c.PreferredIso);
    }
}
