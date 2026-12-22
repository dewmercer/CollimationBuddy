// windows/CollimationBuddy.App/Views/ScrewDiagram.cs
// Purpose:
//   The three secondary screws, with the one to turn and which way.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Themes;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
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
        Rgba white = new(255, 255, 255), turn = tighten ? new Rgba(255, 214, 10) : new Rgba(255, 159, 10);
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
            if (on) AddTurn(at, dot * 1.9, 0.12 * r, turn);
        }
    }

    /// <summary>Draws the curved arrow around a screw.</summary>
    /// <param name="center">The screw.</param>
    /// <param name="radius">The arrow's distance from its middle.</param>
    /// <param name="head">The length of the arrow's head.</param>
    /// <param name="color">Its color.</param>
    private void AddTurn(Point center, double radius, double head, Rgba color)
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
        Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = shape, Stroke = Brush(color), StrokeThickness = 1.5 });
    }

    /// <summary>Adds an element.</summary>
    /// <param name="element">The element.</param>
    /// <param name="left">Its left edge.</param>
    /// <param name="top">Its top edge.</param>
    private void Add(FrameworkElement element, double left, double top)
    {
        SetLeft(element, left);
        SetTop(element, top);
        Children.Add(element);
    }

    /// <summary>A brush for now.</summary>
    /// <param name="day">The day color.</param>
    /// <returns>The brush.</returns>
    private static SolidColorBrush Brush(Rgba day) => new(NightTheme.Now(day));
}
