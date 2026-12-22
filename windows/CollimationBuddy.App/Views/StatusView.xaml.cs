// windows/CollimationBuddy.App/Views/StatusView.xaml.cs
// Purpose:
//   The reading and the focus helper: what the bindings cannot do.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using CollimationBuddy.ViewModels.Drawing;
using CollimationBuddy.ViewModels.Panels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CollimationBuddy.App.Views;

/// <summary>The status panel over the picture.</summary>
public sealed partial class StatusView : UserControl
{
    /// <summary>Creates the view.</summary>
    /// <param name="session">The session it shows.</param>
    public StatusView(ScopeSession session)
    {
        Status = new StatusViewModel(session);
        InitializeComponent();
        Status.PropertyChanged += (_, _) => ShowColors();
        ShowColors();
    }

    /// <summary>What the view shows.</summary>
    internal StatusViewModel Status { get; }

    /// <summary>Picks the colors, as styles so that they follow the theme, and draws the trend.</summary>
    private void ShowColors()
    {
        Use(ReadingText, Status.IsWithinTolerance ? "GoodReading" : "Reading");
        Use(Steadiness, Status.IsSteady ? "SteadyBar" : "UnsteadyBar");
        Use(Badge, Status.SeeingRating switch { SeeingRating.Good => "GoodBadge", SeeingRating.Fair => "FairBadge", _ => "PoorBadge" });

        Sparkline? trend = Status.HasFocus ? Sparkline.Build(Status.FocusHistory, Status.FocusBestValue, Trend.Width, Trend.Height) : null;
        Trend.Visibility = Show.If(trend is not null);
        if (trend is null) return;
        TrendBest.Y1 = TrendBest.Y2 = trend.BestY;
        var points = new PointCollection();
        foreach (Point2 p in trend.Points) points.Add(new Windows.Foundation.Point(p.X, p.Y));
        TrendLine.Points = points;
    }

    /// <summary>Gives an element one of this view's styles.</summary>
    /// <param name="element">The element.</param>
    /// <param name="style">The name of the style.</param>
    private void Use(FrameworkElement element, string style)
    {
        var wanted = (Style)Resources[style];
        if (element.Style != wanted) element.Style = wanted;
    }
}
