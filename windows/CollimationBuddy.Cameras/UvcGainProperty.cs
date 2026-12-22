// windows/CollimationBuddy.Cameras/UvcGainProperty.cs
// Purpose:
//   The gain of a USB camera as Windows' camera driver wants it asked for (ksmedia.h).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace CollimationBuddy.Cameras;

/// <summary>
/// Requests for a camera's gain. Windows' camera classes have a property for exposure but none for gain, so gain goes
/// to the driver directly: KSPROPERTY_VIDEOPROCAMP_GAIN of PROPSETID_VIDCAP_VIDEOPROCAMP.
/// </summary>
public static class UvcGainProperty
{
    /// <summary>The bytes in a KSPROPERTY_VIDEOPROCAMP_S: set, number, kind; then value, flags and capabilities.</summary>
    public const int Size = 36;

    /// <summary>The bytes in the answer about the range: a description, a list header and one stepped range.</summary>
    public const int RangeSize = 72;

    /// <summary>KSPROPERTY_VIDEOPROCAMP_GAIN.</summary>
    private const int Gain = 9;

    /// <summary>KSPROPERTY_VIDEOPROCAMP_FLAGS_MANUAL.</summary>
    private const int Manual = 2;

    /// <summary>KSPROPERTY_MEMBER_STEPPEDRANGES.</summary>
    private const int SteppedRanges = 2;

    /// <summary>PROPSETID_VIDCAP_VIDEOPROCAMP.</summary>
    private static readonly Guid VideoProcAmp = new("C6E13360-30AC-11D0-A18C-00A0C9118956");

    /// <summary>What is asked for; the KSPROPERTY_TYPE values.</summary>
    public enum Kind
    {
        /// <summary>Sets the gain.</summary>
        Set = 2,

        /// <summary>Asks for the range.</summary>
        Range = 0x200,
    }

    /// <summary>Makes a request.</summary>
    /// <param name="kind">What is asked for.</param>
    /// <param name="value">The gain to set.</param>
    /// <returns>The bytes.</returns>
    public static byte[] Request(Kind kind, int value = 0)
    {
        var bytes = new byte[Size];
        VideoProcAmp.TryWriteBytes(bytes);
        int[] fields = { Gain, (int)kind, value, Manual };
        for (int i = 0; i < fields.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16 + 4 * i), fields[i]);
        return bytes;
    }

    /// <summary>Reads the driver's answer about the range.</summary>
    /// <param name="answer">The bytes, or null when there was no answer.</param>
    /// <returns>The lowest and highest gain, or null when there is nothing to choose.</returns>
    public static (int Lowest, int Highest)? ParseRange(byte[]? answer)
    {
        if (answer is null || answer.Length < RangeSize) return null;
        // The number at an offset in bytes. Valid range: 0 to the length of the answer less 4.
        int At(int offset) => BinaryPrimitives.ReadInt32LittleEndian(answer.AsSpan(offset));
        if (At(40) != SteppedRanges || At(48) < 1) return null;
        (int lowest, int highest) = (At(64), At(68));
        return highest > lowest ? (lowest, highest) : null;
    }
}
