// windows/CollimationBuddy.Core.Tests/SeeingParityTests.cs
// Purpose:
//   Feeds the recorded sample sequences in Parity/seeing to SeeingMonitor and compares every
//   reading with the one the Swift SeeingMonitor produced.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for <see cref="SeeingMonitor"/> against the Swift fixtures.</summary>
public class SeeingParityTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string SeeingDir = Path.Combine(AppContext.BaseDirectory, "Parity", "seeing");

    /// <summary>One recorded sample.</summary>
    /// <param name="Time">Frame time, seconds.</param>
    /// <param name="Result">The analysis result.</param>
    /// <param name="Reading">The Swift reading after the sample; null when none.</param>
    private sealed record Sample(double Time, AnalysisResult Result, SeeingReading? Reading);

    /// <summary>One case file.</summary>
    /// <param name="Id">Case id.</param>
    /// <param name="Capacity">Monitor capacity.</param>
    /// <param name="MinimumSamples">Monitor minimum samples.</param>
    /// <param name="MaxGap">Monitor maximum gap.</param>
    /// <param name="Threshold">Threshold used for each reading.</param>
    /// <param name="Samples">The samples in order.</param>
    private sealed record SeeingCase(string Id, int Capacity, int MinimumSamples, double MaxGap, double Threshold, List<Sample> Samples);

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is empty or malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(SeeingDir, "index.json")), SwiftJson.Options)
        ?? throw new InvalidDataException("seeing/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>The index must list at least four cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() => Assert.True(LoadIndex().Count >= 4, "seeing/index.json lists fewer than 4 cases.");

    /// <summary>Replays one sequence and compares each reading.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        var c = JsonSerializer.Deserialize<SeeingCase>(File.ReadAllText(Path.Combine(SeeingDir, id + ".json")), SwiftJson.Options)
            ?? throw new InvalidDataException($"seeing/{id}.json is empty.");
        Assert.NotEmpty(c.Samples);
        var m = new SeeingMonitor(c.Capacity, c.MinimumSamples, c.MaxGap);
        var failures = new List<string>();
        for (int i = 0; i < c.Samples.Count; i++)
        {
            m.Add(c.Samples[i].Result, c.Samples[i].Time);
            var actual = m.Reading(c.Threshold);
            var expected = c.Samples[i].Reading;
            if ((expected is null) != (actual is null))
            {
                failures.Add($"{id}[{i}]: reading expected {(expected is null ? "null" : "present")} but was {(actual is null ? "null" : "present")}");
                continue;
            }
            if (expected is null || actual is null) continue;
            if (expected.Mode != actual.Mode) failures.Add($"{id}[{i}]: mode expected {expected.Mode} but was {actual.Mode}");
            if (expected.Rating != actual.Rating) failures.Add($"{id}[{i}]: rating expected {expected.Rating} but was {actual.Rating}");
            Near(failures, $"{id}[{i}].scatter", expected.Scatter, actual.Scatter);
            Near(failures, $"{id}[{i}].ratio", expected.Ratio, actual.Ratio);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Records a failure when two doubles differ by more than the parity tolerance.</summary>
    /// <param name="failures">Failure list to append to.</param>
    /// <param name="field">Field name for the message.</param>
    /// <param name="expected">The Swift value.</param>
    /// <param name="actual">The C# value.</param>
    private static void Near(List<string> failures, string field, double expected, double actual)
    {
        double d = Math.Abs(expected - actual);
        if (!(d <= AbsTolerance + RelTolerance * Math.Abs(expected)))
            failures.Add($"{field} expected {expected:R} but was {actual:R} (diff {d:G3})");
    }
}
