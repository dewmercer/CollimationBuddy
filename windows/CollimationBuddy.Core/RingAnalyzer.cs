// windows/CollimationBuddy.Core/RingAnalyzer.cs
// Purpose:
//   Measures how far a defocused SCT star is from collimation (port of RingAnalyzer.swift).
//   Coarse mode fits circles to the outer edge of the defocused disk and to the secondary
//   mirror's shadow and reports their offset; fine mode reports the first azimuthal harmonic
//   of ring brightness around a near-focus core. The port keeps the Swift iteration and
//   arithmetic order so results agree to within rounding.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>Tuning of <see cref="RingAnalyzer"/>; the defaults are the Swift defaults.</summary>
public sealed record RingAnalyzerConfiguration
{
    /// <summary>Minimum peak-over-background difference (8-bit levels) to call it a star; 0 to 255.</summary>
    public double MinContrast { get; init; } = 25;

    /// <summary>Minimum star area in pixels; 1 or more.</summary>
    public int MinArea { get; init; } = 80;

    /// <summary>Number of radial rays used to find edges; 1 or more.</summary>
    public int RayCount { get; init; } = 180;

    /// <summary>Ray sampling step in pixels; positive.</summary>
    public double RayStep { get; init; } = 0.5;

    /// <summary>Pixel value treated as clipped; 0 to 255.</summary>
    public byte SaturationLevel { get; init; } = 250;

    /// <summary>Fraction of star pixels allowed to be clipped before flagging Saturated; 0 to 1.</summary>
    public double MaxSaturatedFraction { get; init; } = 0.02;

    /// <summary>Lower end of the plausible shadow/ring radius ratio for an SCT (inclusive); 0 to RadiusRatioMax.</summary>
    public double RadiusRatioMin { get; init; } = 0.2;

    /// <summary>Upper end of the plausible shadow/ring radius ratio for an SCT (inclusive); RadiusRatioMin to 1.</summary>
    public double RadiusRatioMax { get; init; } = 0.6;

    /// <summary>Circle-fit RMS (fraction of outer radius) above which the fit is PoorFit; positive.</summary>
    public double MaxRmsFraction { get; init; } = 0.04;

    /// <summary>The star must stay this many outer radii away from the frame edge; 0 or more.</summary>
    public double EdgeMarginRadii { get; init; } = 1.1;

    /// <summary>Inner radius of the fine-mode annulus, in core HWHMs (about the first dark ring); positive.</summary>
    public double FineAnnulusMin { get; init; } = 2.4;

    /// <summary>Outer radius of the fine-mode annulus, in core HWHMs (about the third bright ring); above FineAnnulusMin.</summary>
    public double FineAnnulusMax { get; init; } = 8.0;

    /// <summary>Number of fine-mode azimuthal sectors; 1 or more.</summary>
    public int FineSectors { get; init; } = 36;
}

/// <summary>
/// Measures how far a defocused SCT star is from collimation.
/// Coarse mode: the defocused star is a bright disk with the dark shadow of the secondary mirror in
/// it; the analyser fits circles to the outer edge and the shadow edge and reports their offset.
/// Fine mode: near focus, a miscollimated star shows rings brighter on one side; the analyser
/// reports the first azimuthal harmonic of ring brightness around the core.
/// </summary>
public static class RingAnalyzer
{
    /// <summary>Default configuration used when none is given.</summary>
    private static readonly RingAnalyzerConfiguration DefaultConfiguration = new();

    /// <summary>Analyses one frame.</summary>
    /// <param name="image">The frame.</param>
    /// <param name="mode">Coarse (defocused disk) or fine (near focus).</param>
    /// <param name="configuration">Tuning; null for the defaults.</param>
    /// <returns>The result; frames without a usable star are flagged (for example NoStar), never thrown.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="image"/> is null.</exception>
    public static AnalysisResult Analyze(LumaImage image, AnalysisMode mode = AnalysisMode.Coarse,
        RingAnalyzerConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        var cfg = configuration ?? DefaultConfiguration;
        return mode == AnalysisMode.Coarse ? AnalyzeCoarse(image, cfg) : AnalyzeFine(image, cfg);
    }

