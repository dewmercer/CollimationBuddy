// windows/CollimationBuddy.Core/Png.cs
// Purpose:
//   A small PNG encoder and decoder for 8-bit grayscale images (no System.Drawing, no Windows API), used for
//   recorded camera frames. It reads what Swift's ImageIO writes for a grayscale frame (colour type 0, 8 bit,
//   not interlaced) and what it writes itself.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.IO.Compression;

namespace CollimationBuddy.Core;

/// <summary>
/// 8-bit grayscale PNG files. The decoder never throws on bad input: anything that is not a complete, valid,
/// non-interlaced 8-bit grayscale PNG (bad signature, CRC, header, filter, zlib data or size) gives null.
/// </summary>
public static class Png
{
    /// <summary>The most pixels a decoded image may have (64 Mi, an 8192 x 8192 frame); larger headers are rejected before any allocation.</summary>
    public const long MaxPixels = 64L * 1024 * 1024;

    /// <summary>The eight bytes every PNG file starts with.</summary>
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>CRC-32 lookup table (polynomial 0xEDB88320), built once.</summary>
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Builds the CRC-32 table.</summary>
    /// <returns>A 256-entry table.</returns>
    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    /// <summary>CRC-32 as PNG defines it (over a chunk's type and data).</summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The CRC.</returns>
    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>Encodes an image as an 8-bit grayscale PNG (colour type 0, filter chosen per row, one IDAT chunk).</summary>
    /// <param name="image">The image.</param>
    /// <returns>The file bytes; the same image always gives the same bytes.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="image"/> is null.</exception>
    public static byte[] EncodeGray8(LumaImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        int w = image.Width, h = image.Height;
        var raw = new byte[checked((w + 1) * h)];
        var candidate = new byte[w];
        var best = new byte[w];
        for (int y = 0; y < h; y++)
        {
            int bestFilter = 0;
            long bestScore = long.MaxValue;
            for (int f = 0; f <= 4; f++)
            {
                long score = 0;
                for (int x = 0; x < w; x++)
                {
                    byte v = Filter(f, image.Pixels, w, x, y);
                    candidate[x] = v;
                    score += v < 128 ? v : 256 - v;
                }
                if (score < bestScore)
                {
                    bestScore = score;
                    bestFilter = f;
                    (best, candidate) = (candidate, best);
                }
            }
            raw[y * (w + 1)] = (byte)bestFilter;
            Buffer.BlockCopy(best, 0, raw, y * (w + 1) + 1, w);
        }

        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw, 0, raw.Length);

