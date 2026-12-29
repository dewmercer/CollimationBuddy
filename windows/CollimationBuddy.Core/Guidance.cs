// windows/CollimationBuddy.Core/Guidance.cs
// Purpose:
//   Collimation guidance (port of Guidance.swift): the collimated thresholds and tolerance, the three
//   secondary-mirror screws, the screw calibration and the wizard that learns it, the solver that turns
//   the measured error into screw turns, the detector that decides when the scope is collimated, and
//   the guidance state shown by the UI.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

// MARK: - Thresholds

/// <summary>Thresholds for calling the scope collimated (to be tuned on real data).</summary>
public static class CollimationThresholds
{
    /// <summary>Coarse mode: shadow offset divided by ring radius. Positive.</summary>
    public const double Coarse = 0.015;

    /// <summary>Fine mode: relative ring brightness asymmetry. Positive.</summary>
    public const double Fine = 0.05;

    /// <summary>The threshold for a mode, scaled by the tolerance.</summary>
    /// <param name="mode">The analysis mode.</param>
    /// <param name="tolerance">How strict to be. Default <see cref="CollimationTolerance.Standard"/>.</param>
    /// <returns>The mode's base threshold times the tolerance factor; positive.</returns>
    public static double Threshold(AnalysisMode mode, CollimationTolerance tolerance = CollimationTolerance.Standard) =>
        (mode == AnalysisMode.Coarse ? Coarse : Fine) * tolerance.Factor();
}

/// <summary>
/// How close is close enough. The standard thresholds are first estimates; until they are tuned on
/// recordings from real telescopes, the user can make them stricter or looser. JSON is the raw value
/// (<c>"strict"</c>, <c>"standard"</c>, <c>"relaxed"</c>).
/// </summary>
[JsonConverter(typeof(RawValueEnumConverter<CollimationTolerance>))]
public enum CollimationTolerance
{
    /// <summary>0.6 times the standard threshold.</summary>
    Strict,

    /// <summary>The standard threshold.</summary>
    Standard,

    /// <summary>1.7 times the standard threshold.</summary>
    Relaxed,
}

/// <summary>Members of <see cref="CollimationTolerance"/> (Swift's computed properties and <c>allCases</c>).</summary>
public static class CollimationToleranceExtensions
{
    /// <summary>All tolerances, strictest first (Swift's <c>allCases</c> order).</summary>
    public static IReadOnlyList<CollimationTolerance> AllCases { get; } =
        new[] { CollimationTolerance.Strict, CollimationTolerance.Standard, CollimationTolerance.Relaxed };

    /// <summary>The identifier, which is the raw value.</summary>
    /// <param name="tolerance">The tolerance.</param>
    /// <returns>"strict", "standard" or "relaxed".</returns>
    public static string Id(this CollimationTolerance tolerance) => tolerance switch
    {
        CollimationTolerance.Strict => "strict",
        CollimationTolerance.Standard => "standard",
        _ => "relaxed",
    };

    /// <summary>The factor applied to the standard threshold.</summary>
    /// <param name="tolerance">The tolerance.</param>
    /// <returns>0.6, 1.0 or 1.7.</returns>
    public static double Factor(this CollimationTolerance tolerance) => tolerance switch
    {
        CollimationTolerance.Strict => 0.6,
        CollimationTolerance.Standard => 1.0,
        _ => 1.7,
    };

    /// <summary>The title shown in the UI.</summary>
    /// <param name="tolerance">The tolerance.</param>
    /// <returns>"Strict", "Standard" or "Relaxed".</returns>
    public static string Title(this CollimationTolerance tolerance) => tolerance switch
    {
        CollimationTolerance.Strict => "Strict",
        CollimationTolerance.Standard => "Standard",
        _ => "Relaxed",
    };
}

// MARK: - Screws

/// <summary>
/// The three collimation screws on the SCT secondary holder. The user picks any screw as A; B and C
/// follow clockwise as seen from the front of the telescope. Ordered A &lt; B &lt; C (Swift compares the
/// raw values, which sort the same way). JSON is the raw value (<c>"a"</c>, <c>"b"</c>, <c>"c"</c>).
/// </summary>
[JsonConverter(typeof(RawValueEnumConverter<ScrewID>))]
public enum ScrewID
{
    /// <summary>The screw the user calls A.</summary>
    A,

    /// <summary>The next screw clockwise from A.</summary>
    B,

    /// <summary>The next screw clockwise from B.</summary>
    C,
}

/// <summary>Members of <see cref="ScrewID"/> (Swift's computed properties and <c>allCases</c>).</summary>
public static class ScrewIDs
{
    /// <summary>All screws in order A, B, C.</summary>
    public static IReadOnlyList<ScrewID> AllCases { get; } = new[] { ScrewID.A, ScrewID.B, ScrewID.C };

