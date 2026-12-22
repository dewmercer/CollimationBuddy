// windows/CollimationBuddy.ViewModels/Drawing/OverlayScene.cs
// Purpose:
//   The circles, crosses and arrow drawn over the picture.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>Something drawn over the picture.</summary>
/// <param name="Color">Its day color.</param>
/// <param name="Width">The width of its line.</param>
public abstract record OverlayShape(Rgba Color, double Width);

/// <summary>A circle.</summary>
/// <param name="Center">Its middle, in the view.</param>
/// <param name="Radius">Its radius, in view units.</param>
/// <param name="Color">Its day color.</param>
/// <param name="Width">The width of its line.</param>
/// <param name="Dashed">Whether the line is dashed, 4 on and 4 off.</param>
public sealed record OverlayCircle(Point2 Center, double Radius, Rgba Color, double Width, bool Dashed = false) : OverlayShape(Color, Width);

/// <summary>A line.</summary>
/// <param name="From">Its start, in the view.</param>
/// <param name="To">Its end, in the view.</param>
/// <param name="Color">Its day color.</param>
/// <param name="Width">Its width.</param>
public sealed record OverlayLine(Point2 From, Point2 To, Rgba Color, double Width) : OverlayShape(Color, Width);

/// <summary>Works out what is drawn over the picture.</summary>
public static class OverlayScene
{
    /// <summary>An arrow within tolerance.</summary>
    public static readonly Rgba Green = new(50, 215, 75);

    /// <summary>An arrow outside tolerance.</summary>
    public static readonly Rgba Yellow = new(255, 214, 10);

    /// <summary>The bright ring, or the star's core.</summary>
    private static readonly Rgba Ring = Green with { A = 204 };

    /// <summary>The shadow, or the edges of the measured rings.</summary>
    private static readonly Rgba Shadow = new(100, 210, 255, 204);

    /// <summary>The middle of the picture.</summary>
    private static readonly Rgba Middle = new(142, 142, 147, 153);

    /// <summary>How many times longer than the shadow's offset the arrow is.</summary>
    private const double CoarseGain = 8;

    /// <summary>An arrow must be longer than this to be of use.</summary>
    private const double LeastArrow = 3;

    /// <summary>Works out the shapes, those behind first.</summary>
    /// <param name="result">The newest analysis, or null.</param>
    /// <param name="estimate">The smoothed measurement, or null.</param>
    /// <param name="tolerance">What counts as collimated.</param>
    /// <param name="layout">Where the picture is.</param>
    /// <returns>The shapes, all with finite numbers.</returns>
    public static IReadOnlyList<OverlayShape> Build(AnalysisResult? result, RollingEstimator.Estimate? estimate, CollimationTolerance tolerance,
        PictureLayout layout)
    {
        var shapes = new List<OverlayShape>();
        Cross(shapes, new Point2(layout.X + layout.Width / 2, layout.Y + layout.Height / 2), 12, Middle, 1);
        if (result is null) return shapes;

        RollingEstimator.Estimate? smoothed = estimate?.Mode == result.Mode ? estimate : null;
        Rgba color = smoothed is not null && smoothed.Error < CollimationThresholds.Threshold(result.Mode, tolerance) ? Green : Yellow;
        if (result.Coarse is { } c)
        {
            Point2 outer = layout.Map(c.Outer.Center), inner = layout.Map(c.Inner.Center);
            Circle(shapes, outer, c.Outer.Radius * layout.Scale, Ring, 1.5);
            Circle(shapes, inner, c.Inner.Radius * layout.Scale, Shadow, 1.5);
            Cross(shapes, outer, 6, Ring, 1.5);
            Cross(shapes, inner, 6, Shadow, 1.5);
            Arrow(shapes, outer, (smoothed?.Vector ?? c.Offset) * (CoarseGain * layout.Scale), color);
        }
        else if (result.Fine is { } f)
        {
            Point2 core = layout.Map(f.CoreCenter);
            Circle(shapes, core, f.CoreRadius * layout.Scale, Green, 1.5);
            Circle(shapes, core, f.AnnulusInner * layout.Scale, Shadow with { A = 179 }, 1, dashed: true);
            Circle(shapes, core, f.AnnulusOuter * layout.Scale, Shadow with { A = 179 }, 1, dashed: true);
            Point2 vector = smoothed?.Vector ?? new Point2(Math.Cos(f.AsymmetryAngle), Math.Sin(f.AsymmetryAngle)) * f.Asymmetry;
            Arrow(shapes, core, vector * (f.AnnulusOuter * 2 * layout.Scale), color);
        }
        return shapes;
    }

    /// <summary>Adds a circle, if it can be drawn.</summary>
    /// <param name="shapes">The shapes.</param>
    /// <param name="center">Its middle.</param>
    /// <param name="radius">Its radius.</param>
    /// <param name="color">Its color.</param>
    /// <param name="width">Its line width.</param>
    /// <param name="dashed">Whether it is dashed.</param>
    private static void Circle(List<OverlayShape> shapes, Point2 center, double radius, Rgba color, double width, bool dashed = false)
    {
        if (IsFinite(center) && double.IsFinite(radius) && radius > 0) shapes.Add(new OverlayCircle(center, radius, color, width, dashed));
    }

    /// <summary>Adds a cross.</summary>
    /// <param name="shapes">The shapes.</param>
    /// <param name="center">Its middle.</param>
    /// <param name="arm">The length of each arm.</param>
    /// <param name="color">Its color.</param>
    /// <param name="width">Its line width.</param>
    private static void Cross(List<OverlayShape> shapes, Point2 center, double arm, Rgba color, double width)
    {
        if (!IsFinite(center)) return;
        shapes.Add(new OverlayLine(center - new Point2(arm, 0), center + new Point2(arm, 0), color, width));
        shapes.Add(new OverlayLine(center - new Point2(0, arm), center + new Point2(0, arm), color, width));
    }

    /// <summary>Adds an arrow, unless it is too short to see its direction.</summary>
    /// <param name="shapes">The shapes.</param>
    /// <param name="from">Its start.</param>
    /// <param name="vector">Its direction and length.</param>
    /// <param name="color">Its color.</param>
    private static void Arrow(List<OverlayShape> shapes, Point2 from, Point2 vector, Rgba color)
    {
        double length = vector.Length;
        if (!IsFinite(from) || !double.IsFinite(length) || length <= LeastArrow) return;
        Point2 tip = from + vector;
        shapes.Add(new OverlayLine(from, tip, color, 2.5));
        double head = Math.Min(12, 0.4 * length);
        foreach (double side in new[] { -0.5, 0.5 })
            shapes.Add(new OverlayLine(tip, tip - new Point2(Math.Cos(vector.Angle + side), Math.Sin(vector.Angle + side)) * head, color, 2.5));
    }

    /// <summary>Whether a point can be drawn.</summary>
    /// <param name="p">The point.</param>
    /// <returns>True when both numbers are finite.</returns>
    private static bool IsFinite(Point2 p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
}
