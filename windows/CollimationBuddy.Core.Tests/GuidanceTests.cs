// windows/CollimationBuddy.Core.Tests/GuidanceTests.cs
// Purpose:
//   Tests for Guidance.cs: the ported GuidanceTests.swift cases (solver, turn text, calibrator,
//   detector), JSON literals produced by the Swift encoder, and the review-focus cases (no
//   calibration, unusable analysis, parallel responses, empty or flat history), and the end-to-end
//   calibration and collimation of the simulated star (EndToEndGuidanceTests).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the types in Guidance.cs.</summary>
public class GuidanceTests
{
    /// <summary>
    /// Responses 120 degrees apart, rotated by <paramref name="rotationDeg"/> (port of the Swift test helper).
    /// </summary>
    /// <param name="rotationDeg">Rotation of screw A's response, degrees. Default 30.</param>
    /// <param name="magnitude">Response length per full turn. Default 0.25.</param>
    /// <returns>A coarse calibration dated at the Swift reference date.</returns>
    internal static ScrewCalibration Calibration(double rotationDeg = 30, double magnitude = 0.25)
    {
        var r = new Dictionary<ScrewID, Point2>();
        foreach (var (id, k) in ScrewIDs.AllCases.Select((id, k) => (id, k)))
        {
            double a = (rotationDeg + k * 120) * Math.PI / 180;
            r[id] = new Point2(Math.Cos(a), Math.Sin(a)) * magnitude;
        }
        return new ScrewCalibration(AnalysisMode.Coarse, r, SwiftDateJsonConverter.ReferenceDate);
    }

    /// <summary>A smoothed estimate with the given error (port of the Swift detector test helper).</summary>
    /// <param name="error">The error metric.</param>
    /// <param name="sampleCount">Samples behind the estimate. Default 10.</param>
    /// <returns>The estimate.</returns>
    private static RollingEstimator.Estimate Estimate(double error, int sampleCount = 10) =>
        new(AnalysisMode.Coarse, Point2.Zero, error, 100, 1, sampleCount);

