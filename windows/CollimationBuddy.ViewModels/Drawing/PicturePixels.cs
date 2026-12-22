// windows/CollimationBuddy.ViewModels/Drawing/PicturePixels.cs
// Purpose:
//   Turns the camera picture into the pixels of a screen bitmap.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Drawing;

/// <summary>Makes screen pixels.</summary>
public static class PicturePixels
{
    /// <summary>The pixel for each brightness by day, as the four bytes blue, green, red and 255.</summary>
    private static readonly uint[] Day = Table(static v => new Rgba(v, v, v));

    /// <summary>The same at night.</summary>
    private static readonly uint[] Night = Table(static v => NightPalette.Tint(new Rgba(v, v, v)));

    /// <summary>Fills a bitmap's memory.</summary>
    /// <param name="image">The picture.</param>
    /// <param name="night">Whether to show it in red.</param>
    /// <param name="pixels">The memory: blue, green, red and opacity for each pixel.</param>
    /// <exception cref="ArgumentException">When the memory is not exactly the picture's size.</exception>
    public static void Fill(LumaImage image, bool night, Span<byte> pixels)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (pixels.Length != image.Pixels.Length * 4) throw new ArgumentException("The bitmap has another size.", nameof(pixels));
        uint[] table = night ? Night : Day;
        Span<uint> target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels);
        for (int i = 0; i < target.Length; i++) target[i] = table[image.Pixels[i]];
    }

    /// <summary>Makes a table.</summary>
    /// <param name="color">The color of a brightness.</param>
    /// <returns>The pixel for each of the 256.</returns>
    private static uint[] Table(Func<byte, Rgba> color) => Enumerable.Range(0, 256).Select(v =>
    {
        Rgba c = color((byte)v);
        return BitConverter.ToUInt32(new[] { c.B, c.G, c.R, c.A });
    }).ToArray();
}
