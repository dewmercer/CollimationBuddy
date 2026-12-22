// windows/CollimationBuddy.ViewModels/Drawing/StarCrop.cs
// Purpose:
//   Which part of the picture is shown enlarged.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>A part of the picture, in whole pixels.</summary>
/// <param name="X">The left column.</param>
/// <param name="Y">The top row.</param>
/// <param name="Width">Columns.</param>
/// <param name="Height">Rows.</param>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>Finds the star's part of the picture.</summary>
public static class StarCrop
{
    /// <summary>The least distance from the star to the edge, pixels.</summary>
    private const double LeastHalf = 12;

    /// <summary>A square around the star with a little margin, cut off at the edges of the picture.</summary>
    /// <param name="result">The analysis.</param>
    /// <returns>The part, or null when there is no star in the picture.</returns>
    public static PixelRect? Rect(AnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Point2 center;
        double half;
        if (result.Coarse is { } coarse)
        {
            center = coarse.Outer.Center;
            half = coarse.Outer.Radius * 1.25;
        }
        else if (result.StarCenter is { } star && result.HalfFluxRadius is { } size)
        {
            // Fine mode: big enough for the whole star, from a sharp point to a wide ring.
            center = result.Fine?.CoreCenter ?? star;
            half = Math.Max(3 * size, (result.Fine?.AnnulusOuter ?? 0) * 1.1);
        }
        else if (result.StarCenter is { } place && result.StarRadius is { } radius)
        {
            center = place;
            half = radius * 1.6;
        }
        else return null;

        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(half)) return null;
        half = Math.Max(half, LeastHalf);
        int left = Edge(Math.Floor(center.X - half), result.ImageWidth), right = Edge(Math.Ceiling(center.X + half), result.ImageWidth);
        int top = Edge(Math.Floor(center.Y - half), result.ImageHeight), bottom = Edge(Math.Ceiling(center.Y + half), result.ImageHeight);
        return right - left >= 4 && bottom - top >= 4 ? new PixelRect(left, top, right - left, bottom - top) : null;
    }

    /// <summary>Keeps an edge inside the picture.</summary>
    /// <param name="at">The edge.</param>
    /// <param name="size">The picture's size in that direction.</param>
    /// <returns>The edge, 0 to the size.</returns>
    private static int Edge(double at, int size) => (int)Math.Clamp(at, 0, size);
}
