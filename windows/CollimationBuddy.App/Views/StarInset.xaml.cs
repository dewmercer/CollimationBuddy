// windows/CollimationBuddy.App/Views/StarInset.xaml.cs
// Purpose:
//   The star enlarged: shows a part of the live bitmap, without copying it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.ViewModels.Drawing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace CollimationBuddy.App.Views;

/// <summary>The enlarged star.</summary>
public sealed partial class StarInset : UserControl
{
    /// <summary>Creates the view.</summary>
    public StarInset() => InitializeComponent();

    /// <summary>Shows a part of a bitmap.</summary>
    /// <param name="bitmap">The bitmap, or null.</param>
    /// <param name="part">The part, or null for nothing.</param>
    /// <param name="size">The width and height of the view.</param>
    internal void ShowPart(WriteableBitmap? bitmap, PixelRect? part, double size)
    {
        Visibility = Show.If(bitmap is not null && part is not null);
        if (bitmap is null || part is not { } p) return;
        Width = Height = size;
        double inside = size - 2; // the border
        double scale = inside / Math.Max(p.Width, p.Height);
        double left = (inside - p.Width * scale) / 2, top = (inside - p.Height * scale) / 2;
        if (Star.Source != bitmap) Star.Source = bitmap;
        Star.Width = bitmap.PixelWidth * scale;
        Star.Height = bitmap.PixelHeight * scale;
        Canvas.SetLeft(Star, left - p.X * scale);
        Canvas.SetTop(Star, top - p.Y * scale);
        Frame.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(left, top, p.Width * scale, p.Height * scale) };
    }
}
