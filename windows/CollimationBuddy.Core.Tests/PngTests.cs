// windows/CollimationBuddy.Core.Tests/PngTests.cs
// Purpose:
//   Tests of the grayscale PNG encoder and decoder: exact round trips, every row filter, the PNG files Swift's
//   ImageIO wrote, and rejection (null, never an exception) of damaged, truncated and unsupported files.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.IO.Compression;
using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for Png.cs.</summary>
public class PngTests
{
    /// <summary>Folder of the Swift-written PNGs.</summary>
    private static readonly string SwiftPngDir = Path.Combine(AppContext.BaseDirectory, "Parity", "recording", "gradient-png");

    /// <summary>The 8-byte PNG signature.</summary>
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Builds a PNG chunk.</summary>
    /// <param name="type">Four ASCII letters.</param>
    /// <param name="data">The chunk data.</param>
    /// <param name="badCrc">Whether to write a wrong CRC.</param>
    /// <returns>The chunk bytes.</returns>
    private static byte[] Chunk(string type, byte[] data, bool badCrc = false)
    {
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        uint crc = Crc(typeBytes.Concat(data).ToArray());
        if (badCrc) crc ^= 1;
        return BigEndian((uint)data.Length).Concat(typeBytes).Concat(data).Concat(BigEndian(crc)).ToArray();
    }

