// windows/CollimationBuddy.ViewModels/Drawing/JogLayout.cs
// Purpose:
//   Where the arrow buttons over the picture stand.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>The middles of the four arrow buttons.</summary>
/// <param name="Up">The up button.</param>
/// <param name="Down">The down button.</param>
/// <param name="Left">The left button.</param>
/// <param name="Right">The right button.</param>
public readonly record struct JogLayout(Point2 Up, Point2 Down, Point2 Left, Point2 Right)
{
    /// <summary>Places the buttons just outside the picture where there is room, otherwise inside its edge.</summary>
    /// <param name="picture">Where the picture is.</param>
    /// <param name="viewWidth">The view's width.</param>
    /// <param name="viewHeight">The view's height.</param>
    /// <param name="top">The bottom of the panel above the up button; 0 for none.</param>
    /// <param name="size">The size of a button.</param>
    /// <returns>The places.</returns>
    public static JogLayout Around(PictureLayout picture, double viewWidth, double viewHeight, double top, double size)
    {
        double half = size / 2 + 6, x = picture.X + picture.Width / 2, y = picture.Y + picture.Height / 2;
        double up = Math.Max(picture.Y - half, top + half);
        double down = Math.Max(Math.Min(picture.Y + picture.Height + half, viewHeight - half), up + 2 * size);
        double left = Math.Max(picture.X + half, half), right = Math.Min(picture.X + picture.Width - half, viewWidth - half);
        return new JogLayout(new Point2(x, up), new Point2(x, down), new Point2(left, y), new Point2(right, y));
    }
}
