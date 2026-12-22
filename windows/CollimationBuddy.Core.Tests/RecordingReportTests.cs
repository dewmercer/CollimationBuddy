// windows/CollimationBuddy.Core.Tests/RecordingReportTests.cs
// Purpose:
//   Tests of RecordingReport and its number formatting: the text the Swift report tool prints must match exactly
//   for the Swift-written recordings, and the numbers must match within the parity tolerance.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for RecordingReport.cs.</summary>
public class RecordingReportTests
{
    /// <summary>The recording cases listed in the fixture index.</summary>
    /// <returns>Ids of the cases whose kind is "recording".</returns>
    /// <exception cref="InvalidDataException">When the index lists no recordings.</exception>
    public static IEnumerable<object[]> RecordingCases()
    {
        var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(FrameRecordingTests.FixtureDir, "index.json")))!;
        var found = ids.Where(id => JsonDocument.Parse(File.ReadAllText(Path.Combine(FrameRecordingTests.FixtureDir, id, "case.json")))
            .RootElement.GetProperty("kind").GetString() == "recording").ToList();
        if (found.Count == 0) throw new InvalidDataException("recording/index.json lists no recording cases.");
        return found.Select(id => new object[] { id });
    }

    /// <summary>The index lists the cases (the theory above also throws when there are none).</summary>
    [Fact]
    public void Index_ListsRecordingAndPngCases()
    {
        Assert.True(RecordingCases().Count() >= 2);
        Assert.Contains("gradient-png", JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(FrameRecordingTests.FixtureDir, "index.json")))!);
    }

    /// <summary>The report text, with and without the per-frame lines, equals Swift's for the same recording.</summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(RecordingCases))]
    public void Recording_LoadsSwiftFolder_AndReportMatchesSwiftText(string id)
    {
        var dir = Path.Combine(FrameRecordingTests.FixtureDir, id);
        var load = FrameRecording.Load(Path.Combine(dir, "folder"));
        Assert.Null(load.Error);
        Assert.Empty(load.Warnings);
        var report = RecordingReport.Make(load.Frames);
        Assert.Equal(File.ReadAllText(Path.Combine(dir, "expected", "report.txt")), report.Text(perFrame: false));
        Assert.Equal(File.ReadAllText(Path.Combine(dir, "expected", "report-frames.txt")), report.Text(perFrame: true));
    }

    /// <summary>The report's numbers (frame errors, percentiles, fractions, flags) match Swift's within tolerance.</summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(RecordingCases))]
    public void Report_NumbersMatchSwift(string id)
    {
        var dir = Path.Combine(FrameRecordingTests.FixtureDir, id);
        var report = RecordingReport.Make(FrameRecording.Load(Path.Combine(dir, "folder")).Frames);
        using var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "expected", "report.json")));

        var frames = expected.RootElement.GetProperty("frames");
        Assert.Equal(frames.GetArrayLength(), report.Frames.Count);
        for (int i = 0; i < report.Frames.Count; i++)
        {
            var e = frames[i];
            var f = report.Frames[i];
            Assert.Equal(e.GetProperty("index").GetInt32(), f.Index);
            Assert.Equal(e.GetProperty("quality").GetInt32(), (int)f.Quality);
            Assert.Equal(e.GetProperty("mode").GetString(), f.Mode == AnalysisMode.Coarse ? "coarse" : "fine");
            Near(e, "time", f.Time);
            Near(e, "error", f.Error);
            Near(e, "recordedError", f.RecordedError);
            Near(e, "smoothedError", f.SmoothedError);
        }

        var summaries = expected.RootElement.GetProperty("summaries");
        Assert.Equal(summaries.GetArrayLength(), report.Summaries.Count);
        for (int i = 0; i < report.Summaries.Count; i++)
        {
            var e = summaries[i];
            var s = report.Summaries[i];
            Assert.Equal(e.GetProperty("frames").GetInt32(), s.Frames);
            Assert.Equal(e.GetProperty("usable").GetInt32(), s.Usable);
            Near(e, "median", s.Median);
            Near(e, "p10", s.P10);
            Near(e, "p90", s.P90);
            Near(e, "spread", s.Spread);
            Near(e, "maxChangeFromRecorded", s.MaxChangeFromRecorded);
            var counts = e.GetProperty("qualityCounts");
            Assert.Equal(counts.EnumerateObject().Count(), s.QualityCounts.Count);
            foreach (var c in counts.EnumerateObject()) Assert.Equal(c.Value.GetInt32(), s.QualityCounts[c.Name]);
            foreach (var t in CollimationToleranceExtensions.AllCases)
            {
                Assert.Equal(e.GetProperty("wouldDeclareCollimated").GetProperty(t.Id()).GetBoolean(), s.WouldDeclareCollimated[t]);
                Near(e.GetProperty("underThreshold"), t.Id(), s.UnderThreshold.TryGetValue(t, out var u) ? u : null);
            }
        }
    }

    /// <summary>Compares an optional number to a JSON property that is absent when the value is null.</summary>
    /// <param name="obj">The JSON object.</param>
    /// <param name="name">The property.</param>
    /// <param name="actual">The C# value.</param>
    private static void Near(JsonElement obj, string name, double? actual)
    {
        if (!obj.TryGetProperty(name, out var e)) { Assert.Null(actual); return; }
        Assert.NotNull(actual);
        double x = e.GetDouble();
        Assert.True(Math.Abs(actual!.Value - x) <= 1e-6 + 1e-9 * Math.Abs(x), $"{name}: expected {x:R}, got {actual:R}");
    }

    /// <summary>The Swift fixture shows what the formatting must do: 1.25 prints as 1.2, not 1.3.</summary>
    [Fact]
    public void Text_UsesPrintfRounding()
    {
        var text = File.ReadAllText(Path.Combine(FrameRecordingTests.FixtureDir, "three-frames", "expected", "report-frames.txt"));
        Assert.Contains("    3    1.2  fine 30.03%", text);
        Assert.Equal("1.2", SwiftFormat.Fixed(1.25, 1));
        Assert.Equal("1.4", SwiftFormat.Fixed(1.35, 1)); // 1.35 is just above 1.35 in binary
        Assert.Equal("0.5", SwiftFormat.Fixed(0.5, 1));
        Assert.Equal("2", SwiftFormat.Fixed(2.5, 0));
        Assert.Equal("4", SwiftFormat.Fixed(3.5, 0));
        Assert.Equal("0", SwiftFormat.Fixed(0.5, 0));
        Assert.Equal("1", SwiftFormat.Fixed(0.51, 0));
        Assert.Equal("10.00", SwiftFormat.Fixed(9.995000000000001, 2));
        Assert.Equal("100.00", SwiftFormat.Fixed(99.999, 2));
        Assert.Equal("6.91", SwiftFormat.Fixed(6.9074, 2));
        Assert.Equal("-0.00", SwiftFormat.Fixed(-0.001, 2));
        Assert.Equal("0.00", SwiftFormat.Fixed(0, 2));
        Assert.Equal("nan", SwiftFormat.Fixed(double.NaN, 2));
        Assert.Equal("inf", SwiftFormat.Fixed(double.PositiveInfinity, 2));
        Assert.Equal("-inf", SwiftFormat.Fixed(double.NegativeInfinity, 2));
        Assert.Equal("1234567.89", SwiftFormat.Fixed(1234567.891, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SwiftFormat.Fixed(1, 21));
    }

    /// <summary>Port of "reportShowsMiscollimation": a clearly off-centre shadow is never declared collimated.</summary>
    [Fact]
    public void Report_ShowsMiscollimation()
    {
        var load = FrameRecording.Load(Path.Combine(FrameRecordingTests.FixtureDir, "three-frames", "folder"));
        var coarse = load.Frames.Where(f => f.Record.AnalysisMode == AnalysisMode.Coarse).ToList();
        var many = Enumerable.Range(0, 20).Select(i => new LoadedFrame(coarse[0].Record with { Index = i + 1, Time = i / 3.0 }, coarse[0].Image)).ToList();
        var s = RecordingReport.Make(many).Summaries[0];
        Assert.All(s.WouldDeclareCollimated.Values, v => Assert.False(v));
        Assert.Equal(0, s.UnderThreshold[CollimationTolerance.Relaxed]);
        Assert.NotNull(s.Spread);
    }

    /// <summary>An empty recording gives an empty report, and one frame gives no spread; none of it throws.</summary>
    [Fact]
    public void Report_EmptyAndTinyInputs()
    {
        var empty = RecordingReport.Make(Array.Empty<LoadedFrame>());
        Assert.Empty(empty.Frames);
        Assert.Empty(empty.Summaries);
        Assert.Equal("", empty.Text(perFrame: false));
        Assert.Equal("frame   time  mode    error   smoothed  recorded  flags\n", empty.Text(perFrame: true));
        Assert.Throws<ArgumentNullException>(() => RecordingReport.Make(null!));

        var one = FrameRecording.Load(Path.Combine(FrameRecordingTests.FixtureDir, "three-frames", "folder")).Frames.Take(1);
        var s = RecordingReport.Make(one).Summaries.Single();
        Assert.Null(s.Spread);
        Assert.Equal(s.Median, s.P10);
        Assert.Equal(s.Median, s.P90);
    }

    /// <summary>A frame with no star is reported as unusable: no error, flags counted, "–" in the text.</summary>
    [Fact]
    public void Report_UnusableFrame_ShowsDashes()
    {
        var load = FrameRecording.Load(Path.Combine(FrameRecordingTests.FixtureDir, "three-frames", "folder"));
        var blank = new LoadedFrame(load.Frames[0].Record, new LumaImage(120, 90, 5));
        var report = RecordingReport.Make(new[] { blank });
        var s = report.Summaries.Single();
        Assert.Equal(0, s.Usable);
        Assert.Null(s.Median);
        Assert.Empty(s.UnderThreshold);
        Assert.True(s.QualityCounts.ContainsKey("no star"));
        var text = report.Text(perFrame: true);
        Assert.Contains("median \u2013, 10\u201390% \u2013\u2013\u2013, seeing spread \u2013", text);
        Assert.Contains("\u2013 of frames under, would not show Collimated", text);
        Assert.DoesNotContain("largest difference", text);
    }
}
