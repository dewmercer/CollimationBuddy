// windows/CollimationBuddy.Core/AuxPacket.cs
// Purpose:
//   Celestron AUX-bus packets: devices, commands, packet encoding and summaries, the resynchronising
//   stream parser, the 24-bit position encoding and the SkyPortal connection constants (port of
//   AUXPacket.swift, the constants of CelestronAUX.swift and AUXMount.positionBytes).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace CollimationBuddy.Core;

/// <summary>Devices on the Celestron AUX bus.</summary>
public enum AuxDevice : byte
{
    /// <summary>Main board.</summary>
    MainBoard = 0x01,

    /// <summary>Hand control.</summary>
    HandControl = 0x04,

    /// <summary>NexStar hand control.</summary>
    NexstarHC = 0x0D,

    /// <summary>Azimuth motor controller.</summary>
    AzimuthMotor = 0x10,

    /// <summary>Altitude motor controller.</summary>
    AltitudeMotor = 0x11,

    /// <summary>Source address used by apps (this one).</summary>
    App = 0x20,

    /// <summary>GPS.</summary>
    Gps = 0xB0,

    /// <summary>WiFi module.</summary>
    Wifi = 0xB5,

    /// <summary>Any address this app does not know.</summary>
    Unknown = 0xFF,
}

/// <summary>Helpers for <see cref="AuxDevice"/> (the Swift enum's initialisers and name).</summary>
public static class AuxDeviceExtensions
{
    /// <summary>Port of <c>AUXDevice(byte:)</c>.</summary>
    /// <param name="value">An address byte, 0 to 255.</param>
    /// <returns>The matching device, or <see cref="AuxDevice.Unknown"/> for an address that is not known.</returns>
    public static AuxDevice FromByte(byte value) => value switch
    {
        0x01 => AuxDevice.MainBoard,
        0x04 => AuxDevice.HandControl,
        0x0D => AuxDevice.NexstarHC,
        0x10 => AuxDevice.AzimuthMotor,
        0x11 => AuxDevice.AltitudeMotor,
        0x20 => AuxDevice.App,
        0xB0 => AuxDevice.Gps,
        0xB5 => AuxDevice.Wifi,
        _ => AuxDevice.Unknown,
    };

    /// <summary>Port of <c>AUXDevice(axis:)</c>.</summary>
    /// <param name="axis">A mount axis.</param>
    /// <returns>The motor controller that drives the axis.</returns>
    public static AuxDevice FromAxis(MountAxis axis) =>
        axis == MountAxis.Azimuth ? AuxDevice.AzimuthMotor : AuxDevice.AltitudeMotor;

    /// <summary>Short display name used in summaries.</summary>
    /// <param name="device">The device.</param>
    /// <returns>For example "AZM"; "?" for unknown.</returns>
    public static string Name(this AuxDevice device) => device switch
    {
        AuxDevice.MainBoard => "MAIN",
        AuxDevice.HandControl => "HC",
        AuxDevice.NexstarHC => "NSHC",
        AuxDevice.AzimuthMotor => "AZM",
        AuxDevice.AltitudeMotor => "ALT",
        AuxDevice.App => "APP",
        AuxDevice.Gps => "GPS",
        AuxDevice.Wifi => "WIFI",
        _ => "?",
    };
}

/// <summary>Motor-controller commands used by Collimation Buddy.</summary>
public enum AuxCommand : byte
{
    /// <summary>Read the axis position.</summary>
    GetPosition = 0x01,

    /// <summary>Fast goto to a 24-bit position.</summary>
    GotoFast = 0x02,

    /// <summary>Set the positive guide rate.</summary>
    SetPositiveGuideRate = 0x06,

    /// <summary>Set the negative guide rate.</summary>
    SetNegativeGuideRate = 0x07,

    /// <summary>Slew done check.</summary>
    MoveSwitchCheck = 0x13,

    /// <summary>Move in the positive direction at a rate.</summary>
    MovePositive = 0x24,

    /// <summary>Move in the negative direction at a rate.</summary>
    MoveNegative = 0x25,