    /// <summary>The identifier, which is the raw value.</summary>
    /// <param name="screw">The screw.</param>
    /// <returns>"a", "b" or "c".</returns>
    public static string Id(this ScrewID screw) => screw switch
    {
        ScrewID.A => "a",
        ScrewID.B => "b",
        _ => "c",
    };

    /// <summary>The label shown to the user.</summary>
    /// <param name="screw">The screw.</param>
    /// <returns>"A", "B" or "C".</returns>
    public static string Label(this ScrewID screw) => screw.Id().ToUpperInvariant();

    /// <summary>The screw calibrated after this one.</summary>
    /// <param name="screw">The screw.</param>
    /// <returns>B after A, C after B, null after C.</returns>
    public static ScrewID? Next(this ScrewID screw) => screw switch
    {
        ScrewID.A => ScrewID.B,
        ScrewID.B => ScrewID.C,
        _ => null,
    };
}

/// <summary>The 2-D cross product (Swift's <c>Point2.cross</c> extension, declared in Guidance.swift).</summary>
public static class Point2CrossExtensions
{
    /// <summary>2-D cross product (z component), <c>x * o.y - y * o.x</c>.</summary>
    /// <param name="p">The first vector.</param>
    /// <param name="o">The second vector.</param>
    /// <returns>The signed area of the parallelogram; positive when <paramref name="o"/> is counter-clockwise of <paramref name="p"/> in x-right, y-up axes.</returns>
    public static double Cross(this Point2 p, Point2 o) => p.X * o.Y - p.Y * o.X;
}

/// <summary>
/// Learned effect of each screw on the measured error vector. The error vector is the shadow offset
/// divided by the ring radius (coarse mode) or the ring asymmetry vector (fine mode). Both are
/// independent of zoom and defocus, so the calibration stays valid until the phone is rotated in its adapter.
/// Immutable: the responses are copied on construction, so no two calibrations share a dictionary.
/// JSON has the Swift shape: <c>responses</c> is a flat array <c>[screw, point, screw, point]</c>
/// (written in screw order here; Swift writes hash order).
/// </summary>
public sealed record ScrewCalibration
{
    /// <summary>Backing store of <see cref="Responses"/>: a read-only wrapper around a private copy.</summary>
    private readonly IReadOnlyDictionary<ScrewID, Point2> responses = new ReadOnlyDictionary<ScrewID, Point2>(new Dictionary<ScrewID, Point2>());

    /// <summary>Creates a calibration.</summary>
    /// <param name="mode">The analysis mode it was measured in.</param>
    /// <param name="responses">Change of the error vector per full turn of tightening, per screw; copied.</param>
    /// <param name="date">When it was measured.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="responses"/> is null.</exception>
    public ScrewCalibration(AnalysisMode mode, IReadOnlyDictionary<ScrewID, Point2> responses, DateTimeOffset date)
    {
        Mode = mode;
        Responses = responses;
        Date = date;
    }

    /// <summary>
    /// Used by the JSON reader, which then sets every property; going through setters (not constructor
    /// parameters) lets <see cref="JsonRequiredAttribute"/> reject a missing key, as Swift does.
    /// </summary>
    [JsonConstructor]
    private ScrewCalibration() { }

    /// <summary>Creates a calibration dated now.</summary>
    /// <param name="mode">The analysis mode it was measured in.</param>
    /// <param name="responses">Change of the error vector per full turn of tightening, per screw; copied.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="responses"/> is null.</exception>
    public ScrewCalibration(AnalysisMode mode, IReadOnlyDictionary<ScrewID, Point2> responses)
        : this(mode, responses, DateTimeOffset.UtcNow) { }

    /// <summary>The analysis mode the calibration was measured in.</summary>
    [JsonRequired]
    public AnalysisMode Mode { get; init; }

    /// <summary>Change of the error vector per full turn of tightening, per screw. Copied on set; read-only.</summary>
    /// <exception cref="ArgumentNullException">When set to null.</exception>
    [JsonRequired]
    [JsonConverter(typeof(ScrewResponsesJsonConverter))]
    public IReadOnlyDictionary<ScrewID, Point2> Responses
    {
        get => responses;
        init => responses = new ReadOnlyDictionary<ScrewID, Point2>(
            new Dictionary<ScrewID, Point2>(value ?? throw new ArgumentNullException(nameof(value))));
    }

    /// <summary>When it was measured.</summary>
    [JsonRequired]
    public DateTimeOffset Date { get; init; }

