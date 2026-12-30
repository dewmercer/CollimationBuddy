// windows/CollimationBuddy.App/Views/ScrewDiagram.cs
// Purpose:
//   The three secondary screws, with the one to turn and which way.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Themes;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace CollimationBuddy.App.Views;

/// <summary>The secondary mirror from the front: A at 10 o'clock, B and C clockwise from it.</summary>
public sealed partial class ScrewDiagram : Canvas
{
    /// <summary>The screw to turn, or null.</summary>
    private ScrewID? screw;

    /// <summary>Whether to tighten it.</summary>
    private bool tighten = true;

    /// <summary>Creates the diagram.</summary>
    public ScrewDiagram()
    {
        ActualThemeChanged += (_, _) => Draw();
        Loaded += (_, _) => Draw();
    }

    /// <summary>Shows a turn.</summary>
    /// <param name="which">The screw, or null for none.</param>
    /// <param name="tightens">Whether to tighten it.</param>
    internal void ShowTurn(ScrewID? which, bool tightens)
    {
        if (which == screw && tightens == tighten && Children.Count > 0) return;
        screw = which;
        tighten = tightens;
        Draw();
    }

    /// <summary>Draws everything.</summary>
    private void Draw()
    {
        Children.Clear();
        AutomationProperties.SetName(this, screw is { } s ? $"Screw {s.Label()}" : "Secondary screws");
        double r = Math.Min(Width, Height) / 2;
        if (!double.IsFinite(r)) return;
        Rgba white = new(255, 255, 255), turn = TurnColor(tighten);
        Add(new Ellipse { Width = 2 * r - 2, Height = 2 * r - 2, Stroke = Brush(white with { A = 128 }), StrokeThickness = 1.5 }, 1, 1);
        foreach (ScrewID id in Enum.GetValues<ScrewID>())
        {
            double angle = -Math.PI / 2 - Math.PI / 3 + (int)id * 2 * Math.PI / 3;
            var at = new Point(r + 0.62 * r * Math.Cos(angle), r + 0.62 * r * Math.Sin(angle));
            bool on = id == screw;
            double dot = 0.2 * r;
            Add(new Ellipse { Width = 2 * dot, Height = 2 * dot, Fill = Brush(on ? turn : white with { A = 89 }) }, at.X - dot, at.Y - dot);
            var label = new TextBlock
            {
                Text = id.Label(), FontSize = Math.Max(8, 0.24 * r), FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = Brush(on ? new Rgba(0, 0, 0) : white),
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Add(label, at.X - label.DesiredSize.Width / 2, at.Y - label.DesiredSize.Height / 2);
            if (on) AddTurn(this, at, dot * 1.9, 0.12 * r, tighten);
        }
    }

    /// <summary>Draws a screw over the camera picture, with its turn when there is one.</summary>
    /// <param name="canvas">Where to draw.</param>
    /// <param name="figure">The screw.</param>
    /// <param name="picture">Where the picture is; the text stays inside it.</param>
    internal static void DrawMark(Canvas canvas, ScrewFigure figure, PictureLayout picture)
    {
        const double r = ScrewScene.Radius;
        ScrewMark mark = figure.Mark;
        bool tightens = (mark.Turns ?? 1) > 0;
        Rgba white = new(255, 255, 255), black = new(0, 0, 0);
        Put(canvas, new Ellipse
        {
            Width = 2 * r, Height = 2 * r, Fill = Brush(mark.IsActive ? TurnColor(tightens) : black with { A = 140 }),
            Stroke = Brush(white with { A = 204 }), StrokeThickness = 1,
        }, figure.Center.X - r, figure.Center.Y - r);
        TextBlock letter = Label(mark.Screw.Label(), mark.IsActive ? black : white);
        Put(canvas, letter, figure.Center.X - letter.DesiredSize.Width / 2, figure.Center.Y - letter.DesiredSize.Height / 2);
        if (mark.Text is not { } text) return;
        AddTurn(canvas, new Point(figure.Center.X, figure.Center.Y), r + 6, 6, tightens);
        TextBlock label = Label(text, white);
        var box = new Border { Child = label, Padding = new Thickness(5, 2, 5, 2), CornerRadius = new CornerRadius(6), Background = Brush(black with { A = 153 }) };
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double middle = figure.TextCenter.X + ScrewPlacement.TextShift(mark.Angle, box.DesiredSize.Width, r);
        double left = Math.Max(picture.X, Math.Min(middle - box.DesiredSize.Width / 2, picture.X + picture.Width - box.DesiredSize.Width));
        Put(canvas, box, left, figure.TextCenter.Y - box.DesiredSize.Height / 2);
    }

    /// <summary>A bold text, measured.</summary>
    /// <param name="text">The text.</param>
    /// <param name="color">Its day color.</param>
    /// <returns>The element.</returns>
    private static TextBlock Label(string text, Rgba color)
    {
        var label = new TextBlock { Text = text, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = Brush(color) };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label;
    }

    /// <summary>The color of a screw to turn.</summary>
    /// <param name="tightens">Whether to tighten it.</param>
    /// <returns>Yellow for tightening, orange for loosening.</returns>
    private static Rgba TurnColor(bool tightens) => tightens ? new Rgba(255, 214, 10) : new Rgba(255, 159, 10);

    /// <summary>Draws the curved arrow around a screw, as seen from the front.</summary>
    /// <param name="canvas">Where to draw.</param>
    /// <param name="center">The screw.</param>
    /// <param name="radius">The arrow's distance from its middle.</param>
    /// <param name="head">The length of the arrow's head.</param>
    /// <param name="tighten">Whether to turn it clockwise.</param>
    private static void AddTurn(Canvas canvas, Point center, double radius, double head, bool tighten)
    {
        double one = (-150 - 60) * Math.PI / 180, other = 0; // 210 degrees, turned with the diagram
        (double start, double end) = tighten ? (one, other) : (other, one);
        // The point on the arc at an angle in radians.
        Point On(double angle) => new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
        var arc = new PathFigure { StartPoint = On(start) };
        arc.Segments.Add(new ArcSegment
        {
            Point = On(end), Size = new Size(radius, radius), IsLargeArc = true,
            SweepDirection = tighten ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
        });
        var shape = new PathGeometry();
        shape.Figures.Add(arc);
        double way = end + (tighten ? Math.PI / 2 : -Math.PI / 2);
        Point tip = On(end);
        foreach (double side in new[] { -0.5, 0.5 })
        {
            var line = new PathFigure { StartPoint = tip };
            line.Segments.Add(new LineSegment { Point = new Point(tip.X - head * Math.Cos(way + side), tip.Y - head * Math.Sin(way + side)) });
            shape.Figures.Add(line);
        }
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = shape, Stroke = Brush(TurnColor(tighten)), StrokeThickness = 1.5 });
    }

    /// <summary>Adds an element.</summary>
    /// <param name="element">The element.</param>
    /// <param name="left">Its left edge.</param>
    /// <param name="top">Its top edge.</param>
    private void Add(FrameworkElement element, double left, double top) => Put(this, element, left, top);

    /// <summary>Adds an element to a canvas.</summary>
    /// <param name="canvas">The canvas.</param>
    /// <param name="element">The element.</param>
    /// <param name="left">Its left edge.</param>
    /// <param name="top">Its top edge.</param>
    private static void Put(Canvas canvas, FrameworkElement element, double left, double top)
    {
        SetLeft(element, left);
        SetTop(element, top);
        canvas.Children.Add(element);
    }

    /// <summary>A brush for now.</summary>
    /// <param name="day">The day color.</param>
    /// <returns>The brush.</returns>
    private static SolidColorBrush Brush(Rgba day) => new(NightTheme.Now(day));
}
