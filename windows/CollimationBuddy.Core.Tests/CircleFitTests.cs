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

    /// <summary>One or two points cannot define a circle: like Swift, the robust fit gives null.</summary>
    /// <param name="count">Number of points, 1 or 2.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Robust_OneOrTwoPoints_ReturnsNull(int count)
    {
        var pts = new[] { new Point2(0, 0), new Point2(10, 0) }.Take(count).ToArray();
        Assert.Null(CircleFit.Robust(pts));
    }

    /// <summary>The robust fit ignores 10% gross outliers.</summary>
    [Fact]
    public void Robust_FitIgnoresOutliers()
    {
        var rng = new SplitMix64(7);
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