    /// <summary>
    /// True when every direction can be corrected by tightening only (the three response vectors
    /// surround the origin). False when a screw is missing.
    /// </summary>
    [JsonIgnore]
    public bool TighteningCoversAllDirections
    {
        get
        {
            if (!Responses.TryGetValue(ScrewID.A, out var a) || !Responses.TryGetValue(ScrewID.B, out var b)
                || !Responses.TryGetValue(ScrewID.C, out var c)) return false;
            double s1 = a.Cross(b), s2 = b.Cross(c), s3 = c.Cross(a);
            return (s1 > 0 && s2 > 0 && s3 > 0) || (s1 < 0 && s2 < 0 && s3 < 0);
        }
    }

    /// <summary>Value equality that compares the responses by content, as Swift's dictionary equality does.</summary>
    /// <param name="other">The other calibration.</param>
    /// <returns>True when mode, date and every response are equal.</returns>
    public bool Equals(ScrewCalibration? other) =>
        other is not null && Mode == other.Mode && Date == other.Date && Responses.Count == other.Responses.Count
        && Responses.All(kv => other.Responses.TryGetValue(kv.Key, out var v) && v == kv.Value);

    /// <summary>Hash consistent with <see cref="Equals(ScrewCalibration?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() =>
        HashCode.Combine(Mode, Date, Responses.Aggregate(0, (h, kv) => h ^ HashCode.Combine(kv.Key, kv.Value)));
}

/// <summary>
/// Reads Swift's flat-array <c>[ScrewID: Point2]</c> JSON into a read-only dictionary and writes it in
/// screw order (deterministic; Swift's order follows its per-process hash seed).
/// </summary>
public sealed class ScrewResponsesJsonConverter : JsonConverter<IReadOnlyDictionary<ScrewID, Point2>>
{
    /// <summary>The flat-array reader shared with other Swift dictionaries.</summary>
    private static readonly SwiftDictionaryConverter<ScrewID, Point2> Inner = new();

    /// <summary>Also called for JSON null, so null is rejected with a <see cref="JsonException"/>.</summary>
    public override bool HandleNull => true;

    /// <summary>Reads <c>[k1, v1, k2, v2]</c>.</summary>
    /// <param name="reader">The reader, positioned at the array start.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Options used for keys and values.</param>
    /// <returns>The responses (empty for <c>[]</c>).</returns>
    /// <exception cref="JsonException">When the value is null or not an array, the array has an odd length, or an element is invalid.</exception>
    public override IReadOnlyDictionary<ScrewID, Point2> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) throw new JsonException("Screw responses must not be null.");
        return Inner.Read(ref reader, typeof(Dictionary<ScrewID, Point2>), options);
    }

    /// <summary>Writes screws and responses alternately, in screw order.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The responses.</param>
    /// <param name="options">Options used for keys and values.</param>
    public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<ScrewID, Point2> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var (k, v) in value.OrderBy(kv => kv.Key))
        {
            JsonSerializer.Serialize(writer, k, options);
            JsonSerializer.Serialize(writer, v, options);
        }
        writer.WriteEndArray();
    }
}

