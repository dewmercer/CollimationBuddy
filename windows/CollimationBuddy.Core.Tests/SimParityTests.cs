// windows/CollimationBuddy.Core.Tests/SimParityTests.cs
// Purpose:
//   Replays the scripted sessions the Swift SimulatedMount ran (Parity/sim) on the C# SimulatedMount and
//   compares the star offsets, positions, goto flags and log texts after every step.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for <see cref="SimulatedMount"/> against the Swift fixtures.</summary>
public class SimParityTests
{
    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string SimDir = Path.Combine(AppContext.BaseDirectory, "Parity", "sim");

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(SimDir, "index.json")))
        ?? throw new InvalidDataException("sim/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>The index must list at least six scripts, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheScripts() => Assert.True(LoadIndex().Count >= 6, "sim/index.json lists fewer than 6 cases.");

    /// <summary>Asserts two doubles are within the parity tolerance.</summary>
    /// <param name="expected">Swift value.</param>
    /// <param name="actual">C# value.</param>
    /// <param name="what">Context for the failure message.</param>
    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(actual - expected) <= 1e-6 + 1e-9 * Math.Abs(expected), $"{what}: expected {expected:R}, got {actual:R}");

    /// <summary>Replays one script.</summary>
    /// <param name="id">The script id.</param>
    /// <returns>A task.</returns>
    /// <exception cref="InvalidDataException">When the script has an unknown step.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task MatchesSwift(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SimDir, id + ".json")));
        var clock = new VirtualMountClock();
        var total = Point2.Zero;
        int calls = 0;
        double slack = doc.RootElement.TryGetProperty("backlash", out var b) ? b.GetDouble() : 0;
        var mount = new SimulatedMount(p => { total += p; calls++; return Task.CompletedTask; }, clock: clock, tickInterval: null,
            backlash: new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = slack, [MountAxis.Altitude] = slack });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var log = mount.Log.GetAsyncEnumerator(cts.Token);
        var obs = doc.RootElement.GetProperty("observations");
        Assert.True(obs.GetArrayLength() > 3);
        int n = 0;
        foreach (var o in obs.EnumerateArray())
        {
            string at = $"{id} step {n++}";
            var step = o.GetProperty("step");
            string op = step.GetProperty("op").GetString()!;
            MountAxis axis = step.TryGetProperty("axis", out var ax) && ax.GetString() == "altitude" ? MountAxis.Altitude : MountAxis.Azimuth;
            var none = CancellationToken.None;
            switch (op)
            {
                case "connect": await mount.ConnectAsync(none); break;
                case "disconnect": await mount.DisconnectAsync(); break;
                case "move":
                    await mount.MoveAsync(axis, step.GetProperty("direction").GetInt32() == -1 ? MoveDirection.Negative : MoveDirection.Positive,
                        step.GetProperty("rate").GetInt32(), none);
                    break;
                case "stop": await mount.StopAsync(axis, none); break;
                case "stopAll": await mount.StopAllAsync(); break;
                case "goto": await mount.GotoAsync(axis, step.GetProperty("position").GetDouble(), none); break;
                case "advance": clock.Advance(step.GetProperty("value").GetDouble()); break;
                case "sync": await mount.SyncAsync(); break;
                case "setGotoSpeed": mount.SetGotoSpeed(step.GetProperty("value").GetDouble()); break;
                default: throw new InvalidDataException($"{at}: unknown op {op}");
            }
            var expectedLog = o.GetProperty("log").EnumerateArray().Select(e => e.GetString()!).ToList();
            // The new log lines of this step, compared per step.
            var gotLog = new List<string>();
            for (int k = 0; k < expectedLog.Count; k++)
            {
                Assert.True(await log.MoveNextAsync(), $"{at}: log ended early");
                gotLog.Add(log.Current.Text);
            }
            Assert.Equal(expectedLog, gotLog);
            Near(o.GetProperty("starX").GetDouble(), total.X, at + " starX");
            Near(o.GetProperty("starY").GetDouble(), total.Y, at + " starY");
            Assert.Equal(o.GetProperty("calls").GetInt32(), calls);
            if (o.TryGetProperty("positions", out var pos))
            {
                var p = await mount.PositionsAsync(none);
                Near(pos[0].GetDouble(), p[MountAxis.Azimuth], at + " az");
                Near(pos[1].GetDouble(), p[MountAxis.Altitude], at + " alt");
                var done = o.GetProperty("slewDone");
                Assert.Equal(done[0].GetBoolean(), await mount.IsSlewDoneAsync(MountAxis.Azimuth, none));
                Assert.Equal(done[1].GetBoolean(), await mount.IsSlewDoneAsync(MountAxis.Altitude, none));
            }
        }
    }
}
