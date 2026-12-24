// windows/CollimationBuddy.Core.Tests/AuxAutomationParityTests.cs
// Purpose:
//   Holds the C# MountCoordinator automation to the Swift one with the fixtures in Parity/mount/search
//   (star search places) and Parity/mount/calibration (scripted calibrations, recenters, searches and
//   slews replayed on the C# SimulatedMount and VirtualMountClock with the same star model: the
//   controller calls must match exactly and in order, times, measurements and calibrations within the
//   parity tolerance, messages exactly).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for the coordinator automation against the Swift fixtures.</summary>
public class AuxAutomationParityTests
{
    /// <summary>The mount fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string AuxDir = Path.Combine(AppContext.BaseDirectory, "Parity", "mount");

    /// <summary>Reads the case ids of a fixture kind.</summary>
    /// <param name="kind">search or calibration.</param>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is malformed.</exception>
    private static List<string> LoadIndex(string kind) =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(AuxDir, kind, "index.json")))
        ?? throw new InvalidDataException($"mount/{kind}/index.json is empty.");

    /// <summary>The search case ids.</summary>
    public static IEnumerable<object[]> SearchIds => LoadIndex("search").Select(id => new object[] { id });

    /// <summary>The calibration case ids.</summary>
    public static IEnumerable<object[]> CalibrationIds => LoadIndex("calibration").Select(id => new object[] { id });

    /// <summary>The search index must list cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void SearchIndexListsTheCases() => Assert.True(LoadIndex("search").Count >= 5, "mount/search/index.json lists fewer than 5 cases.");

    /// <summary>The calibration index must list cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void CalibrationIndexListsTheCases() => Assert.True(LoadIndex("calibration").Count >= 5, "mount/calibration/index.json lists fewer than 5 cases.");

    /// <summary>Asserts two doubles are within the parity tolerance.</summary>
    /// <param name="expected">The Swift value.</param>
    /// <param name="actual">The C# value.</param>
    /// <param name="what">What is compared, for the message.</param>
    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(actual - expected) <= 1e-6 + 1e-9 * Math.Abs(expected), $"{what}: expected {expected:R}, got {actual:R}");

    /// <summary>SearchPlaces gives Swift's places in Swift's order.</summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(SearchIds))]
    public void SearchMatchesSwift(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AuxDir, "search", id + ".json")));
        JsonElement r = doc.RootElement;
        Assert.Equal("search", r.GetProperty("kind").GetString());
        var fix = new StarFix(new Point2(r.GetProperty("offsetX").GetDouble(), r.GetProperty("offsetY").GetDouble()),
            r.GetProperty("width").GetInt32(), r.GetProperty("height").GetInt32());
        IReadOnlyList<Point2> places = MountCoordinator.SearchPlaces(fix, r.GetProperty("step").GetDouble(),
            r.GetProperty("rings").GetInt32(), r.GetProperty("nearEdge").GetBoolean());
        JsonElement expected = r.GetProperty("places");
        Assert.Equal(expected.GetArrayLength(), places.Count);
        int i = 0;
        foreach (JsonElement p in expected.EnumerateArray())
        {
            Near(p[0].GetDouble(), places[i].X, $"{id} place {i} x");
            Near(p[1].GetDouble(), places[i].Y, $"{id} place {i} y");
            i++;
        }
    }

    /// <summary>The star with Swift's test noise (the exporter's <c>AuxStarField</c>).</summary>
    private sealed class Field
    {
        /// <summary>Guards the fields below.</summary>
        private readonly object gate = new();

        /// <summary>The offset without noise.</summary>
        private Point2 position = new(150, -80);

        /// <summary>Counts fixes for the noise.</summary>
        private int step;

        /// <summary>The offset without noise.</summary>
        public Point2 Position
        {
            get { lock (gate) return position; }
        }

        /// <summary>Moves the star.</summary>
        /// <param name="delta">The offset to add.</param>
        public void Move(Point2 delta)
        {
            lock (gate) position += delta;
        }

        /// <summary>The star with noise.</summary>
        /// <returns>The fix in a 960 x 540 frame.</returns>
        public StarFix Fix()
        {
            lock (gate)
            {
                step++;
                var wobble = new Point2(Math.Sin(step * 2.1), Math.Cos(step * 1.3)) * 0.5;
                return new StarFix(position + wobble, 960, 540);
            }
        }

        /// <summary>What the camera sees.</summary>
        /// <returns>The fix, or null outside the frame.</returns>
        public StarFix? VisibleFix()
        {
            Point2 p = Position;
            return Math.Abs(p.X) < 480 && Math.Abs(p.Y) < 270 ? Fix() : null;
        }
    }

    /// <summary>Records every controller call as the exporter's <c>AuxCommandRecorder</c> formats it, with its virtual time.</summary>
    private sealed class Recorder : IMountController
    {
        /// <summary>The real mount.</summary>
        private readonly SimulatedMount inner;

        /// <summary>The clock.</summary>
        private readonly VirtualMountClock clock;

        /// <summary>The calls and times; guarded by itself.</summary>
        private readonly List<(string Call, double Time)> calls = new();

        /// <summary>Wraps a mount.</summary>
        /// <param name="inner">The mount.</param>
        /// <param name="clock">Its clock.</param>
        public Recorder(SimulatedMount inner, VirtualMountClock clock)
        {
            this.inner = inner;
            this.clock = clock;
        }

        /// <summary>The calls so far.</summary>
        public List<(string Call, double Time)> Calls
        {
            get { lock (calls) return calls.ToList(); }
        }

        /// <summary>Records a call.</summary>
        /// <param name="text">The call.</param>
        private void Note(string text)
        {
            lock (calls) calls.Add((text, clock.Now));
        }

        /// <summary>Swift's raw value of an axis.</summary>
        /// <param name="axis">The axis.</param>
        /// <returns>"azimuth" or "altitude".</returns>
        private static string Raw(MountAxis axis) => axis == MountAxis.Azimuth ? "azimuth" : "altitude";

        /// <inheritdoc/>
        public IAsyncEnumerable<MountLogEntry> Log => inner.Log;

        /// <inheritdoc/>
        public IAsyncEnumerable<string> ConnectionLost => inner.ConnectionLost;

        /// <inheritdoc/>
        public Task<string> ConnectAsync(CancellationToken cancellationToken)
        {
            Note("connect");
            return inner.ConnectAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public Task DisconnectAsync()
        {
            Note("disconnect");
            return inner.DisconnectAsync();
        }

        /// <inheritdoc/>
        public Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken)
        {
            Note($"move {Raw(axis)} {(int)direction} {rate}");
            return inner.MoveAsync(axis, direction, rate, cancellationToken);
        }

        /// <inheritdoc/>
        public Task StopAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Note($"stop {Raw(axis)}");
            return inner.StopAsync(axis, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<bool> StopAllAsync()
        {
            Note("stopAll");
            return inner.StopAllAsync();
        }

        /// <inheritdoc/>
        public Task StopTrackingAsync(CancellationToken cancellationToken)
        {
            Note("stopTracking");
            return inner.StopTrackingAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken)
        {
            Note("positions");
            return inner.PositionsAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken)
        {
            Note($"goto {Raw(axis)} {position.ToString("F6", CultureInfo.InvariantCulture)}");
            return inner.GotoAsync(axis, position, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Note($"isSlewDone {Raw(axis)}");
            return inner.IsSlewDoneAsync(axis, cancellationToken);
        }

        /// <inheritdoc/>
        public Task PingAsync(CancellationToken cancellationToken)
        {
            Note("ping");
            return inner.PingAsync(cancellationToken);
        }
    }

    /// <summary>Replays a scripted automation run and compares everything with Swift.</summary>
    /// <param name="id">The case id.</param>
    /// <returns>A task.</returns>
    /// <exception cref="InvalidDataException">When the script has an unknown step.</exception>
    [Theory]
    [MemberData(nameof(CalibrationIds))]
    public async Task CalibrationMatchesSwift(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AuxDir, "calibration", id + ".json")));
        JsonElement r = doc.RootElement;
        Assert.Equal("calibration", r.GetProperty("kind").GetString());
        var clock = new VirtualMountClock();
        var field = new Field();
        double[]? backlash = r.TryGetProperty("backlash", out JsonElement slack) ? slack.EnumerateArray().Select(e => e.GetDouble()).ToArray() : null;
        var mount = new SimulatedMount(d => { field.Move(d); return Task.CompletedTask; },
            altitudeAngle: r.GetProperty("altitudeAngle").GetDouble() * Math.PI / 180, clock: clock, tickInterval: null,
            backlash: backlash is null ? null
                : new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = backlash[0], [MountAxis.Altitude] = backlash[1] });
        var recorder = new Recorder(mount, clock);
        var measurements = new List<(double Time, StarFix? Fix)>();
        var c = new MountCoordinator(
            null,
            async () =>
            {
                await mount.SyncAsync();
                StarFix? fix = field.VisibleFix();
                lock (measurements) measurements.Add((clock.Now, fix));
                return fix;
            },
            () => (1, CameraLens.Wide),
            clock);
        c.Tuning = c.Tuning with { Heartbeat = null };
        c.CompensatesBacklash = backlash is not null;
        var messages = new List<string?>();
        try
        {
            foreach (JsonElement opElement in r.GetProperty("script").EnumerateArray())
            {
                string op = opElement.GetString()!;
                string[] parts = op.Split(' ');
                // The number at a position in the step; position 0 is its name.
                double Arg(int i) => double.Parse(parts[i], CultureInfo.InvariantCulture);
                switch (parts[0])
                {
                    case "connect": await c.ConnectAsync(recorder, true, false); break;
                    case "connect-day": await c.ConnectAsync(recorder, true, true); break;
                    case "disconnect": await c.DisconnectAsync(); break;
                    case "calibrate": await c.Calibrate(); break;
                    case "recenter": await c.Recenter(); break;
                    case "observe":
                        await mount.SyncAsync();
                        await c.Observe(field.VisibleFix());
                        break;
                    case "move": field.Move(new Point2(Arg(1), Arg(2))); break;
                    case "place":
                        await mount.SyncAsync();
                        field.Move(new Point2(Arg(1), Arg(2)) - field.Fix().Offset);
                        break;
                    case "slew":
                        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = Arg(1), [MountAxis.Altitude] = Arg(2) }, parts[3]);
                        break;
                    default: throw new InvalidDataException($"unknown op {op}");
                }
                await MountCoordinatorTests.WaitFor($"{id}: {op}", () => !c.IsAutomating);
                messages.Add(c.State.Message);
            }
        }
        finally
        {
            await c.DisconnectAsync();
        }
        await mount.SyncAsync();

        // Controller calls: exact and in order, at the same virtual times.
        List<(string Call, double Time)> calls = recorder.Calls;
        string[] expectedCalls = r.GetProperty("commands").EnumerateArray().Select(e => e.GetString()!).ToArray();
        double[] expectedTimes = r.GetProperty("commandTimes").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        for (int i = 0; i < Math.Min(expectedCalls.Length, calls.Count); i++)
        {
            Assert.True(expectedCalls[i] == calls[i].Call, $"{id} call {i}: expected '{expectedCalls[i]}', got '{calls[i].Call}'");
            Near(expectedTimes[i], calls[i].Time, $"{id} call {i} time");
        }
        Assert.Equal(expectedCalls.Length, calls.Count);

        // Measurements, step by step.
        JsonElement expectedMeasurements = r.GetProperty("measurements");
        Assert.Equal(expectedMeasurements.GetArrayLength(), measurements.Count);
        int k = 0;
        foreach (JsonElement m in expectedMeasurements.EnumerateArray())
        {
            (double time, StarFix? fix) = measurements[k];
            Near(m.GetProperty("time").GetDouble(), time, $"{id} measurement {k} time");
            bool found = m.TryGetProperty("x", out JsonElement x);
            Assert.True(found == fix.HasValue, $"{id} measurement {k}: found {fix.HasValue}, Swift {found}");
            if (fix is StarFix f)
            {
                Near(x.GetDouble(), f.Offset.X, $"{id} measurement {k} x");
                Near(m.GetProperty("y").GetDouble(), f.Offset.Y, $"{id} measurement {k} y");
            }
            k++;
        }

        // The result.
        Assert.Equal(r.GetProperty("messages").EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString()), messages);
        Assert.Equal(r.GetProperty("isCalibrated").GetBoolean(), c.State.IsCalibrated);
        if (r.TryGetProperty("responses", out JsonElement responses))
        {
            MountCalibration cal = c.Calibration ?? throw new InvalidDataException($"{id}: no calibration");
            Near(responses[0].GetDouble(), cal.Responses[MountAxis.Azimuth].X, $"{id} azimuth x");
            Near(responses[1].GetDouble(), cal.Responses[MountAxis.Azimuth].Y, $"{id} azimuth y");
            Near(responses[2].GetDouble(), cal.Responses[MountAxis.Altitude].X, $"{id} altitude x");
            Near(responses[3].GetDouble(), cal.Responses[MountAxis.Altitude].Y, $"{id} altitude y");
            Assert.Equal(r.GetProperty("rate").GetInt32(), cal.Rate);
            Assert.Equal(r.TryGetProperty("measuredBacklash", out JsonElement measured), cal.Backlash is not null);
            if (cal.Backlash is { } found)
            {
                Assert.Equal(measured.GetArrayLength(), found.Count);
                Near(measured[0].GetDouble(), found[MountAxis.Azimuth], $"{id} azimuth backlash");
                Near(measured[1].GetDouble(), found[MountAxis.Altitude], $"{id} altitude backlash");
            }
        }
        else
        {
            Assert.Null(c.Calibration);
        }
        string[] own = c.Log.Select(e => e.Text)
            .Where(t => t.StartsWith("Found the star", StringComparison.Ordinal) || t.StartsWith("Arrived at", StringComparison.Ordinal)).ToArray();
        Assert.Equal(r.GetProperty("activityLog").EnumerateArray().Select(e => e.GetString()!), own);
        JsonElement star = r.GetProperty("finalStar");
        Near(star[0].GetDouble(), field.Position.X, $"{id} final star x");
        Near(star[1].GetDouble(), field.Position.Y, $"{id} final star y");
    }
}
