// windows/CollimationBuddy.Core/StarRenderer.cs
// Purpose:
//   Renders synthetic star images (a defocused SCT star and a near-focus star) for tests, the
//   simulated camera and previews, pixel for pixel like the Swift StarRenderer (port of StarRenderer.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;

namespace CollimationBuddy.Core;

/// <summary>
/// Renders synthetic star images. Every floating-point step uses the same operations in the same order as Swift, so on
/// macOS (where .NET calls the same libm for exp, log, cos and atan2) the pixels are identical; on other platforms
/// libm rounding may move a few pixels by one level.
/// </summary>
public static class StarRenderer
{
    /// <summary>A defocused SCT star: bright disk with the secondary mirror's shadow. Swift's defaults; compares by value.</summary>
    public sealed record Defocused
    {
        /// <summary>Image width, pixels; must be positive to render. Default 640.</summary>
        public int Width { get; init; } = 640;

        /// <summary>Image height, pixels; must be positive to render. Default 480.</summary>
        public int Height { get; init; } = 480;

        /// <summary>Disk center, pixels. Default (319.5, 239.5).</summary>
        public Point2 Center { get; init; } = new(319.5, 239.5);

        /// <summary>Outer (disk) radius, pixels. Default 120.</summary>
        public double OuterRadius { get; init; } = 120.0;

        /// <summary>Inner (shadow) radius, pixels. Default 45.</summary>
        public double InnerRadius { get; init; } = 45.0;

        /// <summary>Shadow center relative to <see cref="Center"/>. Zero = collimated.</summary>
        public Point2 ShadowOffset { get; init; } = Point2.Zero;

        /// <summary>Background level, 8-bit levels. Default 12.</summary>
        public double Background { get; init; } = 12.0;

        /// <summary>Ring brightness above background, levels; 0 or less (or NaN) renders background only. Default 170.</summary>
        public double Brightness { get; init; } = 170.0;

        /// <summary>Edge softness (logistic scale), pixels. Default 1.5.</summary>
        public double EdgeWidth { get; init; } = 1.5;

        /// <summary>
        /// Brightness gradient across the ring toward <see cref="ShadowOffset"/> (miscollimated rings are brighter on the
        /// thin side); fraction of <see cref="Brightness"/>. Default 0.
        /// </summary>
        public double ThinSideBrightening { get; init; } = 0.0;

        /// <summary>Gaussian read noise sigma, 8-bit levels. Default 3.</summary>
        public double Noise { get; init; } = 3.0;

        /// <summary>Noise seed; any value. Default 1.</summary>
        public ulong Seed { get; init; } = 1;
    }

    /// <summary>A near-focus star: Airy-like core with rings whose brightness varies around the azimuth. Swift's defaults; compares by value.</summary>
    public sealed record NearFocus
    {
        /// <summary>The ring radii (a read-only copy).</summary>
        private readonly ReadOnlyCollection<double> ringRadii = Array.AsReadOnly(new[] { 10.0, 15, 20 });

        /// <summary>Image width, pixels; must be positive to render. Default 320.</summary>
        public int Width { get; init; } = 320;

        /// <summary>Image height, pixels; must be positive to render. Default 320.</summary>
        public int Height { get; init; } = 320;

        /// <summary>Star center, pixels. Default (159.5, 159.5).</summary>
        public Point2 Center { get; init; } = new(159.5, 159.5);

        /// <summary>Core Gaussian sigma, pixels. Default 2.5.</summary>
        public double CoreSigma { get; init; } = 2.5;

        /// <summary>Core peak above background, levels. Default 220.</summary>
        public double CoreBrightness { get; init; } = 220.0;

        /// <summary>Ring radii, pixels. Default [10, 15, 20]. The setter keeps its own copy (Swift arrays are values).</summary>
        /// <exception cref="ArgumentNullException">When set to null.</exception>
        public IReadOnlyList<double> RingRadii
        {
            get => ringRadii;
            init => ringRadii = Array.AsReadOnly((value ?? throw new ArgumentNullException(nameof(RingRadii))).ToArray());
        }

        /// <summary>Ring brightness, levels. Default 40.</summary>
        public double RingBrightness { get; init; } = 40.0;

        /// <summary>Ring Gaussian width, pixels. Default 1.5.</summary>
        public double RingWidth { get; init; } = 1.5;