    /// <summary>Read the firmware version.</summary>
    GetVersion = 0xFE,
}

/// <summary>Helpers for <see cref="AuxCommand"/>.</summary>
public static class AuxCommandExtensions
{
    /// <summary>Display name used in summaries.</summary>
    /// <param name="command">The command.</param>
    /// <returns>For example "MOVE_POS". A value that is not a defined command (only possible by casting)
    /// gives "0x%02X" in uppercase hex, as <see cref="AuxPacket.Summary"/> does for unknown bytes.</returns>
    public static string Name(this AuxCommand command) => command switch
    {
        AuxCommand.GetPosition => "GET_POSITION",
        AuxCommand.GotoFast => "GOTO_FAST",
        AuxCommand.SetPositiveGuideRate => "SET_POS_GUIDERATE",
        AuxCommand.SetNegativeGuideRate => "SET_NEG_GUIDERATE",
        AuxCommand.MoveSwitchCheck => "SLEW_DONE",
        AuxCommand.MovePositive => "MOVE_POS",
        AuxCommand.MoveNegative => "MOVE_NEG",
        AuxCommand.GetVersion => "GET_VER",
        _ => "0x" + ((byte)command).ToString("X2", CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// <c>0x3B, len, src, dst, cmd, data…, checksum</c> where <c>len = 3 + data.Length</c> and the checksum is
/// the two's complement of the sum of the bytes from <c>len</c> through the last data byte. Packets compare
/// by content; the data is copied on the way in and on the way out, so no caller can alias or change it.
/// </summary>
public sealed record AuxPacket
{
    /// <summary>The byte that starts every packet.</summary>
    public const byte Preamble = 0x3B;

    /// <summary>The most data bytes a packet can carry: the length byte holds <c>3 + data.Length</c>.</summary>
    public const int MaxDataLength = 252;

    /// <summary>The private copy of the data.</summary>
    private readonly byte[] data;

    /// <summary>Creates a packet from raw bytes.</summary>
    /// <param name="source">Source address, 0 to 255.</param>
    /// <param name="destination">Destination address, 0 to 255.</param>
    /// <param name="command">Command byte, 0 to 255.</param>
    /// <param name="data">Data bytes (copied), at most <see cref="MaxDataLength"/>; null means none.</param>
    /// <exception cref="ArgumentException">When <paramref name="data"/> is longer than <see cref="MaxDataLength"/>
    /// (Swift traps when encoding such a packet).</exception>
    public AuxPacket(byte source, byte destination, byte command, byte[]? data = null)
    {
        if (data != null && data.Length > MaxDataLength)
            throw new ArgumentException($"An AUX packet carries at most {MaxDataLength} data bytes.", nameof(data));
        Source = source;
        Destination = destination;
        Command = command;
        this.data = data == null ? Array.Empty<byte>() : (byte[])data.Clone();
    }

    /// <summary>Source address.</summary>
    public byte Source { get; }

    /// <summary>Destination address.</summary>
    public byte Destination { get; }

    /// <summary>Command byte.</summary>
    public byte Command { get; }

    /// <summary>A copy of the data bytes; changing it does not change the packet.</summary>
    public byte[] Data => (byte[])data.Clone();

    /// <summary>Port of <c>AUXPacket(from:to:_:_:)</c>, from the app.</summary>
    /// <param name="to">The destination device.</param>
    /// <param name="command">The command.</param>
    /// <param name="data">Data bytes, at most <see cref="MaxDataLength"/>.</param>
    /// <returns>The packet.</returns>
    /// <exception cref="ArgumentException">When there are more than <see cref="MaxDataLength"/> data bytes.</exception>
    public static AuxPacket To(AuxDevice to, AuxCommand command, params byte[] data) =>
        new((byte)AuxDevice.App, (byte)to, (byte)command, data);

    /// <summary>Port of <c>AUXPacket(from:to:_:_:)</c> with an explicit source.</summary>
    /// <param name="from">The source device.</param>
    /// <param name="to">The destination device.</param>
    /// <param name="command">The command.</param>
    /// <param name="data">Data bytes, at most <see cref="MaxDataLength"/>.</param>
    /// <returns>The packet.</returns>
    /// <exception cref="ArgumentException">When there are more than <see cref="MaxDataLength"/> data bytes.</exception>
    public static AuxPacket From(AuxDevice from, AuxDevice to, AuxCommand command, params byte[] data) =>
        new((byte)from, (byte)to, (byte)command, data);

    /// <summary>The wire bytes: preamble, body and checksum. A new array on every call.</summary>
    public byte[] Bytes
    {
        get
        {
            var result = new byte[data.Length + 6];
            result[0] = Preamble;
            result[1] = (byte)(3 + data.Length);
            result[2] = Source;
            result[3] = Destination;
            result[4] = Command;
            data.CopyTo(result, 5);
            result[^1] = Checksum(result.AsSpan(1, result.Length - 2));
            return result;
        }
    }

    /// <summary>Two's complement of the byte sum.</summary>
    /// <param name="body">The bytes from the length byte through the last data byte.</param>
    /// <returns>The checksum byte.</returns>
    internal static byte Checksum(ReadOnlySpan<byte> body)
    {
        int sum = 0;
        foreach (byte b in body) sum += b;
        return (byte)(-sum & 0xFF);
    }

    /// <summary>For example "APP→AZM MOVE_POS [03]".</summary>
    public string Summary
    {
        get
        {
            var ci = CultureInfo.InvariantCulture;
            string cmd = Enum.IsDefined(typeof(AuxCommand), Command)
                ? ((AuxCommand)Command).Name()
                : "0x" + Command.ToString("X2", ci);
            string d = data.Length == 0 ? "" : " [" + string.Join(" ", data.Select(b => b.ToString("X2", ci))) + "]";
            return $"{AuxDeviceExtensions.FromByte(Source).Name()}→{AuxDeviceExtensions.FromByte(Destination).Name()} {cmd}{d}";
        }
    }

    /// <summary>Content equality.</summary>
    /// <param name="other">The other packet.</param>
    /// <returns>True when source, destination, command and data are all equal.</returns>
    public bool Equals(AuxPacket? other) =>
        other != null && Source == other.Source && Destination == other.Destination && Command == other.Command
        && data.AsSpan().SequenceEqual(other.data);

    /// <summary>Hash of the content.</summary>
    /// <returns>A hash consistent with <see cref="Equals(AuxPacket?)"/>.</returns>
    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Source);
        h.Add(Destination);
        h.Add(Command);
        foreach (byte b in data) h.Add(b);
        return h.ToHashCode();
    }
}

/// <summary>
/// Extracts packets from a byte stream, resynchronising on garbage or bad checksums (port of
/// <c>AUXParser</c>). The buffer is bounded: after every <see cref="Feed"/> it holds at most
/// <see cref="MaxBufferedBytes"/> bytes (one incomplete packet, at most 26 bytes); during a call it also
/// holds the call's input. Work is linear in the input. Not thread safe.
/// </summary>
public sealed class AuxParser
{
    /// <summary>Smallest valid length byte (Swift's <c>lengthRange</c> 3...24): source, destination and command.</summary>
    internal const int MinLength = 3;

