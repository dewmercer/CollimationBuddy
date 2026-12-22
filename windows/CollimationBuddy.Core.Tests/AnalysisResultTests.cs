// windows/CollimationBuddy.Core.Tests/AnalysisResultTests.cs
// Purpose:
//   Tests for the analysis result types: usability rules, frame-centre offset and the JSON contract.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;
using Xunit;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="AnalysisResult"/> and its JSON mapping.</summary>
public class AnalysisResultTests
{
    /// <summary>JSON produced by the Swift encoder, used verbatim as the contract.</summary>
    private const string SwiftJson =
        "{\"mode\":\"coarse\",\"quality\":2,\"imageWidth\":320,\"imageHeight\":240,\"background\":12.5,\"peak\":200,\"saturatedFraction\":0.01,\"coarse\":{\"outer\":{\"center\":{\"x\":160,\"y\":120},\"radius\":60},\"inner\":{\"center\":{\"x\":161,\"y\":120},\"radius\":22},\"offset\":{\"x\":1,\"y\":0},\"normalizedError\":0.0166,\"thinnestAngle\":0,\"outerRMS\":0.4,\"innerRMS\":0.5}}";

    /// <summary>Builds a coarse measurement with arbitrary values.</summary>
    /// <returns>A coarse measurement.</returns>
    private static CoarseMeasurement Coarse() => new(
        new Circle(new Point2(10, 10), 5), new Circle(new Point2(11, 10), 2),
        new Point2(1, 0), 0.2, 0, 0.1, 0.1);

    /// <summary>Builds a fine measurement with arbitrary values.</summary>
    /// <returns>A fine measurement.</returns>
    private static FineMeasurement Fine() => new(new Point2(5, 5), 2, 4, 8, 0.1, 0, new[] { 1.0, 2.0 });

    /// <summary>Builds a result with the given mode, quality and measurements.</summary>
    /// <param name="mode">Analysis mode.</param>
    /// <param name="q">Quality flags.</param>
    /// <param name="c">Coarse measurement or null.</param>
    /// <param name="f">Fine measurement or null.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Make(AnalysisMode mode, AnalysisQuality q, CoarseMeasurement? c, FineMeasurement? f) =>
        new(mode, q, 640, 480, 0, 1, null, null, 0, c, f, null);

    /// <summary>A blocking flag makes the result unusable.</summary>
    [Fact]
    public void IsUsable_FalseWhenBlockingFlagSet() =>
        Assert.False(Make(AnalysisMode.Coarse, AnalysisQuality.PoorFit, Coarse(), null).IsUsable);

    /// <summary>Coarse mode without a coarse measurement is unusable.</summary>
    [Fact]
    public void IsUsable_FalseWhenCoarseMissing() =>
        Assert.False(Make(AnalysisMode.Coarse, AnalysisQuality.None, null, Fine()).IsUsable);

    /// <summary>A clean coarse result is usable; non-blocking flags do not matter.</summary>
    [Fact]
    public void IsUsable_TrueForCleanCoarse()
    {
        Assert.True(Make(AnalysisMode.Coarse, AnalysisQuality.None, Coarse(), null).IsUsable);
        Assert.True(Make(AnalysisMode.Coarse, AnalysisQuality.Saturated | AnalysisQuality.NearEdge, Coarse(), null).IsUsable);
    }

    /// <summary>Fine mode looks at the fine measurement.</summary>
    [Fact]
    public void IsUsable_UsesFineInFineMode()
    {
        Assert.True(Make(AnalysisMode.Fine, AnalysisQuality.None, null, Fine()).IsUsable);
        Assert.False(Make(AnalysisMode.Fine, AnalysisQuality.None, Coarse(), null).IsUsable);
    }

    /// <summary>The frame centre is ((w-1)/2, (h-1)/2).</summary>
    [Fact]
    public void StarOffsetFromFrameCenter_IsRelativeToImageCentre()
    {
        var r = Make(AnalysisMode.Coarse, AnalysisQuality.None, null, null) with { StarCenter = new Point2(319.5, 239.5) };
        Assert.Equal(new Point2(0, 0), r.StarOffsetFromFrameCenter);
        Assert.Null(Make(AnalysisMode.Coarse, AnalysisQuality.None, null, null).StarOffsetFromFrameCenter);
    }

    /// <summary>The Swift encoder's output parses into the C# types.</summary>
    [Fact]
    public void Json_ParsesSwiftEncoding()
    {
        var r = JsonSerializer.Deserialize<AnalysisResult>(SwiftJson, AnalysisResultJson.Options)!;
        Assert.Equal(AnalysisMode.Coarse, r.Mode);
        Assert.Equal(AnalysisQuality.Saturated, r.Quality);
        Assert.Equal(320, r.ImageWidth);
        Assert.Equal(1, r.Coarse!.Offset.X);
        Assert.Equal(22, r.Coarse.Inner.Radius);
        Assert.Equal(0.4, r.Coarse.OuterRms);
        Assert.Equal(0.5, r.Coarse.InnerRms);
        Assert.Null(r.StarCenter);
        Assert.Null(r.Fine);
    }

