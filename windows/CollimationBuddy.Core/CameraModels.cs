// windows/CollimationBuddy.Core/CameraModels.cs
// Purpose:
//   Camera lens, settings, capabilities and ZWO gain conversion (port of CameraModels.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>Which lens of a multi-lens camera to use.</summary>
[JsonConverter(typeof(RawValueEnumConverter<CameraLens>))]
public enum CameraLens
{
    /// <summary>The wide (1x) lens.</summary>
    Wide,

    /// <summary>The telephoto lens.</summary>
    Telephoto,
}

/// <summary>Display texts for <see cref="CameraLens"/>.</summary>
public static class CameraLensExtensions
{
    /// <summary>The Swift raw value, used as the identifier.</summary>
    /// <param name="lens">The lens.</param>
    /// <returns>"wide" or "telephoto".</returns>
    public static string Id(this CameraLens lens) => lens == CameraLens.Wide ? "wide" : "telephoto";

    /// <summary>Short title.</summary>
    /// <param name="lens">The lens.</param>
    /// <returns>"Wide (1×)" or "Telephoto".</returns>
    public static string Title(this CameraLens lens) => lens == CameraLens.Wide ? "Wide (1\u00D7)" : "Telephoto";
}

/// <summary>Manual camera settings for imaging a star through the eyepiece.</summary>
public sealed record CameraSettings
{
    /// <summary>The settings Swift's <c>CameraSettings()</c> gives.</summary>
    public static CameraSettings Default => new();

    /// <summary>The lens to use. Default: wide.</summary>
    public CameraLens Lens { get; init; } = CameraLens.Wide;

    /// <summary>Exposure time, seconds. Default 1/30.</summary>
    public double ExposureDuration { get; init; } = 1.0 / 30;

    /// <summary>Sensitivity as a linear ISO equivalent. Default 400.</summary>
    public double Iso { get; init; } = 400;

    /// <summary>Zoom factor, at least 1. Default 1.</summary>
    public double Zoom { get; init; } = 1;

    /// <summary>Locked focus position, 0 (near) to 1 (far, about infinity). Default 1.</summary>
    public double LensPosition { get; init; } = 1;
}

/// <summary>What the camera's sensitivity control means: ISO, or ZWO gain (0.1 dB units). The app always works in linear ISO equivalents.</summary>
[JsonConverter(typeof(RawValueEnumConverter<Sensitivity>))]
public enum Sensitivity
{
    /// <summary>ISO.</summary>
    Iso,

    /// <summary>ZWO gain.</summary>
    Gain,
}

/// <summary>Converts between ZWO gain (0.1 dB steps) and a linear ISO equivalent.</summary>
public static class ZWOGain
{
    /// <summary>
    /// The highest gain that is converted; from about 61,000 the ISO equivalent would be infinite, which can't be
    /// saved. Some USB cameras report a range up to 65,535.
    /// </summary>
    internal const int HighestGain = 60_000;

    /// <summary>ISO equivalent of a gain.</summary>
    /// <param name="gain">ZWO gain, normally 0 to 600.</param>
    /// <returns><c>100 * 10^(gain/200)</c>.</returns>
    public static double IsoEquivalent(int gain) => 100 * Math.Pow(10, Math.Min(gain, HighestGain) / 200.0);

    /// <summary>Gain of an ISO equivalent.</summary>
    /// <param name="isoEquivalent">ISO equivalent; should be positive and finite.</param>
    /// <returns>The nearest gain (halves round away from zero), or 0 when the input is not a positive finite number.</returns>
    public static int Gain(double isoEquivalent)
    {
        if (!(isoEquivalent > 0) || !double.IsFinite(isoEquivalent)) return 0;
        return (int)Math.Round(200 * Math.Log10(isoEquivalent / 100), MidpointRounding.AwayFromZero);
    }
}

