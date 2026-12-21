// windows/CollimationBuddy.Core/AnalysisResult.cs
// Purpose:
//   Result types of the star analyser (port of AnalysisResult.swift) and the JSON options that
//   read and write them in the same format as the Swift Codable encoding.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>Enum converter that writes <see cref="AnalysisMode"/> as its lowercase name ("coarse", "fine").</summary>
public sealed class AnalysisModeJsonConverter : JsonStringEnumConverter<AnalysisMode>
{
    /// <summary>Creates the converter with a camelCase naming policy, which gives the Swift raw values.</summary>
    public AnalysisModeJsonConverter() : base(JsonNamingPolicy.CamelCase) { }
}

/// <summary>Which kind of star image was analysed.</summary>
[JsonConverter(typeof(AnalysisModeJsonConverter))]
public enum AnalysisMode
{
    /// <summary>Well defocused star: bright annulus with the secondary mirror's shadow.</summary>
    Coarse,

    /// <summary>Near focus: Airy core plus a few diffraction rings.</summary>
    Fine,
}

/// <summary>Quality flags of an analysis; serialised as the integer raw value, like the Swift OptionSet.</summary>
[Flags]
public enum AnalysisQuality
{
    /// <summary>No flags set.</summary>
    None = 0,

    /// <summary>No star bright enough to analyse.</summary>
    NoStar = 1,

    /// <summary>Too many clipped pixels; reduce exposure or gain.</summary>
    Saturated = 2,

    /// <summary>Star is close to or clipped by the frame edge; recentre it.</summary>
    NearEdge = 4,

    /// <summary>Shadow/ring radius ratio is outside what an SCT produces.</summary>
    RatioImplausible = 8,

    /// <summary>Edge points do not fit a circle well (seeing, clouds, wrong target).</summary>
    PoorFit = 16,

    /// <summary>Coarse mode found no central shadow (star near focus or not an SCT pattern).</summary>
    NoShadow = 32,
}

/// <summary>Helpers for <see cref="AnalysisQuality"/>.</summary>
public static class AnalysisQualityExtensions
{
    /// <summary>Flags that make a measurement unusable for guidance.</summary>
    public const AnalysisQuality Blocking =
        AnalysisQuality.NoStar | AnalysisQuality.RatioImplausible | AnalysisQuality.PoorFit | AnalysisQuality.NoShadow;
}

/// <summary>Coarse-mode measurement of a defocused SCT star.</summary>
/// <param name="Outer">Outer edge of the bright ring.</param>
/// <param name="Inner">Edge of the central shadow of the secondary mirror.</param>
/// <param name="Offset"><c>Inner.Center - Outer.Center</c>, in pixels. Zero when collimated.</param>
/// <param name="NormalizedError"><c>|Offset| / Outer.Radius</c>, at least 0.</param>
/// <param name="ThinnestAngle">Image angle (radians, atan2(dy, dx), in [-pi, pi]) where the ring is thinnest; equals the offset direction.</param>
/// <param name="OuterRms">RMS residual of the outer circle fit, pixels; at least 0.</param>
/// <param name="InnerRms">RMS residual of the inner circle fit, pixels; at least 0.</param>
public sealed record CoarseMeasurement(
    [property: JsonRequired] Circle Outer,
    [property: JsonRequired] Circle Inner,
    [property: JsonRequired] Point2 Offset,
    [property: JsonRequired] double NormalizedError,
    [property: JsonRequired] double ThinnestAngle,
    [property: JsonRequired] [property: JsonPropertyName("outerRMS")] double OuterRms,
    [property: JsonRequired] [property: JsonPropertyName("innerRMS")] double InnerRms);

/// <summary>Fine-mode measurement of a near-focus star.</summary>
/// <param name="CoreCenter">Brightness-weighted centre of the Airy core.</param>
/// <param name="CoreRadius">Half width at half maximum of the core, pixels; at least 0.</param>
/// <param name="AnnulusInner">Inner radius of the annulus analysed for ring asymmetry, pixels.</param>
/// <param name="AnnulusOuter">Outer radius of that annulus, pixels.</param>
/// <param name="Asymmetry">Relative brightness modulation of the rings (first azimuthal harmonic); 0 means symmetric.</param>
/// <param name="AsymmetryAngle">Image angle (radians) of the brightest side of the rings (the "flare").</param>
/// <param name="SectorProfile">Mean background-subtracted brightness per sector, starting at angle 0, clockwise.</param>
public sealed record FineMeasurement(
    [property: JsonRequired] Point2 CoreCenter,
    [property: JsonRequired] double CoreRadius,
    [property: JsonRequired] double AnnulusInner,
    [property: JsonRequired] double AnnulusOuter,
    [property: JsonRequired] double Asymmetry,
    [property: JsonRequired] double AsymmetryAngle,
    IReadOnlyList<double> SectorProfile)
{
    /// <summary>Mean background-subtracted brightness per sector, starting at angle 0, clockwise. Never null.</summary>
    /// <exception cref="ArgumentNullException">When set to null (a JSON null is rejected the same way).</exception>
    [JsonRequired]
    public IReadOnlyList<double> SectorProfile { get; init; } = SectorProfile ?? throw new ArgumentNullException(nameof(SectorProfile));
}