        /// <summary>Relative brightness modulation of the rings (0 = symmetric). Default 0.</summary>
        public double Asymmetry { get; init; } = 0.0;

        /// <summary>Direction of the modulation, radians. Default 0.</summary>
        public double AsymmetryAngle { get; init; } = 0.0;

        /// <summary>Background level, 8-bit levels. Default 12.</summary>
        public double Background { get; init; } = 12.0;

        /// <summary>Gaussian read noise sigma, 8-bit levels. Default 2.</summary>
        public double Noise { get; init; } = 2.0;

        /// <summary>Noise seed; any value. Default 1.</summary>
        public ulong Seed { get; init; } = 1;

        /// <summary>Value equality, comparing the ring radii by content like Swift's Equatable.</summary>
        /// <param name="other">The other settings.</param>
        /// <returns>True when every field is equal.</returns>
        public bool Equals(NearFocus? other) =>
            other is not null && Width == other.Width && Height == other.Height && Center.Equals(other.Center)
            && CoreSigma.Equals(other.CoreSigma) && CoreBrightness.Equals(other.CoreBrightness)
            && ringRadii.SequenceEqual(other.ringRadii) && RingBrightness.Equals(other.RingBrightness)
            && RingWidth.Equals(other.RingWidth) && Asymmetry.Equals(other.Asymmetry)
            && AsymmetryAngle.Equals(other.AsymmetryAngle) && Background.Equals(other.Background)
            && Noise.Equals(other.Noise) && Seed == other.Seed;

