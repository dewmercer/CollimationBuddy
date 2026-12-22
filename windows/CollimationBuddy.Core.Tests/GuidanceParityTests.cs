// windows/CollimationBuddy.Core.Tests/GuidanceParityTests.cs
// Purpose:
//   Replays the guidance cases in Parity/guidance (frame pipelines, calibration wizard runs, detector
//   sequences, solver grids and turn texts) through the C# port and compares every output with the
//   one the Swift code produced.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;
using Xunit.Abstractions;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for Guidance.cs against the Swift fixtures.</summary>
public class GuidanceParityTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fewest cases the index may list (the plan asks for at least 12).</summary>
    private const int MinimumCases = 12;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string GuidanceDir = Path.Combine(AppContext.BaseDirectory, "Parity", "guidance");

    /// <summary>Receives the largest double difference of each case.</summary>
    private readonly ITestOutputHelper output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">xUnit output, used to log the largest difference per case.</param>
    public GuidanceParityTests(ITestOutputHelper output) => this.output = output;

    // MARK: - Fixture shapes

    /// <summary>One frame of a pipeline case and the Swift outputs after it.</summary>
    /// <param name="Time">Frame time, seconds.</param>
    /// <param name="Result">The frame's analysis.</param>
    /// <param name="Estimate">The smoothed estimate; null when none.</param>
    /// <param name="ErrorVector">The solver's error vector from the estimate; null when no estimate.</param>
    /// <param name="Became">What the detector's update returned.</param>
    /// <param name="IsCollimated">The detector state after the update.</param>
    /// <param name="Instructions">The screw instructions.</param>
    /// <param name="AmountTexts">Each instruction's amount text.</param>
    /// <param name="SpokenTexts">Each instruction's spoken amount.</param>
    /// <param name="State">The guidance state.</param>
    private sealed record PipelineStep(
        double Time, AnalysisResult Result, RollingEstimator.Estimate? Estimate, Point2? ErrorVector, bool Became,
        bool IsCollimated, List<ScrewInstruction> Instructions, List<string> AmountTexts, List<string> SpokenTexts, GuidanceState State);

    /// <summary>A frame pipeline case.</summary>
    /// <param name="Mode">Analysis mode.</param>
    /// <param name="Tolerance">Collimation tolerance.</param>
    /// <param name="Calibration">Calibration; null when not calibrated.</param>
    /// <param name="Capacity">Estimator capacity.</param>
    /// <param name="HoldSeconds">Detector hold time.</param>
    /// <param name="ReleaseFactor">Detector release factor.</param>
    /// <param name="Threshold">The Swift threshold for mode and tolerance.</param>
    /// <param name="Steps">The frames and outputs.</param>
    private sealed record PipelineCase(
        AnalysisMode Mode, CollimationTolerance Tolerance, ScrewCalibration? Calibration, int Capacity, double HoldSeconds,
        double ReleaseFactor, double Threshold, List<PipelineStep> Steps);

    /// <summary>A calibration result without its date (the Swift calibrator dates it now).</summary>
    /// <param name="Mode">The mode.</param>
    /// <param name="Responses">The learned responses.</param>
    private sealed record CalibrationResult(AnalysisMode Mode, Dictionary<ScrewID, Point2> Responses);

    /// <summary>One calibration wizard action and the Swift state after it.</summary>
    /// <param name="Action">"record", "recordFrames" or "confirm".</param>
    /// <param name="Vector">The recorded vector; for recordFrames the Swift error vector of the frames (null when no estimate).</param>
    /// <param name="Results">The frames of a recordFrames action.</param>
    /// <param name="Phase">The phase after the action.</param>
    /// <param name="Result">The calibration result after the action; null when none.</param>
    /// <param name="State">The guidance state during calibration.</param>
    private sealed record CalibrationStep(
        string Action, Point2? Vector, List<AnalysisResult>? Results, CalibrationPhase Phase, CalibrationResult? Result, GuidanceState State);

    /// <summary>A calibration wizard case.</summary>
    /// <param name="Mode">Calibration mode.</param>
    /// <param name="Steps">The actions and outputs.</param>
    private sealed record CalibrationCase(AnalysisMode Mode, List<CalibrationStep> Steps);

    /// <summary>One detector input and the Swift output.</summary>
    /// <param name="Time">Time, seconds.</param>
    /// <param name="Estimate">The estimate; null when none.</param>
    /// <param name="Reset">True when reset is called instead of update.</param>
    /// <param name="Became">What update returned (false for a reset).</param>
    /// <param name="IsCollimated">The state afterwards.</param>
    private sealed record DetectorStep(double Time, RollingEstimator.Estimate? Estimate, bool Reset, bool Became, bool IsCollimated);

    /// <summary>A detector case.</summary>
    /// <param name="HoldSeconds">Hold time.</param>
    /// <param name="ReleaseFactor">Release factor.</param>
    /// <param name="Threshold">Threshold for every update.</param>
    /// <param name="Steps">Inputs and outputs.</param>
    private sealed record DetectorCase(double HoldSeconds, double ReleaseFactor, double Threshold, List<DetectorStep> Steps);

    /// <summary>One solve and the Swift instructions.</summary>
    /// <param name="Error">The error vector.</param>
    /// <param name="MinimumTurn">Smallest turn kept.</param>
    /// <param name="Instructions">The Swift instructions.</param>
    private sealed record SolveRow(Point2 Error, double MinimumTurn, List<ScrewInstruction> Instructions);

    /// <summary>A solver case.</summary>
    /// <param name="Calibration">The calibration.</param>
    /// <param name="TighteningCoversAllDirections">The Swift value for the calibration.</param>
    /// <param name="Solves">The solves.</param>
    private sealed record SolveCase(ScrewCalibration Calibration, bool TighteningCoversAllDirections, List<SolveRow> Solves);

    /// <summary>One turn amount and its Swift texts.</summary>
    /// <param name="Turns">Turns.</param>
    /// <param name="Formatted">formatTurns.</param>
    /// <param name="Spoken">spokenTurns.</param>
    private sealed record TextRow(double Turns, string Formatted, string Spoken);

    /// <summary>A text case.</summary>
    /// <param name="Values">The rows.</param>
    private sealed record TextCase(List<TextRow> Values);

    /// <summary>Collects failures and the largest double difference of one case.</summary>
    private sealed class Checker
    {
        /// <summary>Failure messages.</summary>
        public List<string> Failures { get; } = new();

        /// <summary>Largest absolute difference seen between two compared doubles; 0 or more.</summary>
        public double MaxDiff { get; private set; }

        /// <summary>Records a failure when two doubles differ by more than the parity tolerance.</summary>
        /// <param name="field">Field name for the message.</param>
        /// <param name="expected">The Swift value.</param>
        /// <param name="actual">The C# value.</param>
        public void Near(string field, double expected, double actual)
        {
            if (expected.Equals(actual)) return; // also matches NaN with NaN and equal infinities
            double d = Math.Abs(expected - actual);
            if (double.IsFinite(d)) MaxDiff = Math.Max(MaxDiff, d);
            if (!(d <= AbsTolerance + RelTolerance * Math.Abs(expected)))
                Failures.Add($"{field} expected {expected:R} but was {actual:R} (diff {d:G3})");
        }

        /// <summary>Compares two points component-wise.</summary>
        /// <param name="field">Field name.</param>
        /// <param name="expected">The Swift value.</param>
        /// <param name="actual">The C# value.</param>
        public void Near(string field, Point2 expected, Point2 actual)
        {
            Near(field + ".x", expected.X, actual.X);
            Near(field + ".y", expected.Y, actual.Y);
        }

        /// <summary>Records a failure when two values differ.</summary>
        /// <typeparam name="T">The value type.</typeparam>
        /// <param name="field">Field name.</param>
        /// <param name="expected">The Swift value.</param>
        /// <param name="actual">The C# value.</param>
        public void Exact<T>(string field, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) Failures.Add($"{field} expected {expected} but was {actual}");
        }

        /// <summary>Compares instruction lists: count and screws exactly, turns within tolerance.</summary>
        /// <param name="field">Field name.</param>
        /// <param name="expected">The Swift list.</param>
        /// <param name="actual">The C# list.</param>
        public void Instructions(string field, IReadOnlyList<ScrewInstruction> expected, IReadOnlyList<ScrewInstruction> actual)
        {
            if (expected.Count != actual.Count)
            {
                Failures.Add($"{field} expected {expected.Count} instructions but got {actual.Count}: " +
                             $"[{string.Join(", ", expected)}] vs [{string.Join(", ", actual)}]");
                return;
            }
            for (int i = 0; i < expected.Count; i++)
            {
                Exact($"{field}[{i}].screw", expected[i].Screw, actual[i].Screw);
                Near($"{field}[{i}].turns", expected[i].Turns, actual[i].Turns);
            }
        }

        /// <summary>Compares two guidance states field by field.</summary>
        /// <param name="field">Field name.</param>
        /// <param name="expected">The Swift state.</param>
        /// <param name="actual">The C# state.</param>
        public void State(string field, GuidanceState expected, GuidanceState actual)
        {
            Exact(field + ".mode", expected.Mode, actual.Mode);
            Exact(field + ".isCalibrated", expected.IsCalibrated, actual.IsCalibrated);
            Exact(field + ".calibrationPhase", expected.CalibrationPhase, actual.CalibrationPhase);
            Near(field + ".calibrationStep", expected.CalibrationStep, actual.CalibrationStep);
            Near(field + ".measurementProgress", expected.MeasurementProgress, actual.MeasurementProgress);
            Instructions(field + ".instructions", expected.Instructions, actual.Instructions);
            Exact(field + ".isCollimated", expected.IsCollimated, actual.IsCollimated);
        }

        /// <summary>Compares two optional estimates.</summary>
        /// <param name="field">Field name.</param>
        /// <param name="expected">The Swift estimate.</param>
        /// <param name="actual">The C# estimate.</param>
        public void Estimate(string field, RollingEstimator.Estimate? expected, RollingEstimator.Estimate? actual)
        {
            if (expected is null || actual is null)
            {
                if ((expected is null) != (actual is null))
                    Failures.Add($"{field} expected {(expected is null ? "null" : "present")} but was {(actual is null ? "null" : "present")}");
                return;
            }
            Exact(field + ".mode", expected.Mode, actual.Mode);
            Near(field + ".vector", expected.Vector, actual.Vector);
            Near(field + ".error", expected.Error, actual.Error);
            Near(field + ".radius", expected.Radius, actual.Radius);
            Near(field + ".confidence", expected.Confidence, actual.Confidence);
            Exact(field + ".sampleCount", expected.SampleCount, actual.SampleCount);
        }
    }

    // MARK: - Index

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is empty or malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(GuidanceDir, "index.json")), SwiftJson.Options)
        ?? throw new InvalidDataException("guidance/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>The index must list the cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() =>
        Assert.True(LoadIndex().Count >= MinimumCases, $"guidance/index.json lists fewer than {MinimumCases} cases.");

    /// <summary>Replays one case and compares every output.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty or of an unknown kind.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        string json = File.ReadAllText(Path.Combine(GuidanceDir, id + ".json"));
        string kind;
        using (var doc = JsonDocument.Parse(json)) kind = doc.RootElement.GetProperty("kind").GetString()!;
        var check = new Checker();
        switch (kind)
        {
            case "pipeline": Pipeline(id, Parse<PipelineCase>(json), check); break;
            case "calibrate": Calibrate(id, Parse<CalibrationCase>(json), check); break;
            case "detect": Detect(id, Parse<DetectorCase>(json), check); break;
            case "solve": Solve(id, Parse<SolveCase>(json), check); break;
            case "text": Text(id, Parse<TextCase>(json), check); break;
            default: throw new InvalidDataException($"guidance/{id}.json has unknown kind '{kind}'.");
        }
        output.WriteLine($"{id}: largest double difference {check.MaxDiff:G3}");
        Assert.True(check.Failures.Count == 0, string.Join(Environment.NewLine, check.Failures.Take(40)));
    }

    /// <summary>Deserialises a case with the Swift-compatible options.</summary>
    /// <typeparam name="T">The case type.</typeparam>
    /// <param name="json">The case file.</param>
    /// <returns>The case.</returns>
    /// <exception cref="InvalidDataException">When the file holds null.</exception>
    private static T Parse<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, SwiftJson.Options) ?? throw new InvalidDataException("Empty guidance case.");

    // MARK: - Replays

    /// <summary>
    /// Feeds the frames through RollingEstimator, CollimationDetector and GuidanceSolver, composed as the
    /// exporter (and the iPhone's LocalSession) does outside calibration.
    /// </summary>
    /// <param name="id">Case id.</param>
    /// <param name="c">The case.</param>
    /// <param name="check">Collects the comparisons.</param>
    private static void Pipeline(string id, PipelineCase c, Checker check)
    {
        Assert.NotEmpty(c.Steps);
        var est = new RollingEstimator(c.Capacity);
        var det = new CollimationDetector(c.HoldSeconds, c.ReleaseFactor);
        double threshold = CollimationThresholds.Threshold(c.Mode, c.Tolerance);
        check.Near($"{id}.threshold", c.Threshold, threshold);
        for (int i = 0; i < c.Steps.Count; i++)
        {
            var s = c.Steps[i];
            string at = $"{id}[{i}]";
            est.Add(s.Result);
            var e = est.Current;
            bool became = det.Update(e, threshold, s.Time, s.Result.IsUsable);
            var instructions = new List<ScrewInstruction>();
            if (!det.IsCollimated && c.Calibration is { } cal && e is not null && e.Mode == c.Mode && e.SampleCount >= 5)
                instructions.AddRange(GuidanceSolver.Solve(GuidanceSolver.ErrorVector(e), cal));
            var state = new GuidanceState
            {
                Mode = c.Mode, IsCalibrated = c.Calibration is not null, CalibrationStep = ScrewCalibrator.StepFor(c.Mode),
                IsCollimated = det.IsCollimated, Instructions = instructions,
            };
            check.Estimate(at + ".estimate", s.Estimate, e);
            if (s.ErrorVector is { } ev && e is not null) check.Near(at + ".errorVector", ev, GuidanceSolver.ErrorVector(e));
            check.Exact(at + ".became", s.Became, became);
            check.Exact(at + ".isCollimated", s.IsCollimated, det.IsCollimated);
            check.Instructions(at + ".instructions", s.Instructions, instructions);
            if (s.Instructions.Count == instructions.Count)
            {
                check.Exact(at + ".amountTexts", string.Join("|", s.AmountTexts), string.Join("|", instructions.Select(x => x.AmountText)));
                check.Exact(at + ".spokenTexts", string.Join("|", s.SpokenTexts),
                    string.Join("|", instructions.Select(x => ScrewInstruction.SpokenTurns(x.Turns))));
            }
            check.State(at + ".state", s.State, state);
        }
    }

    /// <summary>Runs the calibration wizard over the recorded actions.</summary>
    /// <param name="id">Case id.</param>
    /// <param name="c">The case.</param>
    /// <param name="check">Collects the comparisons.</param>
    /// <exception cref="InvalidDataException">When a step is incomplete or its action unknown.</exception>
    private static void Calibrate(string id, CalibrationCase c, Checker check)
    {
        Assert.NotEmpty(c.Steps);
        var cal = new ScrewCalibrator(c.Mode);
        for (int i = 0; i < c.Steps.Count; i++)
        {
            var s = c.Steps[i];
            string at = $"{id}[{i}]";
            switch (s.Action)
            {
                case "record":
                    cal.Record(s.Vector ?? throw new InvalidDataException($"{at}: record without a vector."));
                    break;
                case "recordFrames":
                    var results = s.Results ?? throw new InvalidDataException($"{at}: recordFrames without frames.");
                    var est = new RollingEstimator(results.Count);
                    results.ForEach(est.Add);
                    Point2? v = est.Current is { } e ? GuidanceSolver.ErrorVector(e) : null;
                    check.Exact(at + ".vector present", s.Vector.HasValue, v.HasValue);
                    if (s.Vector is { } sv && v is { } cv) check.Near(at + ".vector", sv, cv);
                    if (v is { } rv) cal.Record(rv);
                    break;
                case "confirm":
                    cal.ConfirmTurn();
                    break;
                default:
                    throw new InvalidDataException($"{at}: unknown action '{s.Action}'.");
            }
            check.Exact(at + ".phase", s.Phase, cal.Phase);
            check.Exact(at + ".result present", s.Result is not null, cal.Result is not null);
            if (s.Result is { } sr && cal.Result is { } cr)
            {
                check.Exact(at + ".result.mode", sr.Mode, cr.Mode);
                check.Exact(at + ".result.count", sr.Responses.Count, cr.Responses.Count);
                foreach (var (screw, r) in sr.Responses.OrderBy(kv => kv.Key))
                {
                    if (cr.Responses.TryGetValue(screw, out var actual)) check.Near($"{at}.result.{screw}", r, actual);
                    else check.Failures.Add($"{at}.result is missing screw {screw}");
                }
            }
            var state = new GuidanceState
            {
                Mode = c.Mode, IsCalibrated = cal.Result is not null, CalibrationStep = ScrewCalibrator.StepFor(c.Mode),
                CalibrationPhase = cal.Phase,
            };
            check.State(at + ".state", s.State, state);
        }
    }

    /// <summary>Runs the detector over the recorded inputs.</summary>
    /// <param name="id">Case id.</param>
    /// <param name="c">The case.</param>
    /// <param name="check">Collects the comparisons.</param>
    private static void Detect(string id, DetectorCase c, Checker check)
    {
        Assert.NotEmpty(c.Steps);
        var d = new CollimationDetector(c.HoldSeconds, c.ReleaseFactor);
        for (int i = 0; i < c.Steps.Count; i++)
        {
            var s = c.Steps[i];
            bool became = false;
            if (s.Reset) d.Reset();
            else became = d.Update(s.Estimate, c.Threshold, s.Time);
            check.Exact($"{id}[{i}].became", s.Became, became);
            check.Exact($"{id}[{i}].isCollimated", s.IsCollimated, d.IsCollimated);
        }
    }

    /// <summary>Solves every recorded error with the case's calibration.</summary>
    /// <param name="id">Case id.</param>
    /// <param name="c">The case.</param>
    /// <param name="check">Collects the comparisons.</param>
    private static void Solve(string id, SolveCase c, Checker check)
    {
        Assert.NotEmpty(c.Solves);
        check.Exact(id + ".tighteningCoversAllDirections", c.TighteningCoversAllDirections, c.Calibration.TighteningCoversAllDirections);
        for (int i = 0; i < c.Solves.Count; i++)
        {
            var s = c.Solves[i];
            check.Instructions($"{id}[{i}]", s.Instructions, GuidanceSolver.Solve(s.Error, c.Calibration, s.MinimumTurn));
        }
    }

    /// <summary>Formats every recorded amount.</summary>
    /// <param name="id">Case id.</param>
    /// <param name="c">The case.</param>
    /// <param name="check">Collects the comparisons.</param>
    private static void Text(string id, TextCase c, Checker check)
    {
        Assert.NotEmpty(c.Values);
        foreach (var v in c.Values)
        {
            check.Exact($"{id}[{v.Turns:R}].formatted", v.Formatted, ScrewInstruction.FormatTurns(v.Turns));
            check.Exact($"{id}[{v.Turns:R}].spoken", v.Spoken, ScrewInstruction.SpokenTurns(v.Turns));
        }
    }
}
