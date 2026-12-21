// windows/CollimationBuddy.Core/RecordingReport.cs
// Purpose:
//   Re-runs the analysis over recorded frames and summarises what it means for the thresholds
//   (port of RecordingReport.swift), including the plain-text report the Swift tool prints.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text;

namespace CollimationBuddy.Core;

/// <summary>
/// Re-analyses recorded frames and summarises them per analysis mode. Build one with <see cref="Make"/>.
/// Deviation from Swift, whose <c>RollingEstimator</c> does not guard: frames whose measurements are not finite are not
/// added to the smoothing (see <see cref="RollingEstimator"/>).
/// </summary>
public sealed class RecordingReport
{
    /// <summary>The name shown for each quality flag, in the order the report lists them.</summary>
    private static readonly (AnalysisQuality Flag, string Name)[] FlagNames =
    {
        (AnalysisQuality.NoStar, "no star"), (AnalysisQuality.Saturated, "saturated"), (AnalysisQuality.NearEdge, "near edge"),
        (AnalysisQuality.RatioImplausible, "implausible ring ratio"), (AnalysisQuality.PoorFit, "poor fit"), (AnalysisQuality.NoShadow, "no shadow"),
    };

    /// <summary>One re-analysed frame.</summary>
    /// <param name="Index">The frame's number in the recording.</param>
    /// <param name="Time">Seconds since the recording started.</param>
    /// <param name="Mode">The analysis mode.</param>
    /// <param name="Quality">The quality flags of the new analysis.</param>
    /// <param name="Error">Normalized error of this single frame (coarse: offset/R, fine: asymmetry), null if unusable.</param>
    /// <param name="RecordedError">What the app measured at the time, null if it was unusable.</param>
    /// <param name="SmoothedError">Smoothed error after this frame, as the app would show it; null while there is no estimate.</param>
    public sealed record Frame(int Index, double Time, AnalysisMode Mode, AnalysisQuality Quality, double? Error, double? RecordedError, double? SmoothedError);

    /// <summary>The summary of one analysis mode.</summary>
    /// <param name="Mode">The mode.</param>
    /// <param name="Frames">How many frames were recorded in this mode.</param>
    /// <param name="Usable">How many of them gave a usable measurement.</param>
    /// <param name="QualityCounts">How many frames had each flag, by flag name (only flags that occur).</param>
    /// <param name="Median">Median of the single-frame error; null when no frame was usable.</param>
    /// <param name="P10">10th percentile of the single-frame error; null when none was usable.</param>
    /// <param name="P90">90th percentile of the single-frame error; null when none was usable.</param>
    /// <param name="Spread">Robust frame-to-frame spread (seeing): 1.4826 times the MAD; null with fewer than 3 usable frames.</param>
    /// <param name="UnderThreshold">Fraction of usable frames under each tolerance's threshold (empty when none was usable).</param>
    /// <param name="WouldDeclareCollimated">Whether "Collimated" would have been reached (3 s hold), per tolerance.</param>
    /// <param name="MaxChangeFromRecorded">Largest single-frame difference between this analysis and the recorded one; null when no frame had both.</param>
    public sealed record ModeSummary(
        AnalysisMode Mode,
        int Frames,
        int Usable,
        IReadOnlyDictionary<string, int> QualityCounts,
        double? Median,
        double? P10,
        double? P90,
        double? Spread,
        IReadOnlyDictionary<CollimationTolerance, double> UnderThreshold,
        IReadOnlyDictionary<CollimationTolerance, bool> WouldDeclareCollimated,
        double? MaxChangeFromRecorded);

    /// <summary>Creates a report.</summary>
    /// <param name="frames">The re-analysed frames, in recording order.</param>
    /// <param name="summaries">One summary per mode that occurs, coarse first.</param>
    private RecordingReport(IReadOnlyList<Frame> frames, IReadOnlyList<ModeSummary> summaries)
    {
        Frames = frames;
        Summaries = summaries;
    }

    /// <summary>The re-analysed frames, in recording order.</summary>
    public IReadOnlyList<Frame> Frames { get; }

    /// <summary>One summary per mode that occurs, coarse first.</summary>
    public IReadOnlyList<ModeSummary> Summaries { get; }

