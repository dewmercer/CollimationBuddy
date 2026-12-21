// windows/CollimationBuddy.Core.Tests/AuxPacketTests.cs
// Purpose:
//   Tests for the AUX packet encoding, summaries, position bytes and the resynchronising parser: the
//   Swift AUXPacketTests plus hostile input (garbage, half packets, odd lengths, bad checksums, stray
//   preambles, a megabyte of preambles).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="AuxPacket"/>, <see cref="AuxParser"/> and <see cref="AuxPositions"/>.</summary>
public class AuxPacketTests
{
    /// <summary>Port of Swift encodesMoveCommand.</summary>
    [Fact]
    public void EncodesMoveCommand()
    {
        var p = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.MovePositive, 3);
        Assert.Equal(new byte[] { 0x3B, 0x04, 0x20, 0x10, 0x24, 0x03, 0xA5 }, p.Bytes);
        Assert.Equal("APP→AZM MOVE_POS [03]", p.Summary);
    }

    /// <summary>Port of Swift encodesGotoPositions.</summary>
    [Fact]
    public void EncodesGotoPositions()
    {
        Assert.Equal(new byte[] { 0x80, 0, 0 }, AuxPositions.PositionBytes(0.5));
        Assert.Equal(new byte[] { 0x40, 0, 0 }, AuxPositions.PositionBytes(0.25));
        Assert.Equal(new byte[] { 0xC0, 0, 0 }, AuxPositions.PositionBytes(-0.25));
        Assert.Equal(new byte[] { 0, 0, 0 }, AuxPositions.PositionBytes(1.0));
        var p = AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.GotoFast, AuxPositions.PositionBytes(0.5));
        Assert.StartsWith("APP→ALT GOTO_FAST", p.Summary);
    }

    /// <summary>Non-finite fractions give zeros (Swift would trap).</summary>
    [Fact]
    public void NonFinitePositionsAreZero()
    {
        foreach (double d in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.Equal(new byte[] { 0, 0, 0 }, AuxPositions.PositionBytes(d));
    }

    /// <summary>The Swift test stream, with the Swift chunking.</summary>
    /// <returns>The stream, and the two valid packets in it.</returns>
    private static (byte[] Stream, AuxPacket A, AuxPacket B) SwiftStream()
    {
        var a = new AuxPacket(0x10, 0x20, 0xFE, new byte[] { 7, 11, 0x13, 0x88 });
        var b = AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.MoveNegative, 9);
        var corrupt = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetPosition).Bytes;
        corrupt[^1] ^= 0xFF;
        var stream = new List<byte> { 0x00, 0x3B };
        stream.AddRange(corrupt);
        stream.AddRange(a.Bytes);
        stream.Add(0x55);
        stream.AddRange(b.Bytes);
        return (stream.ToArray(), a, b);
    }

    /// <summary>Feeds a stream in chunks.</summary>
    /// <param name="stream">The bytes.</param>
    /// <param name="size">Chunk size.</param>
    /// <returns>All packets returned.</returns>
    private static List<AuxPacket> FeedChunks(byte[] stream, int size)
    {
        var parser = new AuxParser();
        var outp = new List<AuxPacket>();
        for (int i = 0; i < stream.Length; i += size)
            outp.AddRange(parser.Feed(stream.AsSpan(i, Math.Min(size, stream.Length - i))));
        return outp;
    }

    /// <summary>Port of Swift parsesAcrossChunksSkippingGarbage.</summary>
    [Fact]
    public void ParsesAcrossChunksSkippingGarbage()
    {
        var (stream, a, b) = SwiftStream();
        Assert.Equal(new[] { a, b }, FeedChunks(stream, 3));
    }

    /// <summary>Byte-by-byte and one-shot feeding agree.</summary>
    [Fact]
    public void ByteByByteEqualsOneShot()
    {
        var (stream, a, b) = SwiftStream();
        Assert.Equal(FeedChunks(stream, stream.Length), FeedChunks(stream, 1));
        Assert.Equal(new[] { a, b }, FeedChunks(stream, 1));
    }

    /// <summary>Garbage, half packets, odd lengths and bad checksums produce nothing and never throw.</summary>
    [Fact]
    public void HostileInputsNeverThrow()
    {
        var good = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetVersion);
        var inputs = new List<byte[]>
        {
            Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 0x3B }, new byte[] { 0x3B, 0x3B, 0x3B },
            new byte[] { 0x3B, 0 }, new byte[] { 0x3B, 0, 0, 0 }, new byte[] { 0x3B, 255, 1, 2, 3 },
            new byte[] { 1, 2, 3, 4, 5, 255, 254 }, good.Bytes[..^2],
        };
        foreach (var input in inputs)
        {
            var parser = new AuxParser();
            var ex = Record.Exception(() => parser.Feed(input));
            Assert.Null(ex);
        }
        var bad = good.Bytes; bad[^1] ^= 1;
        Assert.Empty(new AuxParser().Feed(bad));
        Assert.Equal(new[] { good }, new AuxParser().Feed(bad.Concat(good.Bytes).ToArray()));
    }

    /// <summary>Length bytes 0 and 255 are skipped and the next real packet still parses.</summary>
    [Fact]
    public void LengthZeroAndMaxAreResynchronised()
    {
        var good = AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.MoveNegative, 9);
        foreach (byte len in new byte[] { 0, 2, 25, 255 })
        {
            var bytes = new List<byte> { 0x3B, len, 0x20, 0x10 };
            bytes.AddRange(good.Bytes);
            Assert.Equal(new[] { good }, new AuxParser().Feed(bytes.ToArray()));
        }
    }

    /// <summary>A stray preamble that looks like a long packet must not stall the stream.</summary>
    [Fact]
    public void StrayPreambleDoesNotStall()
    {
        var good = AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.MoveNegative, 9);
        var parser = new AuxParser();
        Assert.Empty(parser.Feed(new byte[] { 0x3B, 0x18 }));
        Assert.Equal(new[] { good }, parser.Feed(good.Bytes));
        // Everything in one chunk.
        Assert.Equal(new[] { good }, new AuxParser().Feed(new byte[] { 0x3B, 0x18 }.Concat(good.Bytes).ToArray()));
    }

    /// <summary>A lone preamble waits for more, then a following packet is found.</summary>
    [Fact]
    public void LonePreambleWaits()
    {
        var good = AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.MoveNegative, 9);
        var parser = new AuxParser();
        Assert.Empty(parser.Feed(new byte[] { 0x3B }));
        Assert.Equal(new[] { good }, parser.Feed(good.Bytes));
    }

    /// <summary>A megabyte of preambles finishes quickly and the parser keeps only a few bytes.</summary>
    [Fact]
    public void MegabyteOfPreamblesIsFastAndBounded()
    {
        var junk = new byte[1 << 20];
        Array.Fill(junk, (byte)0x3B);
        var parser = new AuxParser();
        var sw = Stopwatch.StartNew();
        Assert.Empty(parser.Feed(junk));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        Assert.True(parser.BufferedByteCount <= AuxParser.MaxBufferedBytes);
        // The same in many small feeds stays bounded too.
        var small = new AuxParser();
        for (int i = 0; i < 100_000; i++)
        {
            small.Feed(new byte[] { 0x3B, 0x18 });
            Assert.True(small.BufferedByteCount <= AuxParser.MaxBufferedBytes);
        }
        // And the parser still works afterwards.
        var good = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetVersion);
        Assert.Equal(new[] { good }, parser.Feed(good.Bytes));
    }

    /// <summary>Packets compare by content and Data does not alias the caller's array.</summary>
    [Fact]
    public void PacketsCompareByContentAndDoNotAlias()
    {
        var data = new byte[] { 1, 2 };
        var p = new AuxPacket(1, 2, 3, data);
        var q = new AuxPacket(1, 2, 3, new byte[] { 1, 2 });
        Assert.Equal(p, q);
        Assert.Equal(p.GetHashCode(), q.GetHashCode());
        Assert.NotEqual(p, new AuxPacket(1, 2, 3, new byte[] { 1, 3 }));
        data[0] = 99;
        p.Data[1] = 77;
        Assert.Equal(q, p);
        Assert.Equal(new byte[] { 1, 2 }, p.Data);
        Assert.Equal(new AuxPacket(1, 2, 3), new AuxPacket(1, 2, 3, null));
    }

    /// <summary>Summaries for unknown commands and devices use hex and "?".</summary>
    [Fact]
    public void SummaryHandlesUnknowns()
    {
        Assert.Equal("?→? 0x7F [0A BC]", new AuxPacket(0x99, 0x42, 0x7F, new byte[] { 0x0A, 0xBC }).Summary);
        Assert.Equal("MAIN→HC GET_VER", new AuxPacket(0x01, 0x04, 0xFE).Summary);
        Assert.Equal(AuxDevice.Unknown, AuxDeviceExtensions.FromByte(0x42));
        Assert.Equal(AuxDevice.Gps, AuxDeviceExtensions.FromByte(0xB0));
        Assert.Equal(AuxDevice.AzimuthMotor, AuxDeviceExtensions.FromAxis(MountAxis.Azimuth));
        Assert.Equal(AuxDevice.AltitudeMotor, AuxDeviceExtensions.FromAxis(MountAxis.Altitude));
    }

    /// <summary>The constants match Swift.</summary>
    [Fact]
    public void Constants()
    {
        Assert.Equal("1.2.3.4", CelestronAux.DefaultHost);
        Assert.Equal(2000, CelestronAux.DefaultPort);
        Assert.Equal(0x3B, AuxPacket.Preamble);
    }

    /// <summary>A data array too long for the length byte is rejected.</summary>
    [Fact]
    public void RejectsOversizedData() =>
        Assert.Throws<ArgumentException>(() => new AuxPacket(1, 2, 3, new byte[253]));
}