    /// <summary>Serialises with the Swift-compatible options.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>The JSON.</returns>
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, SwiftJson.Options);

    /// <summary>Deserialises with the Swift-compatible options.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="json">The JSON.</param>
    /// <returns>The value.</returns>
    private static T? Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, SwiftJson.Options);

    /// <summary>Rewrites JSON with object keys sorted, so key order does not matter in comparisons.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>Compact JSON with sorted keys.</returns>
    private static string Canonical(string json)
    {
        using var doc = JsonDocument.Parse(json);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) Write(w, doc.RootElement);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());

        // Writes a value, with the keys of every object sorted.
        static void Write(Utf8JsonWriter w, JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();
                    foreach (var p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        w.WritePropertyName(p.Name);
                        Write(w, p.Value);
                    }
                    w.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    w.WriteStartArray();
                    foreach (var x in e.EnumerateArray()) Write(w, x);
                    w.WriteEndArray();
                    break;
                default:
                    e.WriteTo(w);
                    break;
            }
        }
    }

    // MARK: - GuidanceSolverTests

    /// <summary>The instructions cancel the error with at most two screws, tightening only.</summary>
    /// <param name="angleDeg">Direction of the error, degrees.</param>
    [Theory]
    [InlineData(0.0)]
    [InlineData(50.0)]
    [InlineData(100.0)]
    [InlineData(170.0)]
    [InlineData(222.0)]
    [InlineData(300.0)]
    public void InstructionsCancelTheError(double angleDeg)
    {
        var cal = Calibration();
        double a = angleDeg * Math.PI / 180;
        var error = new Point2(Math.Cos(a), Math.Sin(a)) * 0.05;
        var steps = GuidanceSolver.Solve(error, cal, minimumTurn: 0);
        Assert.True(steps.Count <= 2);
        var corrected = steps.Aggregate(error, (e, s) => e + cal.Responses[s.Screw] * s.Turns);
        Assert.True(corrected.Length < 1e-9);
        Assert.True(cal.TighteningCoversAllDirections);
        Assert.All(steps, s => Assert.True(s.Tighten));
    }

    /// <summary>Turns below the minimum are dropped.</summary>
    [Fact]
    public void TinyTurnsAreDropped() =>
        Assert.Empty(GuidanceSolver.Solve(new Point2(0.001, 0), Calibration()));

    /// <summary>Turn amounts format to the nearest sixteenth.</summary>
    [Fact]
    public void FormatsTurns()
    {
        Assert.Equal("1/8 turn", ScrewInstruction.FormatTurns(0.125));
        Assert.Equal("3/16 turn", ScrewInstruction.FormatTurns(0.19));
        Assert.Equal("1/2 turn", ScrewInstruction.FormatTurns(0.5));
        Assert.Equal("1 turn", ScrewInstruction.FormatTurns(1));
        Assert.Equal("1 1/4 turns", ScrewInstruction.FormatTurns(1.25));
        Assert.Equal("a tiny amount", ScrewInstruction.FormatTurns(0.01));
    }

    /// <summary>Written and spoken turn texts match the Swift output for each value (from a Swift run).</summary>
    /// <param name="t">Turns.</param>
    /// <param name="written">Swift <c>formatTurns</c>.</param>
    /// <param name="spoken">Swift <c>spokenTurns</c>.</param>
    [Theory]
    [InlineData(0.0, "a tiny amount", "a tiny amount")]
    [InlineData(0.01, "a tiny amount", "a tiny amount")]
    [InlineData(0.03125, "1/16 turn", "a sixteenth of a turn")]
    [InlineData(0.0625, "1/16 turn", "a sixteenth of a turn")]
    [InlineData(0.09375, "1/8 turn", "an eighth of a turn")]
    [InlineData(0.125, "1/8 turn", "an eighth of a turn")]
    [InlineData(0.19, "3/16 turn", "three sixteenths of a turn")]
    [InlineData(0.25, "1/4 turn", "a quarter turn")]
    [InlineData(0.5, "1/2 turn", "half a turn")]
    [InlineData(0.75, "3/4 turn", "three quarters of a turn")]
    [InlineData(1.0, "1 turn", "one full turn")]
    [InlineData(1.25, "1 1/4 turns", "one and a quarter turns")]
    [InlineData(1.5, "1 1/2 turns", "one and a half turns")]
    [InlineData(2.0, "2 turns", "two full turns")]
    [InlineData(2.0625, "2 1/16 turns", "two and a sixteenth turns")]
    [InlineData(17.0, "17 turns", "17 full turns")]
    [InlineData(-0.5, "a tiny amount", "half a turn")]
    [InlineData(1.03125, "1 1/16 turns", "one and a sixteenth turns")]
    public void TurnTextsMatchSwift(double t, string written, string spoken)
    {
        Assert.Equal(written, ScrewInstruction.FormatTurns(t));
        Assert.Equal(spoken, ScrewInstruction.SpokenTurns(t));
    }

    /// <summary>Non-finite turn amounts give text instead of an exception (Swift traps).</summary>
    [Fact]
    public void NonFiniteTurnsDoNotThrow()
    {
        Assert.Equal("a tiny amount", ScrewInstruction.FormatTurns(double.NaN));
        Assert.Equal("a tiny amount", ScrewInstruction.SpokenTurns(double.NaN));
        Assert.Equal("a tiny amount", ScrewInstruction.FormatTurns(double.PositiveInfinity));
        Assert.Equal("a tiny amount", ScrewInstruction.SpokenTurns(double.NegativeInfinity));
    }

    /// <summary>An instruction's derived members.</summary>
    [Fact]
    public void InstructionMembers()
    {
        var i = new ScrewInstruction(ScrewID.B, -0.25);
        Assert.Equal(ScrewID.B, i.Id);
        Assert.False(i.Tighten);
        Assert.Equal("1/4 turn", i.AmountText);
        Assert.True(new ScrewInstruction(ScrewID.A, 0.1).Tighten);
    }

    /// <summary>A calibration survives a JSON round trip.</summary>
    [Fact]
    public void CalibrationRoundTripsThroughJson()
    {
        var cal = Calibration();
        Assert.Equal(cal, Parse<ScrewCalibration>(Json(cal)));
    }

    // MARK: - ScrewCalibratorTests

    /// <summary>The calibrator learns the responses from measurements.</summary>
    [Fact]
    public void LearnsResponsesFromMeasurements()
    {
        var truth = Calibration(rotationDeg: 75, magnitude: 0.2);
        var cal = new ScrewCalibrator(AnalysisMode.Coarse);
        var v = new Point2(0.06, -0.02);
        cal.Record(v);
        foreach (var id in ScrewIDs.AllCases)
        {
            Assert.Equal(CalibrationPhase.AwaitingTurn(id), cal.Phase);
            cal.ConfirmTurn();
            Assert.Equal(CalibrationPhase.MeasuringResponse(id), cal.Phase);
            v += truth.Responses[id] * cal.Step;
            cal.Record(v);
        }
        var result = Assert.IsType<ScrewCalibration>(cal.Result);
        foreach (var id in ScrewIDs.AllCases)
            Assert.True((result.Responses[id] - truth.Responses[id]).Length < 1e-9);
    }

    /// <summary>A screw that does not move the pattern fails the calibration.</summary>
    [Fact]
    public void FailsWhenScrewDoesNothing()
    {
        var cal = new ScrewCalibrator(AnalysisMode.Coarse);
        cal.Record(new Point2(0.05, 0));
        cal.ConfirmTurn();
        cal.Record(new Point2(0.0505, 0));
        Assert.Equal(CalibrationPhaseKind.Failed, cal.Phase.Kind);
        Assert.Equal(
            "Turning screw A made no measurable change. Make sure it was screw A and turn it a little more, then try again.",
            cal.Phase.Message);
        Assert.Null(cal.Result);
    }

    /// <summary>Three screws moving the pattern the same way fail the calibration.</summary>
    [Fact]
    public void FailsWhenAllScrewsMoveTheSameWay()
    {
        var cal = new ScrewCalibrator(AnalysisMode.Coarse);
        var v = new Point2(0.05, 0);
        cal.Record(v);
        foreach (var _ in ScrewIDs.AllCases)
        {
            cal.ConfirmTurn();
            v += new Point2(0.02, 0.0001);
            cal.Record(v);
        }
        Assert.Equal(CalibrationPhaseKind.Failed, cal.Phase.Kind);
        Assert.Equal(
            "The three screws moved the pattern in the same direction. Check the screw order (A, B, C clockwise from the front) and try again.",
            cal.Phase.Message);
        Assert.Null(cal.Result);
    }

    /// <summary>Step and minimum change per mode; out-of-phase calls are ignored.</summary>
    [Fact]
    public void CalibratorStepsAndIgnoredCalls()
    {
        Assert.Equal(1.0 / 8, ScrewCalibrator.StepFor(AnalysisMode.Coarse));
        Assert.Equal(1.0 / 16, ScrewCalibrator.StepFor(AnalysisMode.Fine));
        var fine = new ScrewCalibrator(AnalysisMode.Fine);
        Assert.Equal(1.0 / 16, fine.Step);
        Assert.Equal(0.02, fine.MinimumChange);
        Assert.Equal(0.004, new ScrewCalibrator(AnalysisMode.Coarse).MinimumChange);
        fine.ConfirmTurn(); // not awaiting a turn: ignored
        Assert.Equal(CalibrationPhase.MeasuringBaseline(ScrewID.A), fine.Phase);
        fine.Record(new Point2(0.1, 0));
        fine.Record(new Point2(0.5, 0)); // awaiting a turn: ignored
        Assert.Equal(CalibrationPhase.AwaitingTurn(ScrewID.A), fine.Phase);
    }

    /// <summary>A clone is independent, as a copy of the Swift struct is.</summary>
    [Fact]
    public void CalibratorCloneIsIndependent()
    {
        var a = new ScrewCalibrator(AnalysisMode.Coarse);
        a.Record(new Point2(0.05, 0));
        var b = a.Clone();
        b.ConfirmTurn();
        Assert.Equal(CalibrationPhase.AwaitingTurn(ScrewID.A), a.Phase);
        Assert.Equal(CalibrationPhase.MeasuringResponse(ScrewID.A), b.Phase);
        b.Record(new Point2(0.1, 0));
        a.ConfirmTurn();
        a.Record(new Point2(0.0501, 0)); // a still has its own baseline: no measurable change
        Assert.Equal(CalibrationPhaseKind.Failed, a.Phase.Kind);
        Assert.Equal(CalibrationPhase.AwaitingTurn(ScrewID.B), b.Phase);
    }

    // MARK: - CollimationDetectorTests

    /// <summary>Collimated needs sustained low error; hysteresis tolerates small excursions.</summary>
    [Fact]
    public void RequiresSustainedLowError()
    {
        var d = new CollimationDetector(holdSeconds: 3);
        Assert.False(d.Update(Estimate(0.01), 0.015, 0));
        Assert.False(d.Update(Estimate(0.01), 0.015, 2));
        Assert.True(d.Update(Estimate(0.01), 0.015, 3.1));
        Assert.True(d.IsCollimated);
        Assert.False(d.Update(Estimate(0.017), 0.015, 4));
        Assert.True(d.IsCollimated);
        d.Update(Estimate(0.03), 0.015, 5);
        Assert.False(d.IsCollimated);
    }

    /// <summary>An interruption restarts the clock.</summary>
    [Fact]
    public void InterruptionRestartsTheClock()
    {
        var d = new CollimationDetector(holdSeconds: 3);
        d.Update(Estimate(0.01), 0.015, 0);
        d.Update(Estimate(0.02), 0.015, 2);
        Assert.False(d.Update(Estimate(0.01), 0.015, 3.5));
        Assert.True(d.Update(Estimate(0.01), 0.015, 6.6));
    }

    /// <summary>A frame without the star repeats the old estimate, which must not run out the clock.</summary>
    [Fact]
    public void FramesThatCouldNotBeMeasuredNeverComplete()
    {
        var d = new CollimationDetector(holdSeconds: 3);
        d.Update(Estimate(0.01), 0.015, 0);
        Assert.False(d.Update(Estimate(0.01), 0.015, 4, measured: false));
        Assert.False(d.IsCollimated);
        Assert.True(d.Update(Estimate(0.01), 0.015, 4.1)); // one bad frame does not restart the clock
    }

    /// <summary>A clone is independent, as a copy of the Swift struct is.</summary>
    [Fact]
    public void DetectorCloneIsIndependent()
    {
        var a = new CollimationDetector(holdSeconds: 3);
        a.Update(Estimate(0.01), 0.015, 0);
        var b = a.Clone();
        Assert.True(b.Update(Estimate(0.01), 0.015, 3)); // b keeps a's start time
        Assert.False(a.IsCollimated);
        a.Reset();
        Assert.True(b.IsCollimated);
        Assert.Equal(3, b.HoldSeconds);
        Assert.Equal(1.3, b.ReleaseFactor);
    }

    // MARK: - Small types

    /// <summary>Screw labels, order and successors.</summary>
    [Fact]
    public void ScrewIdMembers()
    {
        Assert.Equal(new[] { ScrewID.A, ScrewID.B, ScrewID.C }, ScrewIDs.AllCases);
        Assert.Equal("A", ScrewID.A.Label());
        Assert.Equal("c", ScrewID.C.Id());
        Assert.Equal(ScrewID.B, ScrewID.A.Next());
        Assert.Equal(ScrewID.C, ScrewID.B.Next());
        Assert.Null(ScrewID.C.Next());
        Assert.True(ScrewID.A < ScrewID.B && ScrewID.B < ScrewID.C);
        Assert.Equal("\"b\"", Json(ScrewID.B));
    }

    /// <summary>Tolerance factors, titles and the thresholds built from them.</summary>
    [Fact]
    public void ToleranceAndThresholds()
    {
        Assert.Equal(new[] { CollimationTolerance.Strict, CollimationTolerance.Standard, CollimationTolerance.Relaxed },
            CollimationToleranceExtensions.AllCases);
        Assert.Equal(0.6, CollimationTolerance.Strict.Factor());
        Assert.Equal(1.7, CollimationTolerance.Relaxed.Factor());
        Assert.Equal("Standard", CollimationTolerance.Standard.Title());
        Assert.Equal("relaxed", CollimationTolerance.Relaxed.Id());
        Assert.Equal("[\"strict\",\"standard\",\"relaxed\"]", Json(CollimationToleranceExtensions.AllCases));
        Assert.Equal(0.015, CollimationThresholds.Threshold(AnalysisMode.Coarse));
        Assert.Equal(0.05 * 0.6, CollimationThresholds.Threshold(AnalysisMode.Fine, CollimationTolerance.Strict));
    }

    /// <summary>Phase helpers.</summary>
    [Fact]
    public void PhaseMembers()
    {
        Assert.Equal(ScrewID.C, CalibrationPhase.MeasuringResponse(ScrewID.C).Screw);
        Assert.Null(CalibrationPhase.Failed("x").Screw);
        Assert.True(CalibrationPhase.MeasuringBaseline(ScrewID.A).IsMeasuring);
        Assert.False(CalibrationPhase.AwaitingTurn(ScrewID.A).IsMeasuring);
        Assert.False(CalibrationPhase.Failed("x").IsMeasuring);
    }

    // MARK: - Swift JSON literals (from a Swift run with sorted keys)

    /// <summary>A Swift-encoded calibration (flat-array responses in hash order) reads and re-encodes equivalently.</summary>
    [Fact]
    public void CalibrationReadsSwiftJson()
    {
        // A screw calibration as Swift writes it.
        const string swift = """{"date":1000.5,"mode":"coarse","responses":["b",{"x":0,"y":2},"c",{"x":-1,"y":-1},"a",{"x":1,"y":0}]}""";
        var cal = Parse<ScrewCalibration>(swift)!;
        Assert.Equal(AnalysisMode.Coarse, cal.Mode);
        Assert.Equal(SwiftDateJsonConverter.ReferenceDate.AddSeconds(1000.5), cal.Date);
        Assert.Equal(new Point2(1, 0), cal.Responses[ScrewID.A]);
        Assert.Equal(new Point2(0, 2), cal.Responses[ScrewID.B]);
        Assert.Equal(new Point2(-1, -1), cal.Responses[ScrewID.C]);
        // C# writes the keys in screw order (Swift's order is unspecified).
        Assert.Equal(
            """{"date":1000.5,"mode":"coarse","responses":["a",{"x":1,"y":0},"b",{"x":0,"y":2},"c",{"x":-1,"y":-1}]}""",
            Canonical(Json(cal)));
    }

    /// <summary>An empty responses array reads; an odd-length one fails cleanly.</summary>
    [Fact]
    public void CalibrationEmptyAndCorruptResponses()
    {
        // A calibration without responses.
        const string empty = """{"date":0,"mode":"fine","responses":[]}""";
        var cal = Parse<ScrewCalibration>(empty)!;
        Assert.Empty(cal.Responses);
        Assert.Equal(empty, Canonical(Json(cal)));
        Assert.Throws<JsonException>(() =>
            Parse<ScrewCalibration>("""{"mode":"coarse","responses":["a",{"x":1,"y":0},"b"],"date":0}"""));
        Assert.Throws<JsonException>(() => Parse<ScrewCalibration>("""{"mode":"coarse","date":0}"""));
    }

    /// <summary>The calibration copies the dictionary it is given, so later changes to it do not leak in.</summary>
    [Fact]
    public void CalibrationCopiesResponses()
    {
        var d = new Dictionary<ScrewID, Point2> { [ScrewID.A] = new Point2(1, 0) };
        var cal = new ScrewCalibration(AnalysisMode.Coarse, d, SwiftDateJsonConverter.ReferenceDate);
        d[ScrewID.B] = new Point2(0, 1);
        Assert.Single(cal.Responses);
    }

    /// <summary>The phases encode as Swift's enum-with-payload objects.</summary>
    [Fact]
    public void PhasesMatchSwiftJson()
    {
        // The calibration phases as Swift writes them.
        const string swift =
            """[{"measuringBaseline":{"_0":"a"}},{"awaitingTurn":{"_0":"b"}},{"measuringResponse":{"_0":"c"}},{"failed":{"_0":"oops"}}]""";
        var phases = new[]
        {
            CalibrationPhase.MeasuringBaseline(ScrewID.A), CalibrationPhase.AwaitingTurn(ScrewID.B),
            CalibrationPhase.MeasuringResponse(ScrewID.C), CalibrationPhase.Failed("oops"),
        };
        Assert.Equal(swift, Json(phases));
        Assert.Equal(phases, Parse<CalibrationPhase[]>(swift));
        Assert.Throws<JsonException>(() => Parse<CalibrationPhase>("""{"failed":{}}"""));
        Assert.Throws<JsonException>(() => Parse<CalibrationPhase>("""{"awaitingTurn":{"_0":"b"},"failed":{"_0":"x"}}"""));
        Assert.Throws<JsonException>(() => Parse<CalibrationPhase>("""{"spinning":{"_0":"a"}}"""));
        Assert.Throws<JsonException>(() => Parse<CalibrationPhase>("""{"awaitingTurn":{"_0":"d"}}"""));
    }

    /// <summary>Guidance states read Swift's JSON and write the same keys and values.</summary>
    [Fact]
    public void GuidanceStateMatchesSwiftJson()
    {
        // A default state as Swift writes it.
        const string def = """{"calibrationStep":0.125,"instructions":[],"isCalibrated":false,"isCollimated":false,"measurementProgress":0,"mode":"coarse"}""";
        // A state with every field set, as Swift writes it.
        const string full = """{"calibrationPhase":{"awaitingTurn":{"_0":"b"}},"calibrationStep":0.0625,"instructions":[{"screw":"a","turns":-0.25}],"isCalibrated":true,"isCollimated":true,"measurementProgress":0.5,"mode":"fine"}""";
        Assert.Equal(def, Canonical(Json(new GuidanceState())));
        var g = new GuidanceState
        {
            Mode = AnalysisMode.Fine, IsCalibrated = true, CalibrationPhase = CalibrationPhase.AwaitingTurn(ScrewID.B),
            CalibrationStep = 1.0 / 16, MeasurementProgress = 0.5,
            Instructions = new[] { new ScrewInstruction(ScrewID.A, -0.25) }, IsCollimated = true,
        };
        Assert.Equal(full, Canonical(Json(g)));
        Assert.Equal(g, Parse<GuidanceState>(full));
        Assert.Equal(new GuidanceState(), Parse<GuidanceState>(def));
        Assert.Equal("""{"screw":"c","turns":0.125}""", Canonical(Json(new ScrewInstruction(ScrewID.C, 0.125))));
    }

    /// <summary>Like Swift, a guidance state missing a non-optional key does not decode.</summary>
    [Fact]
    public void GuidanceStateMissingKeysFail()
    {
        Assert.Throws<JsonException>(() => Parse<GuidanceState>("""{"mode":"coarse"}"""));
        Assert.Throws<JsonException>(() => Parse<GuidanceState>(
            """{"mode":"coarse","isCalibrated":false,"calibrationStep":0.125,"measurementProgress":0,"instructions":[]}"""));
    }

    // MARK: - Review focus

    /// <summary>No calibration (empty or partial responses): no instructions, no exception.</summary>
    [Fact]
    public void Guidance_NoCalibration_IsNotReady()
    {
        var none = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2>(), SwiftDateJsonConverter.ReferenceDate);
        Assert.Empty(GuidanceSolver.Solve(new Point2(0.05, 0.02), none));
        Assert.False(none.TighteningCoversAllDirections);
        var one = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2> { [ScrewID.B] = new Point2(0.2, 0) },
            SwiftDateJsonConverter.ReferenceDate);
        Assert.Empty(GuidanceSolver.Solve(new Point2(0.05, 0.02), one));
        Assert.False(one.TighteningCoversAllDirections);
        var state = new GuidanceState();
        Assert.False(state.IsCalibrated);
        Assert.Empty(state.Instructions);
        Assert.False(state.IsCollimated);
    }

    /// <summary>Unusable analyses give no estimate, so the detector stays not collimated and no screw is suggested.</summary>
    [Fact]
    public void Guidance_UnusableAnalysis_IsNotReady()
    {
        var est = new RollingEstimator();
        var unusable = new AnalysisResult(AnalysisMode.Coarse, AnalysisQuality.NoStar, 100, 100, 10, 10, null, null, 0, null, null, null);
        var d = new CollimationDetector(holdSeconds: 0);
        for (int i = 0; i < 20; i++)
        {
            est.Add(unusable);
            Assert.Null(est.Current);
            Assert.False(d.Update(est.Current, 0.015, i));
        }
        Assert.False(d.IsCollimated);
        // A collimated state is released by an estimate going away.
        for (int i = 0; i < 2; i++) d.Update(Estimate(0.001), 0.015, i);
        Assert.True(d.IsCollimated);
        Assert.False(d.Update(null, 0.015, 3));
        Assert.False(d.IsCollimated);
        // Too few samples is not ready either.
        Assert.False(d.Update(Estimate(0.001, sampleCount: 4), 0.015, 4));
        Assert.False(d.IsCollimated);
    }

    /// <summary>Parallel responses (singular) give no instructions and never NaN; the calibrator rejects them.</summary>
    [Fact]
    public void Guidance_ParallelResponses_DoNotProduceNaN()
    {
        var cal = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2>
        {
            [ScrewID.A] = new Point2(1, 0), [ScrewID.B] = new Point2(2, 0), [ScrewID.C] = new Point2(0.5, 0),
        }, SwiftDateJsonConverter.ReferenceDate);
        foreach (var error in new[] { new Point2(0.05, 0), new Point2(0, 0.05), Point2.Zero, new Point2(-3, 2) })
        {
            var steps = GuidanceSolver.Solve(error, cal, minimumTurn: 0);
            Assert.Empty(steps);
        }
        Assert.False(cal.TighteningCoversAllDirections);
        var c = new ScrewCalibrator(AnalysisMode.Coarse);
        var v = Point2.Zero;
        c.Record(v);
        foreach (var r in new[] { new Point2(1, 0), new Point2(2, 0), new Point2(0.5, 0) })
        {
            c.ConfirmTurn();
            v += r * c.Step;
            c.Record(v);
        }
        Assert.Equal(CalibrationPhaseKind.Failed, c.Phase.Kind);
        Assert.Null(c.Result);
        // Non-finite errors and responses do not leak NaN or infinity into instructions either.
        foreach (var e in new[] { new Point2(double.NaN, 0), new Point2(0.05, double.NaN) })
            Assert.All(GuidanceSolver.Solve(e, Calibration(), minimumTurn: 0), s => Assert.True(double.IsFinite(s.Turns)));
        var nanCal = new ScrewCalibration(AnalysisMode.Coarse, new Dictionary<ScrewID, Point2>
        {
            [ScrewID.A] = new Point2(double.NaN, 0), [ScrewID.B] = new Point2(0, 1), [ScrewID.C] = new Point2(-1, -1),
        }, SwiftDateJsonConverter.ReferenceDate);
        Assert.All(GuidanceSolver.Solve(new Point2(0.05, 0.02), nanCal, minimumTurn: 0), s => Assert.True(double.IsFinite(s.Turns)));
        // A NaN measurement fails the calibration rather than storing a NaN response.
        var n = new ScrewCalibrator(AnalysisMode.Coarse);
        n.Record(new Point2(0.05, 0));
        n.ConfirmTurn();
        n.Record(new Point2(double.NaN, 0));
        Assert.Equal(CalibrationPhaseKind.Failed, n.Phase.Kind);
    }

    /// <summary>No history, and a flat one, give a defined answer without exceptions.</summary>
    [Fact]
    public void Guidance_EmptyHistory_NoException()
    {
        var est = new RollingEstimator();
        Assert.Null(est.Current);
        var d = new CollimationDetector();
        Assert.False(d.Update(est.Current, CollimationThresholds.Threshold(AnalysisMode.Coarse), 0));
        d.Reset();
        Assert.False(d.IsCollimated);
        // A flat history: the same zero-error estimate over and over.
        var flat = new RollingEstimator.Estimate(AnalysisMode.Coarse, Point2.Zero, 0, 0, 1, 15);
        var ev = GuidanceSolver.ErrorVector(flat);
        Assert.Equal(Point2.Zero, ev);
        Assert.Empty(GuidanceSolver.Solve(ev, Calibration()));
        bool became = false;
        for (int i = 0; i <= 6; i++) became |= d.Update(flat, 0.015, i);
        Assert.True(became);
        Assert.True(d.IsCollimated);
        // A fine estimate's error vector is its vector, unscaled.
        var fine = new RollingEstimator.Estimate(AnalysisMode.Fine, new Point2(0.1, 0.2), 0.22, 3, 1, 15);
        Assert.Equal(new Point2(0.1, 0.2), GuidanceSolver.ErrorVector(fine));
    }

    /// <summary>The cross product used by the solver.</summary>
    [Fact]
    public void CrossProduct() => Assert.Equal(-2.0 - 6.0, new Point2(1, 3).Cross(new Point2(2, -2)));

    /// <summary>Feeds frames into a fresh estimator until it has <paramref name="count"/> samples (Swift EndToEndGuidanceTests.measure).</summary>
    /// <param name="it">The frame enumerator.</param>
    /// <param name="count">Samples wanted; at least 1. Default 8.</param>
    /// <returns>The estimate.</returns>
    private static async Task<RollingEstimator.Estimate> Measure(IAsyncEnumerator<CapturedFrame> it, int count = 8)
    {
        var est = new RollingEstimator(capacity: count);
        await SyntheticFrameSourceTests.NextFrame(it); // drop a frame that may predate the last change (at most one can)
        int frames = 0;
        while ((est.Current?.SampleCount ?? 0) < count)
        {
            Assert.True(++frames < 500, "the estimator never filled");
            est.Add(RingAnalyzer.Analyze((await SyntheticFrameSourceTests.NextFrame(it)).Image));
        }
        return est.Current!;
    }

    /// <summary>
    /// Port of Swift calibratesAndConvergesOnSimulatedStar: calibrate and collimate the simulated star using only
    /// what the app sees (frames), following the instructions like a user would.
    /// </summary>
    [Fact]
    public async Task CalibratesAndConvergesOnSimulatedStar()
    {
        var scene = new SyntheticFrameSource.SceneSettings { ShadowOffset = new Point2(7, 4), FramesPerSecond = 200 }; // about 11% miscollimated
        var source = new SyntheticFrameSource(scene);
        var start = await source.StartAsync(CameraSettings.Default);
        await using var it = start.Frames.GetAsyncEnumerator();

        // Calibration wizard.
        var calibrator = new ScrewCalibrator(AnalysisMode.Coarse);
        calibrator.Record(GuidanceSolver.ErrorVector(await Measure(it)));
        while (calibrator.Phase.Kind == CalibrationPhaseKind.AwaitingTurn && calibrator.Phase.Screw is { } screw)
        {
            source.TurnScrew(screw, calibrator.Step);
            calibrator.ConfirmTurn();
            calibrator.Record(GuidanceSolver.ErrorVector(await Measure(it)));
        }
        var calibration = calibrator.Result;
        Assert.True(calibration is not null, $"phase: {calibrator.Phase}");

        // Follow the guidance like a user would.
        double finalError = double.PositiveInfinity;
        for (int i = 0; i < 5; i++)
        {
            var e = await Measure(it);
            finalError = e.Error;
            if (e.Error < CollimationThresholds.Coarse) break;
            foreach (var step in GuidanceSolver.Solve(GuidanceSolver.ErrorVector(e), calibration!))
                source.TurnScrew(step.Screw, step.Turns);
        }
        await source.StopAsync();
        Assert.True(finalError < CollimationThresholds.Coarse, $"final error {finalError}");
    }
}
