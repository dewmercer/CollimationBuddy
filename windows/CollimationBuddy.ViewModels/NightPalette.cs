// windows/CollimationBuddy.ViewModels/NightPalette.cs
// Purpose:
//   The red colours of night mode, which protect the eyes' adaptation to the dark.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.ViewModels;

/// <summary>A color.</summary>
/// <param name="R">Red.</param>
/// <param name="G">Green.</param>
/// <param name="B">Blue.</param>
/// <param name="A">Opacity; 255 is solid.</param>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255);

/// <summary>Turns the day colors into night ones.</summary>
public static class NightPalette
{
    /// <summary>
    /// The green and blue left for each of the 256 reds: 12%, as in Swift's tint. A little of them keeps text readable.
    /// </summary>
    private static readonly byte[] Rest = Enumerable.Range(0, 256).Select(red => (byte)(red * 12 / 100)).ToArray();

    /// <summary>
    /// The red shade as bright as a color. Swift multiplies the finished screen by red instead, which would leave blue
    /// and green nearly black; here they stay visible.
    /// </summary>
    /// <param name="day">The day color.</param>
    /// <returns>The night color, with the same opacity.</returns>
    public static Rgba Tint(Rgba day)
    {
        byte red = Math.Max(day.R, Math.Max(day.G, day.B));
        return new Rgba(red, Rest[red], Rest[red], day.A);
    }
}
