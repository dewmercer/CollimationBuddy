// windows/CollimationBuddy.App/Views/LivePicture.xaml.cs
// Purpose:
//   The camera picture: copies the newest frame to the screen and draws over it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices.WindowsRuntime;
using CollimationBuddy.App.Themes;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace CollimationBuddy.App.Views;

/// <summary>The live picture. One bitmap is kept for all frames of the same size.</summary>
public sealed partial class LivePicture : UserControl
{
    /// <summary>The session; null until <see cref="Follow"/>.</summary>
    private ScopeSession? session;

    /// <summary>The bitmap on screen.</summary>
    private WriteableBitmap? bitmap;

    /// <summary>The bitmap's pixels, before they are copied to it.</summary>
    private byte[] pixels = Array.Empty<byte>();

    /// <summary>The picture in the bitmap.</summary>
    private LumaImage? shown;

    /// <summary>Whether the picture in the bitmap is red.</summary>
    private bool shownAtNight;

    /// <summary>Whether a drawing is waiting for the screen to have time.</summary>
    private bool isWaiting;

    /// <summary>Creates the view.</summary>
    public LivePicture() => InitializeComponent();

    /// <summary>Raised after each drawing, with the bitmap and the part that holds the star.</summary>
    internal event Action<WriteableBitmap?, PixelRect?>? Drawn;

    /// <summary>Raised when the picture has moved or changed size.</summary>
    internal event Action? LayoutChanged;

    /// <summary>Where the picture is; null when there is none.</summary>
    internal PictureLayout? PictureLayout { get; private set; }

    /// <summary>Shows a session's pictures.</summary>
    /// <param name="shownSession">The session.</param>
    internal void Follow(ScopeSession shownSession)
    {
        session = shownSession;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ScopeSession.LatestImage) or nameof(ScopeSession.LatestResult) or nameof(ScopeSession.StatusMessage)
                or nameof(ScopeSession.Estimate) or nameof(ScopeSession.Tolerance)) DrawSoon();
        };
        NightTheme.Changed += DrawSoon;
        DrawSoon();
    }

    /// <summary>
    /// Draws once the screen has time. Frames that arrive before then replace each other, so a slow screen shows fewer
    /// frames, never old ones.
    /// </summary>
    private void DrawSoon()
    {
        if (isWaiting) return;
        isWaiting = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            isWaiting = false;
            Draw();
        });
    }

    /// <summary>The view has another size.</summary>
    /// <param name="sender">This view.</param>
    /// <param name="e">Unused.</param>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    /// <summary>Shows the newest picture and what was measured in it.</summary>
    private void Draw()
    {
        LumaImage? image = session?.LatestImage;
        Starting.Visibility = Show.If(image is null && session?.StatusMessage is null); // a camera that failed is not starting
        Screen.Visibility = Show.If(image is not null);
        ShowPixels(image);
        PictureLayout? before = PictureLayout;
        PictureLayout = image is null ? null : ViewModels.Drawing.PictureLayout.Fit(image.Width, image.Height, ActualWidth, ActualHeight);
        Overlay.Children.Clear();
        if (PictureLayout is { } at && session is not null)
        {
            Screen.Width = at.Width;
            Screen.Height = at.Height;
            Canvas.SetLeft(Screen, at.X);
            Canvas.SetTop(Screen, at.Y);
            foreach (OverlayShape shape in OverlayScene.Build(session.LatestResult, session.Estimate, session.Tolerance, at))
                Overlay.Children.Add(Element(shape));
        }
        if (PictureLayout != before) LayoutChanged?.Invoke();
        Drawn?.Invoke(bitmap, image is not null && session?.LatestResult is { } r && r.ImageWidth == image.Width && r.ImageHeight == image.Height
            ? StarCrop.Rect(r) : null);
    }

    /// <summary>Copies a picture to the bitmap, unless it is there already.</summary>
    /// <param name="image">The picture, or null.</param>
    private void ShowPixels(LumaImage? image)
    {
        if (image is null || (image == shown && shownAtNight == NightTheme.IsNight)) return;
        shown = image;
        shownAtNight = NightTheme.IsNight;
        if (bitmap is null || bitmap.PixelWidth != image.Width || bitmap.PixelHeight != image.Height)
        {
            bitmap = new WriteableBitmap(image.Width, image.Height);
            pixels = new byte[image.Pixels.Length * 4];
            Screen.Source = bitmap;
        }
        PicturePixels.Fill(image, shownAtNight, pixels);
        pixels.CopyTo(bitmap.PixelBuffer);
        bitmap.Invalidate();
    }

    /// <summary>Makes the screen element for a shape.</summary>
    /// <param name="shape">The shape.</param>
    /// <returns>The element.</returns>
    /// <exception cref="ArgumentException">When the kind of shape is unknown.</exception>
    private static Shape Element(OverlayShape shape)
    {
        Shape element;
        switch (shape)
        {
            case OverlayCircle c:
                element = new Ellipse { Width = 2 * c.Radius, Height = 2 * c.Radius };
                Canvas.SetLeft(element, c.Center.X - c.Radius);
                Canvas.SetTop(element, c.Center.Y - c.Radius);
                // Dashes are counted in line widths.
                if (c.Dashed) element.StrokeDashArray = new DoubleCollection { 4 / c.Width, 4 / c.Width };
                break;
            case OverlayLine l:
                element = new Line
                {
                    X1 = l.From.X, Y1 = l.From.Y, X2 = l.To.X, Y2 = l.To.Y,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                };
                break;
            default:
                throw new ArgumentException("Unknown shape.", nameof(shape));
        }
        element.StrokeThickness = shape.Width;
        element.Stroke = new SolidColorBrush(NightTheme.Now(shape.Color));
        return element;
    }
}