    // MARK: - Shared steps

    /// <summary>Background and peak levels plus the full histogram.</summary>
    /// <param name="Background">Median of the 2-pixel border, 0 to 255 (255 when the image has no border, e.g. 1 pixel wide).</param>
    /// <param name="Peak">99.9th percentile of all pixels, 0 to 255.</param>
    /// <param name="Histogram">256-bin histogram of all pixels.</param>
    internal readonly record struct Levels(double Background, double Peak, int[] Histogram);

    /// <summary>Background = median of the 2-pixel image border; peak = 99.9th percentile.</summary>
    /// <param name="img">The image.</param>
    /// <returns>The levels.</returns>
    internal static Levels ComputeLevels(LumaImage img)
    {
        var border = new int[256];
        int borderCount = 0;
        int bw = Math.Min(2, Math.Min(img.Width / 2, img.Height / 2));
        for (int y = 0; y < img.Height; y++)
        {
            bool isEdgeRow = y < bw || y >= img.Height - bw;
            for (int x = 0; x < img.Width; x++)
            {
                if (!(isEdgeRow || x < bw || x >= img.Width - bw)) continue;
                border[img[x, y]] += 1;
                borderCount += 1;
            }
        }
        var hist = img.Histogram();
        return new Levels(
            Percentile(border, borderCount, 0.5),
            Percentile(hist, img.Pixels.Length, 0.999),
            hist);
    }

    /// <summary>Smallest value whose cumulative count reaches ceil(total * p) (at least 1).</summary>
    /// <param name="hist">Histogram (counts per value).</param>
    /// <param name="total">Sum of the counts; 0 or more.</param>
    /// <param name="p">Fraction, 0 to 1.</param>
    /// <returns>The value, 0 to hist.Length - 1; hist.Length - 1 when the target is never reached (e.g. an empty histogram).</returns>
    internal static int Percentile(int[] hist, int total, double p)
    {
        int target = (int)Math.Ceiling(total * p);
        int acc = 0;
        for (int v = 0; v < hist.Length; v++)
        {
            acc += hist[v];
            if (acc >= Math.Max(target, 1)) return v;
        }
        return hist.Length - 1;
    }

    /// <summary>Otsu threshold over the histogram between background and peak, clamped to a sane band.</summary>
    /// <param name="lv">The levels.</param>
    /// <returns>The threshold, within background + 0.15 to 0.6 of the span (or background + 0.3 of the span as a fallback).</returns>
    internal static double Threshold(Levels lv)
    {
        int lo = (int)Math.Round(lv.Background, MidpointRounding.AwayFromZero);
        int hi = (int)Math.Round(lv.Peak, MidpointRounding.AwayFromZero);
        double span = lv.Peak - lv.Background;
        double fallback = lv.Background + 0.3 * span;
        if (!(hi > lo + 2)) return fallback;
        long total = 0, sum = 0;
        for (int v = lo; v <= hi; v++) { total += lv.Histogram[v]; sum += (long)v * lv.Histogram[v]; }
        if (!(total > 0)) return fallback;
        long wB = 0, sumB = 0;
        double best = -1.0, bestT = fallback;
        for (int t = lo; t < hi; t++)
        {
            wB += lv.Histogram[t];
            sumB += (long)t * lv.Histogram[t];
            long wF = total - wB;
            if (!(wB > 0 && wF > 0)) continue;
            double mB = (double)sumB / wB, mF = (double)(sum - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > best) { best = between; bestT = t + 0.5; }
        }
        return SwiftMin(SwiftMax(bestT, lv.Background + 0.15 * span), lv.Background + 0.6 * span);
    }

