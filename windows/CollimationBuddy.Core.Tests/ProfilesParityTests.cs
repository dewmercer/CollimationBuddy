// windows/CollimationBuddy.Core.Tests/ProfilesParityTests.cs
// Purpose:
//   Replays the cases in Parity/profiles: JSON the Swift encoder wrote for a profile store and for
//   session log entries must read in C# and write back as structurally equal JSON, and a history
//   directory the Swift HistoryStore wrote must load in C# with the same entries and pictures. A
//   directory C# writes must use the same file names.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for SetupProfiles.cs, SessionLog.cs and HistoryStore.cs against the Swift fixtures.</summary>
public class ProfilesParityTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fewest cases the index may list (one store, three entries, one history).</summary>
    private const int MinimumCases = 5;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "Parity", "profiles");

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is empty or malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(Dir, "index.json")), SwiftJson.Options)
        ?? throw new InvalidDataException("profiles/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>Reads a case file.</summary>
    /// <param name="id">The case id.</param>
    /// <returns>The parsed document (the caller disposes it).</returns>
    private static JsonDocument LoadCase(string id) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, id + ".json")));

    /// <summary>
    /// Asserts two JSON values are structurally equal: same properties and array lengths, strings, booleans exact,
    /// numbers within the parity tolerance; a flat-array dictionary under "responses" is compared as a map.
    /// </summary>
    /// <param name="expected">The Swift JSON.</param>
    /// <param name="actual">The C# JSON.</param>
    /// <param name="path">Where we are, for the failure message.</param>
    private static void AssertSameJson(JsonElement expected, JsonElement actual, string path)
    {
        Assert.True(expected.ValueKind == actual.ValueKind
            || (expected.ValueKind is JsonValueKind.True or JsonValueKind.False && actual.ValueKind is JsonValueKind.True or JsonValueKind.False),
            $"{path}: kind {expected.ValueKind} vs {actual.ValueKind}");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                var names = expected.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(names, actual.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
                foreach (var n in names)
                {
                    if (n == "responses") AssertSameResponses(expected.GetProperty(n), actual.GetProperty(n), path + "." + n);
                    else AssertSameJson(expected.GetProperty(n), actual.GetProperty(n), path + "." + n);
                }
                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (int i = 0; i < expected.GetArrayLength(); i++) AssertSameJson(expected[i], actual[i], $"{path}[{i}]");
                break;
            case JsonValueKind.String:
                Assert.Equal(expected.GetString(), actual.GetString());
                break;
            case JsonValueKind.Number:
                double e = expected.GetDouble(), a = actual.GetDouble();
                Assert.True(Math.Abs(a - e) <= AbsTolerance + RelTolerance * Math.Abs(e), $"{path}: expected {e:R}, got {a:R}");
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                Assert.Equal(expected.GetBoolean(), actual.GetBoolean());
                break;
        }
    }

    /// <summary>Compares two flat-array dictionaries ([k, v, k, v]) as maps, ignoring pair order.</summary>
    /// <param name="expected">The Swift array.</param>
    /// <param name="actual">The C# array.</param>
    /// <param name="path">Where we are.</param>
    private static void AssertSameResponses(JsonElement expected, JsonElement actual, string path)
    {
        Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
        var exp = Pairs(expected);
        var act = Pairs(actual);
        Assert.Equal(exp.Keys.OrderBy(k => k, StringComparer.Ordinal), act.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (k, v) in exp) AssertSameJson(v, act[k], $"{path}[{k}]");
    }

    /// <summary>Turns a flat key/value array into a map.</summary>
    /// <param name="flat">The array.</param>
    /// <returns>The pairs by key.</returns>
    private static Dictionary<string, JsonElement> Pairs(JsonElement flat)
    {
        var d = new Dictionary<string, JsonElement>();
        for (int i = 0; i + 1 < flat.GetArrayLength(); i += 2) d[flat[i].GetString()!] = flat[i + 1];
        return d;
    }

    /// <summary>Copies a fixture directory so a test can write to it.</summary>
    /// <param name="source">The fixture directory.</param>
    /// <returns>The copy's path.</returns>
    private static string CopyOf(string source)
    {
        var target = Path.Combine(Path.GetTempPath(), "cb-parity-" + Guid.NewGuid());
        Directory.CreateDirectory(target);
        foreach (var f in Directory.GetFiles(source)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
        return target;
    }

    /// <summary>The index must list the cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() =>
        Assert.True(LoadIndex().Count >= MinimumCases, $"profiles/index.json lists fewer than {MinimumCases} cases.");

    /// <summary>Replays one case.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty or of an unknown kind.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        using var doc = LoadCase(id);
        var root = doc.RootElement;
        switch (root.GetProperty("kind").GetString())
        {
            case "store":
            {
                var swift = root.GetProperty("store");
                var store = JsonSerializer.Deserialize<ProfileStore>(swift.GetRawText(), SwiftJson.Options)!;
                Assert.Equal(2, store.Profiles.Count);
                Assert.Equal(2, store.Profiles[0].Calibrations.Count);
                Assert.NotNull(store.Profiles[0].MountCalibration);
                Assert.Equal(store.Profiles[1].Id, store.ActiveID);
                using var back = JsonDocument.Parse(JsonSerializer.Serialize(store, SwiftJson.Options));
                AssertSameJson(swift, back.RootElement, "store");
                Assert.Equal(store, JsonSerializer.Deserialize<ProfileStore>(back.RootElement.GetRawText(), SwiftJson.Options));
                break;
            }
            case "entry":
            {
                var swift = root.GetProperty("entry");
                var entry = JsonSerializer.Deserialize<SessionLogEntry>(swift.GetRawText(), SwiftJson.Options)!;
                using var back = JsonDocument.Parse(JsonSerializer.Serialize(entry, SwiftJson.Options));
                AssertSameJson(swift, back.RootElement, "entry");
                Assert.Equal(Guid.Parse(swift.GetProperty("id").GetString()!), entry.Id);
                var started = swift.GetProperty("started").GetDouble();
                Assert.True(Math.Abs((entry.Started - SwiftDateJsonConverter.ReferenceDate).TotalSeconds - started) < 1e-3);
                break;
            }
            case "history":
                CheckHistory(root);
                break;
            default:
                throw new InvalidDataException($"profiles/{id}.json is an unknown case.");
        }
    }

    /// <summary>Loads the Swift-written history directory and checks entries and pictures; then writes it back with C#.</summary>
    /// <param name="root">The history case.</param>
    private static void CheckHistory(JsonElement root)
    {
        var source = Path.Combine(Dir, root.GetProperty("directory").GetString()!);
        var dir = CopyOf(source);
        var store = new HistoryStore(dir);
        foreach (var (profileKey, entriesKey) in new[] { ("firstProfileID", "firstEntries"), ("secondProfileID", "secondEntries") })
        {
            var profile = Guid.Parse(root.GetProperty(profileKey).GetString()!);
            var expected = root.GetProperty(entriesKey);
            var actual = store.Entries(profile);
            Assert.True(expected.GetArrayLength() > 0);
            Assert.Equal(expected.GetArrayLength(), actual.Count);
            for (int i = 0; i < actual.Count; i++)
            {
                using var back = JsonDocument.Parse(JsonSerializer.Serialize(actual[i], SwiftJson.Options));
                AssertSameJson(expected[i], back.RootElement, $"{entriesKey}[{i}]");
            }
        }
        var pictures = root.GetProperty("pictures");
        Assert.True(pictures.GetArrayLength() > 0);
        foreach (var pic in pictures.EnumerateArray())
        {
            var bytes = pic.GetProperty("bytes").EnumerateArray().Select(b => (byte)b.GetInt32()).ToArray();
            Assert.Equal(bytes, store.Picture(Guid.Parse(pic.GetProperty("id").GetString()!), pic.GetProperty("after").GetBoolean()));
        }

        // A C#-written directory with the same content has the same file names as the Swift one.
        var written = Path.Combine(Path.GetTempPath(), "cb-parity-out-" + Guid.NewGuid());
        var csharp = new HistoryStore(written);
        foreach (var profile in new[] { root.GetProperty("firstProfileID"), root.GetProperty("secondProfileID") })
            foreach (var e in store.Entries(Guid.Parse(profile.GetString()!))) csharp.Save(e with { HasBeforePicture = false, HasAfterPicture = false });
        foreach (var pic in pictures.EnumerateArray())
            csharp.SetPicture(pic.GetProperty("bytes").EnumerateArray().Select(b => (byte)b.GetInt32()).ToArray(),
                Guid.Parse(pic.GetProperty("id").GetString()!), pic.GetProperty("after").GetBoolean());
        Assert.Equal(
            Directory.GetFiles(source).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList(),
            Directory.GetFiles(written).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList());
        Assert.Equal(store.Entries(Guid.Parse(root.GetProperty("secondProfileID").GetString()!)),
            new HistoryStore(written).Entries(Guid.Parse(root.GetProperty("secondProfileID").GetString()!)));
    }
}