    /// <summary>Largest valid length byte: AUX packets carry at most a few data bytes.</summary>
    internal const int MaxLength = 24;

    /// <summary>The most bytes kept between calls: an incomplete packet whose length byte is 24 (26 of 27 bytes).</summary>
    internal const int MaxBufferedBytes = 26;

    /// <summary>Bytes not yet consumed; valid data is <c>buffer[..count]</c>.</summary>
    private byte[] buffer = new byte[64];

    /// <summary>Number of valid bytes in <see cref="buffer"/>.</summary>
    private int count;

    /// <summary>Number of bytes waiting for the rest of a packet.</summary>
    internal int BufferedByteCount => count;

    /// <summary>Adds bytes and returns every complete, valid packet they finish. Never throws.</summary>
    /// <param name="bytes">Any bytes, any length, including none.</param>
    /// <returns>The packets in stream order, possibly empty.</returns>
    public IReadOnlyList<AuxPacket> Feed(ReadOnlySpan<byte> bytes)
    {
        if (count + bytes.Length > buffer.Length)
            Array.Resize(ref buffer, Math.Max(buffer.Length * 2, count + bytes.Length));
        bytes.CopyTo(buffer.AsSpan(count));
        count += bytes.Length;

        var output = new List<AuxPacket>();
        int head = 0;
        while (true)
        {
            int rel = buffer.AsSpan(head, count - head).IndexOf(AuxPacket.Preamble);
            if (rel < 0)
            {
                head = count; // drop everything
                break;
            }
            head += rel;
            if (count - head < 2) break;
            if (TryPacket(head, out var packet, out int length))
            {
                output.Add(packet!);
                head += length;
                continue;
            }
            int len = buffer[head + 1];
            if (len >= MinLength && len <= MaxLength && count - head < len + 3)
            {
                // Incomplete. A stray 0x3B can look like a long packet and stall the stream, so
                // skip ahead if a complete, valid packet starts further on.
                int next = -1;
                for (int i = head + 1; i < count; i++)
                {
                    if (buffer[i] == AuxPacket.Preamble && TryPacket(i, out _, out _)) { next = i; break; }
                }
                if (next >= 0)
                {
                    head = next;
                    continue;
                }
                break;
            }
            head++; // not a real packet start; look for the next preamble
        }
        Array.Copy(buffer, head, buffer, 0, count - head);
        count -= head;
        return output;
    }

