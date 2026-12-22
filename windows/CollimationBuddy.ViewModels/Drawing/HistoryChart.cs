// windows/CollimationBuddy.ViewModels/Drawing/HistoryChart.cs
// Purpose:
//   The chart of how far off the telescope was at each session.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels.Panels;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>A line through the sessions.</summary>
/// <param name="Points">Where each session is.</param>
/// <param name="Maximum">The value at the top, percent; the bottom is 0.</param>
public sealed record HistoryChart(IReadOnlyList<Point2> Points, double Maximum)
{
    /// <summary>Works out the line.</summary>
    /// <param name="sessions">The sessions, oldest first.</param>
    /// <param name="width">The width of the chart.</param>
    /// <param name="height">The height of the chart.</param>
    /// <returns>The line, or null with fewer than two sessions.</returns>
    public static HistoryChart? Build(IReadOnlyList<HistoryPoint> sessions, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count < 2) return null;
        double top = Top(sessions.Max(s => s.Percent));
        double days = (sessions[^1].Date - sessions[0].Date).TotalDays;
        return new HistoryChart(sessions.Select(s => new Point2(
            days > 0 ? (s.Date - sessions[0].Date).TotalDays / days * width : width / 2, height - height * s.Percent / top)).ToArray(), top);
    }

    /// <summary>A round number for the top.</summary>
    /// <param name="value">The highest value.</param>
    /// <returns>1, 2 or 5 times a power of ten, at least 1.</returns>
    internal static double Top(double value)
    {
        for (double power = 1; ; power *= 10)
            foreach (double step in new[] { power, 2 * power, 5 * power })
                if (value <= step || !double.IsFinite(value)) return step;
    }
}