    /// <summary>Re-analyses the frames and builds the report.</summary>
    /// <param name="recorded">The frames from <see cref="FrameRecording.Load"/> (may be empty).</param>
    /// <returns>The report; with no frames it has no summaries.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="recorded"/> is null.</exception>
    public static RecordingReport Make(IEnumerable<LoadedFrame> recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        var frames = new List<Frame>();
        var estimators = new Dictionary<AnalysisMode, RollingEstimator>();
        var detectors = new Dictionary<(CollimationTolerance, AnalysisMode), CollimationDetector>();
        var declared = new HashSet<(CollimationTolerance, AnalysisMode)>();

        foreach (var (record, image) in recorded)
        {
            var mode = record.AnalysisMode;
            var result = RingAnalyzer.Analyze(image, mode);
            if (!estimators.TryGetValue(mode, out var estimator)) estimators[mode] = estimator = new RollingEstimator();
            estimator.Add(result);
            var estimate = estimator.Current;
            foreach (var tolerance in CollimationToleranceExtensions.AllCases)
            {
                if (!detectors.TryGetValue((tolerance, mode), out var d)) detectors[(tolerance, mode)] = d = new CollimationDetector();
                d.Update(estimate, CollimationThresholds.Threshold(mode, tolerance), record.Time);
                if (d.IsCollimated) declared.Add((tolerance, mode));
            }
            frames.Add(new Frame(record.Index, record.Time, mode, result.Quality, ErrorOf(result), ErrorOf(record.Result), estimate?.Error));
        }

        var summaries = new List<ModeSummary>();
        foreach (var mode in new[] { AnalysisMode.Coarse, AnalysisMode.Fine })
        {
            var fs = frames.Where(f => f.Mode == mode).ToList();
            if (fs.Count == 0) continue;
            var errors = fs.Where(f => f.Error.HasValue).Select(f => f.Error!.Value).ToList();
            errors.Sort();
            var counts = new Dictionary<string, int>();
            foreach (var f in fs)
                foreach (var (flag, name) in FlagNames)
                    if ((f.Quality & flag) != 0) counts[name] = counts.GetValueOrDefault(name) + 1;
            double? median = errors.Count == 0 ? null : Stats.Median(errors);
            var under = new Dictionary<CollimationTolerance, double>();
            if (errors.Count > 0)
            {
                foreach (var t in CollimationToleranceExtensions.AllCases)
                {
                    double th = CollimationThresholds.Threshold(mode, t);
                    under[t] = (double)errors.Count(e => e < th) / errors.Count;
                }
            }
            var changes = fs.Where(f => f.Error.HasValue && f.RecordedError.HasValue).Select(f => Math.Abs(f.Error!.Value - f.RecordedError!.Value));
            summaries.Add(new ModeSummary(
                mode, fs.Count, errors.Count, counts, median, Percentile(errors, 0.1), Percentile(errors, 0.9),
                errors.Count > 2 ? 1.4826 * Stats.Mad(errors, median ?? 0) : null,
                under,
                CollimationToleranceExtensions.AllCases.ToDictionary(t => t, t => declared.Contains((t, mode))),
                SwiftMath.Max(changes)));
        }
        return new RecordingReport(frames, summaries);
    }

    /// <summary>The single-frame error of a result.</summary>
    /// <param name="r">The analysis result.</param>
    /// <returns>Coarse: offset/R; fine: asymmetry; null when the result is not usable.</returns>
    internal static double? ErrorOf(AnalysisResult r)
    {
        if (!r.IsUsable) return null;
        return r.Mode == AnalysisMode.Coarse ? r.Coarse?.NormalizedError : r.Fine?.Asymmetry;
    }