/// <summary>What the active camera supports. Compares by value.</summary>
public sealed class CameraCapabilities : IEquatable<CameraCapabilities>
{
    /// <summary>Creates capabilities.</summary>
    /// <param name="lenses">Available lenses.</param>
    /// <param name="exposureRange">Exposure range, seconds.</param>
    /// <param name="isoRange">ISO-equivalent range.</param>
    /// <param name="zoomRange">Zoom range.</param>
    /// <param name="supportsFocusLock">Whether focus can be locked.</param>
    /// <param name="sensitivity">What the sensitivity control means. Default: ISO.</param>
    /// <param name="manualExposure">False when the camera sets its own exposure and the controls are hidden. Default true.</param>
    [JsonConstructor]
    public CameraCapabilities(
        IReadOnlyList<CameraLens> lenses, ClosedRange exposureRange, ClosedRange isoRange, ClosedRange zoomRange,
        bool supportsFocusLock, Sensitivity sensitivity = Sensitivity.Iso, bool manualExposure = true)
    {
        Lenses = lenses;
        ExposureRange = exposureRange;
        IsoRange = isoRange;
        ZoomRange = zoomRange;
        SupportsFocusLock = supportsFocusLock;
        Sensitivity = sensitivity;
        ManualExposure = manualExposure;
    }

    /// <summary>Available lenses.</summary>
    public IReadOnlyList<CameraLens> Lenses { get; }

    /// <summary>Exposure range, seconds.</summary>
    public ClosedRange ExposureRange { get; }

    /// <summary>ISO-equivalent range.</summary>
    public ClosedRange IsoRange { get; }

    /// <summary>Zoom range.</summary>
    public ClosedRange ZoomRange { get; }

    /// <summary>Whether focus can be locked.</summary>
    public bool SupportsFocusLock { get; }

    /// <summary>What the sensitivity control means.</summary>
    public Sensitivity Sensitivity { get; }

    /// <summary>False when the camera sets its own exposure (a USB camera without UVC exposure control): exposure and ISO are fixed and the controls are hidden.</summary>
    public bool ManualExposure { get; }

    /// <summary>Forces settings into what the camera supports.</summary>
    /// <param name="s">The requested settings.</param>
    /// <returns>Settings with an available lens (the first, when the requested one is missing) and every number inside its range; lens position is clamped to 0...1.</returns>
    public CameraSettings Clamped(CameraSettings s)
    {
        var lens = !Lenses.Contains(s.Lens) && Lenses.Count > 0 ? Lenses[0] : s.Lens;
        return s with
        {
            Lens = lens,
            ExposureDuration = ExposureRange.Clamp(s.ExposureDuration),
            Iso = IsoRange.Clamp(s.Iso),
            Zoom = ZoomRange.Clamp(s.Zoom),
            LensPosition = new ClosedRange(0, 1).Clamp(s.LensPosition),
        };
    }

    /// <summary>Value equality.</summary>
    /// <param name="other">The other capabilities.</param>
    /// <returns>True when every field is equal (lenses compared in order).</returns>
    public bool Equals(CameraCapabilities? other) =>
        other is not null && Lenses.SequenceEqual(other.Lenses) && ExposureRange == other.ExposureRange
        && IsoRange == other.IsoRange && ZoomRange == other.ZoomRange && SupportsFocusLock == other.SupportsFocusLock
        && Sensitivity == other.Sensitivity && ManualExposure == other.ManualExposure;

    /// <summary>Value equality against any object.</summary>
    /// <param name="obj">The object.</param>
    /// <returns>True when it is equal capabilities.</returns>
    public override bool Equals(object? obj) => Equals(obj as CameraCapabilities);

    /// <summary>Hash consistent with <see cref="Equals(CameraCapabilities?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var l in Lenses) h.Add(l);
        h.Add(ExposureRange); h.Add(IsoRange); h.Add(ZoomRange); h.Add(SupportsFocusLock); h.Add(Sensitivity); h.Add(ManualExposure);
        return h.ToHashCode();
    }
}