/// <summary>One instruction: turn <paramref name="Screw"/> by <paramref name="Turns"/> (positive = tighten, clockwise from the front).</summary>
/// <param name="Screw">The screw to turn.</param>
/// <param name="Turns">Full turns; positive tightens, negative loosens.</param>
public readonly record struct ScrewInstruction(ScrewID Screw, double Turns)
{
    /// <summary>Spoken words for 0 to 15; larger numbers are spoken as digits.</summary>
    private static readonly string[] Words =
    {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen",
    };

    /// <summary>The identifier, which is the screw (one instruction per screw).</summary>
    [JsonIgnore]
    public ScrewID Id => Screw;

    /// <summary>True when the screw is tightened (positive turns).</summary>
    [JsonIgnore]
    public bool Tighten => Turns > 0;

    /// <summary>The amount as text, for example "1/8 turn"; rounded to the nearest 1/16.</summary>
    [JsonIgnore]
    public string AmountText => FormatTurns(Math.Abs(Turns));

    /// <summary>
    /// Formats an amount: "1/8 turn", "3/16 turn", "1 1/4 turns"; rounded to the nearest 1/16 (halves away from zero).
    /// </summary>
    /// <param name="t">Turns. Zero, negative and amounts under 1/32 give "a tiny amount".</param>
    /// <returns>The text. Deviation from Swift, which traps: NaN, infinite and over-large amounts give "a tiny amount".</returns>
    public static string FormatTurns(double t)
    {
        long sixteenths = Sixteenths(t);
        if (sixteenths <= 0) return "a tiny amount";
        long whole = sixteenths / 16;
        long frac = sixteenths % 16, den = 16;
        while (frac > 0 && frac % 2 == 0) { frac /= 2; den /= 2; }
        string fracText = frac > 0 ? $"{N(frac)}/{N(den)}" : "";
        if (whole == 0) return $"{fracText} turn";
        if (fracText.Length == 0) return whole == 1 ? "1 turn" : $"{N(whole)} turns";
        return $"{N(whole)} {fracText} turns";
    }

    /// <summary>
    /// The amount as it should be spoken: "an eighth of a turn", "a quarter turn", "half a turn",
    /// "three sixteenths of a turn", "one and a quarter turns" (rounded to the nearest 1/16; the sign is ignored).
    /// </summary>
    /// <param name="t">Turns; the absolute value is used.</param>
    /// <returns>The text. Deviation from Swift, which traps: NaN, infinite and over-large amounts give "a tiny amount".</returns>
    public static string SpokenTurns(double t)
    {
        long sixteenths = Sixteenths(Math.Abs(t));
        if (sixteenths <= 0) return "a tiny amount";
        long whole = sixteenths / 16;
        long num = sixteenths % 16, den = 16;
        while (num > 0 && num % 2 == 0) { num /= 2; den /= 2; }
        if (num == 0) return whole == 1 ? "one full turn" : $"{SpokenNumber(whole)} full turns";
        var (one, many) = den switch
        {
            2 => ("half", "halves"),
            4 => ("quarter", "quarters"),
            8 => ("eighth", "eighths"),
            _ => ("sixteenth", "sixteenths"),
        };
        string fraction = num == 1 ? (den == 8 ? "an " : "a ") + one : $"{SpokenNumber(num)} {many}";
        if (whole > 0) return $"{SpokenNumber(whole)} and {fraction} turns";
        return (num, den) switch
        {
            (1, 2) => "half a turn",
            (1, 4) => "a quarter turn",
            _ => $"{fraction} of a turn",
        };
    }

    /// <summary>Rounds turns to whole sixteenths like Swift's <c>Int((t * 16).rounded())</c>.</summary>
    /// <param name="t">Turns.</param>
    /// <returns>The sixteenths, halves rounded away from zero; 0 for NaN, infinities and values beyond the long range.</returns>
    private static long Sixteenths(double t)
    {
        double r = Math.Round(t * 16, MidpointRounding.AwayFromZero);
        return double.IsFinite(r) && Math.Abs(r) < 9.2e18 ? (long)r : 0;
    }

    /// <summary>Formats an integer with invariant digits.</summary>
    /// <param name="n">The number.</param>
    /// <returns>The digits.</returns>
    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>A number as a word for 0 to 15, otherwise as digits.</summary>
    /// <param name="n">The number; 0 or more.</param>
    /// <returns>The word or digits.</returns>
    private static string SpokenNumber(long n) => n >= 0 && n < Words.Length ? Words[n] : N(n);
}

// MARK: - Calibration

/// <summary>Which case a <see cref="CalibrationPhase"/> is.</summary>
public enum CalibrationPhaseKind
{
    /// <summary>Hold steady while the current pattern is measured.</summary>
    MeasuringBaseline,

    /// <summary>The user should tighten the screw by the calibration step, then confirm.</summary>
    AwaitingTurn,

    /// <summary>Measuring the pattern after the turn.</summary>
    MeasuringResponse,

    /// <summary>The calibration failed; the message says why.</summary>
    Failed,
}

/// <summary>
/// Where the calibration wizard is (Swift enum with payloads). JSON is Swift's
/// <c>{"awaitingTurn":{"_0":"b"}}</c> and <c>{"failed":{"_0":"text"}}</c>.
/// </summary>
[JsonConverter(typeof(CalibrationPhaseJsonConverter))]
public sealed record CalibrationPhase
{
    /// <summary>Creates a value; use the static members.</summary>
    /// <param name="kind">The case.</param>
    /// <param name="screw">The screw for every case but Failed.</param>
    /// <param name="message">The failure text for Failed.</param>
    private CalibrationPhase(CalibrationPhaseKind kind, ScrewID? screw, string? message)
    {
        Kind = kind;
        Screw = screw;
        Message = message;
    }

    /// <summary>Which case this is.</summary>
    public CalibrationPhaseKind Kind { get; }

    /// <summary>The screw being calibrated; null when failed.</summary>
    public ScrewID? Screw { get; }

    /// <summary>The failure text; null unless failed (C# addition: Swift reads it by pattern matching).</summary>
    public string? Message { get; }