    /// <summary>A complete packet with a valid checksum starting at <paramref name="i"/>.</summary>
    /// <param name="i">Index of a candidate preamble, inside the buffered bytes.</param>
    /// <param name="packet">The packet when found.</param>
    /// <param name="length">The packet's total length in bytes when found.</param>
    /// <returns>True when a valid packet starts at <paramref name="i"/>.</returns>
    private bool TryPacket(int i, out AuxPacket? packet, out int length)
    {
        packet = null;
        length = 0;
        if (count < i + 2 || buffer[i] != AuxPacket.Preamble) return false;
        int len = buffer[i + 1];
        if (len < MinLength || len > MaxLength) return false;
        int total = len + 3;
        if (count < i + total) return false;
        var body = buffer.AsSpan(i + 1, total - 2);
        if (AuxPacket.Checksum(body) != buffer[i + total - 1]) return false;
        packet = new AuxPacket(body[1], body[2], body[3], body[4..].ToArray());
        length = total;
        return true;
    }
}

/// <summary>The motor's 24-bit position encoding (port of <c>AUXMount.positionBytes</c>).</summary>
internal static class AuxPositions
{
    /// <summary>A fraction of a turn as the motor's 24-bit position.</summary>
    /// <param name="fraction">Fraction of a turn; any finite value (wrapped into 0 up to 1). Non-finite
    /// values return zeros: Swift traps on them, so this is a deliberate deviation.</param>
    /// <returns>Three bytes, most significant first.</returns>
    internal static byte[] PositionBytes(double fraction)
    {
        if (!double.IsFinite(fraction)) return new byte[3];
        double f = fraction % 1.0;
        if (f < 0) f += 1;
        long raw = (long)Math.Round(f * (1 << 24), MidpointRounding.AwayFromZero) & 0xFFFFFF;
        return new[] { (byte)(raw >> 16), (byte)((raw >> 8) & 0xFF), (byte)(raw & 0xFF) };
    }
}

/// <summary>Celestron AUX-bus protocol over SkyPortal WiFi (Direct mode: 1.2.3.4:2000).</summary>
public static class CelestronAux
{
    /// <summary>The SkyPortal address in Direct mode.</summary>
    public const string DefaultHost = "1.2.3.4";

    /// <summary>The SkyPortal TCP port, 2000.</summary>
    public const ushort DefaultPort = 2000;
}
