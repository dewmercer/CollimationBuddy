// windows/CollimationBuddy.Core/RollingEstimator.cs
// Purpose:
//   Median-of-N smoothing of analysis results against atmospheric seeing (port of RollingEstimator.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// Smooths frame-to-frame jitter from atmospheric seeing by taking the median of the last N usable
/// measurements. A class here (a mutable struct in Swift); not thread-safe.
/// Deviation from Swift, which does not guard: results with non-finite values are ignored.
/// </summary>
public sealed class RollingEstimator
{
    /// <summary>The smoothed measurement.</summary>
    /// <param name="Mode">Analysis mode of the samples.</param>
    /// <param name="Vector">Median offset vector (coarse: shadow offset in pixels; fine: asymmetry times unit direction).</param>
    /// <param name="Error">Median error metric (coarse: normalized error; fine: asymmetry).</param>
    /// <param name="Radius">Median outer radius (coarse) or core radius (fine), pixels.</param>
    /// <param name="Confidence">0 to 1; high when recent measurements agree with each other.</param>
    /// <param name="SampleCount">Number of samples held, at least 1.</param>
    public sealed record Estimate(
        AnalysisMode Mode, Point2 Vector, double Error, double Radius, double Confidence, int SampleCount);

    /// <summary>One stored measurement.</summary>
    private readonly record struct Sample(Point2 Vector, double Error, double Radius);

    /// <summary>The most recent samples, oldest first; at most <see cref="Capacity"/>.</summary>
    private readonly List<Sample> samples = new();

    /// <summary>Mode of the stored samples; null when empty or after reset.</summary>
    private AnalysisMode? mode;

    /// <summary>Unusable results since the last usable one.</summary>
    private int misses;

    /// <summary>Creates an estimator.</summary>
    /// <param name="capacity">Samples kept; must be positive. Default 15.</param>
    /// <param name="spreadScale">Error spread at which confidence drops to 0.5. Default 0.01.</param>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="capacity"/> is not positive.</exception>
    public RollingEstimator(int capacity = 15, double spreadScale = 0.01)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        Capacity = capacity;
        SpreadScale = spreadScale;
    }

    /// <summary>Samples kept; positive.</summary>
    public int Capacity { get; }

    /// <summary>Error spread at which confidence drops to 0.5.</summary>
    public double SpreadScale { get; set; }

    /// <summary>Forgets all samples and the mode.</summary>
    public void Reset()
    {
        samples.Clear();
        mode = null;
        misses = 0;
    }

    /// <summary>
    /// Adds a frame's result. A few unusable results are ignored (seeing); <see cref="Capacity"/> of them in a row mean
    /// the star is gone and reset history, and so does a mode change. Non-finite results are ignored.
    /// </summary>
    /// <param name="result">The analysis result.</param>
    public void Add(AnalysisResult result)
    {
        if (!result.IsUsable)
        {
            if (++misses >= Capacity) Reset();
            return;
        }
        misses = 0;
        Sample s;
        switch (result.Mode)
        {
            case AnalysisMode.Coarse:
                if (result.Coarse is not { } c) return;
                s = new Sample(c.Offset, c.NormalizedError, c.Outer.Radius);
                break;
            default:
                if (result.Fine is not { } f) return;
                s = new Sample(new Point2(Math.Cos(f.AsymmetryAngle), Math.Sin(f.AsymmetryAngle)) * f.Asymmetry, f.Asymmetry, f.CoreRadius);
                break;
        }
        if (!double.IsFinite(s.Vector.X) || !double.IsFinite(s.Vector.Y) || !double.IsFinite(s.Error) || !double.IsFinite(s.Radius)) return;
        if (mode != result.Mode) { Reset(); mode = result.Mode; }
        samples.Add(s);
        if (samples.Count > Capacity) samples.RemoveRange(0, samples.Count - Capacity);
    }

    /// <summary>The smoothed measurement, or null while no usable sample has been added.</summary>
    public Estimate? Current
    {
        get
        {
            if (mode is not { } m || samples.Count == 0) return null;
            var vector = new Point2(Stats.Median(samples.Select(s => s.Vector.X).ToArray()), Stats.Median(samples.Select(s => s.Vector.Y).ToArray()));
            double radius = Stats.Median(samples.Select(s => s.Radius).ToArray());
            // Error from the median vector (more robust than the median of magnitudes near zero).
            double error = m == AnalysisMode.Coarse ? vector.Length / radius : vector.Length;
            // Spread: median distance of each sample from the median vector, in error units.
            double scale = m == AnalysisMode.Coarse ? radius : 1;
            double spread = samples.Count > 1 ? Stats.Median(samples.Select(s => (s.Vector - vector).Length / scale).ToArray()) : SpreadScale;
            double confidence = 1 / (1 + spread / SpreadScale) * Math.Min(1, (double)samples.Count / Capacity);
            return new Estimate(m, vector, error, radius, confidence, samples.Count);
        }
    }
}
