// windows/CollimationBuddy.Core/Seeing.cs
// Purpose:
//   Rates the atmospheric seeing from the frame-to-frame scatter of the measurement (port of Seeing.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>
/// How steady the air is, judged by how much the measurement wobbles from frame to frame
/// compared with the collimation threshold.
/// </summary>
[JsonConverter(typeof(RawValueEnumConverter<SeeingRating>))]
public enum SeeingRating
{
    /// <summary>The wobble is well under the threshold: the reading settles quickly.</summary>
    Good,

    /// <summary>The wobble is comparable to the threshold: the reading settles, slowly.</summary>
    Fair,

    /// <summary>The wobble is larger than the threshold: the reading can't resolve collimation this fine.</summary>
    Poor,
}

/// <summary>Display texts for <see cref="SeeingRating"/>.</summary>
public static class SeeingRatingExtensions
{
    /// <summary>Short title.</summary>
    /// <param name="rating">The rating.</param>
    /// <returns>"Good", "Fair" or "Poor".</returns>
    public static string Title(this SeeingRating rating) => rating switch
    {
        SeeingRating.Good => "Good",
        SeeingRating.Fair => "Fair",
        _ => "Poor",
    };
}

/// <summary>A seeing rating with the numbers behind it.</summary>
/// <param name="Mode">The analysis mode the reading belongs to.</param>
/// <param name="Rating">The rating.</param>
/// <param name="Scatter">Frame-to-frame scatter of a single measurement, in error units (coarse: fraction of the ring radius; fine: asymmetry), per axis.</param>
/// <param name="Ratio"><paramref name="Scatter"/> divided by the collimation threshold it was rated against.</param>
public sealed record SeeingReading(AnalysisMode Mode, SeeingRating Rating, double Scatter, double Ratio)
{
    /// <summary>Advice to show; null when there is nothing to do about it.</summary>
    [JsonIgnore]
    public string? Advice => (Rating, Mode) switch
    {
        (SeeingRating.Good, _) => null,
        (SeeingRating.Fair, _) => "Fair seeing: the reading takes longer to settle.",
        (SeeingRating.Poor, AnalysisMode.Fine) => "Poor seeing: Fine mode can't settle tonight. Coarse is as close as it gets.",
        _ => "Poor seeing: the reading wanders. Wait for steadier air, or use Relaxed.",
    };
}

/// <summary>
/// Rates the seeing from the scatter between consecutive measurements.
/// Differences between consecutive frames cancel slow changes, such as a screw being turned,
/// so only the fast wobble from the air counts. For independent Gaussian scatter sigma per axis,
/// the length of a difference vector is Rayleigh distributed with scale sigma*sqrt(2), whose median is
/// sigma*sqrt(4 ln 2), about 1.665 sigma. A class here (a mutable struct in Swift); not thread-safe.
/// Deviation from Swift, which does not guard: results or times that are not finite are ignored.
/// </summary>
public sealed class SeeingMonitor
{
    /// <summary>Ratio (scatter / threshold) below which the seeing is good.</summary>
    public const double GoodBelow = 0.5;

    /// <summary>Ratio above which the seeing is poor.</summary>
    public const double PoorAbove = 1.25;

    /// <summary>How far past a boundary the ratio must go before the rating changes (fraction of the boundary).</summary>
    public const double Hysteresis = 0.15;

    /// <summary>Median of a Rayleigh distribution with scale 1, sqrt(4 ln 2).</summary>
    internal static readonly double RayleighMedian = Math.Sqrt(4 * Math.Log(2.0));

    /// <summary>Mode of the stored differences; null when empty or after reset.</summary>
    private AnalysisMode? mode;

    /// <summary>The previous usable vector and its time.</summary>
    private (Point2 Vector, double Time)? last;

    /// <summary>The most recent differences, oldest first.</summary>
    private readonly List<double> differences = new();

    /// <summary>The remembered rating, for hysteresis.</summary>
    private SeeingRating? rating;

    /// <summary>Creates a monitor.</summary>
    /// <param name="capacity">Differences kept (about 2 to 4 s of frames); at least <paramref name="minimumSamples"/>. Default 40.</param>
    /// <param name="minimumSamples">Differences needed before rating; positive. Default 12.</param>
    /// <param name="maxGap">Consecutive usable frames further apart than this, in seconds, are not compared. Default 1.5.</param>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="minimumSamples"/> is not positive or <paramref name="capacity"/> is smaller than it.</exception>
    public SeeingMonitor(int capacity = 40, int minimumSamples = 12, double maxGap = 1.5)
    {
        if (!(capacity >= minimumSamples && minimumSamples > 0))
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least minimumSamples, which must be positive.");
        Capacity = capacity;
        MinimumSamples = minimumSamples;
        MaxGap = maxGap;
    }

