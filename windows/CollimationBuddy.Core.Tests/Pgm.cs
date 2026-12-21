// windows/CollimationBuddy.Core.Tests/Pgm.cs
// Purpose:
//   Minimal reader for binary PGM (P5, maxval 255) files, the format of the parity fixture frames.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Loads binary 8-bit PGM images.</summary>
public static class Pgm
{
    /// <summary>Loads a binary PGM file.</summary>
    /// <param name="path">Path of a P5 file with maxval 255.</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidDataException">When the file is not binary P5 with maxval 255, the header is
    /// malformed, a dimension is not positive, or the pixel data is short.</exception>
    /// <exception cref="IOException">When the file cannot be read.</exception>
    public static LumaImage Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int pos = 0;
        string magic = NextToken(data, ref pos);
        if (magic != "P5") throw new InvalidDataException($"{path}: not a binary PGM (magic '{magic}').");
        int width = NextInt(data, ref pos, path);
        int height = NextInt(data, ref pos, path);
        int maxval = NextInt(data, ref pos, path);
        if (maxval != 255) throw new InvalidDataException($"{path}: maxval {maxval}, expected 255.");
        if (width <= 0 || height <= 0) throw new InvalidDataException($"{path}: bad size {width}x{height}.");
        // Exactly one whitespace byte separates the header from the pixels.
        if (pos >= data.Length || !IsSpace(data[pos])) throw new InvalidDataException($"{path}: header not terminated.");
        pos++;
        long count = (long)width * height;
        if (data.Length - pos < count) throw new InvalidDataException($"{path}: pixel data is short.");
        return new LumaImage(width, height, data.AsSpan(pos, (int)count).ToArray());
    }

    /// <summary>True for the PGM header whitespace bytes (space, tab, CR, LF, VT, FF).</summary>
    /// <param name="b">The byte.</param>
    /// <returns>Whether it is whitespace.</returns>
    private static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 11 or 12;

    /// <summary>Reads the next header token, skipping whitespace and '#' comments.</summary>
    /// <param name="data">The file bytes.</param>
    /// <param name="pos">Read position; advanced past the token (left on the byte after it).</param>
    /// <returns>The token; empty at end of data.</returns>
    private static string NextToken(byte[] data, ref int pos)
    {
        while (pos < data.Length)
        {
            if (IsSpace(data[pos])) pos++;
            else if (data[pos] == (byte)'#') { while (pos < data.Length && data[pos] != (byte)'\n') pos++; }
            else break;
        }
        int start = pos;
        while (pos < data.Length && !IsSpace(data[pos]) && data[pos] != (byte)'#') pos++;
        return Encoding.ASCII.GetString(data, start, pos - start);
    }

    /// <summary>Reads the next header token as a non-negative integer.</summary>
    /// <param name="data">The file bytes.</param>
    /// <param name="pos">Read position; advanced past the token.</param>
    /// <param name="path">File path, for the error message.</param>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidDataException">When the token is not a non-negative integer.</exception>
    private static int NextInt(byte[] data, ref int pos, string path)
    {
        string t = NextToken(data, ref pos);
        if (!int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int v))
            throw new InvalidDataException($"{path}: bad header number '{t}'.");
        return v;
    }
}