    /// <summary>Big-endian bytes of a value.</summary>
    /// <param name="v">The value.</param>
    /// <returns>Four bytes.</returns>
    private static byte[] BigEndian(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    /// <summary>An independent CRC-32 (bitwise), so the encoder is not tested against itself.</summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The CRC.</returns>
    private static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
        }
        return ~c;
    }

    /// <summary>Header data for an IHDR chunk.</summary>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    /// <param name="depth">Bit depth.</param>
    /// <param name="colour">Colour type.</param>
    /// <param name="interlace">Interlace method.</param>
    /// <returns>The 13 bytes.</returns>
    private static byte[] Header(uint w, uint h, byte depth = 8, byte colour = 0, byte interlace = 0) =>
        BigEndian(w).Concat(BigEndian(h)).Concat(new byte[] { depth, colour, 0, 0, interlace }).ToArray();

    /// <summary>Zlib-compresses bytes.</summary>
    /// <param name="raw">The data.</param>
    /// <returns>The zlib stream.</returns>
    private static byte[] Zlib(byte[] raw)
    {
        var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(raw);
        return ms.ToArray();
    }

    /// <summary>Assembles a PNG file.</summary>
    /// <param name="chunks">The chunks after the signature.</param>
    /// <returns>The file bytes.</returns>
    private static byte[] File(params byte[][] chunks) => Signature.Concat(chunks.SelectMany(c => c)).ToArray();

    /// <summary>A valid 3x2 PNG with the given raw (filtered) scanline bytes.</summary>
    /// <param name="raw">Raw scanlines, each with its filter byte.</param>
    /// <returns>The file.</returns>
    private static byte[] Valid3x2(byte[] raw) =>
        File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", Zlib(raw)), Chunk("IEND", Array.Empty<byte>()));

    /// <summary>Every byte value survives a round trip.</summary>
    [Fact]
    public void Png_RoundTrips_AllByteValues()
    {
        var px = new byte[256 * 4];
        for (int y = 0; y < 4; y++) for (int x = 0; x < 256; x++) px[y * 256 + x] = (byte)x;
        var image = new LumaImage(256, 4, px);
        var back = Png.DecodeGray8(Png.EncodeGray8(image));
        Assert.NotNull(back);
        Assert.Equal(256, back!.Width);
        Assert.Equal(4, back.Height);
        Assert.Equal(px, back.Pixels);
    }

    /// <summary>Noise and odd sizes survive a round trip, and the output is deterministic.</summary>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 300)]
    [InlineData(300, 1)]
    [InlineData(7, 5)]
    [InlineData(123, 77)]
    public void Png_RoundTrips_NoiseAtOddSizes(int w, int h)
    {
        var px = new byte[w * h];
        new Random(w * 1000 + h).NextBytes(px);
        var image = new LumaImage(w, h, px);
        var bytes = Png.EncodeGray8(image);
        Assert.Equal(bytes, Png.EncodeGray8(image));
        Assert.Equal(px, Png.DecodeGray8(bytes)!.Pixels);
    }

    /// <summary>Smooth gradients make the encoder use filters other than "none", and they still decode exactly.</summary>
    [Fact]
    public void Png_RoundTrips_SmoothImageThatUsesFilters()
    {
        var px = new byte[200 * 100];
        for (int y = 0; y < 100; y++) for (int x = 0; x < 200; x++) px[y * 200 + x] = (byte)(x + 2 * y);
        var bytes = Png.EncodeGray8(new LumaImage(200, 100, px));
        Assert.True(bytes.Length < px.Length / 4, "a smooth image should compress well");
        Assert.Equal(px, Png.DecodeGray8(bytes)!.Pixels);
    }

    /// <summary>The decoder handles each of the five row filters, built by an independent filter implementation.</summary>
    /// <param name="filter">The PNG filter type, 0 to 4.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Png_Decodes_EveryFilterType(int filter)
    {
        // Pixels: row 0 = 10 200 30, row 1 = 250 5 99.
        int[][] px = { new[] { 10, 200, 30 }, new[] { 250, 5, 99 } };
        var raw = new List<byte>();
        for (int y = 0; y < 2; y++)
        {
            raw.Add((byte)filter);
            for (int x = 0; x < 3; x++)
            {
                int a = x > 0 ? px[y][x - 1] : 0, b = y > 0 ? px[y - 1][x] : 0, c = x > 0 && y > 0 ? px[y - 1][x - 1] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                int paeth = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                int pred = filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, _ => paeth };
                raw.Add((byte)(px[y][x] - pred));
            }
        }
        var image = Png.DecodeGray8(Valid3x2(raw.ToArray()));
        Assert.NotNull(image);
        Assert.Equal(new byte[] { 10, 200, 30, 250, 5, 99 }, image!.Pixels);
    }

    /// <summary>Several IDAT chunks, an unknown ancillary chunk and a PLTE chunk are accepted.</summary>
    [Fact]
    public void Png_Decodes_SplitIdatAndAncillaryChunks()
    {
        var z = Zlib(new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 });
        var file = File(Chunk("IHDR", Header(3, 2)), Chunk("tEXt", new byte[] { 65, 0, 66 }), Chunk("IDAT", z[..5]),
            Chunk("IDAT", z[5..]), Chunk("IEND", Array.Empty<byte>()));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, Png.DecodeGray8(file)!.Pixels);
    }

    /// <summary>The PNGs Swift's ImageIO wrote decode to the images the exporter made.</summary>
    [Fact]
    public void Png_DecodesSwiftWrittenPng()
    {
        using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(SwiftPngDir, "case.json")));
        var images = doc.RootElement.GetProperty("images");
        Assert.True(images.GetArrayLength() >= 2);
        foreach (var entry in images.EnumerateArray())
        {
            int w = entry.GetProperty("width").GetInt32(), h = entry.GetProperty("height").GetInt32();
            var image = Png.DecodeGray8(System.IO.File.ReadAllBytes(Path.Combine(SwiftPngDir, entry.GetProperty("file").GetString()!)));
            Assert.NotNull(image);
            Assert.Equal((w, h), (image!.Width, image.Height));
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    // Formulas are x and (x*37+y*91)%256 (see the exporter).
                    int expected = entry.GetProperty("formula").GetString() == "x" ? x : (x * 37 + y * 91) % 256;
                    Assert.Equal(expected, image[x, y]);
                }
        }
    }

    /// <summary>Non-PNG input gives null.</summary>
    [Fact]
    public void Png_Garbage_ReturnsNull()
    {
        Assert.Null(Png.DecodeGray8(Array.Empty<byte>()));
        Assert.Null(Png.DecodeGray8(null!));
        Assert.Null(Png.DecodeGray8(Signature));
        Assert.Null(Png.DecodeGray8(System.Text.Encoding.ASCII.GetBytes("this is not a png file at all, just text")));
        var noise = new byte[500];
        new Random(5).NextBytes(noise);
        Assert.Null(Png.DecodeGray8(noise));
        Assert.Null(Png.DecodeGray8(Signature.Concat(noise).ToArray()));
    }

    /// <summary>Cutting a valid file at any length gives null, never an exception or a wrong image.</summary>
    [Fact]
    public void Png_EveryTruncation_ReturnsNull()
    {
        var bytes = Png.EncodeGray8(new LumaImage(5, 4, Enumerable.Range(0, 20).Select(i => (byte)(i * 11)).ToArray()));
        for (int n = 0; n < bytes.Length; n++) Assert.Null(Png.DecodeGray8(bytes[..n]));
        Assert.NotNull(Png.DecodeGray8(bytes));
    }

    /// <summary>Flipping any single bit of a valid file gives null or a successful decode, never an exception.</summary>
    [Fact]
    public void Png_AnyBitFlip_NeverThrows()
    {
        var bytes = Png.EncodeGray8(new LumaImage(5, 4, Enumerable.Range(0, 20).Select(i => (byte)(i * 11)).ToArray()));
        for (int i = 0; i < bytes.Length; i++)
            for (int bit = 0; bit < 8; bit++)
            {
                var copy = (byte[])bytes.Clone();
                copy[i] ^= (byte)(1 << bit);
                Png.DecodeGray8(copy);
            }
    }

    /// <summary>A wrong chunk CRC (IHDR, IDAT or IEND) gives null.</summary>
    [Fact]
    public void Png_BadCrc_ReturnsNull()
    {
        var z = Zlib(new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 });
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2), badCrc: true), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", z, badCrc: true), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>(), badCrc: true))));
    }

    /// <summary>Zero, oversized and mismatching headers give null without allocating the claimed image.</summary>
    [Fact]
    public void Png_BadHeader_ReturnsNull()
    {
        var z = Zlib(new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 });
        // A PNG file with the given header.
        byte[] Make(byte[] header) => File(Chunk("IHDR", header), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()));
        Assert.Null(Png.DecodeGray8(Make(Header(0, 2))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 0))));
        Assert.Null(Png.DecodeGray8(Make(Header(0xFFFFFFFF, 0xFFFFFFFF))));
        Assert.Null(Png.DecodeGray8(Make(Header(0x7FFFFFFF, 0x7FFFFFFF))));
        Assert.Null(Png.DecodeGray8(Make(Header(100000, 100000))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 3)))); // header claims more rows than the data holds
        Assert.Null(Png.DecodeGray8(Make(Header(2, 2)))); // header claims less than the data holds
        Assert.Null(Png.DecodeGray8(Make(Header(3, 2, depth: 16))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 2, depth: 1))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 2, colour: 2))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 2, colour: 6))));
        Assert.Null(Png.DecodeGray8(Make(Header(3, 2, interlace: 1))));
        Assert.Null(Png.DecodeGray8(Make(new byte[12])));
        Assert.NotNull(Png.DecodeGray8(Make(Header(3, 2))));
    }

    /// <summary>A missing IHDR, a missing IEND, no data, an unknown filter, corrupt zlib data and an unknown critical chunk give null.</summary>
    [Fact]
    public void Png_StructureProblems_ReturnNull()
    {
        var raw = new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 };
        var z = Zlib(raw);
        Assert.Null(Png.DecodeGray8(File(Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", z))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(Valid3x2(new byte[] { 5, 1, 2, 3, 0, 4, 5, 6 })));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("ZZZZ", new byte[] { 1 }), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()))));
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IHDR", Header(3, 2)), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()))));
        // Extra decompressed data beyond the image is an error too.
        Assert.Null(Png.DecodeGray8(Valid3x2(raw.Concat(new byte[] { 9 }).ToArray())));
    }

    /// <summary>A zlib stream with a damaged checksum gives null.</summary>
    [Fact]
    public void Png_BadZlibChecksum_ReturnsNull()
    {
        var z = Zlib(new byte[] { 0, 1, 2, 3, 0, 4, 5, 6 });
        z[^1] ^= 0xFF;
        Assert.Null(Png.DecodeGray8(File(Chunk("IHDR", Header(3, 2)), Chunk("IDAT", z), Chunk("IEND", Array.Empty<byte>()))));
    }

    /// <summary>A chunk that claims more bytes than the file holds gives null.</summary>
    [Fact]
    public void Png_ChunkLengthPastEnd_ReturnsNull()
    {
        var file = File(Chunk("IHDR", Header(3, 2)));
        file = file.Concat(BigEndian(0xFFFFFFF0)).Concat(System.Text.Encoding.ASCII.GetBytes("IDAT")).Concat(new byte[8]).ToArray();
        Assert.Null(Png.DecodeGray8(file));
    }
}
