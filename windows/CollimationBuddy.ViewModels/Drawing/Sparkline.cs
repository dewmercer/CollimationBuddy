// windows/CollimationBuddy.ViewModels/Drawing/Sparkline.cs
// Purpose:
//   The small chart of the star size while focusing.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>Recent values as a line; lower is better and at the top.</summary>
/// <param name="Points">The line.</param>
/// <param name="BestY">The height of the best value.</param>
public sealed record Sparkline(IReadOnlyList<Point2> Points, double BestY)
{
    /// <summary>Works out the line.</summary>
    /// <param name="values">The values, oldest first.</param>
    /// <param name="best">The best value.</param>
    /// <param name="width">The width of the chart.</param>
    /// <param name="height">The height of the chart.</param>
    /// <returns>The line, or null when there is nothing to draw.</returns>
    public static Sparkline? Build(IReadOnlyList<double> values, double best, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2 || !double.IsFinite(best) || !values.All(double.IsFinite)) return null;
        double low = values.Min(), high = values.Max();
        double span = Math.Max(high - low, Math.Max(0.05 * high, 0.1));
        // The height at which a value is drawn; y points down, with a margin of 2 above and below.
        double Y(double value) => (value - low) / span * (height - 4) + 2;
        return new Sparkline(values.Select((v, i) => new Point2(i * width / (values.Count - 1), Y(v))).ToArray(), Y(best));
    }
}