        /// <summary>Hash consistent with <see cref="Equals(NearFocus?)"/>.</summary>
        /// <returns>The hash code.</returns>
        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(Width); h.Add(Height); h.Add(Center); h.Add(CoreSigma); h.Add(CoreBrightness);
            foreach (double r in ringRadii) h.Add(r);
            h.Add(RingBrightness); h.Add(RingWidth); h.Add(Asymmetry); h.Add(AsymmetryAngle); h.Add(Background);
            h.Add(Noise); h.Add(Seed);
            return h.ToHashCode();
        }
    }

    /// <summary>
    /// Renders a defocused star. Pixels outside a box around the disk get background plus noise only (each pixel draws one
    /// Gaussian either way). Where Swift traps building that box (a non-finite or huge center or radius, or a disk wholly
    /// beyond the right or bottom edge), this renders background plus noise everywhere instead.
    /// </summary>
    /// <param name="s">The settings.</param>
    /// <returns>A new Width x Height image.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="s"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">When the width or height is not positive or the pixel count does not fit an int (Swift traps).</exception>
    public static LumaImage Render(Defocused s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var px = Allocate(s.Width, s.Height);
        var rng = new SplitMix64(s.Seed);
        var shadowCenter = s.Center + s.ShadowOffset;
        var gradDir = s.ShadowOffset.Length > 0 ? s.ShadowOffset / s.ShadowOffset.Length : Point2.Zero;
        // Only pixels near the star need the full model; elsewhere it is background + noise.
        double reach = s.OuterRadius + 12 * s.EdgeWidth + 2;
        bool hasBox = Bounds(s.Center.X, reach, s.Width, out long bx0, out long bx1)
                      & Bounds(s.Center.Y, reach, s.Height, out long by0, out long by1);
        for (int y = 0; y < s.Height; y++)
        {
            for (int x = 0; x < s.Width; x++)
            {
                if (!(hasBox && y >= by0 && y <= by1 && x >= bx0 && x <= bx1 && s.Brightness > 0))
                {
                    px[y * s.Width + x] = Clamp8(s.Background + s.Noise * rng.NextGaussian());
                    continue;
                }
                var p = new Point2(x, y);
                double ro = p.DistanceTo(s.Center);
                double ri = p.DistanceTo(shadowCenter);
                double inside = Logistic((s.OuterRadius - ro) / s.EdgeWidth);
                double outsideShadow = Logistic((ri - s.InnerRadius) / s.EdgeWidth);
                var d = p - s.Center;
                double grad = 1 + s.ThinSideBrightening * (d.X * gradDir.X + d.Y * gradDir.Y) / s.OuterRadius;
                double v = s.Background + s.Brightness * grad * inside * outsideShadow + s.Noise * rng.NextGaussian();
                px[y * s.Width + x] = Clamp8(v);
            }
        }
        return new LumaImage(s.Width, s.Height, px);
    }

    /// <summary>Renders a near-focus star.</summary>
    /// <param name="s">The settings.</param>
    /// <returns>A new Width x Height image.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="s"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">When the width or height is not positive or the pixel count does not fit an int (Swift traps).</exception>
    public static LumaImage Render(NearFocus s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var px = Allocate(s.Width, s.Height);
        var rng = new SplitMix64(s.Seed);
        var radii = s.RingRadii;
        for (int y = 0; y < s.Height; y++)
        {
            for (int x = 0; x < s.Width; x++)
            {
                var d = new Point2(x, y) - s.Center;
                double r = d.Length;
                double v = s.Background + s.CoreBrightness * Math.Exp(-r * r / (2 * s.CoreSigma * s.CoreSigma));
                double mod = 1 + s.Asymmetry * Math.Cos(d.Angle - s.AsymmetryAngle);
                for (int k = 0; k < radii.Count; k++)
                {
                    double t = (r - radii[k]) / s.RingWidth;
                    v += s.RingBrightness * mod * Math.Exp(-0.5 * t * t);
                }
                v += s.Noise * rng.NextGaussian();
                px[y * s.Width + x] = Clamp8(v);
            }
        }
        return new LumaImage(s.Width, s.Height, px);
    }

    /// <summary>The logistic function.</summary>
    /// <param name="t">Any value.</param>
    /// <returns><c>1 / (1 + exp(-t))</c>, in [0, 1]; NaN for NaN.</returns>
    internal static double Logistic(double t) => 1 / (1 + Math.Exp(-t));

    /// <summary>
    /// Swift's <c>UInt8(max(0, min(255, v.rounded())))</c>: rounds half away from zero, then clamps with Swift's min and max,
    /// so +infinity and NaN give 255 and -infinity gives 0.
    /// </summary>
    /// <param name="v">The level; any value.</param>
    /// <returns>The pixel value, 0 to 255.</returns>
    internal static byte Clamp8(double v) =>
        (byte)SwiftMath.Max(0, SwiftMath.Min(255, Math.Round(v, MidpointRounding.AwayFromZero)));

    /// <summary>Allocates the pixels of an image.</summary>
    /// <param name="width">Width; must be positive.</param>
    /// <param name="height">Height; must be positive.</param>
    /// <returns>A zeroed array of width * height bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When a dimension is not positive or the product does not fit an int.</exception>
    private static byte[] Allocate(int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
        long count = (long)width * height;
        if (count > Array.MaxLength) throw new ArgumentOutOfRangeException(nameof(width), "The image is too large.");
        return new byte[count];
    }

    /// <summary>
    /// One axis of the model box, as Swift builds it: <c>max(0, Int(c - reach))...max(0, min(size - 1, Int(c + reach) + 1))</c>.
    /// </summary>
    /// <param name="c">Star center on this axis.</param>
    /// <param name="reach">Half-size of the box, pixels.</param>
    /// <param name="size">Image size on this axis; positive.</param>
    /// <param name="lower">Lowest pixel index in the box.</param>
    /// <param name="upper">Highest pixel index in the box.</param>
    /// <returns>False where Swift traps: a bound that is NaN, infinite or outside Int's range, or a lower bound past the upper one.</returns>
    private static bool Bounds(double c, double reach, int size, out long lower, out long upper)
    {
        lower = upper = 0;
        if (!TryTruncate(c - reach, out long lo) || !TryTruncate(c + reach, out long hi)) return false;
        lower = Math.Max(0, lo);
        upper = Math.Max(0, Math.Min(size - 1, hi + 1));
        return lower <= upper;
    }

    /// <summary>Swift's <c>Int(v)</c> (truncation toward zero), where Swift does not trap.</summary>
    /// <param name="v">The value.</param>
    /// <param name="result">The truncated value; 0 when the conversion fails.</param>
    /// <returns>False for NaN, infinities and values outside [-2^63, 2^63) after truncation (Swift traps on these).</returns>
    private static bool TryTruncate(double v, out long result)
    {
        // The doubles next to Int's range: Swift requires -9223372036854777856 < v < 9223372036854775808.
        if (!(v > -9223372036854777856.0 && v < 9223372036854775808.0))
        {
            result = 0;
            return false;
        }
        result = (long)v;
        return true;
    }
}
