// windows/CollimationBuddy.Core.Tests/CircleFitTests.cs
// Purpose:
//   Tests for CircleFit (Kasa fit, geometric refinement, robust fit) mirroring the Swift CircleFitTests.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="CircleFit"/>.</summary>
public class CircleFitTests
{
    /// <summary>Deterministic SplitMix64 generator with Box-Muller Gaussians, for reproducible test data.</summary>
    private sealed class TestRng
    {
        /// <summary>Generator state; any 64-bit value.</summary>
        private ulong _state;

        /// <summary>Creates a generator.</summary>
        /// <param name="seed">Initial state; any value.</param>
        public TestRng(ulong seed) => _state = seed;

        /// <summary>Next 64 random bits.</summary>
        /// <returns>A pseudo-random 64-bit value.</returns>
        public ulong Next()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        /// <summary>Uniform sample.</summary>
        /// <returns>A value in [0, 1).</returns>
        private double NextUnit() => (Next() >> 11) * (1.0 / (1UL << 53));

        /// <summary>Standard normal sample (Box-Muller).</summary>
        /// <returns>A normally distributed value with mean 0 and standard deviation 1.</returns>
        public double NextGaussian()
        {
            double u1 = Math.Max(NextUnit(), double.Epsilon);
            double u2 = NextUnit();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
    }

    /// <summary>Kasa recovers an exact circle to 1e-9.</summary>
    [Fact]
    public void Kasa_RecoversExactCircle()
    {
        var pts = Enumerable.Range(0, 36).Select(k =>
        {
            double a = k * Math.PI / 18;
            return new Point2(50 + 20 * Math.Cos(a), -30 + 20 * Math.Sin(a));
        }).ToArray();
        var c = CircleFit.Kasa(pts);
        Assert.NotNull(c);
        Assert.True(Math.Abs(c.Value.Center.X - 50) < 1e-9);
        Assert.True(Math.Abs(c.Value.Center.Y + 30) < 1e-9);
        Assert.True(Math.Abs(c.Value.Radius - 20) < 1e-9);
    }

    /// <summary>The robust fit ignores 10% gross outliers.</summary>
    [Fact]
    public void Robust_FitIgnoresOutliers()
    {
        var rng = new TestRng(7);
        var pts = Enumerable.Range(0, 180).Select(k =>
        {
            double a = k * 2 * Math.PI / 180;
            double r = 100 + 0.3 * rng.NextGaussian();
            return new Point2(200 + r * Math.Cos(a), 150 + r * Math.Sin(a));
        }).ToArray();
        for (int k = 0; k < 180; k += 10) pts[k] = pts[k] * 0.7;
        var fit = CircleFit.Robust(pts);
        Assert.NotNull(fit);
        Assert.True(fit.Value.Circle.Center.DistanceTo(new Point2(200, 150)) < 0.15);
        Assert.True(Math.Abs(fit.Value.Circle.Radius - 100) < 0.15);
        Assert.True(fit.Value.InlierCount <= 162);
    }

    /// <summary>Fewer than three points gives null.</summary>
    [Fact]
    public void Kasa_ReturnsNullForTwoPoints()
    {
        Assert.Null(CircleFit.Kasa(new[] { new Point2(0, 0), new Point2(1, 1) }));
    }

    /// <summary>Collinear points give null.</summary>
    [Fact]
    public void Kasa_ReturnsNullForCollinearPoints()
    {
        Assert.Null(CircleFit.Kasa(new[] { new Point2(0, 0), new Point2(1, 1), new Point2(2, 2), new Point2(3, 3) }));
        Assert.Null(CircleFit.Kasa(new[] { new Point2(0, 0), new Point2(1, 1), new Point2(2, 2) }));
    }

    /// <summary>Empty input gives null from the robust fit.</summary>
    [Fact]
    public void Robust_ReturnsNullForEmptyInput()
    {
        Assert.Null(CircleFit.Robust(Array.Empty<Point2>()));
    }

    /// <summary>Two points 40 px off a 20-point circle are rejected.</summary>
    [Fact]
    public void Robust_RejectsOutliers()
    {
        var pts = Enumerable.Range(0, 20).Select(k =>
        {
            double a = k * 2 * Math.PI / 20;
            return new Point2(100 + 50 * Math.Cos(a), 80 + 50 * Math.Sin(a));
        }).ToList();
        pts.Add(new Point2(100 + 90, 80));
        pts.Add(new Point2(100, 80 - 90));
        var fit = CircleFit.Robust(pts);
        Assert.NotNull(fit);
        Assert.True(fit.Value.Circle.Center.DistanceTo(new Point2(100, 80)) < 0.5);
        Assert.Equal(20, fit.Value.InlierCount);
    }

    /// <summary>Solve3 returns null for a singular matrix and solves a regular one.</summary>
    [Fact]
    public void Solve3_HandlesSingularAndRegular()
    {
        Assert.Null(CircleFit.Solve3(new[] { new[] { 1.0, 2, 3 }, new[] { 2.0, 4, 6 }, new[] { 1.0, 1, 1 } }, new[] { 1.0, 2, 3 }));
        var x = CircleFit.Solve3(new[] { new[] { 2.0, 0, 0 }, new[] { 0.0, 3, 0 }, new[] { 0.0, 0, 4 } }, new[] { 2.0, 6, 12 });
        Assert.NotNull(x);
        Assert.Equal(new[] { 1.0, 2.0, 3.0 }, x);
    }
}
