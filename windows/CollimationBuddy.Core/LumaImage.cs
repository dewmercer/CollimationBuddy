// windows/CollimationBuddy.Core/LumaImage.cs
// Purpose:
//   An 8-bit grayscale image with bilinear sampling, histogram and box downscale (port of LumaImage.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// An 8-bit grayscale image (row-major, no padding).
/// Coordinates: x grows to the right, y grows downward, pixel centers at integer coordinates.
/// Angles derived from image vectors use <c>atan2(dy, dx)</c>, so they increase clockwise as seen on screen.
/// </summary>
public sealed class LumaImage
{
    /// <summary>Width in pixels; at least 1.</summary>
    public int Width { get; }

    /// <summary>Height in pixels; at least 1.</summary>
    public int Height { get; }

    /// <summary>Row-major pixel values; length is Width * Height.</summary>
    public byte[] Pixels { get; }

    /// <summary>Creates an image that takes ownership of <paramref name="pixels"/> (not copied).</summary>
    /// <param name="width">Width in pixels; must be positive.</param>
    /// <param name="height">Height in pixels; must be positive.</param>
    /// <param name="pixels">Row-major pixels; length must equal width * height.</param>
    /// <exception cref="ArgumentException">When width or height is not positive, or the pixel count is wrong.</exception>
    public LumaImage(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Width and height must be positive.");
        if (pixels is null || pixels.Length != (long)width * height)
            throw new ArgumentException("Pixel count must equal width * height.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// <summary>Creates an image filled with one value.</summary>
    /// <param name="width">Width in pixels; must be positive.</param>
    /// <param name="height">Height in pixels; must be positive.</param>
    /// <param name="fill">Value for every pixel, 0 to 255.</param>
    /// <exception cref="ArgumentException">When width or height is not positive.</exception>
    public LumaImage(int width, int height, byte fill = 0)
        : this(width, height, MakeFilled(width, height, fill))
    {
    }

    /// <summary>Allocates a filled pixel array, validating the size first.</summary>
    /// <param name="width">Width in pixels; must be positive.</param>
    /// <param name="height">Height in pixels; must be positive.</param>
    /// <param name="fill">Value for every pixel, 0 to 255.</param>
    /// <returns>A new array of width * height bytes, each set to <paramref name="fill"/>.</returns>
    /// <exception cref="ArgumentException">When width or height is not positive.</exception>
    /// <exception cref="OverflowException">When width * height does not fit in an int.</exception>
    private static byte[] MakeFilled(int width, int height, byte fill)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Width and height must be positive.");
        var px = new byte[checked(width * height)];
        if (fill != 0) Array.Fill(px, fill);
        return px;
    }

    /// <summary>Copies a luminance plane that may have row padding.</summary>
    /// <param name="width">Width in pixels; must be positive.</param>
    /// <param name="height">Height in pixels; must be positive.</param>
    /// <param name="bytesPerRow">Row stride in bytes; at least width.</param>
    /// <param name="data">Source bytes; at least bytesPerRow * (height - 1) + width long.</param>
    /// <returns>A new tightly packed image.</returns>
    /// <exception cref="ArgumentException">When bytesPerRow is less than width, data is too short, or a dimension is not positive.</exception>
    public static LumaImage FromPadded(int width, int height, int bytesPerRow, ReadOnlySpan<byte> data)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Width and height must be positive.");
        if (bytesPerRow < width)
            throw new ArgumentException("bytesPerRow must be at least width.", nameof(bytesPerRow));
        if (data.Length < (long)bytesPerRow * (height - 1) + width)
            throw new ArgumentException("Data is too short for the given size and stride.", nameof(data));
        var px = new byte[width * height];
        for (int y = 0; y < height; y++)
            data.Slice(y * bytesPerRow, width).CopyTo(px.AsSpan(y * width, width));
        return new LumaImage(width, height, px);
    }

    /// <summary>Gets or sets one pixel.</summary>
    /// <param name="x">Column, 0 to Width - 1.</param>
    /// <param name="y">Row, 0 to Height - 1.</param>
    /// <exception cref="IndexOutOfRangeException">When the computed index is outside the pixel array.</exception>
    public byte this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    /// <summary>Bilinear sample.</summary>
    /// <param name="x">Column coordinate.</param>
    /// <param name="y">Row coordinate.</param>
    /// <returns>The interpolated value in 0 to 255, or null when (x, y) is outside [0, Width-1] x [0, Height-1] (or NaN).</returns>
    public double? Sample(double x, double y)
    {
        if (!(x >= 0 && y >= 0 && x <= Width - 1 && y <= Height - 1)) return null;
        int x0 = Math.Min((int)x, Width - 2 < 0 ? 0 : Width - 2);
        int y0 = Math.Min((int)y, Height - 2 < 0 ? 0 : Height - 2);
        double fx = x - x0, fy = y - y0;
        int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        double a = Pixels[y0 * Width + x0], b = Pixels[y0 * Width + x1];
        double c = Pixels[y1 * Width + x0], d = Pixels[y1 * Width + x1];
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
    }

    /// <summary>256-bin histogram of all pixels.</summary>
    /// <returns>An array of 256 counts that sums to Width * Height.</returns>
    public int[] Histogram()
    {
        var h = new int[256];
        foreach (byte p in Pixels) h[p]++;
        return h;
    }

    /// <summary>Box-filter downscale by an integer factor (used to make a fast detection image).</summary>
    /// <param name="factor">Box size; values of 1 or less return an independent copy of this image (Swift's value semantics).</param>
    /// <returns>A new image of size max(1, Width / factor) by max(1, Height / factor), or a copy of this image when factor is 1 or less.</returns>
    /// <exception cref="IndexOutOfRangeException">When factor exceeds the image width or height (the Swift original traps here too).</exception>
    public LumaImage Downscaled(int factor)
    {
        if (factor <= 1) return new LumaImage(Width, Height, (byte[])Pixels.Clone());
        int w = Math.Max(1, Width / factor), h = Math.Max(1, Height / factor);
        var output = new byte[w * h];
        int n = factor * factor;
        for (int oy = 0; oy < h; oy++)
        {
            for (int ox = 0; ox < w; ox++)
            {
                int sum = 0;
                for (int dy = 0; dy < factor; dy++)
                {
                    int row = (oy * factor + dy) * Width + ox * factor;
                    for (int dx = 0; dx < factor; dx++) sum += Pixels[row + dx];
                }
                output[oy * w + ox] = (byte)(sum / n);
            }
        }
        return new LumaImage(w, h, output);
    }
}
