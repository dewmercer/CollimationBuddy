// windows/CollimationBuddy.Core.Tests/SeeingTests.cs
// Purpose:
//   Tests for SeeingMonitor, SeeingRating and SeeingReading mirroring the Swift SeeingMonitorTests.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="SeeingMonitor"/>.</summary>
public class SeeingTests
{
    /// <summary>Fine-mode collimation threshold (Swift CollimationThresholds.fine; Guidance is ported later).</summary>
    private const double Threshold = 0.05;

    /// <summary>The Relaxed tolerance factor (Swift CollimationTolerance.relaxed.factor).</summary>
    private const double RelaxedFactor = 1.7;

    /// <summary>Deterministic SplitMix64 generator with Box-Muller Gaussians, for reproducible test data.</summary>
    private sealed class TestRng
    {
        /// <summary>Generator state; any 64-bit value.</summary>
        private ulong _state;

        /// <summary>Creates a generator.</summary>
        /// <param name="seed">Initial state; any value.</param>
        public TestRng(ulong seed) => _state = seed;

        /// <summary>Uniform sample.</summary>
        /// <returns>A value in [0, 1).</returns>
        private double NextUnit()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return ((z ^ (z >> 31)) >> 11) * (1.0 / (1UL << 53));
            }
        }

        /// <summary>Standard normal sample (Box-Muller).</summary>
        /// <returns>A normally distributed value with mean 0 and standard deviation 1.</returns>
        public double NextGaussian()
        {
            double u1 = Math.Max(NextUnit(), double.Epsilon);
            double u2 = NextUnit();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
    }

    /// <summary>Builds a fine-mode result whose error vector is <paramref name="v"/>.</summary>
    /// <param name="v">Error vector (asymmetry times unit direction).</param>
    /// <param name="quality">Quality flags.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Fine(Point2 v, AnalysisQuality quality = AnalysisQuality.None) =>
        new(AnalysisMode.Fine, quality, 100, 100, 10, 200, new Point2(50, 50), 5, 0, null,
            new FineMeasurement(new Point2(50, 50), 3, 5, 15, v.Length, Math.Atan2(v.Y, v.X), new List<double>()), null);

    /// <summary>Builds a coarse-mode result with the given shadow offset on a ring of radius 45.</summary>
    /// <param name="offset">Shadow offset, pixels.</param>
    /// <returns>The result.</returns>
    private static AnalysisResult Coarse(Point2 offset) =>
        new(AnalysisMode.Coarse, AnalysisQuality.None, 200, 160, 10, 200, new Point2(99.5, 79.5), 45, 0,
            new CoarseMeasurement(new Circle(new Point2(99.5, 79.5), 45), new Circle(new Point2(99.5, 79.5) + offset, 16),
                offset, offset.Length / 45, Math.Atan2(offset.Y, offset.X), 0.5, 0.5), null, null);

    /// <summary>Feeds fine frames at 10 fps: base plus Gaussian scatter per axis.</summary>
    /// <param name="m">The monitor.</param>
    /// <param name="count">Number of frames.</param>
    /// <param name="sigma">Scatter per axis.</param>
    /// <param name="baseAt">Base vector for frame i; default (0.03, 0.01).</param>
    private static void Feed(SeeingMonitor m, int count, double sigma, Func<int, Point2>? baseAt = null)
    {
        var rng = new TestRng(7);
        for (int i = 0; i < count; i++)
        {
            var b = baseAt?.Invoke(i) ?? new Point2(0.03, 0.01);
            m.Add(Fine(b + new Point2(rng.NextGaussian(), rng.NextGaussian()) * sigma), i / 10.0);
        }
    }

    /// <summary>The measured scatter is close to the injected sigma.</summary>
    /// <param name="sigma">Injected scatter.</param>
    [Theory]
    [InlineData(0.005)]
    [InlineData(0.02)]
    [InlineData(0.06)]
    public void EstimatesTheScatter(double sigma)
    {
        var m = new SeeingMonitor(capacity: 400);
        Feed(m, 401, sigma);
        var r = m.Reading(Threshold);
        Assert.NotNull(r);
        Assert.True(Math.Abs(r!.Scatter / sigma - 1) < 0.15, $"sigma {sigma} gave {r.Scatter}");
    }

    /// <summary>Scatter relative to the threshold gives good, fair and poor.</summary>
    /// <param name="factor">Scatter as a multiple of the threshold.</param>
    /// <param name="expected">The expected rating.</param>
    [Theory]
    [InlineData(0.3, SeeingRating.Good)]
    [InlineData(0.85, SeeingRating.Fair)]
    [InlineData(2.0, SeeingRating.Poor)]
    public void RatesAgainstTheThreshold(double factor, SeeingRating expected)
    {
        var m = new SeeingMonitor();
        Feed(m, 41, factor * Threshold);
        var r = m.Reading(Threshold);
        Assert.NotNull(r);
        Assert.True(r!.Rating == expected, $"x{factor}: ratio {r.Ratio}");
        Assert.Equal(AnalysisMode.Fine, r.Mode);
    }

    /// <summary>A relaxed threshold improves the rating.</summary>
    [Fact]
    public void ARelaxedThresholdImprovesTheRating()
    {
        var m = new SeeingMonitor();
        Feed(m, 41, 1.6 * Threshold);
        Assert.Equal(SeeingRating.Poor, m.Reading(Threshold)?.Rating);
        Assert.Equal(SeeingRating.Fair, m.Reading(Threshold * RelaxedFactor)?.Rating);
    }

    /// <summary>A steady sweep (a screw being turned) is not bad seeing.</summary>
    [Fact]
    public void TurningAScrewIsNotBadSeeing()
    {
        var m = new SeeingMonitor();
        Feed(m, 41, 0.2 * Threshold, i => new Point2(0.3 - 0.006 * i, 0.05));
        Assert.Equal(SeeingRating.Good, m.Reading(Threshold)?.Rating);
    }

    /// <summary>No reading until minimumSamples differences exist.</summary>
    [Fact]
    public void NeedsEnoughFramesFirst()
    {
        var m = new SeeingMonitor(minimumSamples: 12);
        Feed(m, 12, 0.01); // 11 differences
        Assert.Null(m.Reading(Threshold));
        m.Add(Fine(new Point2(0.03, 0.01)), 1.2);
        Assert.NotNull(m.Reading(Threshold));
    }

    /// <summary>Unusable frames are ignored and a gap breaks the comparison.</summary>
    [Fact]
    public void SkipsUnusableFramesAndGaps()
    {
        var m = new SeeingMonitor(minimumSamples: 2);
        m.Add(Fine(new Point2(0, 0)), 0);
        m.Add(Fine(new Point2(1, 1), AnalysisQuality.PoorFit), 0.1); // unusable: ignored
        m.Add(Fine(new Point2(0.01, 0)), 0.2);
        m.Add(Fine(new Point2(0.5, 0)), 5); // after a gap: not compared
        m.Add(Fine(new Point2(0.51, 0)), 5.1);
        var r = m.Reading(Threshold);
        Assert.NotNull(r);
        Assert.True(Math.Abs(r!.Scatter - 0.01 / SeeingMonitor.RayleighMedian) < 1e-9);
    }

    /// <summary>A mode change discards the history.</summary>
    [Fact]
    public void AModeChangeStartsOver()
    {
        var m = new SeeingMonitor();
        Feed(m, 41, 0.01);
        m.Add(Coarse(new Point2(1, 0)), 5);
        Assert.Null(m.Reading(Threshold));
    }

    /// <summary>The rating holds near a boundary and changes once clearly past it.</summary>
    [Fact]
    public void HysteresisHoldsTheRatingNearABoundary()
    {
        const double g = SeeingMonitor.GoodBelow, p = SeeingMonitor.PoorAbove;
        Assert.Equal(SeeingRating.Good, SeeingMonitor.Rate(g * 1.05, SeeingRating.Good));
        Assert.Equal(SeeingRating.Fair, SeeingMonitor.Rate(g * 1.2, SeeingRating.Good));
        Assert.Equal(SeeingRating.Fair, SeeingMonitor.Rate(g * 0.95, SeeingRating.Fair));
        Assert.Equal(SeeingRating.Good, SeeingMonitor.Rate(g * 0.8, SeeingRating.Fair));
        Assert.Equal(SeeingRating.Poor, SeeingMonitor.Rate(p * 0.95, SeeingRating.Poor));
        Assert.Equal(SeeingRating.Fair, SeeingMonitor.Rate(p * 0.8, SeeingRating.Poor));
        Assert.Equal(SeeingRating.Fair, SeeingMonitor.Rate(p * 1.05, SeeingRating.Fair));
        Assert.Equal(SeeingRating.Poor, SeeingMonitor.Rate(p * 1.2, SeeingRating.Fair));
        Assert.Equal(SeeingRating.Good, SeeingMonitor.Rate(0.1, SeeingRating.Poor));
        Assert.Equal(SeeingRating.Poor, SeeingMonitor.Rate(3, SeeingRating.Good));
        Assert.Equal(SeeingRating.Fair, SeeingMonitor.Rate(1, null));
    }

    /// <summary>
    /// End to end on coarse frames: a steady shadow rates good, a dancing one poor. The Swift test renders
    /// stars; StarRenderer is ported later, so the measurements are built by hand with the same jitter.
    /// </summary>
    /// <param name="shadowJitter">Per-axis shadow jitter, pixels.</param>
    /// <param name="expected">The expected rating.</param>
    [Theory]
    [InlineData(0.1, SeeingRating.Good)]
    [InlineData(2.0, SeeingRating.Poor)]
    public void RatesCoarseFrames(double shadowJitter, SeeingRating expected)
    {
        const double coarseThreshold = 0.015;
        var m = new SeeingMonitor();
        var rng = new TestRng(3);
        for (int i = 0; i < 20; i++)
            m.Add(Coarse(new Point2(3, -1) + new Point2(rng.NextGaussian(), rng.NextGaussian()) * shadowJitter), i / 10.0);
        var r = m.Reading(coarseThreshold);
        Assert.NotNull(r);
        Assert.True(r!.Rating == expected, $"jitter {shadowJitter}: ratio {r.Ratio}");
        Assert.Equal(AnalysisMode.Coarse, r.Mode);
    }

    /// <summary>Advice texts match Swift; good has none.</summary>
    [Fact]
    public void AdviceMatchesSwift()
    {
        Assert.Null(new SeeingReading(AnalysisMode.Fine, SeeingRating.Good, 0, 0).Advice);
        Assert.Equal("Fair seeing: the reading takes longer to settle.", new SeeingReading(AnalysisMode.Coarse, SeeingRating.Fair, 0, 0).Advice);
        Assert.Equal("Poor seeing: Fine mode can't settle tonight. Coarse is as close as it gets.", new SeeingReading(AnalysisMode.Fine, SeeingRating.Poor, 0, 0).Advice);
        Assert.Equal("Poor seeing: the reading wanders. Wait for steadier air, or use Relaxed.", new SeeingReading(AnalysisMode.Coarse, SeeingRating.Poor, 0, 0).Advice);
        Assert.Equal(new[] { "Good", "Fair", "Poor" }, Enum.GetValues<SeeingRating>().Select(r => r.Title()));
    }

    /// <summary>The constants hold the documented values.</summary>
    [Fact]
    public void ConstantsHaveTheDocumentedValues()
    {
        Assert.Equal(0.5, SeeingMonitor.GoodBelow);
        Assert.Equal(1.25, SeeingMonitor.PoorAbove);
        Assert.Equal(0.15, SeeingMonitor.Hysteresis);
    }

    /// <summary>The constructor rejects capacity below minimumSamples or a non-positive minimum (Swift preconditions).</summary>
    [Fact]
    public void ConstructorRejectsBadSizes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SeeingMonitor(capacity: 5, minimumSamples: 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SeeingMonitor(capacity: 5, minimumSamples: 0));
    }

    /// <summary>Zero, one, NaN and infinite inputs never throw and give no reading.</summary>
    [Fact]
    public void ToleratesEmptyAndNonFiniteInput()
    {
        var m = new SeeingMonitor(minimumSamples: 2);
        Assert.Null(m.Reading(Threshold));
        m.Add(Fine(new Point2(0.1, 0)), 0);
        Assert.Null(m.Reading(Threshold));
        m.Add(Fine(new Point2(double.NaN, 0)), 0.1);
        m.Add(Fine(new Point2(double.PositiveInfinity, 0)), 0.2);
        m.Add(Fine(new Point2(0.1, 0)), double.NaN);
        m.Add(Fine(new Point2(0.1, 0)), double.PositiveInfinity);
        Assert.Null(m.Reading(Threshold));
        m.Add(Fine(new Point2(0.11, 0)), 0.3);
        m.Add(Fine(new Point2(0.12, 0)), 0.4);
        Assert.NotNull(m.Reading(Threshold));
        Assert.Null(m.Reading(0));
        Assert.Null(m.Reading(double.NaN));
        Assert.Null(m.Reading(-1));
    }

    /// <summary>Reset forgets everything, including the remembered rating.</summary>
    [Fact]
    public void ResetForgetsEverything()
    {
        var m = new SeeingMonitor();
        Feed(m, 41, 0.01);
        Assert.NotNull(m.Reading(Threshold));
        m.Reset();
        Assert.Null(m.Reading(Threshold));
    }

    /// <summary>A reading serialises with the Swift shape and reads back.</summary>
    [Fact]
    public void ReadingJsonRoundTrips()
    {
        var r = new SeeingReading(AnalysisMode.Fine, SeeingRating.Fair, 0.02, 0.4);
        string json = JsonSerializer.Serialize(r, SwiftJson.Options);
        Assert.Equal("{\"mode\":\"fine\",\"rating\":\"fair\",\"scatter\":0.02,\"ratio\":0.4}", json);
        Assert.Equal(r, JsonSerializer.Deserialize<SeeingReading>(json, SwiftJson.Options));
    }
}