    /// <summary>An 8-connected set of pixels with its bounding box.</summary>
    internal sealed class Component
    {
        /// <summary>Linear pixel indices (y * width + x) in discovery order.</summary>
        public List<int> Pixels { get; } = new();

        /// <summary>Smallest column; the image width while empty.</summary>
        public int MinX { get; set; }

        /// <summary>Smallest row; the image height while empty.</summary>
        public int MinY { get; set; }

        /// <summary>Largest column; -1 while empty.</summary>
        public int MaxX { get; set; }

        /// <summary>Largest row; -1 while empty.</summary>
        public int MaxY { get; set; }

        /// <summary>True when any pixel lies on the outermost row or column of the image.</summary>
        public bool TouchesEdge { get; set; }
    }

    /// <summary>Largest 8-connected component of pixels above <paramref name="threshold"/> (explicit stack, no recursion).</summary>
    /// <param name="img">The image.</param>
    /// <param name="threshold">Pixels strictly above this level belong to components.</param>
    /// <returns>The largest component (the first found on a tie), or null when no pixel is above the threshold.</returns>
    internal static Component? LargestComponent(LumaImage img, double threshold)
    {
        int w = img.Width, h = img.Height;
        var visited = new bool[w * h];
        Component? best = null;
        var stack = new Stack<int>();
        for (int start = 0; start < w * h; start++)
        {
            if (visited[start] || !(img.Pixels[start] > threshold)) continue;
            var comp = new Component { MinX = w, MinY = h, MaxX = -1, MaxY = -1, TouchesEdge = false };
            visited[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                comp.Pixels.Add(i);
                int x = i % w, y = i / w;
                comp.MinX = Math.Min(comp.MinX, x); comp.MaxX = Math.Max(comp.MaxX, x);
                comp.MinY = Math.Min(comp.MinY, y); comp.MaxY = Math.Max(comp.MaxY, y);
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) comp.TouchesEdge = true;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (!(ny >= 0 && ny < h)) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (!(nx >= 0 && nx < w && (dx != 0 || dy != 0))) continue;
                        int j = ny * w + nx;
                        if (!visited[j] && img.Pixels[j] > threshold)
                        {
                            visited[j] = true;
                            stack.Push(j);
                        }
                    }
                }
            }
            if (comp.Pixels.Count > (best?.Pixels.Count ?? 0)) best = comp;
        }
        return best;
    }

    /// <summary>The component plus its enclosed holes.</summary>
    /// <param name="comp">A non-empty component.</param>
    /// <param name="w">Width of the image the component came from.</param>
    /// <returns>The filled area in pixels (at least the component size) and its centroid.</returns>
    internal static (int Area, Point2 Centroid) FilledRegion(Component comp, int w)
    {
        // Local grid with a 1-pixel pad so the outside flood can go around the component.
        int gw = comp.MaxX - comp.MinX + 3, gh = comp.MaxY - comp.MinY + 3;
        var grid = new byte[gw * gh]; // 0 unknown, 1 star, 2 outside
        foreach (int i in comp.Pixels)
            grid[(i / w - comp.MinY + 1) * gw + (i % w - comp.MinX + 1)] = 1;
        var stack = new Stack<int>();
        stack.Push(0);
        grid[0] = 2;
        Span<int> nxs = stackalloc int[4];
        Span<int> nys = stackalloc int[4];
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            int x = i % gw, y = i / gw;
            nxs[0] = x - 1; nys[0] = y;
            nxs[1] = x + 1; nys[1] = y;
            nxs[2] = x; nys[2] = y - 1;
            nxs[3] = x; nys[3] = y + 1;
            for (int n = 0; n < 4; n++)
            {
                int nx = nxs[n], ny = nys[n];
                if (nx >= 0 && ny >= 0 && nx < gw && ny < gh && grid[ny * gw + nx] == 0)
                {
                    grid[ny * gw + nx] = 2;
                    stack.Push(ny * gw + nx);
                }
            }
        }
        int area = 0;
        double sx = 0.0, sy = 0.0;
        for (int gy = 0; gy < gh; gy++)
        {
            for (int gx = 0; gx < gw; gx++)
            {
                if (grid[gy * gw + gx] == 2) continue;
                area += 1;
                sx += gx + comp.MinX - 1;
                sy += gy + comp.MinY - 1;
            }
        }
        return (area, new Point2(sx / area, sy / area));
    }

    /// <summary>Samples a smoothed intensity profile along a ray. Stops at the image edge.</summary>
    /// <param name="img">The image.</param>
    /// <param name="c">Ray origin.</param>
    /// <param name="angle">Ray direction, radians.</param>
    /// <param name="maxRadius">Ray length, pixels; 0 or more.</param>
    /// <param name="step">Sampling step, pixels; positive.</param>
    /// <returns>The [1/4, 1/2, 1/4]-smoothed samples (unsmoothed when fewer than 3) and whether the ray left the image.</returns>
    internal static (double[] Values, bool Clipped) Profile(LumaImage img, Point2 c, double angle, double maxRadius, double step)
    {
        double dx = Math.Cos(angle), dy = Math.Sin(angle);
        int n = (int)(maxRadius / step) + 1;
        var raw = new List<double>(Math.Max(n, 0));
        bool clipped = false;
        for (int i = 0; i < n; i++)
        {
            double r = i * step;
            double? v = img.Sample(c.X + dx * r, c.Y + dy * r);
            if (v is null) { clipped = true; break; }
            raw.Add(v.Value);
        }
        if (raw.Count < 3) return (raw.ToArray(), clipped);
        var output = raw.ToArray();
        for (int i = 1; i < raw.Count - 1; i++) output[i] = 0.25 * raw[i - 1] + 0.5 * raw[i] + 0.25 * raw[i + 1];
        return (output, clipped);
    }

    // MARK: - Coarse

    /// <summary>Coarse analysis: circles fitted to the outer edge of the defocused disk and to the shadow edge.</summary>
    /// <param name="img">The image.</param>
    /// <param name="cfg">The configuration.</param>
    /// <returns>The result, with <see cref="AnalysisResult.Coarse"/> set when both circles were fitted.</returns>
    internal static AnalysisResult AnalyzeCoarse(LumaImage img, RingAnalyzerConfiguration cfg)
    {
        var lv = ComputeLevels(img);
        var quality = AnalysisQuality.None;
        Point2? starCenter = null;
        double? starRadius = null;
        double saturatedFraction = 0;

        // Purpose: builds the result from the current local state, optionally with the measurement.
        // Param coarse: The coarse measurement, or null when the analysis stopped early.
        // Returns: the analysis result carrying the quality flags and star data gathered so far.
        AnalysisResult Make(CoarseMeasurement? coarse = null) => new(
            AnalysisMode.Coarse, quality, img.Width, img.Height, lv.Background, lv.Peak,
            starCenter, starRadius, saturatedFraction, coarse, null, null);

        Component? comp = null;
        if (!(lv.Peak - lv.Background >= cfg.MinContrast)
            || (comp = LargestComponent(img, Threshold(lv))) is null
            || !(comp.Pixels.Count >= cfg.MinArea))
        {
            quality |= AnalysisQuality.NoStar;
            return Make();
        }

        // Rough star geometry from the filled region.
        var filled = FilledRegion(comp, img.Width);
        double r0 = Math.Sqrt(filled.Area / Math.PI);
        starCenter = filled.Centroid;
        starRadius = r0;
        if (comp.TouchesEdge) quality |= AnalysisQuality.NearEdge;

        // Saturation and ring brightness.
        var ringValues = new int[256];
        int saturated = 0;
        foreach (int i in comp.Pixels)
        {
            byte v = img.Pixels[i];
            ringValues[v] += 1;
            if (v >= cfg.SaturationLevel) saturated += 1;
        }
        saturatedFraction = (double)saturated / comp.Pixels.Count;
        if (saturatedFraction > cfg.MaxSaturatedFraction) quality |= AnalysisQuality.Saturated;
        double ringLevel = Percentile(ringValues, comp.Pixels.Count, 0.6);
        double edgeLevel = lv.Background + 0.5 * (ringLevel - lv.Background);

        // Edge points, then a second pass of rays from each fitted center.
        Point2 outerCenter = filled.Centroid, innerCenter = filled.Centroid;
        CircleFitResult? outerFit = null, innerFit = null;
        int clippedRays = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            var o = EdgePoints(img, outerCenter, 1.6 * r0, edgeLevel, lv.Background, cfg);
            var ip = EdgePoints(img, innerCenter, 1.6 * r0, edgeLevel, lv.Background, cfg);
            clippedRays = o.Clipped;
            outerFit = o.Outer.Count >= cfg.RayCount / 3 ? CircleFit.Robust(o.Outer) : null;
            innerFit = ip.Inner.Count >= cfg.RayCount / 2 ? CircleFit.Robust(ip.Inner) : null;
            if (outerFit is not { } of) break;
            outerCenter = of.Circle.Center;
            innerCenter = innerFit is { } inf ? inf.Circle.Center : outerCenter;
        }
        if (clippedRays > 0) quality |= AnalysisQuality.NearEdge;

        if (outerFit is not { } outer)
        {
            quality |= AnalysisQuality.PoorFit;
            return Make();
        }
        starCenter = outer.Circle.Center;
        starRadius = outer.Circle.Radius;
        double rOuter = outer.Circle.Radius;
        var c = outer.Circle.Center;
        double margin = cfg.EdgeMarginRadii * rOuter;
        if (c.X < margin || c.Y < margin || (img.Width - 1) - c.X < margin || (img.Height - 1) - c.Y < margin)
            quality |= AnalysisQuality.NearEdge;
        if (innerFit is not { } inner)
        {
            quality |= AnalysisQuality.NoShadow;
            return Make();
        }
        double ratio = inner.Circle.Radius / rOuter;
        if (!(cfg.RadiusRatioMin <= ratio && ratio <= cfg.RadiusRatioMax)) quality |= AnalysisQuality.RatioImplausible;
        if (outer.RmsResidual > cfg.MaxRmsFraction * rOuter || inner.RmsResidual > cfg.MaxRmsFraction * rOuter)
            quality |= AnalysisQuality.PoorFit;

        var offset = inner.Circle.Center - outer.Circle.Center;
        return Make(new CoarseMeasurement(
            outer.Circle,
            inner.Circle,
            offset,
            offset.Length / rOuter,
            offset.Angle,
            outer.RmsResidual,
            inner.RmsResidual));
    }

    /// <summary>
    /// Casts rays from <paramref name="center"/>; returns the last falling edge (outer ring edge) and,
    /// when the ray starts in shadow, the first rising edge (shadow edge), with sub-pixel interpolation.
    /// </summary>
    /// <param name="img">The image.</param>
    /// <param name="center">Ray origin.</param>
    /// <param name="maxRadius">Ray length, pixels; 0 or more.</param>
    /// <param name="level">Global edge level used to locate the ring on each ray.</param>
    /// <param name="background">Background level.</param>
    /// <param name="cfg">The configuration (ray count and step).</param>
    /// <returns>Outer and inner edge points (each up to RayCount) and the number of rays that left the image.</returns>
    internal static (List<Point2> Outer, List<Point2> Inner, int Clipped) EdgePoints(
        LumaImage img, Point2 center, double maxRadius, double level, double background, RingAnalyzerConfiguration cfg)
    {
        var outer = new List<Point2>();
        var inner = new List<Point2>();
        int clipped = 0;
        double step = cfg.RayStep;
        for (int k = 0; k < cfg.RayCount; k++)
        {
            double a = 2 * Math.PI * k / cfg.RayCount;
            var (v, wasClipped) = Profile(img, center, a, maxRadius, step);
            if (wasClipped) clipped += 1;
            if (!(v.Length >= 3)) continue;
            var dir = new Point2(Math.Cos(a), Math.Sin(a));

            // Locate the ring along this ray with the global level, then re-measure both edges at
            // half of this ray's own ring brightness. A per-ray level keeps brightness gradients
            // across the ring (common when miscollimated) from biasing the edges.
            int? o0 = wasClipped ? null : OuterCrossing(v, level);
            int? i0 = InnerCrossing(v, level);
            int start = i0 ?? 0, end = o0 ?? (v.Length - 1);
            double localLevel = level;
            if (end > start + 2)
            {
                double plateau = Stats.Median(v[start..(end + 1)]);
                localLevel = background + 0.5 * (plateau - background);
            }
            if (!wasClipped && OuterCrossing(v, localLevel) is { } io)
            {
                double r = (io + (v[io] - localLevel) / (v[io] - v[io + 1])) * step;
                outer.Add(center + dir * r);
            }
            if (InnerCrossing(v, localLevel) is { } ii)
            {
                double r = ((ii - 1) + (localLevel - v[ii - 1]) / (v[ii] - v[ii - 1])) * step;
                inner.Add(center + dir * r);
            }
        }
        return (outer, inner, clipped);
    }

    /// <summary>Last index at/above <paramref name="level"/> followed by one below it (outer ring edge).</summary>
    /// <param name="v">The profile.</param>
    /// <param name="level">The level.</param>
    /// <returns>The index, 0 to v.Length - 2, or null when there is no such falling edge.</returns>
    internal static int? OuterCrossing(double[] v, double level)
    {
        for (int i = v.Length - 2; i >= 0; i--)
            if (v[i] >= level && v[i + 1] < level) return i;
        return null;
    }

    /// <summary>When the ray starts in shadow, the first index at/above <paramref name="level"/> (shadow edge).</summary>
    /// <param name="v">The profile; must not be empty.</param>
    /// <param name="level">The level.</param>
    /// <returns>The index, 1 to v.Length - 1, or null when v[0] is not below the level or the level is never reached.</returns>
    /// <exception cref="IndexOutOfRangeException">When <paramref name="v"/> is empty.</exception>
    internal static int? InnerCrossing(double[] v, double level)
    {
        if (!(v[0] < level)) return null;
        for (int i = 1; i < v.Length; i++)
            if (v[i] >= level) return i;
        return null;
    }

    // MARK: - Fine

    /// <summary>
    /// Radius of the circle around <paramref name="c"/> holding half the light above
    /// <paramref name="floor"/> within <paramref name="maxR"/>. A standard focus measure: it shrinks
    /// as the star gets sharper.
    /// </summary>
    /// <param name="img">The image.</param>
    /// <param name="c">Star centre.</param>
    /// <param name="bg">Background level subtracted from each pixel.</param>
    /// <param name="maxR">Radius of the measured disk, pixels.</param>
    /// <param name="floor">Background-subtracted pixels at or below this are ignored.</param>
    /// <returns>The half-flux radius in pixels (0 to maxR), or null when maxR is below 2, the disk misses the image, or there is no flux.</returns>
    internal static double? HalfFluxRadius(LumaImage img, Point2 c, double bg, double maxR, double floor)
    {
        if (!(maxR >= 2)) return null;
        // Width in pixels of each radial flux bin; fixed at 0.25 (must be greater than 0).
        const double binSize = 0.25;
        var flux = new double[(int)(maxR / binSize) + 1];
        int x0 = Math.Max(0, (int)(c.X - maxR)), x1 = Math.Min(img.Width - 1, (int)(c.X + maxR) + 1);
        int y0 = Math.Max(0, (int)(c.Y - maxR)), y1 = Math.Min(img.Height - 1, (int)(c.Y + maxR) + 1);
        if (!(x0 <= x1 && y0 <= y1)) return null;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double dx = x - c.X, dy = y - c.Y;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (!(r <= maxR)) continue;
                double v = img[x, y] - bg;
                if (!(v > floor)) continue;
                flux[(int)(r / binSize)] += v;
            }
        }
        double total = 0;
        foreach (double f in flux) total += f; // Sequential, like Swift's reduce.
        if (!(total > 0)) return null;
        double acc = 0.0;
        for (int k = 0; k < flux.Length; k++)
        {
            double f = flux[k];
            if (!(f > 0)) continue;
            if (acc + f >= total / 2) return (k + (total / 2 - acc) / f) * binSize;
            acc += f;
        }
        return null;
    }

    /// <summary>Fine analysis: core centre, HWHM, half-flux radius and ring asymmetry.</summary>
    /// <param name="img">The image.</param>
    /// <param name="cfg">The configuration.</param>
    /// <returns>The result, with <see cref="AnalysisResult.Fine"/> set when the sector profile was measured.</returns>
    internal static AnalysisResult AnalyzeFine(LumaImage img, RingAnalyzerConfiguration cfg)
    {
        var lv = ComputeLevels(img);
        var quality = AnalysisQuality.None;
        Point2? starCenter = null;
        double? starRadius = null;
        double saturatedFraction = 0;
        double? halfFlux = null;

        // Purpose: builds the result from the current local state, optionally with the measurement.
        // Param fine: The fine measurement, or null when the analysis stopped early.
        // Returns: the analysis result carrying the quality flags and star data gathered so far.
        AnalysisResult Make(FineMeasurement? fine = null) => new(
            AnalysisMode.Fine, quality, img.Width, img.Height, lv.Background, lv.Peak,
            starCenter, starRadius, saturatedFraction, null, fine, halfFlux);

        double maxPixel = 0;
        foreach (byte p in img.Pixels) if (p > maxPixel) maxPixel = p;
        Component? core = null;
        if (!(maxPixel - lv.Background >= cfg.MinContrast)
            || (core = LargestComponent(img, lv.Background + 0.5 * (maxPixel - lv.Background))) is null)
        {
            quality |= AnalysisQuality.NoStar;
            return Make();
        }
        // Brightness-weighted core centroid.
        double sw = 0.0, sx = 0.0, sy = 0.0;
        int saturated = 0;
        foreach (int i in core.Pixels)
        {
            double v = img.Pixels[i];
            if (img.Pixels[i] >= cfg.SaturationLevel) saturated += 1;
            double wgt = v - lv.Background;
            sw += wgt; sx += wgt * (i % img.Width); sy += wgt * (i / img.Width);
        }
        var cc = new Point2(sx / sw, sy / sw);
        starCenter = cc;
        saturatedFraction = (double)saturated / core.Pixels.Count;
        // The core of a near-focus star is often clipped; only flag heavy clipping.
        if (saturatedFraction > 0.5) quality |= AnalysisQuality.Saturated;

        // Focus: half-flux radius over the whole star (also while still defocused into a ring).
        double extent = (double)Math.Max(core.MaxX - core.MinX, core.MaxY - core.MinY) / 2;
        double edgeRoom = SwiftMin(SwiftMin(SwiftMin(cc.X, cc.Y), (img.Width - 1) - cc.X), (img.Height - 1) - cc.Y);
        halfFlux = HalfFluxRadius(
            img, cc, lv.Background,
            SwiftMin(SwiftMax(3 * extent, 12), edgeRoom),
            SwiftMax(3, 0.03 * (maxPixel - lv.Background)));

        // Azimuthally averaged profile -> HWHM of the core.
        double maxR = SwiftMin(SwiftMin(SwiftMin(cc.X, cc.Y), (img.Width - 1) - cc.X), (img.Height - 1) - cc.Y);
        if (!(maxR > 4))
        {
            quality |= AnalysisQuality.NearEdge;
            return Make();
        }
        double center0 = img.Sample(cc.X, cc.Y) ?? maxPixel;
        double half = lv.Background + 0.5 * (center0 - lv.Background);
        double? hwhm = null;
        double r = 0.5;
        while (r < maxR)
        {
            double s = 0.0;
            for (int k = 0; k < 16; k++)
            {
                double a = 2 * Math.PI * k / 16;
                s += img.Sample(cc.X + r * Math.Cos(a), cc.Y + r * Math.Sin(a)) ?? lv.Background;
            }
            if (s / 16 < half) { hwhm = r; break; }
            r += 0.25;
        }
        if (hwhm is not { } coreR)
        {
            quality |= AnalysisQuality.PoorFit;
            return Make();
        }
        starRadius = coreR;
        double r1 = cfg.FineAnnulusMin * coreR, r2 = cfg.FineAnnulusMax * coreR;
        if (r2 > maxR) quality |= AnalysisQuality.NearEdge;

        // Sector means within the annulus.
        int n = cfg.FineSectors;
        var sums = new double[n];
        var counts = new int[n];
        int x0 = Math.Max(0, (int)(cc.X - r2)), x1 = Math.Min(img.Width - 1, (int)(cc.X + r2) + 1);
        int y0 = Math.Max(0, (int)(cc.Y - r2)), y1 = Math.Min(img.Height - 1, (int)(cc.Y + r2) + 1);
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                double dx = x - cc.X, dy = y - cc.Y;
                double rr = Math.Sqrt(dx * dx + dy * dy);
                if (!(rr >= r1 && rr <= r2)) continue;
                double a = Math.Atan2(dy, dx);
                if (a < 0) a += 2 * Math.PI;
                int k = Math.Min(n - 1, (int)(a / (2 * Math.PI) * n));
                sums[k] += img[x, y] - lv.Background;
                counts[k] += 1;
            }
        }
        if (!counts.All(cnt => cnt > 0))
        {
            quality |= AnalysisQuality.PoorFit;
            return Make();
        }
        var means = new double[n];
        for (int k = 0; k < n; k++) means[k] = sums[k] / counts[k];
        double ca = 0.0, sa = 0.0;
        for (int k = 0; k < n; k++)
        {
            double a = 2 * Math.PI * (k + 0.5) / n;
            ca += means[k] * Math.Cos(a); sa += means[k] * Math.Sin(a);
        }
        double total = 0;
        foreach (double m in means) total += m; // Sequential, like Swift's reduce.
        if (!(total > 0))
        {
            quality |= AnalysisQuality.PoorFit;
            return Make();
        }
        return Make(new FineMeasurement(
            cc,
            coreR,
            r1,
            r2,
            2 * Math.Sqrt(ca * ca + sa * sa) / total,
            Math.Atan2(sa, ca),
            means));
    }

    /// <summary>Swift's <c>min(x, y)</c>: returns y when y &lt; x, otherwise x (differs from Math.Min only for NaN and signed zeros).</summary>
    /// <param name="x">First value.</param>
    /// <param name="y">Second value.</param>
    /// <returns>The smaller value, as Swift picks it.</returns>
    private static double SwiftMin(double x, double y) => y < x ? y : x;

    /// <summary>Swift's <c>max(x, y)</c>: returns y when y &gt;= x, otherwise x (differs from Math.Max only for NaN and signed zeros).</summary>
    /// <param name="x">First value.</param>
    /// <param name="y">Second value.</param>
    /// <returns>The larger value, as Swift picks it.</returns>
    private static double SwiftMax(double x, double y) => y >= x ? y : x;
}