    /// <summary>True while a stable measurement is wanted (baseline or response).</summary>
    public bool IsMeasuring => Kind is CalibrationPhaseKind.MeasuringBaseline or CalibrationPhaseKind.MeasuringResponse;

    /// <summary>Hold steady while the current pattern is measured.</summary>
    /// <param name="screw">The screw about to be calibrated.</param>
    /// <returns>The value.</returns>
    public static CalibrationPhase MeasuringBaseline(ScrewID screw) => new(CalibrationPhaseKind.MeasuringBaseline, screw, null);

    /// <summary>The user should tighten the screw by the calibration step, then confirm.</summary>
    /// <param name="screw">The screw to turn.</param>
    /// <returns>The value.</returns>
    public static CalibrationPhase AwaitingTurn(ScrewID screw) => new(CalibrationPhaseKind.AwaitingTurn, screw, null);

    /// <summary>Measuring the pattern after the turn.</summary>
    /// <param name="screw">The screw that was turned.</param>
    /// <returns>The value.</returns>
    public static CalibrationPhase MeasuringResponse(ScrewID screw) => new(CalibrationPhaseKind.MeasuringResponse, screw, null);

    /// <summary>The calibration failed.</summary>
    /// <param name="message">Why, as shown to the user.</param>
    /// <returns>The value.</returns>
    public static CalibrationPhase Failed(string message) => new(CalibrationPhaseKind.Failed, null, message);
}

/// <summary>Reads and writes <see cref="CalibrationPhase"/> in Swift's Codable shape.</summary>
public sealed class CalibrationPhaseJsonConverter : JsonConverter<CalibrationPhase>
{
    /// <summary>Reads <c>{"case":{"_0":value}}</c>.</summary>
    /// <param name="reader">The reader, positioned at the object start.</param>
    /// <param name="typeToConvert">Ignored.</param>
    /// <param name="options">Ignored.</param>
    /// <returns>The value.</returns>
    /// <exception cref="JsonException">When the shape is wrong, the case or screw is unknown, or the payload is missing.</exception>
    public override CalibrationPhase Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var (name, payload) = SwiftCaseJson.ReadCase(ref reader);
        string value = SwiftCaseJson.String(payload, "_0");
        if (name == "failed") return CalibrationPhase.Failed(value);
        ScrewID screw = value switch
        {
            "a" => ScrewID.A,
            "b" => ScrewID.B,
            "c" => ScrewID.C,
            _ => throw new JsonException($"Unknown screw '{value}'."),
        };
        return name switch
        {
            "measuringBaseline" => CalibrationPhase.MeasuringBaseline(screw),
            "awaitingTurn" => CalibrationPhase.AwaitingTurn(screw),
            "measuringResponse" => CalibrationPhase.MeasuringResponse(screw),
            _ => throw new JsonException($"Unknown calibration phase '{name}'."),
        };
    }

    /// <summary>Writes <c>{"case":{"_0":value}}</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The value.</param>
    /// <param name="options">Ignored.</param>
    public override void Write(Utf8JsonWriter writer, CalibrationPhase value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WritePropertyName(SwiftCaseJson.CaseName(value.Kind.ToString()));
        writer.WriteStartObject();
        writer.WriteString("_0", value.Kind == CalibrationPhaseKind.Failed ? value.Message : value.Screw!.Value.Id());
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}

/// <summary>
/// Walks the user through tightening each screw by a small step and records how the error vector moves.
/// The caller supplies stable (smoothed) measurements while <c>Phase.IsMeasuring</c>.
/// A class here (a mutable struct in Swift); not thread-safe. Where Swift would copy the value, call
/// <see cref="Clone"/>: two holders of one instance share its state.
/// </summary>
public sealed class ScrewCalibrator
{
    /// <summary>The error vector at the last measurement; null before the baseline.</summary>
    private Point2? current;

    /// <summary>Responses learned so far, per screw (change of the error vector per full turn).</summary>
    private Dictionary<ScrewID, Point2> responses = new();

    /// <summary>Starts a calibration at the baseline measurement for screw A.</summary>
    /// <param name="mode">The analysis mode to calibrate.</param>
    public ScrewCalibrator(AnalysisMode mode)
    {
        Mode = mode;
        Step = StepFor(mode);
        MinimumChange = mode == AnalysisMode.Coarse ? 0.004 : 0.02;
        Phase = CalibrationPhase.MeasuringBaseline(ScrewID.A);
    }

    /// <summary>The analysis mode being calibrated.</summary>
    public AnalysisMode Mode { get; }

    /// <summary>Turn used per screw, in turns: 1/8 (coarse) or 1/16 (fine).</summary>
    public double Step { get; }

