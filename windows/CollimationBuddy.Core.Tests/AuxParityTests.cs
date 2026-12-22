// windows/CollimationBuddy.Core.Tests/AuxParityTests.cs
// Purpose:
//   Compares AuxPacket, AuxParser, AuxDevice and AuxPositions with the results the Swift CelestronAUX
//   code recorded in Parity/mount. Everything is integers and strings, so every comparison is exact.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for the AUX protocol against the Swift fixtures.</summary>
public class AuxParityTests
{
    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string AuxDir = Path.Combine(AppContext.BaseDirectory, "Parity", "mount");

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(AuxDir, "index.json")))
        ?? throw new InvalidDataException("mount/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>The index must list the three cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() => Assert.True(LoadIndex().Count >= 3, "mount/index.json lists fewer than 3 cases.");

    /// <summary>Converts a JSON array of numbers to bytes.</summary>
    /// <param name="e">The array.</param>
    /// <returns>The bytes.</returns>
    private static byte[] Bytes(JsonElement e) => e.EnumerateArray().Select(x => (byte)x.GetInt32()).ToArray();

    /// <summary>Builds a packet from a recorded row.</summary>
    /// <param name="r">The row.</param>
    /// <returns>The packet.</returns>
    private static AuxPacket Packet(JsonElement r) =>
        new((byte)r.GetProperty("source").GetInt32(), (byte)r.GetProperty("destination").GetInt32(),
            (byte)r.GetProperty("command").GetInt32(), Bytes(r.GetProperty("data")));

    /// <summary>Compares one case file with the C# results.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty or of an unknown kind.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AuxDir, id + ".json")));
        var root = doc.RootElement;
        switch (root.GetProperty("kind").GetString())
        {
            case "packets": Packets(root); break;
            case "parser": Parser(root); break;
            case "positions": Positions(root); break;
            default: throw new InvalidDataException($"mount/{id}.json has an unknown kind.");
        }
    }

    /// <summary>Encodings, summaries, device names and constants.</summary>
    /// <param name="root">The case JSON.</param>
    private static void Packets(JsonElement root)
    {
        Assert.Equal(CelestronAux.DefaultHost, root.GetProperty("defaultHost").GetString());
        Assert.Equal((int)CelestronAux.DefaultPort, root.GetProperty("defaultPort").GetInt32());
        var devices = root.GetProperty("devices");
        Assert.Equal(256, devices.GetArrayLength());
        foreach (var d in devices.EnumerateArray())
        {
            var dev = AuxDeviceExtensions.FromByte((byte)d.GetProperty("byte").GetInt32());
            Assert.Equal(d.GetProperty("resolved").GetInt32(), (int)dev);
            Assert.Equal(d.GetProperty("name").GetString(), dev.Name());
        }
        var rows = root.GetProperty("rows");
        Assert.True(rows.GetArrayLength() > 100);
        foreach (var r in rows.EnumerateArray())
        {
            var p = Packet(r);
            Assert.Equal(Bytes(r.GetProperty("bytes")), p.Bytes);
            Assert.Equal(r.GetProperty("summary").GetString(), p.Summary);
        }
    }

    /// <summary>Parser runs.</summary>
    /// <param name="root">The case JSON.</param>
    private static void Parser(JsonElement root)
    {
        var runs = root.GetProperty("runs");
        Assert.True(runs.GetArrayLength() > 10);
        foreach (var run in runs.EnumerateArray())
        {
            string name = run.GetProperty("name").GetString()!;
            var parser = new AuxParser();
            var got = new List<AuxPacket>();
            foreach (var chunk in run.GetProperty("chunks").EnumerateArray()) got.AddRange(parser.Feed(Bytes(chunk)));
            var expected = run.GetProperty("packets").EnumerateArray().Select(Packet).ToList();
            Assert.True(expected.SequenceEqual(got), $"run {name}: expected {expected.Count} packets, got {got.Count}");
            Assert.Equal(run.GetProperty("packets").EnumerateArray().Select(r => r.GetProperty("summary").GetString()),
                got.Select(g => g.Summary));
        }
    }

    /// <summary>Position bytes.</summary>
    /// <param name="root">The case JSON.</param>
    private static void Positions(JsonElement root)
    {
        var rows = root.GetProperty("rows");
        Assert.True(rows.GetArrayLength() > 20);
        foreach (var r in rows.EnumerateArray())
        {
            double f = r.GetProperty("fraction").GetDouble();
            Assert.True(Bytes(r.GetProperty("bytes")).SequenceEqual(AuxPositions.PositionBytes(f)), $"positionBytes({f:R})");
        }
    }
}
