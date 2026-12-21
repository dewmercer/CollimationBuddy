// windows/CollimationBuddy.Core.Tests/MountCoordinatorTests.cs
// Purpose:
//   Tests for the connection and jogging half of MountCoordinator, ported from Swift's
//   MountAutomationTests (MountTests.swift) plus the review-focus cases: a controller that throws on
//   everything, failed connects, drops during a reconnect, the generation guard, jog stops that must
//   reach the mount, the threading contract and concurrent callers. Everything runs on a
//   VirtualMountClock with a SimulatedMount that has no ticker.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Diagnostics;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="MountCoordinator"/> (connection, reconnection, heartbeat, jogging, calibration state).</summary>
public class MountCoordinatorTests
{
    /// <summary>The longest a <see cref="WaitFor"/> waits in real time before failing the test.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A usable calibration matching the simulated mount at rate 3, zoom 1, wide lens (Swift's test values).</summary>
    private static MountCalibration TestCalibration() =>
        new(new Dictionary<MountAxis, Point2> { [MountAxis.Azimuth] = new(-28, -10), [MountAxis.Altitude] = new(-12, 27) }, 3, 1, CameraLens.Wide);

    /// <summary>
    /// Waits until <paramref name="condition"/> holds (Swift's <c>Rig.wait</c>): checks, then advances the
    /// virtual clock by <paramref name="step"/> and yields for a real millisecond so scheduler continuations
    /// run. This helper is the only place the tests wait in real time.
    /// </summary>
    /// <param name="what">What is awaited, for the failure message.</param>
    /// <param name="condition">The condition; evaluated on the test thread.</param>
    /// <param name="clock">The clock to advance, or null to leave virtual time alone.</param>
    /// <param name="step">Virtual seconds per step; 0 or more.</param>
    /// <returns>A task that completes once the condition holds.</returns>
    internal static async Task WaitFor(string what, Func<bool> condition, VirtualMountClock? clock = null, double step = 0.01)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > Patience) Assert.Fail($"Timed out waiting for {what}");
            clock?.Advance(step);
            await Task.Delay(1);
        }
    }

    /// <summary>Lets background work run for a while (for "nothing more happens" checks), advancing virtual time.</summary>
    /// <param name="clock">The clock to advance, or null.</param>
    /// <param name="rounds">How many 1 ms real yields; 1 or more.</param>
    /// <returns>A task that completes after the rounds.</returns>
    private static async Task Settle(VirtualMountClock? clock, int rounds = 50)
    {
        for (int i = 0; i < rounds; i++)
        {
            clock?.Advance(0.05);
            await Task.Delay(1);
        }
    }

    /// <summary>Where the simulated mount has put the star, with a little deterministic "seeing" noise (Swift's <c>StarField</c>).</summary>
    internal sealed class StarField
    {
        /// <summary>Guards the fields below.</summary>
        private readonly object gate = new();

        /// <summary>The star offset from the frame center, image pixels.</summary>
        private Point2 position;

        /// <summary>Counts fixes for the noise.</summary>
        private int step;

        /// <summary>Creates a field.</summary>
        /// <param name="start">The star's starting offset.</param>
        public StarField(Point2 start) => position = start;

        /// <summary>The star offset without noise.</summary>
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

        /// <summary>Where the star is, seen or not, with noise.</summary>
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

        /// <summary>What the camera sees: nothing when the star is outside the frame.</summary>
        /// <returns>The fix, or null.</returns>
        public StarFix? VisibleFix()
        {
            Point2 p = Position;
            return Math.Abs(p.X) < 480 && Math.Abs(p.Y) < 270 ? Fix() : null;
        }
    }

    /// <summary>
    /// A controller wrapper that records every call (in order, and counts by name) and has hooks for
    /// failing moves, gating a connect and running code inside a stop-all.
    /// </summary>
    internal sealed class RecordingController : IMountController
    {
        /// <summary>The real controller.</summary>
        private readonly IMountController inner;

        /// <summary>Call counts by name; "Name:done" counts successful completions.</summary>
        private readonly ConcurrentDictionary<string, int> counts = new();

        /// <summary>Every call name in order.</summary>
        private readonly List<string> order = new();

        /// <summary>When set, the next connect waits for it (a result proceeds, an exception fails).</summary>
        private TaskCompletionSource? connectGate;

        /// <summary>Wraps a controller.</summary>
        /// <param name="inner">The controller.</param>
        public RecordingController(IMountController inner) => this.inner = inner;

        /// <summary>When true, MoveAsync throws (the mount refused the move).</summary>
        public volatile bool FailMoves;

        /// <summary>When true, StopAsync throws.</summary>
        public volatile bool FailStops;

        /// <summary>When true, StopTrackingAsync throws a timeout.</summary>
        public volatile bool FailStopTracking;

        /// <summary>When true, PositionsAsync throws a timeout.</summary>
        public volatile bool FailPositions;

        /// <summary>Runs (and is awaited) at the start of every StopAllAsync, before the real one; null for none.</summary>
        public Func<Task>? OnStopAll { get; set; }

        /// <summary>Completes when a gated connect has started waiting.</summary>
        public TaskCompletionSource ConnectEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Makes the next connect wait for the returned gate.</summary>
        /// <returns>The gate: SetResult lets the connect go on, SetException fails it.</returns>
        public TaskCompletionSource ArmConnectGate()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref connectGate, gate);
            return gate;
        }

        /// <summary>How many times a call was made.</summary>
        /// <param name="name">The method name, e.g. "StopAllAsync", or "StopAsync:done" for completions.</param>
        /// <returns>The count.</returns>
        public int Calls(string name) => counts.TryGetValue(name, out int n) ? n : 0;

        /// <summary>The call names in order.</summary>
        public IReadOnlyList<string> Order
        {
            get { lock (order) return order.ToArray(); }
        }

        /// <summary>Records a call.</summary>
        /// <param name="name">The name.</param>
        private void Note(string name)
        {
            counts.AddOrUpdate(name, 1, (_, n) => n + 1);
            lock (order) order.Add(name);
        }

        /// <inheritdoc/>
        public IAsyncEnumerable<MountLogEntry> Log => inner.Log;

        /// <inheritdoc/>
        public IAsyncEnumerable<string> ConnectionLost => inner.ConnectionLost;

        /// <inheritdoc/>
        public async Task<string> ConnectAsync(CancellationToken cancellationToken)
        {
            Note("ConnectAsync");
            TaskCompletionSource? gate = Interlocked.Exchange(ref connectGate, null);
            if (gate is not null)
            {
                ConnectEntered.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }
            string description = await inner.ConnectAsync(cancellationToken).ConfigureAwait(false);
            Note("ConnectAsync:done");
            return description;
        }

        /// <inheritdoc/>
        public async Task DisconnectAsync()
        {
            Note("DisconnectAsync");
            await inner.DisconnectAsync().ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken)
        {
            Note("MoveAsync");
            if (FailMoves) throw new InvalidOperationException("The motor refused to move.");
            await inner.MoveAsync(axis, direction, rate, cancellationToken).ConfigureAwait(false);
            Note("MoveAsync:done");
        }

        /// <inheritdoc/>
        public async Task StopAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Note("StopAsync");
            if (cancellationToken.CanBeCanceled) Note("StopAsync:cancellable");
            if (FailStops) throw new InvalidOperationException("The stop failed.");
            await inner.StopAsync(axis, cancellationToken).ConfigureAwait(false);
            Note("StopAsync:done");
        }

        /// <inheritdoc/>
        public async Task StopAllAsync()
        {
            Note("StopAllAsync");
            Func<Task>? hook = OnStopAll;
            if (hook is not null) await hook().ConfigureAwait(false);
            await inner.StopAllAsync().ConfigureAwait(false);
            Note("StopAllAsync:done");
        }

        /// <inheritdoc/>
        public async Task StopTrackingAsync(CancellationToken cancellationToken)
        {
            Note("StopTrackingAsync");
            if (FailStopTracking) throw MountException.Timeout("tracking");
            await inner.StopTrackingAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken)
        {
            Note("PositionsAsync");
            if (FailPositions) return Task.FromException<IReadOnlyDictionary<MountAxis, double>>(MountException.Timeout("position"));
            return inner.PositionsAsync(cancellationToken);
        }

        /// <inheritdoc/>
        public Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken)
        {
            Note("GotoAsync");
            return inner.GotoAsync(axis, position, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Note("IsSlewDoneAsync");
            return inner.IsSlewDoneAsync(axis, cancellationToken);
        }

        /// <inheritdoc/>
        public Task PingAsync(CancellationToken cancellationToken)
        {
            Note("PingAsync");
            return inner.PingAsync(cancellationToken);
        }
    }

    /// <summary>A controller that throws on every call, even the ones documented never to throw.</summary>
    internal sealed class ThrowingController : IMountController
    {
        /// <summary>The message of every exception thrown.</summary>
        public const string Text = "The mount exploded.";

        /// <summary>Counts DisconnectAsync calls.</summary>
        public int Disconnects;

        /// <summary>Counts StopAllAsync calls.</summary>
        public int StopAlls;

        /// <summary>Counts StopAsync calls.</summary>
        public int Stops;

        /// <summary>The exception thrown.</summary>
        /// <returns>A new exception.</returns>
        private static InvalidOperationException Boom() => new(Text);

        /// <inheritdoc/>
        public IAsyncEnumerable<MountLogEntry> Log => throw Boom();

        /// <inheritdoc/>
        public IAsyncEnumerable<string> ConnectionLost => throw Boom();

        /// <inheritdoc/>
        public Task<string> ConnectAsync(CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task DisconnectAsync()
        {
            Interlocked.Increment(ref Disconnects);
            throw Boom();
        }

        /// <inheritdoc/>
        public Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task StopAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Stops);
            return Task.FromException(Boom());
        }

        /// <inheritdoc/>
        public Task StopAllAsync()
        {
            Interlocked.Increment(ref StopAlls);
            return Task.FromException(Boom());
        }

        /// <inheritdoc/>
        public Task StopTrackingAsync(CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken) => throw Boom();

        /// <inheritdoc/>
        public Task PingAsync(CancellationToken cancellationToken) => throw Boom();
    }

    /// <summary>The coordinator on a simulated mount and star field in virtual time (Swift's <c>Rig</c>).</summary>
    internal sealed class Rig
    {
        /// <summary>Creates the rig.</summary>
        /// <param name="heartbeat">Heartbeat interval in seconds, or null for none (Swift's default for the rig).</param>
        /// <param name="scheduler">The coordinator's scheduler, or null for its own.</param>
        public Rig(double? heartbeat = null, TaskScheduler? scheduler = null)
        {
            Field = new StarField(new Point2(150, -80));
            StarField field = Field;
            Mount = new SimulatedMount(delta => { field.Move(delta); return Task.CompletedTask; }, clock: Clock, tickInterval: null);
            Controller = new RecordingController(Mount);
            SimulatedMount mount = Mount;
            Coordinator = new MountCoordinator(
                calibration: null,
                measureStar: async () =>
                {
                    await mount.SyncAsync();
                    return field.VisibleFix();
                },
                optics: () => (1, CameraLens.Wide),
                clock: Clock,
                scheduler: scheduler);
            Coordinator.Tuning = Coordinator.Tuning with { Heartbeat = heartbeat };
        }

        /// <summary>The virtual clock.</summary>
        public VirtualMountClock Clock { get; } = new();

        /// <summary>The star.</summary>
        public StarField Field { get; }

        /// <summary>The simulated mount.</summary>
        public SimulatedMount Mount { get; }

        /// <summary>The recording wrapper around <see cref="Mount"/>, given to the coordinator.</summary>
        public RecordingController Controller { get; }

        /// <summary>The coordinator under test.</summary>
        public MountCoordinator Coordinator { get; }

        /// <summary>Where the star is, seen or not (for checking results).</summary>
        /// <returns>The fix.</returns>
        public async Task<StarFix> Measure()
        {
            await Mount.SyncAsync();
            return Field.Fix();
        }

        /// <summary>Counts coordinator log lines with exactly this text.</summary>
        /// <param name="text">The text.</param>
        /// <returns>The count.</returns>
        public int LogCount(string text) => Coordinator.Log.Count(e => e.Text == text);

        /// <summary>Counts coordinator log lines starting with this text.</summary>
        /// <param name="prefix">The prefix.</param>
        /// <returns>The count.</returns>
        public int LogPrefixCount(string prefix) => Coordinator.Log.Count(e => e.Text.StartsWith(prefix, StringComparison.Ordinal));

        /// <summary>Connects the coordinator to the recording controller.</summary>
        /// <param name="stopTracking">Day mode: turn tracking off.</param>
        /// <returns>A task.</returns>
        public Task Connect(bool stopTracking = false) => Coordinator.ConnectAsync(Controller, simulated: true, stopTracking: stopTracking);
    }

    // ---------------------------------------------------------------- StarFix and Tuning

    /// <summary>StarFix's derived values as Swift computes them.</summary>
    [Fact]
    public void StarFixMinDimensionAndEdgeFraction()
    {
        var fix = new StarFix(new Point2(-240, 54), 960, 540);
        Assert.Equal(540, fix.MinDimension);
        Assert.Equal(0.5, fix.EdgeFraction, 12);
        Assert.Equal(1.0, new StarFix(new Point2(10, 270), 960, 540).EdgeFraction, 12);
        Assert.Equal(0.0, new StarFix(Point2.Zero, 960, 540).EdgeFraction);
    }

    /// <summary>The tuning defaults are Swift's.</summary>
    [Fact]
    public void TuningDefaultsMatchSwift()
    {
        var t = new MountCoordinator.TuningOptions();
        Assert.Equal(0.5, t.Settle);
        Assert.Equal(0.75, t.JogTimeout);
        Assert.Equal(3, t.CalibrationRate);
        Assert.Equal(0.12, t.CalibrationMove);
        Assert.Equal(0.04, t.CenteredTolerance);
        Assert.Equal(0.12, t.DriftThreshold);
        Assert.Equal(1.5, t.DriftHold);
        Assert.Equal(10, t.MaxIterations);
        Assert.Equal(0.5, t.SearchEdge);
        Assert.Equal(3.0, t.SearchAfter);
        Assert.Equal(0.6, t.SearchStep);
        Assert.Equal(2, t.SearchRings);
        Assert.Equal(180, t.SlewTimeout);
        Assert.Equal(3, t.Heartbeat);
        Assert.Equal(2, t.MissedHeartbeats);
        Assert.Equal(new double[] { 1, 2, 4, 8, 10 }, t.ReconnectDelays);
        Assert.Equal(300, t.ReconnectFor);
    }

    /// <summary>Tuning copies its delays, so changing the caller's array changes nothing (Swift copies the struct).</summary>
    [Fact]
    public void TuningCopiesTheDelays()
    {
        double[] delays = { 5, 6 };
        var t = new MountCoordinator.TuningOptions { ReconnectDelays = delays };
        delays[0] = 99;
        Assert.Equal(new double[] { 5, 6 }, t.ReconnectDelays);
        Assert.Throws<ArgumentNullException>(() => new MountCoordinator.TuningOptions { ReconnectDelays = null! });
    }

    // ---------------------------------------------------------------- Ported Swift tests

    /// <summary>Port of Swift <c>setCalibrationReplacesAndRefreshes</c>.</summary>
    [Fact]
    public async Task SetCalibrationReplacesAndRefreshes()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        int changes = 0;
        c.OnChange += () => Interlocked.Increment(ref changes);
        MountCalibration cal = TestCalibration();
        await c.SetKeepCentered(true);
        await c.SetCalibration(cal);
        Assert.False(c.State.KeepCentered, "A new telescope's mount must not start moving by itself");
        Assert.Equal(cal, c.Calibration);
        Assert.True(c.State.IsCalibrated);
        Assert.True(Volatile.Read(ref changes) >= 1);
        int before = Volatile.Read(ref changes);
        await c.SetCalibration(null);
        Assert.Null(c.Calibration);
        Assert.False(c.State.IsCalibrated);
        Assert.True(Volatile.Read(ref changes) > before);
    }

    /// <summary>
    /// Port of the jog parts of Swift <c>calibratesRecentersAndJogs</c> (calibration itself is Task 6, so the
    /// calibration is set): a jog that is never refreshed moves the star the way asked, then the dead-man
    /// timer stops it, and later virtual time moves nothing.
    /// </summary>
    [Fact]
    public async Task AJogThatIsNotRefreshedMovesThenStopsByItself()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        Assert.True(c.State.Connection.IsConnected);
        await c.SetCalibration(TestCalibration());

        StarFix before = await rig.Measure();
        await c.Jog(JogDirection.Right);
        await WaitFor("the jog to time out", () => c.State.Activity.Kind == MountActivityKind.Idle && rig.Controller.Calls("StopAsync:done") >= 1, rig.Clock);
        StarFix after = await rig.Measure();
        Point2 moved = after.Offset - before.Offset;
        Assert.True(moved.X > 15 && Math.Abs(moved.Y) < moved.X * 0.4, $"{moved}");
        rig.Clock.Advance(5);
        Assert.True(((await rig.Measure()).Offset - after.Offset).Length < 2, "Stopped");
        Assert.Equal(0, rig.Controller.Calls("StopAsync:cancellable"));
        await c.DisconnectAsync();
    }

    /// <summary>Port of Swift <c>reconnectsAfterADrop</c> (with the calibration set instead of calibrated).</summary>
    [Fact]
    public async Task ReconnectsAfterADrop()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect(stopTracking: true);
        await c.SetCalibration(TestCalibration());
        await c.SetKeepCentered(true);

        rig.Mount.FailNextConnects(2);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("reconnection", () => c.State.Message == "Reconnected to the mount." && rig.LogCount("Tracking off") == 2, rig.Clock);
        Assert.Contains(c.Log, e => e.Text.StartsWith("Connection lost", StringComparison.Ordinal));
        Assert.True(c.State.Connection.IsConnected);
        Assert.True(c.State.KeepCentered, "Keep centered is restored");
        Assert.Equal("Reconnected to the mount.", c.State.Message);
        Assert.Equal(2, rig.LogCount("Tracking off"));
        Assert.Contains(c.Log, e => e.Text.StartsWith("Reconnected after 3 attempts", StringComparison.Ordinal));
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>
    /// Port of Swift <c>aReconnectFollowsTheCurrentObservingMode</c>. The "current observing mode" is the last
    /// <c>SetTrackingAsync</c> call (false = day mode). The Swift test is flaky because it switches mode while
    /// the first reconnect may still be running and counts asynchronous log lines; this port waits for each
    /// reconnect to finish (its final message) and counts the StopTracking calls themselves.
    /// </summary>
    [Fact]
    public async Task AReconnectFollowsTheCurrentObservingMode()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        int TrackingOff() => rig.Controller.Calls("StopTrackingAsync");
        int Reconnects() => rig.LogPrefixCount("Reconnected after");
        // Connected in day mode, then switched to night: a reconnect must leave tracking alone.
        await rig.Connect(stopTracking: true);
        Assert.Equal(1, TrackingOff());
        await c.SetTrackingAsync(true);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the first reconnect", () => Reconnects() == 1 && c.State.Message == "Reconnected to the mount.", rig.Clock);
        Assert.Equal(1, TrackingOff());
        // Back to day mode: tracking goes off now and again after the next reconnect.
        await c.SetTrackingAsync(false);
        Assert.Equal(2, TrackingOff());
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the second reconnect", () => Reconnects() == 2 && c.State.Message == "Reconnected to the mount.", rig.Clock);
        Assert.Equal(3, TrackingOff());
        // The mount's own log lines agree once they arrive.
        await WaitFor("the mount's log lines", () => rig.LogCount("Tracking off") == 3, rig.Clock);
        await Settle(rig.Clock);
        Assert.Equal(3, rig.LogCount("Tracking off"));
        Assert.Equal(3, TrackingOff());
        await c.DisconnectAsync();
    }

    /// <summary>Port of Swift <c>givesUpReconnectingEventually</c>.</summary>
    [Fact]
    public async Task GivesUpReconnectingEventually()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 30 };
        await rig.Connect();
        rig.Mount.FailNextConnects(1000);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("giving up", () => c.State.Connection.Kind == MountConnectionKind.Failed, rig.Clock);
        Assert.Equal("Lost the connection (Simulated connection loss) and could not reconnect.", c.State.Connection.Text);
        Assert.True(rig.Clock.Now >= 30);
        // The user can connect again afterwards.
        rig.Mount.FailNextConnects(0);
        await rig.Connect();
        Assert.True(c.State.Connection.IsConnected);
        await c.DisconnectAsync();
    }

    /// <summary>Port of Swift <c>heartbeatNoticesASilentDrop</c>.</summary>
    [Fact]
    public async Task HeartbeatNoticesASilentDrop()
    {
        var rig = new Rig(heartbeat: 3);
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e9 };
        await rig.Connect();
        rig.Mount.SetAnswering(false); // WiFi gone without the socket closing
        await WaitFor("the heartbeat to notice", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting, rig.Clock);
        Assert.Contains(c.Log, e => e.Text == "Connection lost: SkyPortal stopped answering. Reconnecting\u2026");
        rig.Mount.SetAnswering(true);
        await WaitFor("reconnection", () => c.State.Connection.IsConnected, rig.Clock);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>The heartbeat pings while connected and stops at disconnect.</summary>
    [Fact]
    public async Task HeartbeatStopsAtDisconnect()
    {
        var rig = new Rig(heartbeat: 3);
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await WaitFor("a ping", () => rig.Controller.Calls("PingAsync") >= 2, rig.Clock);
        await c.DisconnectAsync();
        int pings = rig.Controller.Calls("PingAsync");
        await Settle(rig.Clock);
        Assert.Equal(pings, rig.Controller.Calls("PingAsync"));
    }

    // ---------------------------------------------------------------- Review focus: connection

    /// <summary>A controller that throws on every call: connect fails with its message, nothing escapes, and it is disconnected.</summary>
    [Fact]
    public async Task AControllerThatThrowsOnEverythingFailsCleanly()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        var bad = new ThrowingController();
        await c.ConnectAsync(bad, simulated: false, stopTracking: true);
        Assert.Equal(MountConnection.Failed(ThrowingController.Text), c.State.Connection);
        Assert.Equal(1, Volatile.Read(ref bad.Disconnects));
        Assert.False(c.State.IsSimulated);
        // Everything else is harmless with no controller left.
        await c.Jog(JogDirection.Up);
        await c.SetJogRate(5);
        await c.Stop();
        await c.ProbeAsync();
        await c.SetTrackingAsync(false);
        await c.DisconnectAsync();
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Equal(5, c.State.JogRate);
        await Settle(rig.Clock, 10);
    }

    /// <summary>A controller whose every call throws after a connect that worked: commands, stops, probe and disconnect never throw out.</summary>
    [Fact]
    public async Task ThrowingCommandsAfterConnectSetTheMessage()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailMoves = true;
        await c.Jog(JogDirection.Left);
        await WaitFor("the move error", () => c.State.Message == "The motor refused to move.", rig.Clock);
        await c.Stop();
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>A connect that fails leaves state Failed with the error text, the controller disconnected and no tasks running.</summary>
    [Fact]
    public async Task AFailedConnectDisconnectsTheController()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        rig.Mount.FailNextConnects(1);
        await rig.Connect(stopTracking: true);
        Assert.Equal(MountConnection.Failed("Could not connect to SkyPortal: simulated failure"), c.State.Connection);
        Assert.Equal(1, rig.Controller.Calls("DisconnectAsync"));
        Assert.Equal(0, rig.Controller.Calls("StopTrackingAsync"));
        // Not connected: a jog does nothing.
        await c.Jog(JogDirection.Right);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Equal(0, rig.Controller.Calls("MoveAsync"));
        await Settle(rig.Clock, 10);
        Assert.Equal(1, rig.Controller.Calls("ConnectAsync"));
    }

    /// <summary>
    /// A drop during the reconnect itself (between its connect and its stop-all) is handled by the newer
    /// reconnect; the stale one must not turn tracking off or set the message.
    /// </summary>
    [Fact]
    public async Task ADropDuringTheReconnectIsHandledByTheNewerReconnect()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect(stopTracking: true);
        Assert.Equal(1, rig.Controller.Calls("StopTrackingAsync"));
        int fired = 0;
        rig.Controller.OnStopAll = () => Interlocked.Exchange(ref fired, 1) != 0 ? Task.CompletedTask : DropAgainAndWait(rig);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("both reconnects", () => rig.LogPrefixCount("Reconnected after") == 2 && c.State.Message == "Reconnected to the mount.", rig.Clock);
        Assert.Equal(1, Volatile.Read(ref fired));
        Assert.Equal(2, rig.LogPrefixCount("Connection lost"));
        Assert.True(c.State.Connection.IsConnected);
        await Settle(rig.Clock);
        // Once at connect, once by the newer reconnect; the stale reconnect stopped at its guard.
        Assert.Equal(2, rig.Controller.Calls("StopTrackingAsync"));
        await c.DisconnectAsync();
    }

    /// <summary>
    /// Inside a reconnect's stop-all: drops the connection again and waits (off the scheduler, so the coordinator
    /// can handle it) until the coordinator has logged the newer drop.
    /// </summary>
    /// <param name="rig">The rig.</param>
    /// <returns>A task that completes once the second drop is logged (or after the patience runs out).</returns>
    private static async Task DropAgainAndWait(Rig rig)
    {
        await rig.Mount.SimulateConnectionLossAsync().ConfigureAwait(false);
        var watch = Stopwatch.StartNew();
        while (rig.LogPrefixCount("Connection lost") < 2 && watch.Elapsed < Patience)
            await Task.Delay(1).ConfigureAwait(false);
    }

    /// <summary>The generation guard: a reconnect still in its connect when the user disconnects must not resurrect the state.</summary>
    /// <param name="succeed">Whether the stale connect then succeeds or fails.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStaleReconnectDoesNotResurrectStateAfterDisconnect(bool succeed)
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        TaskCompletionSource gate = rig.Controller.ArmConnectGate();
        await rig.Mount.SimulateConnectionLossAsync();
        await rig.Controller.ConnectEntered.Task.WaitAsync(Patience);
        Assert.Equal(MountConnectionKind.Reconnecting, c.State.Connection.Kind);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        if (succeed) gate.SetResult();
        else gate.SetException(MountException.Timeout("version"));
        await Settle(rig.Clock);
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        Assert.Equal(0, rig.LogPrefixCount("Reconnected after"));
        Assert.Equal(2, rig.Controller.Calls("ConnectAsync"));
    }

    /// <summary>The generation guard: a reconnect still in its connect when a newer connect (same controller) wins must not touch the state.</summary>
    /// <param name="succeed">Whether the stale connect then succeeds or fails.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStaleReconnectDoesNotResurrectStateAfterANewerConnect(bool succeed)
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        TaskCompletionSource gate = rig.Controller.ArmConnectGate();
        await rig.Mount.SimulateConnectionLossAsync();
        await rig.Controller.ConnectEntered.Task.WaitAsync(Patience);
        await rig.Connect(stopTracking: true);
        Assert.True(c.State.Connection.IsConnected);
        string? message = c.State.Message;
        if (succeed) gate.SetResult();
        else gate.SetException(MountException.Timeout("version"));
        await Settle(rig.Clock);
        Assert.True(c.State.Connection.IsConnected, $"{c.State.Connection}");
        Assert.Equal(message, c.State.Message);
        Assert.Equal(0, rig.LogPrefixCount("Reconnected after"));
        Assert.Equal(3, rig.Controller.Calls("ConnectAsync"));
        await c.DisconnectAsync();
    }

    /// <summary>Disconnecting while the reconnect is retrying stops it for good.</summary>
    [Fact]
    public async Task DisconnectWhileReconnectingStopsTheReconnect()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e12 };
        await rig.Connect();
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("a few attempts", () => rig.Controller.Calls("ConnectAsync") >= 4, rig.Clock);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        int attempts = rig.Controller.Calls("ConnectAsync");
        await Settle(rig.Clock);
        Assert.Equal(attempts, rig.Controller.Calls("ConnectAsync"));
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>Connecting twice (in a row and at the same time) ends connected once, and the log is read by one reader.</summary>
    [Fact]
    public async Task ConnectingTwiceUsesTheSecondConnection()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await rig.Connect(stopTracking: true);
        Assert.True(c.State.Connection.IsConnected);
        Assert.Equal(1, rig.Controller.Calls("DisconnectAsync"));
        // At the same time with a mount that answers at once: they simply run one after the other.
        await Task.WhenAll(rig.Connect(), rig.Connect());
        Assert.True(c.State.Connection.IsConnected);
        int connects = rig.Controller.Calls("ConnectAsync:done");
        Assert.InRange(connects, 3, 4);
        Assert.Equal(connects - 1, rig.Controller.Calls("DisconnectAsync"));
        // While the old connection is still stopping: the later call wins and the earlier one gives way.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int stopAlls = rig.Controller.Calls("StopAllAsync");
        rig.Controller.OnStopAll = () => release.Task;
        Task first = rig.Connect();
        Task second = rig.Connect(stopTracking: true);
        await WaitFor("the old connection to start stopping", () => rig.Controller.Calls("StopAllAsync") == stopAlls + 1);
        // The scheduler is FIFO: once this no-op ran, the second connect has started too.
        await Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, c.Scheduler);
        rig.Controller.OnStopAll = null;
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Patience);
        Assert.True(c.State.Connection.IsConnected);
        Assert.True(connects + 1 == rig.Controller.Calls("ConnectAsync:done"), string.Join(",", rig.Controller.Order));
        Assert.Equal(connects, rig.Controller.Calls("DisconnectAsync"));
        Assert.Equal(2, rig.Controller.Calls("StopTrackingAsync"));
        // Every mount log line reaches the coordinator log exactly once.
        await WaitFor("the mount's log lines", () => rig.LogCount("Simulated mount connected") == connects + 1, rig.Clock);
        await Settle(rig.Clock, 10);
        Assert.Equal(connects + 1, rig.LogCount("Simulated mount connected"));
        Assert.Equal(2, rig.LogCount("Tracking off"));
        await c.DisconnectAsync();
    }

    /// <summary>Disconnecting twice is harmless; the second one does nothing.</summary>
    [Fact]
    public async Task DisconnectingTwiceIsHarmless()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await Task.WhenAll(c.DisconnectAsync(), c.DisconnectAsync());
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
        Assert.Equal(1, rig.Controller.Calls("DisconnectAsync"));
        Assert.Equal(1, rig.Controller.Calls("StopAllAsync"));
    }

    /// <summary>Disconnecting with no controller ever connected only resets the activity flags.</summary>
    [Fact]
    public async Task CommandsWithoutAControllerDoNothing()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await c.Jog(JogDirection.Down);
        await c.Jog(null);
        await c.Stop();
        await c.ProbeAsync();
        await c.SetTrackingAsync(false);
        await c.DisconnectAsync();
        Assert.Equal(new MountState(), c.State);
        Assert.Empty(c.Log);
        Assert.False(c.IsAutomating);
        Assert.False(c.CanRecenter);
        await Assert.ThrowsAsync<ArgumentNullException>(() => c.ConnectAsync(null!, false, false));
    }

    /// <summary>SetTrackingAsync follows the wish while disconnected and turns tracking off when connected (day mode).</summary>
    [Fact]
    public async Task SetTrackingTurnsTrackingOffOnlyForDayMode()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.SetTrackingAsync(true);
        Assert.Equal(0, rig.Controller.Calls("StopTrackingAsync"));
        await c.SetTrackingAsync(false);
        Assert.Equal(1, rig.Controller.Calls("StopTrackingAsync"));
        Assert.Equal("Tracking off for the artificial star. If the scope still drifts, turn tracking off on the hand control.", c.State.Message);
        await c.DisconnectAsync();
        // Disconnected: the wish is kept but nothing is sent.
        await c.SetTrackingAsync(false);
        Assert.Equal(1, rig.Controller.Calls("StopTrackingAsync"));
    }

    /// <summary>A failing StopTracking sets Swift's message.</summary>
    [Fact]
    public async Task AFailingStopTrackingSetsTheMessage()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailStopTracking = true;
        await c.SetTrackingAsync(false);
        Assert.Equal("Could not turn tracking off: The mount did not answer (tracking).", c.State.Message);
        await c.DisconnectAsync();
    }

    /// <summary>Probe logs the positions in Swift's order (raw values sorted: altitude before azimuth) and logs an error on failure.</summary>
    [Fact]
    public async Task ProbeLogsThePositions()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.ProbeAsync();
        MountLogEntry line = c.Log.Single(e => e.Text.StartsWith("Position:", StringComparison.Ordinal));
        Assert.Equal("Position: ALT 0.0000\u00b0, AZ 0.0000\u00b0", line.Text);
        Assert.Equal(MountLogEntry.LineKind.Info, line.Kind);
        rig.Controller.FailPositions = true;
        await c.ProbeAsync();
        MountLogEntry error = c.Log[^1];
        Assert.Equal("The mount did not answer (position).", error.Text);
        Assert.Equal(MountLogEntry.LineKind.Error, error.Kind);
        await c.DisconnectAsync();
    }

    // ---------------------------------------------------------------- Review focus: jogging

    /// <summary>A failed move does not lose the stop: Stop still sends Stop and StopAll.</summary>
    [Fact]
    public async Task AJogStopReachesTheMountWhenTheMoveFailed()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailMoves = true;
        await c.Jog(JogDirection.Right);
        await WaitFor("the failed move", () => rig.Controller.Calls("MoveAsync") == 1 && c.State.Message == "The motor refused to move.", rig.Clock);
        await c.Stop();
        await WaitFor("the stops", () => rig.Controller.Calls("StopAsync:done") == 1 && rig.Controller.Calls("StopAllAsync:done") >= 1, rig.Clock);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await c.DisconnectAsync();
    }

    /// <summary>The dead-man timer sends the stop even when the move failed.</summary>
    [Fact]
    public async Task TheDeadManStopReachesTheMountWhenTheMoveFailed()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailMoves = true;
        await c.Jog(JogDirection.Up);
        await WaitFor("the dead-man stop", () => rig.Controller.Calls("StopAsync:done") == 1, rig.Clock);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await c.DisconnectAsync();
    }

    /// <summary>A stop that fails sets the message and is followed by a stop-all (a stop must not be lost).</summary>
    [Fact]
    public async Task AFailingStopFallsBackToStopAll()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        await c.Jog(JogDirection.Right);
        await WaitFor("the move", () => rig.Controller.Calls("MoveAsync:done") == 1);
        rig.Controller.FailStops = true;
        await c.Jog(null);
        await WaitFor("the stop-all", () => rig.Controller.Calls("StopAllAsync:done") == 1 && c.State.Message == "The stop failed.");
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        // The stop-all really stopped the axis.
        Point2 star = rig.Field.Position;
        rig.Clock.Advance(5);
        await rig.Mount.SyncAsync();
        Assert.Equal(star, rig.Field.Position);
        await c.DisconnectAsync();
    }

    /// <summary>Refreshing a jog keeps it going; changing axis stops the old axis first; a null jog stops.</summary>
    [Fact]
    public async Task JogRefreshChangeOfAxisAndRelease()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        // Uncalibrated: right = azimuth positive, up = altitude positive.
        Assert.Equal((MountAxis.Azimuth, MoveDirection.Positive), c.AxisMove(JogDirection.Right));
        Assert.Equal((MountAxis.Altitude, MoveDirection.Positive), c.AxisMove(JogDirection.Up));
        await c.Jog(JogDirection.Right);
        await c.Jog(JogDirection.Right);
        await WaitFor("one move", () => rig.Controller.Calls("MoveAsync:done") == 1);
        Assert.Equal(1, rig.Controller.Calls("MoveAsync"));
        await c.Jog(JogDirection.Up);
        await WaitFor("stop then move", () => rig.Controller.Calls("MoveAsync:done") == 2 && rig.Controller.Calls("StopAsync:done") == 1);
        IReadOnlyList<string> order = rig.Controller.Order;
        int stop = order.ToList().IndexOf("StopAsync");
        int secondMove = order.ToList().LastIndexOf("MoveAsync");
        Assert.True(stop >= 0 && stop < secondMove, string.Join(",", order));
        await c.Jog(null);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await WaitFor("the release stop", () => rig.Controller.Calls("StopAsync:done") == 2);
        await c.DisconnectAsync();
    }

    /// <summary>SetJogRate clamps to 1...9 and resends a running jog at the new rate.</summary>
    [Fact]
    public async Task SetJogRateClampsAndResends()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await c.SetJogRate(0);
        Assert.Equal(1, c.State.JogRate);
        await c.SetJogRate(42);
        Assert.Equal(9, c.State.JogRate);
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        await c.Jog(JogDirection.Left);
        await c.SetJogRate(4);
        Assert.Equal(4, c.State.JogRate);
        await WaitFor("the resend", () => rig.Controller.Calls("MoveAsync:done") == 2);
        await c.DisconnectAsync();
    }

    /// <summary>Disconnect stops everything first (StopAll before Disconnect) and leaves nothing moving.</summary>
    [Fact]
    public async Task DisconnectLeavesNoMotion()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Jog(JogDirection.Right);
        await c.Jog(JogDirection.Right);
        await c.DisconnectAsync();
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await Settle(rig.Clock, 10);
        IReadOnlyList<string> order = rig.Controller.Order.ToList();
        int stopAll = order.ToList().IndexOf("StopAllAsync");
        int disconnect = order.ToList().IndexOf("DisconnectAsync");
        Assert.True(stopAll >= 0 && stopAll < disconnect, string.Join(",", order));
        // No move is sent after the disconnect began.
        Assert.DoesNotContain("MoveAsync", order.Skip(stopAll));
        Point2 star = rig.Field.Position;
        rig.Clock.Advance(10);
        await rig.Mount.SyncAsync();
        Assert.Equal(star, rig.Field.Position);
    }

    /// <summary>A drop forgets the jog without a stop command (the link is down); the reconnect stops everything.</summary>
    [Fact]
    public async Task ADropEndsTheJog()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.SetKeepCentered(true);
        await c.Jog(JogDirection.Right);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the reconnect", () => c.State.Message == "Reconnected to the mount.", rig.Clock);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.False(c.State.KeepCentered, "Keep centered needs a calibration to come back");
        await c.DisconnectAsync();
    }

    // ---------------------------------------------------------------- Calibration state

    /// <summary>Calibration state follows the optics; transform and clear work as in Swift.</summary>
    [Fact]
    public async Task CalibrationStateFollowsOpticsTransformAndClear()
    {
        var lens = CameraLens.Wide;
        var c = new MountCoordinator(TestCalibration(), () => Task.FromResult<StarFix?>(null), () => (2, lens), new VirtualMountClock());
        Assert.True(c.State.IsCalibrated);
        lens = CameraLens.Telephoto;
        await c.RefreshCalibrationState();
        Assert.False(c.State.IsCalibrated);
        lens = CameraLens.Wide;
        await c.RefreshCalibrationState();
        Assert.True(c.State.IsCalibrated);

        int changes = 0;
        c.OnChange += () => Interlocked.Increment(ref changes);
        await c.TransformCalibration(VectorTransform.Identity);
        Assert.Equal(0, Volatile.Read(ref changes));
        await c.TransformCalibration(VectorTransform.FlipHorizontal);
        Assert.Equal(1, Volatile.Read(ref changes));
        Assert.Equal(new Point2(28, -10), c.Calibration!.Responses[MountAxis.Azimuth]);
        // The calibrated jog mapping: the star moves left on screen with azimuth positive now.
        Assert.Equal((MountAxis.Azimuth, MoveDirection.Positive), c.AxisMove(JogDirection.Right));

        await c.SetKeepCentered(true);
        Assert.True(c.State.KeepCentered);
        await c.ClearCalibration();
        Assert.Null(c.Calibration);
        Assert.False(c.State.IsCalibrated);
        Assert.True(Volatile.Read(ref changes) >= 3);
        await c.SetKeepCentered(true);
        Assert.Equal("Calibrate the mount first, so it knows which way to move.", c.State.Message);
        await c.TransformCalibration(VectorTransform.FlipVertical); // nothing to transform
        Assert.Null(c.Calibration);
    }

    /// <summary>CanRecenter needs a connection, a calibration and no activity.</summary>
    [Fact]
    public async Task CanRecenterNeedsConnectionCalibrationAndIdle()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        Assert.False(c.CanRecenter);
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        Assert.False(c.CanRecenter);
        await c.SetCalibration(TestCalibration());
        Assert.True(c.CanRecenter);
        await c.Jog(JogDirection.Up);
        Assert.False(c.CanRecenter);
        await c.Stop();
        Assert.True(c.CanRecenter);
        Assert.False(c.IsAutomating);
        await c.DisconnectAsync();
    }

    /// <summary>The constructor checks its delegates.</summary>
    [Fact]
    public void ConstructorRejectsNullDelegates()
    {
        Assert.Throws<ArgumentNullException>(() => new MountCoordinator(null, null!, () => (1, CameraLens.Wide)));
        Assert.Throws<ArgumentNullException>(() => new MountCoordinator(null, () => Task.FromResult<StarFix?>(null), null!));
        var c = new MountCoordinator(null, () => Task.FromResult<StarFix?>(null), () => (1, CameraLens.Wide));
        Assert.Throws<ArgumentNullException>(() => c.Tuning = null!);
    }

    // ---------------------------------------------------------------- Threading contract

    /// <summary>OnChange is raised on the coordinator's scheduler: its own by default, or the one given.</summary>
    /// <param name="ownScheduler">True to pass a scheduler, false for the coordinator's own.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnChangeIsRaisedOnTheScheduler(bool ownScheduler)
    {
        TaskScheduler? given = ownScheduler ? new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler : null;
        var rig = new Rig(scheduler: given);
        MountCoordinator c = rig.Coordinator;
        if (given is not null) Assert.Same(given, c.Scheduler);
        int raised = 0, wrong = 0;
        c.OnChange += () =>
        {
            Interlocked.Increment(ref raised);
            if (TaskScheduler.Current != c.Scheduler) Interlocked.Increment(ref wrong);
        };
        await rig.Connect(stopTracking: true);
        await c.SetCalibration(TestCalibration());
        await c.Jog(JogDirection.Right);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("reconnection", () => c.State.Message == "Reconnected to the mount.", rig.Clock);
        await c.ProbeAsync();
        await c.DisconnectAsync();
        Assert.True(Volatile.Read(ref raised) > 5);
        Assert.Equal(0, Volatile.Read(ref wrong));
    }

    /// <summary>An OnChange handler that throws does not break the coordinator.</summary>
    [Fact]
    public async Task AThrowingOnChangeHandlerIsContained()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.OnChange += () => throw new InvalidOperationException("handler bug");
        await rig.Connect(stopTracking: true);
        Assert.True(c.State.Connection.IsConnected);
        await c.SetCalibration(TestCalibration());
        Assert.True(c.State.IsCalibrated);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>
    /// 8 threads calling Jog, Stop, SetJogRate and SetCalibration while a reconnect runs: no exception, and
    /// the state is consistent afterwards (disconnected, idle, rate in range, nothing moving).
    /// </summary>
    [Fact]
    public async Task ConcurrentCallsFromManyThreadsLeaveConsistentState()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect(stopTracking: true);
        rig.Mount.FailNextConnects(20);
        await rig.Mount.SimulateConnectionLossAsync();
        MountCalibration cal = TestCalibration();
        var workers = Enumerable.Range(0, 8).Select(w => Task.Run(async () =>
        {
            var random = new Random(w);
            for (int i = 0; i < 150; i++)
            {
                Task call = random.Next(6) switch
                {
                    0 => c.Jog((JogDirection)random.Next(4)),
                    1 => c.Jog(null),
                    2 => c.Stop(),
                    3 => c.SetJogRate(random.Next(-2, 12)),
                    4 => c.SetCalibration(random.Next(2) == 0 ? cal : null),
                    _ => c.SetKeepCentered(random.Next(2) == 0),
                };
                if (i % 3 == 0) await call;
                rig.Clock.Advance(0.05);
            }
        })).ToArray();
        await Task.WhenAll(workers).WaitAsync(Patience);
        await WaitFor("the reconnect", () => c.State.Connection.IsConnected, rig.Clock);
        await c.Jog(JogDirection.Left);
        await c.DisconnectAsync();
        MountState s = c.State;
        Assert.Equal(MountConnection.Disconnected, s.Connection);
        Assert.Equal(MountActivity.Idle, s.Activity);
        Assert.InRange(s.JogRate, 1, 9);
        Assert.False(s.KeepCentered);
        Assert.Equal(c.Calibration is not null, s.IsCalibrated);
        await Settle(rig.Clock, 10);
        Point2 star = rig.Field.Position;
        rig.Clock.Advance(10);
        await rig.Mount.SyncAsync();
        Assert.Equal(star, rig.Field.Position);
    }

    /// <summary>The log keeps the newest 200 lines with increasing ids.</summary>
    [Fact]
    public async Task TheLogKeepsTheNewest200Lines()
    {
        var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        for (int i = 0; i < 210; i++) await c.ProbeAsync();
        await WaitFor("the log to fill", () => c.Log.Count == 200, rig.Clock);
        IReadOnlyList<MountLogEntry> log = c.Log;
        for (int i = 1; i < log.Count; i++) Assert.True(log[i].Id > log[i - 1].Id);
        Assert.Throws<NotSupportedException>(() => ((IList<MountLogEntry>)log).Add(log[0]));
        await c.DisconnectAsync();
    }
}