    /// <summary>Smallest error-vector change a step must produce to count as a real response: 0.004 (coarse) or 0.02 (fine).</summary>
    public double MinimumChange { get; }

    /// <summary>Where the wizard is.</summary>
    public CalibrationPhase Phase { get; private set; }

    /// <summary>
    /// The calibration, once all three screws are measured; null until then. Like Swift, it is kept if a
    /// later (stray) measurement fails the phase.
    /// </summary>
    public ScrewCalibration? Result { get; private set; }

    /// <summary>The calibration turn for a mode (Swift's static <c>step(for:)</c>; renamed because C# cannot share the name with <see cref="Step"/>).</summary>
    /// <param name="mode">The analysis mode.</param>
    /// <returns>1/8 turn for coarse, 1/16 for fine.</returns>
    public static double StepFor(AnalysisMode mode) => mode == AnalysisMode.Coarse ? 1.0 / 8 : 1.0 / 16;

    /// <summary>
    /// Records a stable measurement of the error vector. Ignored unless measuring. A response smaller than
    /// <see cref="MinimumChange"/> (or NaN) fails the calibration. Like Swift, the phase stays at the
    /// response of C after success, so a further measurement is recorded again.
    /// </summary>
    /// <param name="v">The measured error vector.</param>
    public void Record(Point2 v)
    {
        switch (Phase.Kind)
        {
            case CalibrationPhaseKind.MeasuringBaseline:
                current = v;
                Phase = CalibrationPhase.AwaitingTurn(Phase.Screw!.Value);
                break;
            case CalibrationPhaseKind.MeasuringResponse:
                var s = Phase.Screw!.Value;
                if (current is not { } before) return;
                var delta = v - before;
                if (!(delta.Length >= MinimumChange))
                {
                    Phase = CalibrationPhase.Failed(
                        $"Turning screw {s.Label()} made no measurable change. Make sure it was screw {s.Label()} and turn it a little more, then try again.");
                    return;
                }
                responses[s] = delta / Step;
                current = v;
                if (s.Next() is { } next) Phase = CalibrationPhase.AwaitingTurn(next);
                else Finish();
                break;
        }
    }

    /// <summary>The user has turned the screw. Ignored unless awaiting a turn.</summary>
    public void ConfirmTurn()
    {
        if (Phase.Kind == CalibrationPhaseKind.AwaitingTurn) Phase = CalibrationPhase.MeasuringResponse(Phase.Screw!.Value);
    }

    /// <summary>An independent copy, the equivalent of copying the Swift struct.</summary>
    /// <returns>A calibrator with the same state that shares nothing mutable with this one.</returns>
    public ScrewCalibrator Clone()
    {
        var c = (ScrewCalibrator)MemberwiseClone();
        c.responses = new Dictionary<ScrewID, Point2>(responses);
        return c;
    }

    /// <summary>Checks the three responses and stores the result, or fails when they all move the pattern along one line.</summary>
    private void Finish()
    {
        var r = ScrewIDs.AllCases.Where(responses.ContainsKey).Select(id => responses[id]).ToList();
        // Swift indexes r[0...2] unguarded; Record only gets here after all three screws, so this never triggers.
        double longest = SwiftMath.Max(r.Select(x => x.Length)) ?? 0;
        double spread = r.Count < 3 ? 0
            : SwiftMath.Max(new[] { r[0].Cross(r[1]), r[1].Cross(r[2]), r[2].Cross(r[0]) }.Select(Math.Abs)) ?? 0;
        // All three moving the pattern along one line means two of them were not really turned.
        if (!(spread > 0.15 * longest * longest))
        {
            Phase = CalibrationPhase.Failed(
                "The three screws moved the pattern in the same direction. Check the screw order (A, B, C clockwise from the front) and try again.");
            return;
        }
        Result = new ScrewCalibration(Mode, responses);
    }
}

// MARK: - Guidance

