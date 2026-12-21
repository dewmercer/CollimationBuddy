// windows/CollimationBuddy.Core/ExposureAssistant.cs
// Purpose:
//   Chooses exposure and ISO so the ring is bright but not clipped (port of ExposureAssistant.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>Adjusts exposure and ISO so the ring is bright but not clipped.</summary>
public static class ExposureAssistant
{
    /// <summary>Tuning values for <see cref="Suggest"/>.</summary>
    public sealed record Configuration
    {
        /// <summary>Desired brightest-ring level (8-bit, 0 to 255). Default 200.</summary>
        public double TargetPeak { get; init; } = 200;

        /// <summary>Relative band around the target inside which nothing changes. Default 0.15.</summary>
        public double Deadband { get; init; } = 0.15;

        /// <summary>Longest exposure the assistant will choose, seconds (keeps the view responsive). Default 0.25.</summary>
        public double MaxExposure { get; init; } = 0.25;

        /// <summary>ISO the assistant falls back to before shortening exposure. Default 200.</summary>
        public double PreferredIso { get; init; } = 200;
    }

    /// <summary>Suggests new settings.</summary>
    /// <param name="current">The settings in use.</param>
    /// <param name="caps">What the camera supports.</param>
    /// <param name="result">The latest analysis.</param>
    /// <param name="configuration">Tuning values; null for the defaults.</param>
    /// <returns>New settings, or null when the current exposure is fine.</returns>
    public static CameraSettings? Suggest(
        CameraSettings current, CameraCapabilities caps, AnalysisResult result, Configuration? configuration = null)
    {
        var cfg = configuration ?? new Configuration();
        double factor;
        if (result.Quality.HasFlag(AnalysisQuality.NoStar))
        {
            factor = 1.5; // Star may be too faint to detect; brighten gradually.
        }
        else if (result.Quality.HasFlag(AnalysisQuality.Saturated) || result.Peak >= 250)
        {
            factor = 0.6;
        }
        else
        {
            double signal = Math.Max(result.Peak - result.Background, 1);
            double raw = (cfg.TargetPeak - result.Background) / signal;
            if (!(Math.Abs(raw - 1) > cfg.Deadband)) return null;
            factor = new ClosedRange(0.5, 2).Clamp(raw);
        }

        var s = current;
        double maxExp = Math.Min(cfg.MaxExposure, caps.ExposureRange.Upper);
        double preferredIso = Math.Max(cfg.PreferredIso, caps.IsoRange.Lower);
        if (factor > 1)
        {
            // Longer exposure first (less noise), then ISO.
            double exp = Math.Min(s.ExposureDuration * factor, maxExp);
            double remaining = factor / (exp / s.ExposureDuration);
            s = s with { ExposureDuration = exp, Iso = caps.IsoRange.Clamp(s.Iso * remaining) };
        }
        else
        {
            // Lower ISO first, down to the preferred value, then shorter exposure.
            double iso = Math.Max(s.Iso * factor, Math.Min(preferredIso, s.Iso));
            double remaining = factor / (iso / s.Iso);
            // Swift builds the range lower...maxExp and would trap if maxExp < lower; clamp defensively instead.
            double exp = Math.Min(Math.Max(s.ExposureDuration * remaining, caps.ExposureRange.Lower), maxExp);
            s = s with { Iso = iso, ExposureDuration = exp };
        }
        s = caps.Clamped(s);
        return s == current ? null : s;
    }
}