        var output = new MemoryStream();
        output.Write(Signature);
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)w);
        WriteBigEndian(header, 4, (uint)h);
        header[8] = 8; // bit depth
        header[9] = 0; // colour type: grayscale
        WriteChunk(output, "IHDR", header);
        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    /// <summary>Applies a PNG row filter to one pixel.</summary>
    /// <param name="filter">0 none, 1 sub, 2 up, 3 average, 4 Paeth.</param>
    /// <param name="px">The pixels, row-major.</param>
    /// <param name="w">Width.</param>
    /// <param name="x">Column.</param>
    /// <param name="y">Row.</param>
    /// <returns>The filtered byte.</returns>
    private static byte Filter(int filter, byte[] px, int w, int x, int y)
    {
        int cur = px[y * w + x];
        int a = x > 0 ? px[y * w + x - 1] : 0;
        int b = y > 0 ? px[(y - 1) * w + x] : 0;
        int c = x > 0 && y > 0 ? px[(y - 1) * w + x - 1] : 0;
        return (byte)(cur - filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) });
    }

    /// <summary>The Paeth predictor.</summary>
    /// <param name="a">Left neighbour.</param>
    /// <param name="b">Upper neighbour.</param>
    /// <param name="c">Upper-left neighbour.</param>
    /// <returns>Whichever of a, b, c is closest to a + b - c (ties prefer a, then b).</returns>
    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>Writes a big-endian 32-bit value.</summary>
    /// <param name="buffer">The target; at least offset + 4 long.</param>
    /// <param name="offset">Where to write.</param>
    /// <param name="value">The value.</param>
    private static void WriteBigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    /// <summary>Writes one chunk: length, type, data, CRC.</summary>
    /// <param name="output">The stream.</param>
    /// <param name="type">Four ASCII letters.</param>
    /// <param name="data">The chunk data.</param>
    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var head = new byte[8];
        WriteBigEndian(head, 0, (uint)data.Length);
        for (int i = 0; i < 4; i++) head[4 + i] = (byte)type[i];
        output.Write(head);
        output.Write(data);
        var crcInput = new byte[4 + data.Length];
        Buffer.BlockCopy(head, 4, crcInput, 0, 4);
        Buffer.BlockCopy(data, 0, crcInput, 4, data.Length);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc(crcInput));
        output.Write(crc);
    }

    /// <summary>Decodes an 8-bit grayscale PNG.</summary>
    /// <param name="data">The file bytes.</param>
    /// <returns>The image, or null for anything that is not a complete, valid, non-interlaced 8-bit grayscale PNG
    /// (including a null or empty array, a zero or oversized (more than <see cref="MaxPixels"/>) image, a bad CRC or truncated data).</returns>
    public static LumaImage? DecodeGray8(byte[] data)
    {
        if (data is null) return null;
        try { return Decode(data); }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Decodes, throwing the exceptions <see cref="DecodeGray8"/> turns into null.</summary>
    /// <param name="data">The file bytes.</param>
    /// <returns>The image, or null for a structural problem found without an exception.</returns>
    /// <exception cref="InvalidDataException">When the zlib data is corrupt.</exception>
    private static LumaImage? Decode(byte[] data)
    {
        if (data.Length < Signature.Length + 12 || !data.AsSpan(0, Signature.Length).SequenceEqual(Signature)) return null;
        int pos = Signature.Length;
        int width = 0, height = 0;
        bool haveHeader = false, sawEnd = false;
        var idat = new MemoryStream();
        while (pos < data.Length && !sawEnd)
        {
            if (data.Length - pos < 12) return null;
            uint length = ReadBigEndian(data, pos);
            if (length > int.MaxValue || length > (uint)(data.Length - pos - 12)) return null;
            var type = data.AsSpan(pos + 4, 4);
            var body = data.AsSpan(pos + 8, (int)length);
            if (Crc(data.AsSpan(pos + 4, 4 + (int)length)) != ReadBigEndian(data, pos + 8 + (int)length)) return null;
            string name = System.Text.Encoding.ASCII.GetString(type);
            if (!haveHeader)
            {
                if (name != "IHDR" || length != 13) return null;
                uint w = ReadBigEndian(data, pos + 8), h = ReadBigEndian(data, pos + 12);
                if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue || (long)w * h > MaxPixels) return null;
                // Bit depth 8, colour type 0 (grayscale), compression 0, filter method 0, no interlace.
                if (body[8] != 8 || body[9] != 0 || body[10] != 0 || body[11] != 0 || body[12] != 0) return null;
                width = (int)w;
                height = (int)h;
                haveHeader = true;
            }
            else if (name == "IDAT") idat.Write(body);
            else if (name == "IEND") sawEnd = true;
            else if (name == "IHDR") return null;
            else if (char.IsAsciiLetterUpper(name[0]) && name != "PLTE") return null; // unknown critical chunk
            pos += 12 + (int)length;
        }
        if (!haveHeader || !sawEnd || idat.Length == 0) return null;

        long rawLength = ((long)width + 1) * height;
        var raw = new byte[rawLength];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            int got = 0;
            while (got < raw.Length)
            {
                int n = z.Read(raw, got, raw.Length - got);
                if (n == 0) return null; // data ended early
                got += n;
            }
            // The stream must end here (this also verifies the zlib checksum).
            if (z.ReadByte() != -1) return null;
        }

        var pixels = new byte[(long)width * height];
        for (int y = 0; y < height; y++)
        {
            int filter = raw[y * (width + 1)];
            if (filter > 4) return null;
            for (int x = 0; x < width; x++)
            {
                int v = raw[y * (width + 1) + 1 + x];
                int a = x > 0 ? pixels[y * width + x - 1] : 0;
                int b = y > 0 ? pixels[(y - 1) * width + x] : 0;
                int c = x > 0 && y > 0 ? pixels[(y - 1) * width + x - 1] : 0;
                pixels[y * width + x] = (byte)(v + filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => Paeth(a, b, c) });
            }
        }
        return new LumaImage(width, height, pixels);
    }

    /// <summary>Reads a big-endian 32-bit value.</summary>
    /// <param name="data">The bytes; at least offset + 4 long.</param>
    /// <param name="offset">Where to read.</param>
    /// <returns>The value.</returns>
    private static uint ReadBigEndian(byte[] data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];
}