/// <summary>Turns the measured error into screw turns.</summary>
public static class GuidanceSolver
{
    /// <summary>
    /// Screw turns that move the error vector to zero, using the two screws that need the least turning
    /// and preferring tightening (Celestron advises keeping screws snug). Pairs whose responses are
    /// parallel (or NaN) are skipped, so a singular calibration gives no instructions rather than NaN.
    /// </summary>
    /// <param name="error">The error vector to cancel.</param>
    /// <param name="calibration">The screw calibration; screws without a response are not used.</param>
    /// <param name="minimumTurn">Turns smaller than this (in absolute value) are dropped; NaN turns always are. Default 1/32.</param>
    /// <returns>Zero to two instructions, largest turn first.</returns>
    public static IReadOnlyList<ScrewInstruction> Solve(Point2 error, ScrewCalibration calibration, double minimumTurn = 1.0 / 32)
    {
        var target = error * -1;
        (double Cost, (ScrewID, double)[] Turns)? best = null;
        var ids = ScrewIDs.AllCases;
        for (int i = 0; i < ids.Count; i++)
        {
            for (int j = i + 1; j < ids.Count; j++)
            {
                if (!calibration.Responses.TryGetValue(ids[i], out var ri) || !calibration.Responses.TryGetValue(ids[j], out var rj)) continue;
                double det = ri.Cross(rj);
                if (!(Math.Abs(det) > 1e-12)) continue;
                double ti = target.Cross(rj) / det;
                double tj = ri.Cross(target) / det;
                double loosening = Math.Max(0, -ti) + Math.Max(0, -tj);
                double cost = Math.Abs(ti) + Math.Abs(tj) + 2 * loosening;
                // As in Swift, a NaN cost on the first pair is never beaten (NaN compares false).
                if (best is null || cost < best.Value.Cost) best = (cost, new[] { (ids[i], ti), (ids[j], tj) });
            }
        }
        return (best?.Turns ?? Array.Empty<(ScrewID, double)>())
            .Where(t => Math.Abs(t.Item2) >= minimumTurn)
            .Select(t => new ScrewInstruction(t.Item1, t.Item2))
            .OrderByDescending(s => Math.Abs(s.Turns)) // stable, like Swift's sort for these two elements
            .ToArray();
    }

    /// <summary>The error vector a guidance solver works on, from a smoothed estimate.</summary>
    /// <param name="e">The estimate.</param>
    /// <returns>Coarse: the vector divided by the radius (at least 1e-9); fine: the vector itself.</returns>
    public static Point2 ErrorVector(RollingEstimator.Estimate e) =>
        e.Mode == AnalysisMode.Coarse ? e.Vector / SwiftMath.Max(e.Radius, 1e-9) : e.Vector;
}

/// <summary>
/// Decides when the scope is collimated: error under the threshold continuously for a few seconds,
/// with hysteresis so the state does not flicker at the boundary. A class here (a mutable struct in
/// Swift); not thread-safe. Where Swift would copy the value, call <see cref="Clone"/>.
/// </summary>
public sealed class CollimationDetector
{
    /// <summary>When the error first went under the threshold, seconds; null when it is not under.</summary>
    private double? belowSince;

    /// <summary>Creates a detector.</summary>
    /// <param name="holdSeconds">Seconds the error must stay under the threshold. Default 3.</param>
    /// <param name="releaseFactor">Once collimated, the error must exceed the threshold times this to release. Default 1.3.</param>
    public CollimationDetector(double holdSeconds = 3, double releaseFactor = 1.3)
    {
        HoldSeconds = holdSeconds;
        ReleaseFactor = releaseFactor;
    }

    /// <summary>Seconds the error must stay under the threshold.</summary>
    public double HoldSeconds { get; set; }

    /// <summary>Once collimated, the error must exceed the threshold times this to release.</summary>
    public double ReleaseFactor { get; set; }

    /// <summary>True while the scope counts as collimated.</summary>
    public bool IsCollimated { get; private set; }

    /// <summary>Forgets the state: not collimated, clock stopped.</summary>
    public void Reset()
    {
        IsCollimated = false;
        belowSince = null;
    }

    /// <summary>
    /// Feeds the latest estimate. No estimate, or fewer than 5 samples, resets. NaN errors never count
    /// as under the threshold and never release (as in Swift).
    /// </summary>
    /// <param name="estimate">The smoothed estimate; null when there is none.</param>
    /// <param name="threshold">The collimation threshold for the mode and tolerance.</param>
    /// <param name="time">Monotonic time, seconds.</param>
    /// <param name="measured">False when this frame could not be measured, so <paramref name="estimate"/> only repeats
    /// earlier frames. The scope never becomes collimated on such a frame.</param>
    /// <returns>True only at the moment the scope becomes collimated.</returns>
    public bool Update(RollingEstimator.Estimate? estimate, double threshold, double time, bool measured = true)
    {
        if (estimate is not { } e || e.SampleCount < 5)
        {
            Reset();
            return false;
        }
        if (IsCollimated)
        {
            if (e.Error > threshold * ReleaseFactor) Reset();
            return false;
        }
        if (!(e.Error < threshold))
        {
            belowSince = null;
            return false;
        }
        double since = belowSince ?? time;
        belowSince = since;
        if (measured && time - since >= HoldSeconds)
        {
            IsCollimated = true;
            return true;
        }
        return false;
    }

