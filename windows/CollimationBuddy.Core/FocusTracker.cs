// windows/CollimationBuddy.Core/FocusTracker.cs
// Purpose:
//   Focus helper: smooths half-flux radii and remembers the best focus (port of FocusTracker.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>The focus helper's reading: star size now, the best seen, and recent history. Compares by value.</summary>
/// <param name="Current">Half-flux radius, pixels (median of the last few frames).</param>
/// <param name="Best">Smallest <paramref name="Current"/> since the last reset.</param>
/// <param name="History">Recent current values, oldest first (for a sparkline).</param>
public sealed record FocusReading(double Current, double Best, IReadOnlyList<double> History)
{
    /// <summary>1 at the best focus seen, falling toward 0 as the star grows; 0 when Current is not positive.</summary>
    [JsonIgnore]
    public double Quality => Current > 0 ? Math.Min(1, Best / Current) : 0;

    /// <summary>Value equality (history compared element by element).</summary>
    /// <param name="other">The other reading.</param>
    /// <returns>True when all fields are equal.</returns>
    public bool Equals(FocusReading? other) =>
        other is not null && Current == other.Current && Best == other.Best && History.SequenceEqual(other.History);

    /// <summary>Hash consistent with <see cref="Equals(FocusReading?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(Current, Best, History.Count);
}

/// <summary>
/// Smooths half-flux radii from Fine-mode frames and remembers the best focus. A class here (a mutable
/// struct in Swift). Deviation from Swift, which does not guard: non-finite values are ignored.
/// </summary>
public sealed class FocusTracker
{
    /// <summary>Frames in the median window of recent values.</summary>
    private readonly List<double> recent = new();

    /// <summary>Smoothed values, oldest first.</summary>
    private readonly List<double> history = new();

    /// <summary>Smallest smoothed value so far; null before the first.</summary>
    private double? best;

    /// <summary>Frames in the median window. Default 5; at least 1.</summary>
    public int Window { get; set; } = 5;

    /// <summary>Smoothed values kept for the history. Default 60; at least 1.</summary>
    public int HistoryLength { get; set; } = 60;

    /// <summary>Adds a half-flux radius. Non-finite values are ignored; readings start once min(3, Window) values are held.</summary>
    /// <param name="halfFluxRadius">Half-flux radius, pixels.</param>
    public void Add(double halfFluxRadius)
    {
        if (!double.IsFinite(halfFluxRadius)) return;
        recent.Add(halfFluxRadius);
        if (recent.Count > Window) recent.RemoveRange(0, recent.Count - Window);
        if (recent.Count < Math.Min(3, Window)) return;
        double m = Stats.Median(recent);
        best = Math.Min(best ?? m, m);
        history.Add(m);
        if (history.Count > HistoryLength) history.RemoveRange(0, history.Count - HistoryLength);
    }

    /// <summary>Forgets everything.</summary>
    public void Reset()
    {
        recent.Clear();
        history.Clear();
        best = null;
    }

    /// <summary>The current reading, or null until enough frames have arrived.</summary>
    public FocusReading? Reading =>
        best is { } b && history.Count > 0 ? new FocusReading(history[^1], b, history.ToArray()) : null;
}