    /// <summary>Serialising and reading back preserves the result, and uses the Swift key names.</summary>
    [Fact]
    public void Json_RoundTrips()
    {
        var r = Make(AnalysisMode.Fine, AnalysisQuality.NearEdge, null, Fine()) with { StarCenter = new Point2(1, 2) };
        string json = JsonSerializer.Serialize(r, AnalysisResultJson.Options);
        Assert.Contains("\"mode\":\"fine\"", json);
        Assert.Contains("\"quality\":4", json);
        Assert.Contains("\"starCenter\":{\"x\":1,\"y\":2}", json);
        var back = JsonSerializer.Deserialize<AnalysisResult>(json, AnalysisResultJson.Options)!;
        Assert.Equal(r.Fine!.SectorProfile, back.Fine!.SectorProfile);
        Assert.Equal(r with { Fine = null }, back with { Fine = null });
        Assert.Equal(r.Fine with { SectorProfile = Array.Empty<double>() }, back.Fine with { SectorProfile = Array.Empty<double>() });
    }

    /// <summary>Optional keys may be left out: they read as null.</summary>
    [Fact]
    public void AnalysisResult_MissingOptionalKeys_AreNull()
    {
        var r = JsonSerializer.Deserialize<AnalysisResult>(SwiftJson, AnalysisResultJson.Options)!;
        Assert.Null(r.StarCenter);
        Assert.Null(r.StarRadius);
        Assert.Null(r.Fine);
        Assert.Null(r.HalfFluxRadius);
        Assert.Null(r.StarOffsetFromFrameCenter);
    }

    /// <summary>Keys the type does not know are ignored, as Swift's Codable ignores them.</summary>
    [Fact]
    public void AnalysisResult_ExtraKeys_AreIgnored()
    {
        string json = SwiftJson.Replace("{\"mode\"", "{\"futureKey\":{\"a\":[1,2]},\"mode\"");
        var r = JsonSerializer.Deserialize<AnalysisResult>(json, AnalysisResultJson.Options)!;
        Assert.Equal(AnalysisMode.Coarse, r.Mode);
        Assert.Equal(320, r.ImageWidth);
    }

    /// <summary>A fine result from the Swift fixtures keeps its sector profile and optional fields.</summary>
    [Fact]
    public void AnalysisResult_FineSample_ReadsSectorProfile()
    {
        // A fine result as Swift writes it.
        const string json =
            "{\"background\":12,\"fine\":{\"annulusInner\":7.2,\"annulusOuter\":24,\"asymmetry\":0.0032313248306168026,"
            + "\"asymmetryAngle\":-0.4665997363564921,\"coreCenter\":{\"x\":159.49276560562217,\"y\":159.50041339396444},"
            + "\"coreRadius\":3,\"sectorProfile\":[26.06382978723404,25.266666666666666,25.5]},"
            + "\"halfFluxRadius\":6.747222222222222,\"imageHeight\":320,\"imageWidth\":320,\"mode\":\"fine\",\"peak\":53,"
            + "\"quality\":0,\"saturatedFraction\":0,\"starCenter\":{\"x\":159.49276560562217,\"y\":159.50041339396444},\"starRadius\":3}";
        var r = JsonSerializer.Deserialize<AnalysisResult>(json, AnalysisResultJson.Options)!;
        Assert.Equal(AnalysisMode.Fine, r.Mode);
        Assert.Equal(new[] { 26.06382978723404, 25.266666666666666, 25.5 }, r.Fine!.SectorProfile);
        Assert.Equal(6.747222222222222, r.HalfFluxRadius);
        Assert.Equal(3, r.StarRadius);
        Assert.Equal(159.49276560562217, r.StarCenter!.Value.X);
        Assert.True(r.IsUsable);
    }

    /// <summary>Swift's Codable rejects a missing required key; so must the C# reader (a JsonException, or an ArgumentNullException for a missing or null list).</summary>
    /// <param name="json">A document that lacks or nulls a required value.</param>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"mode\":\"coarse\"}")]
    [InlineData("{\"mode\":\"coarse\",\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0}")]
    [InlineData("{\"mode\":null,\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0,\"saturatedFraction\":0}")]
    [InlineData("{\"mode\":\"fine\",\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0,\"saturatedFraction\":0,\"starCenter\":{\"x\":1}}")]
    [InlineData("{\"mode\":\"fine\",\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0,\"saturatedFraction\":0,\"fine\":{\"coreCenter\":{\"x\":1,\"y\":1},\"coreRadius\":1,\"annulusInner\":1,\"annulusOuter\":2,\"asymmetry\":0,\"asymmetryAngle\":0}}")]
    [InlineData("{\"mode\":\"fine\",\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0,\"saturatedFraction\":0,\"fine\":{\"coreCenter\":{\"x\":1,\"y\":1},\"coreRadius\":1,\"annulusInner\":1,\"annulusOuter\":2,\"asymmetry\":0,\"asymmetryAngle\":0,\"sectorProfile\":null}}")]
    [InlineData("{\"mode\":\"coarse\",\"quality\":0,\"imageWidth\":1,\"imageHeight\":1,\"background\":0,\"peak\":0,\"saturatedFraction\":0,\"coarse\":{\"outer\":{\"center\":{\"x\":1,\"y\":1}}}}")]
    public void AnalysisResult_MissingRequiredKeys_AreRejected(string json) =>
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<AnalysisResult>(json, AnalysisResultJson.Options));
}