/// <summary>The outcome of analysing one frame.</summary>
/// <param name="Mode">Which analysis was run.</param>
/// <param name="Quality">Quality flags; see <see cref="AnalysisQuality"/>.</param>
/// <param name="ImageWidth">Width of the analysed image in pixels.</param>
/// <param name="ImageHeight">Height of the analysed image in pixels.</param>
/// <param name="Background">Estimated background level.</param>
/// <param name="Peak">Peak pixel level.</param>
/// <param name="StarCenter">Approximate star centre (centroid of the filled star region, or core centre in fine mode); null when none.</param>
/// <param name="StarRadius">Approximate star radius from its area, pixels; null when none.</param>
/// <param name="SaturatedFraction">Fraction of clipped pixels, in [0, 1].</param>
/// <param name="Coarse">Coarse-mode measurement; null when not available.</param>
/// <param name="Fine">Fine-mode measurement; null when not available.</param>
/// <param name="HalfFluxRadius">Fine mode: radius holding half the star's light, pixels (smaller is sharper focus); null when not measured.</param>
public sealed record AnalysisResult(
    [property: JsonRequired] AnalysisMode Mode,
    [property: JsonRequired] AnalysisQuality Quality,
    [property: JsonRequired] int ImageWidth,
    [property: JsonRequired] int ImageHeight,
    [property: JsonRequired] double Background,
    [property: JsonRequired] double Peak,
    Point2? StarCenter,
    double? StarRadius,
    [property: JsonRequired] double SaturatedFraction,
    CoarseMeasurement? Coarse,
    FineMeasurement? Fine,
    double? HalfFluxRadius)
{
    /// <summary>True when the measurement can drive guidance: no blocking flag and the mode's measurement is present.</summary>
    [JsonIgnore]
    public bool IsUsable =>
        (Quality & AnalysisQualityExtensions.Blocking) == 0 && (Mode == AnalysisMode.Coarse ? Coarse != null : Fine != null);

    /// <summary>Star offset from the frame centre, pixels (for recentring); null when there is no star centre.</summary>
    [JsonIgnore]
    public Point2? StarOffsetFromFrameCenter =>
        StarCenter is { } c ? c - new Point2((ImageWidth - 1) / 2.0, (ImageHeight - 1) / 2.0) : null;
}

/// <summary>
/// Reads and writes <see cref="Point2"/> as exactly <c>{"x":..,"y":..}</c>, as Swift does; the default
/// serialiser would also write the computed Length and Angle properties.
/// </summary>
public sealed class Point2JsonConverter : JsonConverter<Point2>
{
    /// <summary>Reads a point from a JSON object with numeric "x" and "y"; other keys are ignored.</summary>
    /// <param name="reader">The reader, positioned at the start of the object.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The point.</returns>
    /// <exception cref="JsonException">When the token is not an object, a coordinate is not a number, or x or y is missing (Swift's Codable requires both).</exception>
    public override Point2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Point2 must be a JSON object.");
        double x = 0, y = 0;
        bool hasX = false, hasY = false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            string name = reader.GetString()!;
            reader.Read();
            if (name == "x") { x = reader.GetDouble(); hasX = true; }
            else if (name == "y") { y = reader.GetDouble(); hasY = true; }
            else reader.Skip();
        }
        if (!hasX || !hasY) throw new JsonException("Point2 needs both x and y.");
        return new Point2(x, y);
    }

    /// <summary>Writes the point as <c>{"x":..,"y":..}</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The point to write.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, Point2 value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", value.X);
        writer.WriteNumber("y", value.Y);
        writer.WriteEndObject();
    }
}

/// <summary>JSON settings matching the Swift Codable encoding of the analysis types.</summary>
public static class AnalysisResultJson
{
    /// <summary>
    /// Options with camelCase property names, null optionals omitted, quality as an integer and mode as
    /// a lowercase string. Shared and read-only in use; do not modify.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new Point2JsonConverter() },
    };
}