    /// <summary>A percentile of sorted values, by nearest rank (rounding half away from zero, as Swift does).</summary>
    /// <param name="sorted">Values in ascending order.</param>
    /// <param name="p">The fraction, 0 to 1.</param>
    /// <returns>The value, or null when the list is empty.</returns>
    internal static double? Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return null;
        return sorted[Math.Min(sorted.Count - 1, (int)Math.Round((sorted.Count - 1) * p, MidpointRounding.AwayFromZero))];
    }

    /// <summary>Formats a fraction as a percentage with two decimals, "–" (an en dash) when null.</summary>
    /// <param name="v">The fraction, or null.</param>
    /// <returns>For example "6.91%".</returns>
    private static string Pct(double? v) => v is { } x ? SwiftFormat.Fixed(x * 100, 2) + "%" : "\u2013";

    /// <summary>A plain-text report for the terminal, equal to Swift's for the same recording (lines joined by "\n", no final newline).</summary>
    /// <param name="perFrame">Whether to list every frame before the summaries.</param>
    /// <returns>The report.</returns>
    public string Text(bool perFrame)
    {
        var lines = new List<string>();
        if (perFrame)
        {
            lines.Add("frame   time  mode    error   smoothed  recorded  flags");
            foreach (var f in Frames)
            {
                string flags = string.Join(", ", FlagNames.Where(n => (f.Quality & n.Flag) != 0).Select(n => n.Name));
                // Swift's %-6@ and %8@ ignore their widths for string arguments, so those values are not padded.
                lines.Add(f.Index.ToString(CultureInfo.InvariantCulture).PadLeft(5) + " " + SwiftFormat.Fixed(f.Time, 1).PadLeft(6)
                    + "  " + ModeName(f.Mode) + " " + Pct(f.Error) + " " + Pct(f.SmoothedError) + " " + Pct(f.RecordedError) + "  " + flags);
            }
            lines.Add("");
        }
        foreach (var s in Summaries)
        {
            lines.Add($"{Capitalized(ModeName(s.Mode))}: {s.Frames} frames, {s.Usable} usable");
            if (s.QualityCounts.Count > 0)
                lines.Add("  flags: " + string.Join(", ", s.QualityCounts.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value}")));
            lines.Add($"  error: median {Pct(s.Median)}, 10\u201390% {Pct(s.P10)}\u2013{Pct(s.P90)}, seeing spread {Pct(s.Spread)}");
            foreach (var t in CollimationToleranceExtensions.AllCases)
            {
                double th = CollimationThresholds.Threshold(s.Mode, t);
                lines.Add($"  {t.Title().PadRight(8)} threshold {Pct(th)}: "
                    + $"{Pct(s.UnderThreshold.TryGetValue(t, out var u) ? u : null)} of frames under, "
                    + (s.WouldDeclareCollimated.GetValueOrDefault(t) ? "would show Collimated" : "would not show Collimated"));
            }
            if (s.MaxChangeFromRecorded is { } c)
                lines.Add($"  largest difference from the app's measurement at the time: {Pct(c)}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>The Swift raw value of a mode.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>"coarse" or "fine".</returns>
    private static string ModeName(AnalysisMode mode) => mode == AnalysisMode.Coarse ? "coarse" : "fine";

    /// <summary>Upper-cases the first letter (Swift's <c>capitalized</c> for the lowercase mode names).</summary>
    /// <param name="s">A lowercase word.</param>
    /// <returns>The word with its first letter in upper case.</returns>
    private static string Capitalized(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>C-style number formatting that matches Swift's <c>String(format:)</c> where .NET differs.</summary>
internal static class SwiftFormat
{
    /// <summary>
    /// Formats like <c>%.Nf</c>: exact decimal value of the double, rounded half to even on that exact value
    /// (.NET rounds exact ties such as 1.25 to "1.3"; printf gives "1.2").
    /// </summary>
    /// <param name="value">The number.</param>
    /// <param name="decimals">Digits after the point, 0 to 20.</param>
    /// <returns>The text; "nan", "inf" or "-inf" for non-finite values, as printf writes them.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="decimals"/> is outside 0 to 20.</exception>
    public static string Fixed(double value, int decimals)
    {
        if (decimals < 0 || decimals > 20) throw new ArgumentOutOfRangeException(nameof(decimals));
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        bool negative = value < 0 || (value == 0 && double.IsNegative(value));
        // 60 digits show the exact value of every double this code formats (finite expansions of binary fractions need more
        // only for tiny numbers, where the remainder cannot be exactly half anyway).
        string exact = Math.Abs(value).ToString("F60", CultureInfo.InvariantCulture);
        int dot = exact.IndexOf('.');
        var digits = new StringBuilder(exact[..dot] + exact.Substring(dot + 1, decimals));
        string rest = exact[(dot + 1 + decimals)..];
        bool roundUp = rest[0] > '5' || (rest[0] == '5' && (rest.Skip(1).Any(ch => ch != '0') || (digits[^1] - '0') % 2 == 1));
        if (roundUp)
        {
            int i = digits.Length - 1;
            while (i >= 0 && digits[i] == '9') digits[i--] = '0';
            if (i >= 0) digits[i]++;
            else digits.Insert(0, '1');
        }
        string all = digits.ToString();
        string text = decimals == 0 ? all : all[..^decimals] + "." + all[^decimals..];
        return (negative ? "-" : "") + text;
    }
}
