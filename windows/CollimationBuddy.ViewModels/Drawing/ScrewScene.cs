// windows/CollimationBuddy.ViewModels/Drawing/ScrewScene.cs
// Purpose:
//   Where the screws are drawn over the picture, and which one a click means.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>A screw drawn over the picture.</summary>
/// <param name="Mark">The screw and its turn.</param>
/// <param name="Center">Its middle, in the view.</param>
/// <param name="TextCenter">The middle of the text about its turn, before it is moved sideways away from the star and kept inside the picture.</param>
public sealed record ScrewFigure(ScrewMark Mark, Point2 Center, Point2 TextCenter);

/// <summary>Works out where the screws go.</summary>
public static class ScrewScene
{
    /// <summary>A mark's radius, in view units.</summary>
    public const double Radius = 13;

    /// <summary>From a mark's middle to the middle of its text, in view units.</summary>
    private const double TextDistance = Radius + 27;

    /// <summary>Nearer to the star's middle than this, in view units, a click doesn't show a direction.</summary>
    private const double LeastDistance = 8;

    /// <summary>Works out where to draw the screws.</summary>
    /// <param name="marks">The screws.</param>
    /// <param name="outline">The star's outline, in pixels of the picture.</param>
    /// <param name="layout">Where the picture is.</param>
    /// <returns>The screws in the same order; none when the outline is not finite.</returns>
    public static IReadOnlyList<ScrewFigure> Build(IReadOnlyList<ScrewMark> marks, Circle outline, PictureLayout layout)
    {
        Point2 center = layout.Map(outline.Center);
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(outline.Radius)) return Array.Empty<ScrewFigure>();
        double room = Math.Min(Math.Min(center.X - layout.X, layout.X + layout.Width - center.X),
            Math.Min(center.Y - layout.Y, layout.Y + layout.Height - center.Y));
        double distance = ScrewPlacement.MarkDistance(outline.Radius * layout.Scale, room, Radius);
        return marks.Select(mark =>
        {
            Point2 at = center + new Point2(Math.Cos(mark.Angle), Math.Sin(mark.Angle)) * distance;
            // Away from the star's middle: above a screw in the upper half, below one in the lower half.
            return new ScrewFigure(mark, at, at + new Point2(0, Math.Sin(mark.Angle) < 0 ? -TextDistance : TextDistance));
        }).ToArray();
    }

    /// <summary>The outline to place the screws around: the star's, or one in the middle of the picture when there is no star.</summary>
    /// <param name="image">The picture.</param>
    /// <param name="result">Its analysis, or null.</param>
    /// <returns>The outline, in pixels.</returns>
    public static Circle OutlineForPlacing(LumaImage image, AnalysisResult? result) => result?.Outline()
        ?? new Circle(new Point2(image.Width / 2.0, image.Height / 2.0), Math.Min(image.Width, image.Height) / 6.0);

    /// <summary>The direction of a click from the star's middle.</summary>
    /// <param name="click">The click, in the view.</param>
    /// <param name="outline">The star's outline, in pixels.</param>
    /// <param name="layout">Where the picture is.</param>
    /// <returns>The angle in radians, clockwise from the right, or null too close to the middle to tell.</returns>
    public static double? AngleAt(Point2 click, Circle outline, PictureLayout layout)
    {
        Point2 v = click - layout.Map(outline.Center);
        return v.Length > LeastDistance ? v.Angle : null;
    }
}
