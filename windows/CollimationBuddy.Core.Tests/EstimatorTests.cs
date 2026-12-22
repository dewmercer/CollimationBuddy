// windows/CollimationBuddy.Core.Tests/EstimatorTests.cs
// Purpose:
//   Tests for RollingEstimator and FocusTracker.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using Xunit;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="RollingEstimator"/>, <see cref="FocusTracker"/> and <see cref="FocusReading"/>.</summary>
public class EstimatorTests
{
    /// <summary>Builds a usable coarse result with the given shadow offset and outer radius.</summary>
    /// <param name="offset">Shadow offset.</param>
    /// <param name="radius">Outer radius.</param>
    /// <param name="quality">Quality flags.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Coarse(Point2 offset, double radius = 120, AnalysisQuality quality = AnalysisQuality.None) =>
        new(AnalysisMode.Coarse, quality, 640, 480, 10, 200, null, null, 0,
            new CoarseMeasurement(new Circle(new Point2(320, 240), radius), new Circle(new Point2(320, 240) + offset, radius / 3),
                offset, offset.Length / radius, 0, 0.1, 0.1), null, null);

    /// <summary>Builds a usable fine result.</summary>
    /// <param name="asymmetry">Ring asymmetry.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Fine(double asymmetry = 0.1) =>
        new(AnalysisMode.Fine, AnalysisQuality.None, 640, 480, 10, 200, null, null, 0, null,
            new FineMeasurement(new Point2(320, 240), 3, 8, 20, asymmetry, 0, new[] { 1.0 }), null);

    /// <summary>One bad frame among nine does not move the median.</summary>
    [Fact]
    public void Rolling_MedianRejectsSeeingSpikes()
    {
        var est = new RollingEstimator(9);
        for (int k = 0; k < 9; k++) est.Add(Coarse(k == 4 ? new Point2(15, 0) : new Point2(3, 0)));
        var e = est.Current!;
        Assert.Equal(9, e.SampleCount);
        Assert.True(Math.Abs(e.Vector.X - 3) < 0.3);
        Assert.True(Math.Abs(e.Error - 3.0 / 120) < 0.003);
        Assert.True(e.Confidence > 0.5);
    }

    /// <summary>Unusable results are ignored; a mode change starts over.</summary>
    [Fact]
    public void Rolling_IgnoresUnusableAndResetsOnModeChange()
    {
        var est = new RollingEstimator(5);
        est.Add(Coarse(new Point2(3, 0), quality: AnalysisQuality.NoStar));
        Assert.Null(est.Current);
        est.Add(Coarse(new Point2(3, 0)));
        Assert.Equal(AnalysisMode.Coarse, est.Current!.Mode);
        est.Add(Fine());
        var e = est.Current!;
        Assert.Equal(AnalysisMode.Fine, e.Mode);
        Assert.Equal(1, e.SampleCount);
    }

    /// <summary>A few bad frames are only seeing; a full window of them means the star is gone.</summary>
    [Fact]
    public void Rolling_ALostStarClearsTheEstimate()
    {
        var est = new RollingEstimator(5);
        // Adds this many frames without a star.
        void Lose(int frames)
        {
            for (int i = 0; i < frames; i++) est.Add(Coarse(default, quality: AnalysisQuality.NoStar));
        }
        for (int i = 0; i < 5; i++) est.Add(Coarse(new Point2(3, 0)));
        Lose(4);
        Assert.Equal(5, est.Current!.SampleCount);
        est.Add(Coarse(new Point2(3, 0))); // the count of bad frames starts over
        Lose(4);
        Assert.NotNull(est.Current);
        Lose(1);
        Assert.Null(est.Current);
    }

    /// <summary>Only the newest capacity samples count.</summary>
    [Fact]
    public void Rolling_KeepsOnlyCapacitySamples()
    {
        var est = new RollingEstimator(3);
        for (int i = 0; i < 10; i++) est.Add(Coarse(new Point2(i, 0)));
        Assert.Equal(3, est.Current!.SampleCount);
        Assert.Equal(8, est.Current!.Vector.X);
    }

    /// <summary>A single sample uses the nominal spread scale for confidence.</summary>
    [Fact]
    public void Rolling_SingleSampleConfidenceUsesSpreadScale()
    {
        var est = new RollingEstimator(15);
        est.Add(Coarse(new Point2(3, 0)));
        // spread == spreadScale -> 1/(1+1) * 1/15
        Assert.True(Math.Abs(est.Current!.Confidence - 0.5 / 15) < 1e-12);
    }

