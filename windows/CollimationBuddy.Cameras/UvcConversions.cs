// windows/CollimationBuddy.Cameras/UvcConversions.cs
// Purpose:
//   Exposure, gain, cropping and brightness of USB cameras. Port of UVCConversions in UVC.swift, with Windows' exposure steps.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>Converts between a USB camera's own values and pictures and the app's.</summary>
public static class UvcConversions
{
    /// <summary>The most a picture is brightened between two exposure steps.</summary>
    private const double MostBrighten = 2;

    /// <summary>Black in video range.</summary>
    private const double VideoBlack = 16;

    /// <summary>White above black in video range.</summary>
    private const double VideoSpan = 219;

    /// <summary>
    /// The exposure step for a time. Windows only sets exposures of 2^step seconds, so this is the longest step that is
    /// not longer, with the rest as a factor for the picture. Without that factor auto exposure would jump back and
    /// forth between two steps, or never leave one.
    /// </summary>
    /// <param name="seconds">The time asked for; anything that is not a positive number gives the shortest.</param>
    /// <param name="shortest">The camera's lowest step.</param>
    /// <param name="longest">The camera's highest step.</param>
    /// <returns>The step, and how much to brighten the picture: 1 to 2.</returns>
    public static (int Step, double Brighten) ExposureStep(double seconds, int shortest, int longest)
    {
        if (!(seconds > 0)) return (shortest, 1);
        if (double.IsInfinity(seconds)) return (longest, 1);
        int step = Math.Clamp((int)Math.Floor(Math.Log2(seconds) + 1e-9), shortest, longest);
        return (step, Math.Clamp(seconds / Seconds(step), 1, MostBrighten));
    }

    /// <summary>The time of an exposure step.</summary>
    /// <param name="step">The step.</param>
    /// <returns>2^step seconds.</returns>
    public static double Seconds(int step) => Math.Pow(2, step);

    /// <summary>
    /// The ISO equivalent of a gain. USB gain has no defined unit, so it is treated like ZWO's (0.1 dB), counted from
    /// the camera's lowest, which is ISO 100.
    /// </summary>
    /// <param name="gain">The camera's gain.</param>
    /// <param name="lowest">Its lowest gain.</param>
    /// <param name="highest">Its highest gain.</param>
    /// <returns>The ISO equivalent.</returns>
    public static double IsoEquivalent(int gain, int lowest, int highest) => ZWOGain.IsoEquivalent(Math.Clamp(gain, lowest, highest) - lowest);

    /// <summary>The gain for an ISO equivalent.</summary>
    /// <param name="iso">The ISO equivalent; anything that is not a positive number gives the lowest gain.</param>
    /// <param name="lowest">The camera's lowest gain.</param>
    /// <param name="highest">Its highest gain.</param>
    /// <returns>The gain, within the camera's range.</returns>
    public static int Gain(double iso, int lowest, int highest) => (int)Math.Clamp((long)ZWOGain.Gain(iso) + lowest, lowest, highest);

    /// <summary>
    /// The part of a picture to use, and how much to scale it down: at 1x all of it, about 960 pixels wide; at 2x its
    /// middle at twice the size. Narrow pictures only have 1x.
    /// </summary>
    /// <param name="width">The picture's width, at least 1.</param>
    /// <param name="height">The picture's height, at least 1.</param>
    /// <param name="zoom">The zoom asked for.</param>
    /// <returns>The part.</returns>
    public static ZwoRegion Crop(int width, int height, double zoom)
    {
        int full = FullDownscale(width), z = full >= 2 ? (int)ZwoRegion.SnappedZoom(zoom) : 1;
        int w = Math.Max(1, width / z), h = Math.Max(1, height / z);
        return new ZwoRegion((width - w) / 2 / 2 * 2, (height - h) / 2 / 2 * 2, w, h, Math.Max(1, full / z));
    }

    /// <summary>The zooms for a picture's width.</summary>
    /// <param name="width">The width.</param>
    /// <returns>1 to 2, or only 1.</returns>
    public static ClosedRange ZoomRange(int width) => FullDownscale(width) >= 2 ? ZwoRegion.ZoomRange : new ClosedRange(1, 1);

    /// <summary>Makes the analyser's image from a camera's brightness plane.</summary>
    /// <param name="plane">The brightness of each pixel, row by row.</param>
    /// <param name="stride">The bytes from one row to the next; may be more than the width.</param>
    /// <param name="part">The part to use.</param>
    /// <param name="isVideoRange">Whether black is 16 and white 235, instead of 0 and 255.</param>
    /// <param name="brighten">The factor from <see cref="ExposureStep"/>.</param>
    /// <returns>The image; pixels that do not fill a block are left out.</returns>
    /// <exception cref="ArgumentException">When the part is not inside the plane.</exception>
    public static LumaImage Luma(ReadOnlySpan<byte> plane, int stride, ZwoRegion part, bool isVideoRange, double brighten)
    {
        int f = Math.Max(1, part.Downscale), w = part.Width / f, h = part.Height / f;
        if (w <= 0 || h <= 0 || part.X < 0 || part.Y < 0 || part.X + part.Width > stride
            || plane.Length < (long)stride * (part.Y + part.Height - 1) + part.X + part.Width)
            throw new ArgumentException("The part is not inside the picture.", nameof(part));
        double black = isVideoRange ? VideoBlack : 0;
        double factor = (isVideoRange ? 255 / VideoSpan : 1) * brighten;
        // One entry for each possible sum of a block, so that averaging comes first and no brightness step is lost.
        var levels = new byte[255 * f * f + 1];
        for (int sum = 0; sum < levels.Length; sum++)
            levels[sum] = (byte)Math.Clamp((sum / (double)(f * f) - black) * factor + 1e-6, 0, 255);
        var pixels = new byte[w * h];
        var sums = new int[w];
        for (int y = 0; y < h; y++)
        {
            Array.Clear(sums);
            for (int dy = 0; dy < f; dy++)
            {
                ReadOnlySpan<byte> row = plane.Slice((part.Y + y * f + dy) * stride + part.X, w * f);
                for (int x = 0, at = 0; x < sums.Length; x++)
                    for (int dx = 0; dx < f; dx++) sums[x] += row[at++];
            }
            Span<byte> line = pixels.AsSpan(y * w, w);
            for (int x = 0; x < line.Length; x++) line[x] = levels[sums[x]];
        }
        return new LumaImage(w, h, pixels);
    }

    /// <summary>The container of everything that is part of the PC itself.</summary>
    private static readonly Guid ThisPc = new("00000000-0000-0000-FFFF-FFFFFFFFFFFF");

    /// <summary>Whether a camera is plugged in by USB: not built in, not virtual, not a phone on the network.</summary>
    /// <param name="id">Windows' name for the device.</param>
    /// <param name="container">The physical device it belongs to, or null when Windows does not say.</param>
    /// <param name="isInLid">Whether Windows says that it is in the PC's lid.</param>
    /// <returns>True for a USB camera.</returns>
    public static bool IsExternalUsb(string id, Guid? container, bool isInLid)
    {
        ArgumentNullException.ThrowIfNull(id);
        return container != ThisPc && !isInLid && id.StartsWith(@"\\?\USB#", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The scaling that makes a whole picture about 960 pixels wide.</summary>
    /// <param name="width">The picture's width.</param>
    /// <returns>1 or an even number.</returns>
    private static int FullDownscale(int width)
    {
        int nearest = Math.Max(1, (int)Math.Round(width / 960.0, MidpointRounding.AwayFromZero));
        return nearest >= 2 ? nearest / 2 * 2 : 1;
    }
}
