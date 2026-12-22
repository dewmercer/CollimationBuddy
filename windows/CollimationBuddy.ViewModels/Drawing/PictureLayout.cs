// windows/CollimationBuddy.ViewModels/Drawing/PictureLayout.cs
// Purpose:
//   Where the camera picture is on the screen.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>The place of the picture in its view, as large as fits and centered.</summary>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
/// <param name="Scale">View units per pixel.</param>
public readonly record struct PictureLayout(double X, double Y, double Width, double Height, double Scale)
{
    /// <summary>Fits a picture in a view.</summary>
    /// <param name="imageWidth">The picture's width, pixels.</param>
    /// <param name="imageHeight">The picture's height, pixels.</param>
    /// <param name="viewWidth">The view's width.</param>
    /// <param name="viewHeight">The view's height.</param>
    /// <returns>The place, or null when one of them has no size.</returns>
    public static PictureLayout? Fit(int imageWidth, int imageHeight, double viewWidth, double viewHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || !double.IsFinite(viewWidth) || !double.IsFinite(viewHeight)) return null;
        double scale = Math.Min(viewWidth / imageWidth, viewHeight / imageHeight);
        if (scale <= 0) return null;
        double width = imageWidth * scale, height = imageHeight * scale;
        return new PictureLayout((viewWidth - width) / 2, (viewHeight - height) / 2, width, height, scale);
    }

    /// <summary>The place of a point of the picture; whole numbers are the middles of pixels.</summary>
    /// <param name="p">The point, pixels.</param>
    /// <returns>The point in the view.</returns>
    public Point2 Map(Point2 p) => new(X + (p.X + 0.5) * Scale, Y + (p.Y + 0.5) * Scale);
}