    /// <summary>An independent copy, the equivalent of copying the Swift struct.</summary>
    /// <returns>A detector with the same state.</returns>
    public CollimationDetector Clone() => (CollimationDetector)MemberwiseClone();
}

/// <summary>
/// Everything the UI needs to show guidance. Immutable (<c>with</c> gives a copy); the instruction list is
/// copied on set. Like Swift, every key but <c>calibrationPhase</c> and <c>calibrationDoubt</c> is required when decoding.
/// </summary>
public sealed record GuidanceState
{
    /// <summary>Backing store of <see cref="Instructions"/>.</summary>
    private readonly IReadOnlyList<ScrewInstruction> instructions = Array.Empty<ScrewInstruction>();

    /// <summary>The analysis mode. Default coarse.</summary>
    [JsonRequired]
    public AnalysisMode Mode { get; init; } = AnalysisMode.Coarse;

    /// <summary>A calibration exists for <see cref="Mode"/>.</summary>
    [JsonRequired]
    public bool IsCalibrated { get; init; }

    /// <summary>Why the calibration may no longer fit, so there are no instructions; null otherwise (omitted from JSON).</summary>
    public CalibrationDoubt? CalibrationDoubt { get; init; }

    /// <summary>Present while the calibration wizard runs; null otherwise (omitted from JSON).</summary>
    public CalibrationPhase? CalibrationPhase { get; init; }

    /// <summary>Turn size used by the calibration wizard, turns. Default 1/8.</summary>
    [JsonRequired]
    public double CalibrationStep { get; init; } = 1.0 / 8;

    /// <summary>Progress of the current calibration measurement, 0 to 1.</summary>
    [JsonRequired]
    public double MeasurementProgress { get; init; }

    /// <summary>The screw instructions, largest first. Copied on set.</summary>
    /// <exception cref="ArgumentNullException">When set to null.</exception>
    [JsonRequired]
    public IReadOnlyList<ScrewInstruction> Instructions
    {
        get => instructions;
        init => instructions = (value ?? throw new ArgumentNullException(nameof(value))).ToArray();
    }

    /// <summary>The scope counts as collimated.</summary>
    [JsonRequired]
    public bool IsCollimated { get; init; }

    /// <summary>Whether the picture is mirrored, as the calibration shows; null when it can't tell or may not fit (omitted from JSON).</summary>
    public bool? PictureIsMirrored { get; init; }

    /// <summary>Value equality that compares the instructions element by element.</summary>
    /// <param name="other">The other state.</param>
    /// <returns>True when every field is equal.</returns>
    public bool Equals(GuidanceState? other) =>
        other is not null && Mode == other.Mode && IsCalibrated == other.IsCalibrated && Equals(CalibrationPhase, other.CalibrationPhase)
        && CalibrationStep.Equals(other.CalibrationStep) && MeasurementProgress.Equals(other.MeasurementProgress)
        && Instructions.SequenceEqual(other.Instructions) && IsCollimated == other.IsCollimated && CalibrationDoubt == other.CalibrationDoubt
        && PictureIsMirrored == other.PictureIsMirrored;

    /// <summary>Hash consistent with <see cref="Equals(GuidanceState?)"/>.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() =>
        HashCode.Combine(Mode, IsCalibrated, CalibrationPhase, CalibrationStep, MeasurementProgress, Instructions.Count, IsCollimated, CalibrationDoubt);
}

/// <summary>Swift's <c>min</c> and <c>max</c> semantics, which differ from .NET's for NaN.</summary>
internal static class SwiftMath
{
    /// <summary>Swift's <c>max(x, y)</c>: <c>y &gt;= x ? y : x</c>.</summary>
    /// <param name="x">First value.</param>
    /// <param name="y">Second value.</param>
    /// <returns>The larger value; <paramref name="x"/> when the comparison fails (so NaN in x wins).</returns>
    public static double Max(double x, double y) => y >= x ? y : x;

    /// <summary>Swift's <c>min(x, y)</c>: <c>y &lt; x ? y : x</c>.</summary>
    /// <param name="x">First value.</param>
    /// <param name="y">Second value.</param>
    /// <returns>The smaller value; <paramref name="x"/> when the comparison fails (so NaN in y loses to x).</returns>
    public static double Min(double x, double y) => y < x ? y : x;

    /// <summary>Swift's <c>Sequence.max()</c>: starts with the first element and keeps any later one that is greater.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The maximum, or null when empty; NaN when the first element is NaN.</returns>
    public static double? Max(IEnumerable<double> values)
    {
        double? best = null;
        foreach (double v in values)
        {
            if (best is not { } b || v > b) best = v;
        }
        return best;
    }
}