    /// <summary>Fine samples use asymmetry along its direction.</summary>
    [Fact]
    public void Rolling_FineUsesAsymmetryVector()
    {
        var est = new RollingEstimator();
        est.Add(Fine(0.2));
        var e = est.Current!;
        Assert.Equal(0.2, e.Vector.X, 12);
        Assert.Equal(0.2, e.Error, 12);
        Assert.Equal(3, e.Radius);
    }

    /// <summary>Reset forgets everything; a bad capacity throws.</summary>
    [Fact]
    public void Rolling_ResetAndCapacity()
    {
        var est = new RollingEstimator(5);
        est.Add(Coarse(new Point2(3, 0)));
        est.Reset();
        Assert.Null(est.Current);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RollingEstimator(0));
    }

    /// <summary>No samples and one sample (focus) give null where Swift does.</summary>
    [Fact]
    public void Estimators_EmptyAndSingleSample_ReturnNull()
    {
        Assert.Null(new RollingEstimator().Current);
        var t = new FocusTracker();
        Assert.Null(t.Reading);
        t.Add(4);
        Assert.Null(t.Reading);
        t.Add(4);
        Assert.Null(t.Reading);
        t.Add(4);
        Assert.NotNull(t.Reading);
    }

    /// <summary>NaN and infinite values are skipped without exception.</summary>
    [Fact]
    public void Estimators_IgnoreNonFiniteSamples()
    {
        var est = new RollingEstimator();
        est.Add(Coarse(new Point2(double.NaN, 0)));
        est.Add(Coarse(new Point2(double.PositiveInfinity, 0)));
        Assert.Null(est.Current);
        est.Add(Coarse(new Point2(3, 0)));
        Assert.Equal(1, est.Current!.SampleCount);

        var t = new FocusTracker();
        foreach (double v in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity }) t.Add(v);
        Assert.Null(t.Reading);
        foreach (double v in new[] { 5.0, 5.0, double.NaN, 5.0 }) t.Add(v);
        Assert.Equal(5, t.Reading!.Current);
    }

    /// <summary>The tracker smooths outliers and remembers the best focus.</summary>
    [Fact]
    public void Focus_TrackerSmoothsAndRemembersBest()
    {
        var t = new FocusTracker();
        Assert.Null(t.Reading);
        foreach (double v in new[] { 6.0, 5.0, 40.0, 4.0, 4.2 }) t.Add(v);
        var r = t.Reading!;
        Assert.Equal(5.0, r.Current);
        Assert.Equal(5.0, r.Best);
        foreach (double v in new[] { 3.0, 3.0, 3.0, 3.0, 3.0 }) t.Add(v);
        Assert.Equal(3.0, t.Reading!.Best);
        foreach (double v in new[] { 6.0, 6.0, 6.0, 6.0, 6.0 }) t.Add(v);
        Assert.Equal(6.0, t.Reading!.Current);
        Assert.Equal(3.0, t.Reading!.Best);
        Assert.Equal(0.5, t.Reading!.Quality);
        t.Reset();
        Assert.Null(t.Reading);
    }

    /// <summary>History is capped and the reading compares by value.</summary>
    [Fact]
    public void Focus_HistoryCappedAndReadingEquatable()
    {
        var t = new FocusTracker();
        for (int i = 0; i < 100; i++) t.Add(4);
        Assert.Equal(60, t.Reading!.History.Count);
        Assert.Equal(new FocusReading(2, 1, new[] { 1.0, 2.0 }), new FocusReading(2, 1, new[] { 1.0, 2.0 }));
        Assert.Equal(0, new FocusReading(0, 1, Array.Empty<double>()).Quality);
    }

    /// <summary>The reading JSON has only the Swift keys; literal from real Swift output.</summary>
    [Fact]
    public void Focus_ReadingJsonMatchesSwift()
    {
        var r = System.Text.Json.JsonSerializer.Deserialize<FocusReading>("{\"best\":2,\"history\":[3,2.5],\"current\":3}", SwiftJson.Options)!;
        Assert.Equal(new FocusReading(3, 2, new[] { 3.0, 2.5 }), r);
        var keys = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(r, SwiftJson.Options))!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal);
        Assert.Equal(new[] { "best", "current", "history" }, keys);
    }
}
