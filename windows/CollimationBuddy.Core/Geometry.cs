// windows/CollimationBuddy.Core/Geometry.cs
// Purpose:
//   Points, circles, angle arithmetic and small statistics helpers (port of Geometry.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>A point or vector in image coordinates (x right, y down).</summary>
/// <param name="X">Horizontal coordinate.</param>
/// <param name="Y">Vertical coordinate (grows downward).</param>
public readonly record struct Point2(double X, double Y)
{
    /// <summary>The origin (0, 0).</summary>
    public static Point2 Zero { get; } = new(0, 0);

    /// <summary>Euclidean length of the vector from the origin; never negative.</summary>
    public double Length => Math.Sqrt(X * X + Y * Y);

    /// <summary>Angle in radians, <c>atan2(Y, X)</c>, in [-pi, pi] (clockwise on screen because y points down).</summary>
    public double Angle => Math.Atan2(Y, X);

    /// <summary>Component-wise sum.</summary>
    /// <param name="a">Left operand.</param>
    /// <param name="b">Right operand.</param>
    /// <returns>The sum of the two points.</returns>
    public static Point2 operator +(Point2 a, Point2 b) => new(a.X + b.X, a.Y + b.Y);

    /// <summary>Component-wise difference.</summary>
    /// <param name="a">Left operand.</param>
    /// <param name="b">Right operand.</param>
    /// <returns>The vector from <paramref name="b"/> to <paramref name="a"/>.</returns>
    public static Point2 operator -(Point2 a, Point2 b) => new(a.X - b.X, a.Y - b.Y);

    /// <summary>Scales a point by a factor.</summary>
    /// <param name="a">The point.</param>
    /// <param name="s">The scale factor.</param>
    /// <returns>The scaled point.</returns>
    public static Point2 operator *(Point2 a, double s) => new(a.X * s, a.Y * s);

    /// <summary>Divides a point by a divisor (no zero check; follows IEEE semantics).</summary>
    /// <param name="a">The point.</param>
    /// <param name="s">The divisor.</param>
    /// <returns>The divided point.</returns>
    public static Point2 operator /(Point2 a, double s) => new(a.X / s, a.Y / s);

    /// <summary>Distance to another point.</summary>
    /// <param name="p">The other point.</param>
    /// <returns>The Euclidean distance, never negative.</returns>
    public double DistanceTo(Point2 p) => (this - p).Length;
}

/// <summary>A circle in image coordinates.</summary>
/// <param name="Center">Center of the circle.</param>
/// <param name="Radius">Radius in pixels.</param>
public record struct Circle([property: JsonRequired] Point2 Center, [property: JsonRequired] double Radius);

/// <summary>Angle arithmetic helpers.</summary>
public static class Angles
{
    /// <summary>Smallest signed difference between two angles.</summary>
    /// <param name="a">First angle in radians.</param>
    /// <param name="b">Second angle in radians.</param>
    /// <returns>The value of a - b wrapped into (-pi, pi].</returns>
    public static double Difference(double a, double b)
    {
        // C# % truncates toward zero, like Swift's truncatingRemainder.
        double d = (a - b) % (2 * Math.PI);
        if (d > Math.PI) d -= 2 * Math.PI;
        if (d <= -Math.PI) d += 2 * Math.PI;
        return d;
    }
}

/// <summary>Small statistics helpers.</summary>
internal static class Stats
{
    /// <summary>Median of a list of values.</summary>
    /// <param name="values">The values; must not be empty.</param>
    /// <returns>The middle value, or the mean of the two middle values for an even count.</returns>
    /// <exception cref="ArgumentException">When <paramref name="values"/> is empty.</exception>
    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) throw new ArgumentException("Median of an empty list.", nameof(values));
        var s = values.OrderBy(v => v).ToArray();
        int m = s.Length / 2;
        return s.Length % 2 == 0 ? (s[m - 1] + s[m]) / 2 : s[m];
    }

    /// <summary>Median absolute deviation (unscaled).</summary>
    /// <param name="values">The values; must not be empty.</param>
    /// <param name="around">The center to measure deviations from (usually the median).</param>
    /// <returns>The median of |value - around|, never negative.</returns>
    /// <exception cref="ArgumentException">When <paramref name="values"/> is empty.</exception>
    public static double Mad(IReadOnlyList<double> values, double around) =>
        Median(values.Select(v => Math.Abs(v - around)).ToArray());
}