    /// <summary>Differences kept (about 2 to 4 s of frames).</summary>
    public int Capacity { get; set; }

    /// <summary>Differences needed before rating.</summary>
    public int MinimumSamples { get; set; }

    /// <summary>Consecutive usable frames further apart than this are not compared, seconds.</summary>
    public double MaxGap { get; set; }

    /// <summary>Forgets the mode, the last frame, the differences and the remembered rating.</summary>
    public void Reset()
    {
        mode = null;
        last = null;
        differences.Clear();
        rating = null;
    }

    /// <summary>Adds a frame's result. Unusable results are skipped; a mode change resets.</summary>
    /// <param name="result">The analysis result.</param>
    /// <param name="time">When the frame was taken, in seconds; must be finite or the frame is ignored.</param>
    public void Add(AnalysisResult result, double time)
    {
        if (!result.IsUsable || !double.IsFinite(time) || Vector(result) is not { } v) return;
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y)) return;
        if (mode != result.Mode) { Reset(); mode = result.Mode; }
        if (last is { } l && time - l.Time <= MaxGap && time > l.Time)
        {
            differences.Add((v - l.Vector).Length);
            if (differences.Count > Capacity) differences.RemoveRange(0, differences.Count - Capacity);
        }
        last = (v, time);
    }

    /// <summary>
    /// The current reading against <paramref name="threshold"/>, null until enough frames have been seen.
    /// Updates the remembered rating (for hysteresis).
    /// </summary>
    /// <param name="threshold">The collimation threshold for the mode and tolerance; a value that is not positive gives null.</param>
    /// <returns>The reading, or null.</returns>
    public SeeingReading? Reading(double threshold)
    {
        if (mode is not { } m || differences.Count < MinimumSamples || !(threshold > 0)) return null;
        double scatter = Stats.Median(differences) / RayleighMedian;
        double ratio = scatter / threshold;
        var next = Rate(ratio, rating);
        rating = next;
        return new SeeingReading(m, next, scatter, ratio);
    }

    /// <summary>Rates a ratio, holding the previous rating until the ratio is clearly past a boundary.</summary>
    /// <param name="ratio">Scatter divided by the threshold.</param>
    /// <param name="previous">The previous rating, or null.</param>
    /// <returns>The new rating.</returns>
    internal static SeeingRating Rate(double ratio, SeeingRating? previous)
    {
        var plain = ratio < GoodBelow ? SeeingRating.Good : ratio > PoorAbove ? SeeingRating.Poor : SeeingRating.Fair;
        if (previous is not { } prev || prev == plain) return plain;
        // Only leave the previous rating once the ratio is clearly past the boundary.
        double h = 1 + Hysteresis;
        return (prev, plain) switch
        {
            (SeeingRating.Good, _) => ratio > GoodBelow * h ? plain : SeeingRating.Good,
            (SeeingRating.Poor, _) => ratio < PoorAbove / h ? plain : SeeingRating.Poor,
            (SeeingRating.Fair, SeeingRating.Good) => ratio < GoodBelow / h ? SeeingRating.Good : SeeingRating.Fair,
            (SeeingRating.Fair, SeeingRating.Poor) => ratio > PoorAbove * h ? SeeingRating.Poor : SeeingRating.Fair,
            _ => plain,
        };
    }

    /// <summary>The per-frame error vector, in the same units as the error (so its length is the error).</summary>
    /// <param name="r">The analysis result.</param>
    /// <returns>The vector, or null when the measurement is missing or the coarse ring radius is not positive.</returns>
    internal static Point2? Vector(AnalysisResult r)
    {
        switch (r.Mode)
        {
            case AnalysisMode.Coarse:
                if (r.Coarse is not { } c || !(c.Outer.Radius > 0)) return null;
                return c.Offset * (1 / c.Outer.Radius);
            default:
                if (r.Fine is not { } f) return null;
                return new Point2(Math.Cos(f.AsymmetryAngle), Math.Sin(f.AsymmetryAngle)) * f.Asymmetry;
        }
    }
}
