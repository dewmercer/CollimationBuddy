// windows/CollimationBuddy.Cameras/ZwoFrames.cs
// Purpose:
//   Which part of a ZWO sensor is read, and how its 16-bit pixels become the analyser's image. Port of ZWOFrames.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>The part of the sensor that is read, and how much it is scaled down.</summary>
/// <param name="X">The left edge, even.</param>
/// <param name="Y">The top edge, even.</param>
/// <param name="Width">The width, a multiple of 8 as the SDK requires.</param>
/// <param name="Height">The height, even.</param>
/// <param name="Downscale">How many sensor pixels make one picture pixel, along each side.</param>
public readonly record struct ZwoRegion(int X, int Y, int Width, int Height, int Downscale)
{
    /// <summary>The zoom range; only its ends are used.</summary>
    public static ClosedRange ZoomRange { get; } = new(1, 2);

    /// <summary>The nearest zoom there is.</summary>
    /// <param name="zoom">The zoom asked for.</param>
    /// <returns>1 or 2.</returns>
    public static double SnappedZoom(double zoom) => zoom >= 1.5 ? 2 : 1;

    /// <summary>The region for a zoom, in the middle of the sensor. The picture has the same size at both zooms.</summary>
    /// <param name="sensorWidth">The sensor's width.</param>
    /// <param name="sensorHeight">The sensor's height.</param>
    /// <param name="zoom">The zoom.</param>
    /// <returns>The region.</returns>
    public static ZwoRegion Centered(int sensorWidth, int sensorHeight, double zoom)
    {
        int z = (int)SnappedZoom(zoom);
        int w = Math.Min(sensorWidth, Math.Max(8, sensorWidth / z / 8 * 8));
        int h = Math.Min(sensorHeight, Math.Max(4, sensorHeight / z / 2 * 2));
        return new ZwoRegion((sensorWidth - w) / 2 / 2 * 2, (sensorHeight - h) / 2 / 2 * 2, w, h, 4 / z);
    }
}

/// <summary>Turns raw frames into the analyser's 8-bit image.</summary>
public static class ZwoFrameConverter
{
    /// <summary>Averages blocks of pixels. Blocks have an even side, so a color sensor's pattern averages out.</summary>
    /// <param name="raw">The 16-bit pixels, row by row; may be longer than the frame.</param>
    /// <param name="width">The frame's width.</param>
    /// <param name="height">The frame's height.</param>
    /// <param name="downscale">The side of a block.</param>
    /// <returns>The image; pixels that do not fill a block are left out.</returns>
    /// <exception cref="ArgumentException">When there are fewer pixels than the frame needs, or the frame is smaller than a block.</exception>
    public static LumaImage Luma(ReadOnlySpan<ushort> raw, int width, int height, int downscale)
    {
        int f = Math.Max(1, downscale), w = width / f, h = height / f;
        if (w <= 0 || h <= 0 || raw.Length < (long)width * height) throw new ArgumentException("The pixels do not fill the frame.", nameof(raw));
        var pixels = new byte[w * h];
        var sums = new uint[w];
        uint divisor = (uint)(f * f) << 8; // the average, and from 16 to 8 bits
        for (int y = 0; y < h; y++)
        {
            Array.Clear(sums);
            for (int dy = 0; dy < f; dy++)
            {
                ReadOnlySpan<ushort> row = raw.Slice((y * f + dy) * width, w * f);
                for (int x = 0, at = 0; x < sums.Length; x++)
                    for (int dx = 0; dx < f; dx++) sums[x] += row[at++];
            }
            Span<byte> line = pixels.AsSpan(y * w, w);
            for (int x = 0; x < line.Length; x++) line[x] = (byte)(sums[x] / divisor);
        }
        return new LumaImage(w, h, pixels);
    }
}
