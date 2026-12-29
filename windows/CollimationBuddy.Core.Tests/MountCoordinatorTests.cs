// windows/CollimationBuddy.Core.Tests/MountCoordinatorTests.cs
// Purpose:
//   Tests for MountCoordinator, ported from Swift's MountAutomationTests, StarSearchTests and
//   StarSlewTests (MountTests.swift), plus the review-focus cases: a controller that throws on
//   everything, failed connects, drops during a connect, a reconnect, a calibration or a goto, the generation
//   guard, jog stops that must reach the mount, a star measurement that is missing, throws or is not a
//   finite number, parallel calibration responses, Stop during each automation, the threading contract
//   and concurrent callers. Everything runs on a VirtualMountClock with a SimulatedMount that has no
//   ticker.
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
    /// <returns>The calibration.</returns>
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

        /// <summary>Something in front of the star (a cloud, a hand): not seen, though it has not moved.</summary>
        private bool hidden;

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

        /// <summary>Hides or shows the star.</summary>
        /// <param name="h">True to hide it.</param>
        public void SetHidden(bool h)
        {
            lock (gate) hidden = h;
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
            bool isHidden;
            Point2 p;
            lock (gate)
            {
                isHidden = hidden;
                p = position;
            }
            return !isHidden && Math.Abs(p.X) < 480 && Math.Abs(p.Y) < 270 ? Fix() : null;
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

        /// <summary>When set, a later move waits for it; guarded by <see cref="order"/>.</summary>
        private TaskCompletionSource? moveGate;

        /// <summary>Moves to let through before the gated one; guarded by <see cref="order"/>.</summary>
        private int moveGateSkip;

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

        /// <summary>When true, GotoAsync throws a timeout.</summary>
        public volatile bool FailGotos;

        /// <summary>When true, StopAllAsync says a stop was not confirmed.</summary>
        public volatile bool StopsUnconfirmed;

        /// <summary>Awaited in every GotoAsync after it was noted; null for none.</summary>
        public Func<Task>? OnGoto { get; set; }

        /// <summary>When true, IsSlewDoneAsync throws a timeout.</summary>
        public volatile bool FailSlewDone;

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

        /// <summary>Completes when a gated move has started waiting.</summary>
        public TaskCompletionSource MoveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Makes a later move wait for the returned gate.</summary>
        /// <param name="skip">How many moves pass first; 0 or more.</param>
        /// <returns>The gate: SetResult lets the move go on.</returns>
        public TaskCompletionSource ArmMoveGate(int skip = 0)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (order)
            {
                moveGate = gate;
                moveGateSkip = skip;
            }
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
            TaskCompletionSource? gate = null;
            lock (order)
            {
                if (moveGate is not null)
                {
                    if (moveGateSkip == 0)
                    {
                        gate = moveGate;
                        moveGate = null;
                    }
                    else
                    {
                        moveGateSkip--;
                    }
                }
            }
            if (gate is not null)
            {
                MoveEntered.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }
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
        public async Task<bool> StopAllAsync()
        {
            Note("StopAllAsync");
            Func<Task>? hook = OnStopAll;
            if (hook is not null) await hook().ConfigureAwait(false);
            bool stopped = await inner.StopAllAsync().ConfigureAwait(false);
            Note("StopAllAsync:done");
            return stopped && !StopsUnconfirmed;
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
        public async Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken)
        {
            Note("GotoAsync");
            if (FailGotos) throw MountException.Timeout("goto");
            if (OnGoto is { } hook) await hook().ConfigureAwait(false);
            await inner.GotoAsync(axis, position, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken)
        {
            Note("IsSlewDoneAsync");
            if (FailSlewDone) return Task.FromException<bool>(MountException.Timeout("slew done"));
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
        public Task<bool> StopAllAsync()
        {
            Interlocked.Increment(ref StopAlls);
            return Task.FromException<bool>(Boom());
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

    /// <summary>A clock that counts sleeps asked for with a NaN, infinite or negative time (a bad pulse).</summary>
    internal sealed class CheckedClock : IMountClock
    {
        /// <summary>The real virtual clock.</summary>
        private readonly VirtualMountClock inner;

        /// <summary>Bad sleeps so far.</summary>
        private int bad;

        /// <summary>Every sleep asked for, in seconds; guarded by itself.</summary>
        private readonly List<double> sleeps = new();

        /// <summary>When set, the next sleep of exactly <see cref="gatedSeconds"/> waits for it; guarded by <see cref="sleeps"/>.</summary>
        private TaskCompletionSource? sleepGate;

        /// <summary>The sleep length that the gate holds.</summary>
        private double gatedSeconds;

        /// <summary>Wraps a clock.</summary>
        /// <param name="inner">The clock.</param>
        public CheckedClock(VirtualMountClock inner) => this.inner = inner;

        /// <summary>How many sleeps had a NaN, infinite or negative time.</summary>
        public int Bad => Volatile.Read(ref bad);

        /// <summary>Every sleep asked for so far, in seconds.</summary>
        public IReadOnlyList<double> Sleeps
        {
            get { lock (sleeps) return sleeps.ToArray(); }
        }

        /// <summary>Completes when a gated sleep has started waiting (a pulse's motion is then in flight).</summary>
        public TaskCompletionSource SleepEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Makes the next sleep of exactly <paramref name="seconds"/> wait for the returned gate.</summary>
        /// <param name="seconds">The sleep length to hold.</param>
        /// <returns>The gate: SetResult lets the sleep go on (it still honours its token).</returns>
        public TaskCompletionSource ArmSleepGate(double seconds)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sleeps)
            {
                sleepGate = gate;
                gatedSeconds = seconds;
            }
            return gate;
        }

        /// <inheritdoc/>
        public double Now => inner.Now;

        /// <inheritdoc/>
        public Task SleepAsync(double seconds, CancellationToken cancellationToken)
        {
            if (!double.IsFinite(seconds) || seconds < 0) Interlocked.Increment(ref bad);
            TaskCompletionSource? gate = null;
            lock (sleeps)
            {
                sleeps.Add(seconds);
                if (sleepGate is not null && seconds == gatedSeconds)
                {
                    gate = sleepGate;
                    sleepGate = null;
                }
            }
            return gate is null ? inner.SleepAsync(seconds, cancellationToken) : GatedAsync(gate, seconds, cancellationToken);
        }

        /// <summary>Waits for the gate, then sleeps.</summary>
        /// <param name="gate">The gate.</param>
        /// <param name="seconds">The sleep.</param>
        /// <param name="cancellationToken">Cancels the sleep (checked after the gate opens).</param>
        /// <returns>A task.</returns>
        private async Task GatedAsync(TaskCompletionSource gate, double seconds, CancellationToken cancellationToken)
        {
            SleepEntered.TrySetResult();
            await gate.Task.ConfigureAwait(false);
            await inner.SleepAsync(seconds, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The coordinator on a simulated mount and star field in virtual time (Swift's <c>Rig</c>). Disposing it
    /// disconnects, so that a failing assert does not leave virtual-clock loops spinning.
    /// </summary>
    internal sealed class Rig : IAsyncDisposable
    {
        /// <summary>How many times the coordinator measured the star.</summary>
        private int measurements;

        /// <summary>OnChange calls seen while an automation activity was showing.</summary>
        private int automationChanges;

        /// <summary>Creates the rig.</summary>
        /// <param name="heartbeat">Heartbeat interval in seconds, or null for none (Swift's default for the rig).</param>
        /// <param name="scheduler">The coordinator's scheduler, or null for its own.</param>
        /// <param name="altitudeAngle">Direction the altitude axis moves the star, degrees (115 by default; 200 makes it parallel to azimuth).</param>
        /// <param name="measure">Replaces the coordinator's star measurement; gets the 1-based call number. Null measures what the camera sees.</param>
        /// <param name="backlash">The slack in the mount's gears, arcseconds by axis, or null for none.</param>
        public Rig(double? heartbeat = null, TaskScheduler? scheduler = null, double altitudeAngle = 115, Func<int, Task<StarFix?>>? measure = null,
            IReadOnlyDictionary<MountAxis, double>? backlash = null)
        {
            Field = new StarField(new Point2(150, -80));
            StarField field = Field;
            Mount = new SimulatedMount(delta => { field.Move(delta); return Task.CompletedTask; },
                altitudeAngle: altitudeAngle * Math.PI / 180, clock: Clock, tickInterval: null, backlash: backlash);
            Controller = new RecordingController(Mount);
            CheckedClock = new CheckedClock(Clock);
            Coordinator = new MountCoordinator(
                calibration: null,
                measureStar: () =>
                {
                    int n = Interlocked.Increment(ref measurements);
                    return measure is null ? Seen() : measure(n);
                },
                optics: () => (1, CameraLens.Wide),
                clock: CheckedClock,
                scheduler: scheduler);
            Coordinator.Tuning = Coordinator.Tuning with { Heartbeat = heartbeat };
            // Raised synchronously on the scheduler inside the activity change, so an automation that finishes
            // before the test thread looks is still counted (IsAutomating alone would race).
            MountCoordinator coordinator = Coordinator;
            Coordinator.OnChange += () =>
            {
                MountActivityKind kind = coordinator.State.Activity.Kind;
                if (kind != MountActivityKind.Idle && kind != MountActivityKind.Jogging) Interlocked.Increment(ref automationChanges);
            };
        }

        /// <summary>
        /// OnChange calls seen while calibrating, recentering, searching or slewing. Take it before starting
        /// something, then wait for it to grow: that proves an automation started, however quickly it ended.
        /// </summary>
        public int AutomationChanges => Volatile.Read(ref automationChanges);

        /// <summary>The coordinator's clock: <see cref="Clock"/>, checking every sleep.</summary>
        public CheckedClock CheckedClock { get; }

        /// <summary>How many times the coordinator measured the star.</summary>
        public int Measurements => Volatile.Read(ref measurements);

        /// <summary>What the camera sees (for feeding Observe).</summary>
        /// <returns>The fix, or null when the star is out of view or hidden.</returns>
        public async Task<StarFix?> Seen()
        {
            await Mount.SyncAsync();
            return Field.VisibleFix();
        }

        /// <summary>Calibrates and waits for it (Swift's <c>Rig.calibrate</c>).</summary>
        /// <returns>A task.</returns>
        public async Task Calibrate()
        {
            await Coordinator.Calibrate();
            await WaitFor("calibration to finish", () => !Coordinator.IsAutomating);
            Assert.True(Coordinator.State.IsCalibrated, Coordinator.State.Message);
        }

        /// <summary>Asserts that nothing moves the star any more: lets stray commands land, then advances 30 s.</summary>
        /// <returns>A task.</returns>
        public async Task AssertStill()
        {
            await Settle(null, 20);
            await Mount.SyncAsync();
            Point2 star = Field.Position;
            Clock.Advance(30);
            await Mount.SyncAsync();
            Assert.Equal(star, Field.Position);
            Assert.Equal(0, CheckedClock.Bad);
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync() => await Coordinator.DisconnectAsync();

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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        // How often tracking was turned off.
        int TrackingOff() => rig.Controller.Calls("StopTrackingAsync");
        // How often the log says that a connection was made again.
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
        await using var rig = new Rig();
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
        await using var rig = new Rig(heartbeat: 3);
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e9 };
        await rig.Connect();
        // The virtual clock's sleeps return at once, so the reconnect loop can retry hundreds of times before the
        // test looks and push the drop line out of the 200-line log: catch it as it is appended (OnChange runs
        // synchronously inside the append) instead of searching the log afterwards.
        // The log line that reports the lost connection.
        const string dropLine = "Connection lost: SkyPortal stopped answering. Reconnecting\u2026";
        var dropIds = new HashSet<int>(); // ids, since later changes also see the line as the newest
        c.OnChange += () =>
        {
            IReadOnlyList<MountLogEntry> log = c.Log;
            if (log.Count > 0 && log[^1].Text == dropLine)
            {
                lock (dropIds) dropIds.Add(log[^1].Id);
            }
        };
        // How many of those lines were logged.
        int DropLines()
        {
            lock (dropIds) return dropIds.Count;
        }
        rig.Mount.SetAnswering(false); // WiFi gone without the socket closing
        await WaitFor("the heartbeat to notice", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting, rig.Clock);
        await WaitFor("the drop line", () => DropLines() > 0, rig.Clock);
        Assert.Equal(1, DropLines());
        rig.Mount.SetAnswering(true);
        await WaitFor("reconnection", () => c.State.Connection.IsConnected, rig.Clock);
        await c.DisconnectAsync();
        Assert.Equal(MountConnection.Disconnected, c.State.Connection);
    }

    /// <summary>The heartbeat pings while connected and stops at disconnect.</summary>
    [Fact]
    public async Task HeartbeatStopsAtDisconnect()
    {
        await using var rig = new Rig(heartbeat: 3);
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.ProbeAsync();
        MountLogEntry line = c.Log.Single(e => e.Text.StartsWith("Position:", StringComparison.Ordinal));
        Assert.Equal("Position: ALT 0.0000\u00b0, AZ 0.0000\u00b0", line.Text);
        Assert.Equal(MountLogEntry.LineKind.Info, line.Kind);
        rig.Controller.FailPositions = true;
        await c.ProbeAsync();
        // Not the last line: the controller's own lines come through a background reader and can arrive later.
        MountLogEntry error = Assert.Single(c.Log, e => e.Kind == MountLogEntry.LineKind.Error);
        Assert.Equal("The mount did not answer (position).", error.Text);
        await c.DisconnectAsync();
    }

    // ---------------------------------------------------------------- Review focus: jogging

    /// <summary>A failed move does not lose the stop: Stop still sends Stop and StopAll.</summary>
    [Fact]
    public async Task AJogStopReachesTheMountWhenTheMoveFailed()
    {
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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

    /// <summary>Disconnect says when a motor may still run, and goes on saying so until a stop is confirmed.</summary>
    [Fact]
    public async Task DisconnectSaysWhenAStopWasNotConfirmed()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        Assert.True(await c.DisconnectAsync()); // never connected
        await rig.Connect();
        rig.Controller.StopsUnconfirmed = true;
        Assert.False(await c.DisconnectAsync());
        Assert.False(await c.DisconnectAsync());
        rig.Controller.StopsUnconfirmed = false;
        await rig.Connect();
        Assert.True(await c.DisconnectAsync());
    }

    /// <summary>With the link down no stop can be sent: that matters only when the mount was moving as it dropped.</summary>
    /// <param name="moving">Whether an arrow was held.</param>
    /// <param name="giveUp">Whether reconnecting is given up first, which lets the mount go.</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DisconnectAfterADropKnowsWhetherItWasMoving(bool moving, bool giveUp)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = giveUp ? 5 : 1e12, JogTimeout = 1e9 };
        await rig.Connect();
        rig.Controller.StopsUnconfirmed = true;
        if (moving) await c.Jog(JogDirection.Right);
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        MountConnectionKind expected = giveUp ? MountConnectionKind.Failed : MountConnectionKind.Reconnecting;
        await WaitFor("the drop", () => c.State.Connection.Kind == expected, rig.Clock);
        Assert.Equal(!moving, await c.DisconnectAsync());
    }

    /// <summary>A slew stopped while the first axis is being sent off never sends the second one.</summary>
    [Fact]
    public async Task AStoppedSlewDoesNotMoveTheSecondAxis()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Controller.OnGoto = () => gate.Task;
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor("the first goto", () => rig.Controller.Calls("GotoAsync") == 1);
        await c.Stop();
        int stops = rig.Controller.Calls("StopAllAsync");
        gate.SetResult();
        await WaitFor("the slew's own stop", () => rig.Controller.Calls("StopAllAsync") > stops);
        Assert.Equal(1, rig.Controller.Calls("GotoAsync"));
    }

    /// <summary>A drop forgets the jog without a stop command (the link is down); the reconnect stops everything.</summary>
    [Fact]
    public async Task ADropEndsTheJog()
    {
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig(scheduler: given);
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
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
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        for (int i = 0; i < 210; i++) await c.ProbeAsync();
        await WaitFor("the log to fill", () => c.Log.Count == 200, rig.Clock);
        IReadOnlyList<MountLogEntry> log = c.Log;
        for (int i = 1; i < log.Count; i++) Assert.True(log[i].Id > log[i - 1].Id);
        Assert.Throws<NotSupportedException>(() => ((IList<MountLogEntry>)log).Add(log[0]));
        await c.DisconnectAsync();
    }

    // ---------------------------------------------------------------- Automation (ported Swift tests)

    /// <summary>The star must be within this many pixels of the center after a recenter (Swift's 0.04 x 540 + 1).</summary>
    private const double Centered = 0.04 * 540 + 1;

    /// <summary>A rig, connected and calibrated (Swift's <c>StarSearchTests.calibratedRig</c>).</summary>
    /// <returns>The rig; the caller disposes it.</returns>
    private static async Task<Rig> CalibratedRig()
    {
        var rig = new Rig();
        await rig.Connect();
        await rig.Calibrate();
        return rig;
    }

    /// <summary>Port of the calibration, recentering and keep-centered parts of Swift <c>calibratesRecentersAndJogs</c>.</summary>
    [Fact]
    public async Task CalibratesRecentersAndKeepsCentered()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        Assert.True(c.State.Connection.IsConnected);

        await rig.Calibrate();
        MountCalibration cal = c.Calibration!;
        // Simulated: rate 3 = 120"/s x 0.25 px/" = 30 px/s along 200 and 115 degrees.
        Point2 az = cal.Responses[MountAxis.Azimuth];
        Point2 alt = cal.Responses[MountAxis.Altitude];
        Assert.True(Math.Abs(az.Length - 30) < 1, $"{az.Length}");
        Assert.True(Math.Abs(alt.Length - 30) < 1, $"{alt.Length}");
        Assert.True(Math.Abs(Math.Atan2(az.Y, az.X) * 180 / Math.PI - (-160)) < 2);
        Assert.True(Math.Abs(Math.Atan2(alt.Y, alt.X) * 180 / Math.PI - 115) < 2);
        Assert.Equal(3, cal.Rate);
        Assert.Equal("Mount calibrated.", c.State.Message);

        // Calibration finishes by recentering.
        Assert.True((await rig.Measure()).Offset.Length <= Centered);

        // Move the star well off center and recenter.
        rig.Field.Move(new Point2(-180, 90));
        int before = rig.AutomationChanges;
        await c.Recenter();
        await WaitFor("recentering to start", () => rig.AutomationChanges > before);
        await WaitFor("recentering", () => !c.IsAutomating);
        Assert.Null(c.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);

        // Keep centered: a drift past the threshold is corrected once it has lasted.
        await c.SetKeepCentered(true);
        rig.Field.Move(new Point2(0, 120));
        await c.Observe(await rig.Measure());
        rig.Clock.Advance(2);
        before = rig.AutomationChanges;
        await c.Observe(await rig.Measure());
        await WaitFor("keep-centered to recenter", () => rig.AutomationChanges > before);
        await WaitFor("keep-centered to finish", () => !c.IsAutomating);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
        Assert.Equal(0, rig.CheckedClock.Bad);
        Assert.Equal(0, rig.Controller.Calls("StopAsync:cancellable"));
    }

    /// <summary>Port of Swift <c>recentersBeyondACallerThreshold</c>.</summary>
    [Fact]
    public async Task RecentersBeyondACallerThreshold()
    {
        await using Rig rig = await CalibratedRig();
        MountCoordinator c = rig.Coordinator;
        // 0.08 of the frame is below keep-centered's threshold but beyond the caller's 0.06.
        rig.Field.Move(new Point2(0.08 * 540, 0));
        await c.Observe(await rig.Measure());
        rig.Clock.Advance(2);
        await c.Observe(await rig.Measure());
        Assert.False(c.IsAutomating, "Keep centered is off");
        await c.Observe(await rig.Measure(), recenterBeyond: 0.06);
        rig.Clock.Advance(2);
        int before = rig.AutomationChanges;
        await c.Observe(await rig.Measure(), recenterBeyond: 0.06);
        await WaitFor("the recenter beyond the caller's threshold to start", () => rig.AutomationChanges > before);
        await WaitFor("recentering to finish", () => !c.IsAutomating);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
    }

    /// <summary>Port of Swift <c>placesSpiralOutFromTheFirstGuess</c>.</summary>
    [Fact]
    public void PlacesSpiralOutFromTheFirstGuess()
    {
        var last = new StarFix(new Point2(400, 0), 960, 540);
        IReadOnlyList<Point2> edge = MountCoordinator.SearchPlaces(last, 100, 2, true);
        Assert.Equal(25, edge.Count);
        Assert.True(Math.Abs(edge[0].X - 535) < 0.01 && edge[0].Y == 0, "just past where it left");
        IReadOnlyList<Point2> middle = MountCoordinator.SearchPlaces(last, 100, 2, false);
        Assert.Equal(24, middle.Count);
        Assert.Equal(24, middle.Select(p => $"{p.X},{p.Y}").Distinct().Count());
        // The first ring (8 places) comes before the second, and nothing is farther than 2 steps.
        Assert.All(middle.Take(8), p => Assert.Equal(100, Math.Max(Math.Abs(p.X), Math.Abs(p.Y))));
        Assert.All(middle, p => Assert.True(Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) <= 200));
    }

    /// <summary>Port of Swift <c>keepCenteredFindsAStarThatDriftedOutByAnEdge</c>.</summary>
    [Fact]
    public async Task KeepCenteredFindsAStarThatDriftedOutByAnEdge()
    {
        await using Rig rig = await CalibratedRig();
        MountCoordinator c = rig.Coordinator;
        await c.SetKeepCentered(true);
        rig.Field.Move(new Point2(400, 0) - (await rig.Measure()).Offset);
        await c.Observe(await rig.Seen()); // last seen near the right edge
        rig.Field.Move(new Point2(300, 50)); // then gone
        Assert.Null(await rig.Seen());
        await c.Observe(await rig.Seen());
        rig.Clock.Advance(2);
        await c.Observe(await rig.Seen());
        Assert.False(c.IsAutomating, "waits a moment first");
        rig.Clock.Advance(2);
        int before = rig.AutomationChanges;
        await c.Observe(await rig.Seen());
        await WaitFor("the search to start", () => rig.AutomationChanges > before);
        await WaitFor("the search", () => !c.IsAutomating);
        Assert.Null(c.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
        Assert.Contains(c.Log, e => e.Text == "Found the star at search step 1");
    }

    /// <summary>Port of Swift <c>recenterSpiralsWhenThereIsNoClue</c>.</summary>
    [Fact]
    public async Task RecenterSpiralsWhenThereIsNoClue()
    {
        await using Rig rig = await CalibratedRig();
        MountCoordinator c = rig.Coordinator;
        await c.Observe(await rig.Seen()); // seen in the middle
        rig.Field.Move(new Point2(-330, 330) - (await rig.Measure()).Offset);
        Assert.Null(await rig.Seen());
        await c.Recenter();
        await WaitFor("the search", () => !c.IsAutomating);
        Assert.Null(c.State.Message);
        Assert.True((await rig.Measure()).Offset.Length <= Centered);
        // Spiral: right, down, left... At the third place, (0, +1) steps, the star is 330 px left of center.
        Assert.Contains(c.Log, e => e.Text == "Found the star at search step 3");
    }

    /// <summary>Port of Swift <c>aStarHiddenInTheMiddleIsNotSearchedFor</c>.</summary>
    [Fact]
    public async Task AStarHiddenInTheMiddleIsNotSearchedFor()
    {
        await using Rig rig = await CalibratedRig();
        MountCoordinator c = rig.Coordinator;
        await c.SetKeepCentered(true);
        await c.Observe(await rig.Seen());
        rig.Field.SetHidden(true); // a cloud or a hand
        for (int i = 0; i < 5; i++)
        {
            await c.Observe(await rig.Seen());
            rig.Clock.Advance(2);
        }
        Assert.False(c.IsAutomating);
    }

    /// <summary>Port of Swift <c>givesUpReturnsAndDoesNotRetryByItself</c>.</summary>
    [Fact]
    public async Task GivesUpReturnsAndDoesNotRetryByItself()
    {
        await using Rig rig = await CalibratedRig();
        MountCoordinator c = rig.Coordinator;
        await c.SetKeepCentered(true);
        rig.Field.Move(new Point2(420, 0) - (await rig.Measure()).Offset);
        await c.Observe(await rig.Seen());
        rig.Field.Move(new Point2(5000, 5000));
        Point2 start = (await rig.Measure()).Offset;
        await c.Observe(await rig.Seen());
        rig.Clock.Advance(4);
        int before = rig.AutomationChanges;
        await c.Observe(await rig.Seen());
        await WaitFor("the search to start", () => rig.AutomationChanges > before);
        await WaitFor("the search to give up", () => !c.IsAutomating);
        Assert.Equal("Could not find the star nearby. Move it back into view and try again.", c.State.Message);
        Assert.True(((await rig.Measure()).Offset - start).Length < 5, "back where it started");
        for (int i = 0; i < 3; i++)
        {
            rig.Clock.Advance(4);
            await c.Observe(await rig.Seen());
        }
        Assert.False(c.IsAutomating, "a failed search is not repeated by itself");
    }

    /// <summary>Port of Swift <c>slewsBothAxesToThePositionsAndReports</c>.</summary>
    [Fact]
    public async Task SlewsBothAxesToThePositionsAndReports()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        IReadOnlyDictionary<MountAxis, double> start = (await c.AxisPositionsAsync())!;
        Assert.True(Math.Abs(start[MountAxis.Azimuth]) < 1e-9 && Math.Abs(start[MountAxis.Altitude]) < 1e-9);
        int before = rig.AutomationChanges;
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.1, [MountAxis.Altitude] = 0.95 }, "Vega"); // altitude the short way: backwards
        await WaitFor("the slew to start", () => rig.AutomationChanges > before);
        await WaitFor("the slew", () => !c.IsAutomating);
        IReadOnlyDictionary<MountAxis, double> end = (await c.AxisPositionsAsync())!;
        Assert.True(Math.Abs(end[MountAxis.Azimuth] - 0.1) < 1e-6, $"{end[MountAxis.Azimuth]}");
        Assert.True(Math.Abs(end[MountAxis.Altitude] - 0.95) < 1e-6, $"{end[MountAxis.Altitude]}");
        Assert.Equal("Arrived at Vega.", c.State.Message);
        Assert.Contains(c.Log, e => e.Text == "Arrived at Vega");
    }

    /// <summary>Port of Swift <c>stoppingASlewStopsTheMotors</c>.</summary>
    [Fact]
    public async Task StoppingASlewStopsTheMotors()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { SlewTimeout = 1e9 };
        await rig.Connect();
        rig.Mount.SetGotoSpeed(10); // 144 degrees at 10"/s: it will not arrive during the test
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor("the slew to start", () => c.State.Activity == MountActivity.Slewing("Deneb"));
        await c.Stop();
        await WaitFor("the stop", () => !c.IsAutomating);
        // The stop goes to the motors in the background: wait until it has.
        await WaitFor("the motors to stop", () => c.Log.Any(e => e.Text == "Stop all"));
        IReadOnlyDictionary<MountAxis, double> stoppedAt = (await c.AxisPositionsAsync())!;
        rig.Clock.Advance(60);
        IReadOnlyDictionary<MountAxis, double> later = (await c.AxisPositionsAsync())!;
        Assert.Equal(stoppedAt[MountAxis.Azimuth], later[MountAxis.Azimuth]);
        Assert.Equal(stoppedAt[MountAxis.Altitude], later[MountAxis.Altitude]);
        Assert.True(Math.Abs(later[MountAxis.Azimuth] - 0.4) > 0.01, "should not have arrived");
    }

    /// <summary>Port of Swift <c>aSlewThatNeverArrivesTimesOutAndStops</c>.</summary>
    [Fact]
    public async Task ASlewThatNeverArrivesTimesOutAndStops()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { SlewTimeout = 20 };
        await rig.Connect();
        rig.Mount.SetGotoSpeed(10);
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor("the timeout", () => c.State.Message?.StartsWith("The mount did not reach Deneb", StringComparison.Ordinal) == true);
        Assert.Equal("The mount did not reach Deneb. Check nothing is in its way.", c.State.Message);
        await WaitFor("the slew to end", () => !c.IsAutomating);
        IReadOnlyDictionary<MountAxis, double> stoppedAt = (await c.AxisPositionsAsync())!;
        rig.Clock.Advance(60);
        IReadOnlyDictionary<MountAxis, double> later = (await c.AxisPositionsAsync())!;
        Assert.Equal(stoppedAt[MountAxis.Azimuth], later[MountAxis.Azimuth]);
        Assert.Equal(stoppedAt[MountAxis.Altitude], later[MountAxis.Altitude]);
    }

    // ---------------------------------------------------------------- Automation (review focus)

    /// <summary>Automation without a connection says so and starts nothing.</summary>
    [Fact]
    public async Task AutomationWithoutAConnectionSaysSo()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await c.SetCalibration(TestCalibration());
        foreach (Func<Task> start in new Func<Task>[]
        {
            () => c.Calibrate(),
            () => c.Recenter(),
            () => c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.1 }, "Vega"),
        })
        {
            await c.SetKeepCentered(false);
            await start();
            Assert.Equal("The mount is not connected.", c.State.Message);
            Assert.False(c.IsAutomating);
        }
        Assert.Null(await c.AxisPositionsAsync());
        // Observe with no connection does nothing.
        await c.SetKeepCentered(true);
        await c.Observe(new StarFix(new Point2(400, 0), 960, 540));
        rig.Clock.Advance(10);
        await c.Observe(new StarFix(new Point2(400, 0), 960, 540));
        Assert.False(c.IsAutomating);
    }

    /// <summary>Recentering needs a calibration that fits the lens.</summary>
    [Fact]
    public async Task RecenterNeedsAFittingCalibration()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Recenter();
        await WaitFor("the recenter to fail", () => !c.IsAutomating);
        Assert.Equal("Calibrate the mount first, so it knows which way to move.", c.State.Message);
        var tele = TestCalibration() with { Lens = CameraLens.Telephoto };
        await c.SetCalibration(tele);
        await c.Recenter();
        await WaitFor("the recenter to fail", () => !c.IsAutomating);
        Assert.Equal("The lens changed since the mount was calibrated. Calibrate the mount again.", c.State.Message);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await rig.AssertStill();
    }

    /// <summary>A star measurement that finds nothing at any point of a calibration ends it with "Lost the star" and nothing moving.</summary>
    /// <param name="failAt">The 1-based measurement that finds nothing (7 is the first one of the closing recenter).</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task AMissingStarAtAnyPointEndsTheCalibration(int failAt)
    {
        Rig? self = null;
        await using var rig = new Rig(measure: async n => n == failAt ? null : await self!.Seen());
        self = rig;
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("Lost the star. Move it back into view and try again.", c.State.Message);
        Assert.True(rig.Measurements >= failAt);
        Assert.Equal(failAt == 7, c.State.IsCalibrated);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await rig.AssertStill();
    }

    /// <summary>A star measurement that throws ends the automation with its message and nothing moving.</summary>
    /// <param name="failAt">The 1-based measurement that throws.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    public async Task AThrowingMeasurementEndsTheCalibration(int failAt)
    {
        Rig? self = null;
        await using var rig = new Rig(measure: async n => n == failAt ? throw new InvalidOperationException("The camera went away.") : await self!.Seen());
        self = rig;
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("The camera went away.", c.State.Message);
        await rig.AssertStill();
    }

    /// <summary>A star offset that is not a finite number, or a zero-size frame, counts as no star: a clear message and no NaN pulse.</summary>
    /// <param name="kind">nan, inf or zero (frame size).</param>
    [Theory]
    [InlineData("nan")]
    [InlineData("inf")]
    [InlineData("zero")]
    public async Task AnInvalidStarFixCountsAsNoStar(string kind)
    {
        Rig? self = null;
        // A star position that makes no sense.
        StarFix Bad() => kind switch
        {
            "nan" => new StarFix(new Point2(double.NaN, 3), 960, 540),
            "inf" => new StarFix(new Point2(double.PositiveInfinity, 3), 960, 540),
            _ => new StarFix(new Point2(10, 3), 0, 0),
        };
        await using var rig = new Rig(measure: async n => n == 2 ? Bad() : await self!.Seen());
        self = rig;
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("Lost the star. Move it back into view and try again.", c.State.Message);
        await rig.AssertStill();
        // Fed to Observe, an invalid fix does not start anything either.
        await c.SetCalibration(TestCalibration());
        await c.SetKeepCentered(true);
        for (int i = 0; i < 4; i++)
        {
            await c.Observe(Bad(), recenterBeyond: 0.01);
            rig.Clock.Advance(2);
        }
        Assert.False(c.IsAutomating);
        Assert.Equal(0, rig.CheckedClock.Bad);
    }

    /// <summary>Axes that move the star the same way give Swift's message, no calibration and no NaN pulse.</summary>
    [Fact]
    public async Task ParallelResponsesAreRejected()
    {
        await using var rig = new Rig(altitudeAngle: 200);
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("The two axes moved the star in nearly the same direction. Check the star stays in view and try again.", c.State.Message);
        Assert.Null(c.Calibration);
        Assert.False(c.State.IsCalibrated);
        await rig.AssertStill();
    }

    /// <summary>A star that does not move when a motor runs gives Swift's message.</summary>
    [Fact]
    public async Task AStarThatDoesNotMoveIsReported()
    {
        await using var rig = new Rig(measure: _ => Task.FromResult<StarFix?>(new StarFix(new Point2(10, 10), 960, 540)));
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("The star did not move when the azimuth motor ran. Is the mount powered and the clutch locked?", c.State.Message);
        Assert.Equal(3, rig.Controller.Calls("MoveAsync"));
        await rig.AssertStill();
    }

    /// <summary>A drop during a calibration cancels it: no motor running and state Reconnecting.</summary>
    [Fact]
    public async Task ADropDuringACalibrationLeavesNothingRunning()
    {
        Rig? self = null;
        await using var rig = new Rig(measure: async n =>
        {
            if (n == 3)
            {
                self!.Mount.FailNextConnects(int.MaxValue);
                await self.Mount.SimulateConnectionLossAsync();
            }
            return await self!.Seen();
        });
        self = rig;
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e12 };
        await rig.Connect();
        await c.Calibrate();
        await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting && !c.IsAutomating);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Null(c.Calibration);
        await rig.AssertStill();
        Assert.Equal(MountConnectionKind.Reconnecting, c.State.Connection.Kind);
    }

    /// <summary>A drop during a goto cancels the slew: StopAll is asked for, no motor running and state Reconnecting.</summary>
    [Fact]
    public async Task ADropDuringAGotoLeavesNothingRunning()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { SlewTimeout = 1e9, ReconnectFor = 1e12 };
        await rig.Connect();
        rig.Mount.SetGotoSpeed(10);
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor("the slew to start", () => c.State.Activity == MountActivity.Slewing("Deneb"));
        int stopAlls = rig.Controller.Calls("StopAllAsync");
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting && !c.IsAutomating);
        // The coordinator itself asks for the stop (the simulated mount also stops on a loss, so motion alone proves nothing).
        await WaitFor("the slew's stop-all", () => rig.Controller.Calls("StopAllAsync") > stopAlls);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        await rig.AssertStill();
        Assert.Equal(MountConnectionKind.Reconnecting, c.State.Connection.Kind);
    }

    /// <summary>Stop during each automation, with a move in flight, ends with both axes stopped.</summary>
    /// <param name="what">calibrate, recenter, search or slew.</param>
    [Theory]
    [InlineData("calibrate")]
    [InlineData("recenter")]
    [InlineData("search")]
    [InlineData("slew")]
    public async Task StopDuringAnAutomationStopsBothAxes(string what)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { SlewTimeout = 1e9 };
        await rig.Connect();
        if (what != "calibrate") await c.SetCalibration(TestCalibration());
        TaskCompletionSource? gate = null;
        switch (what)
        {
            case "calibrate":
                gate = rig.Controller.ArmMoveGate(skip: 1);
                await c.Calibrate();
                break;
            case "recenter":
                rig.Field.Move(new Point2(-180, 90));
                gate = rig.Controller.ArmMoveGate();
                await c.Recenter();
                break;
            case "search":
                await c.Observe(await rig.Seen());
                rig.Field.Move(new Point2(-330, 330) - (await rig.Measure()).Offset);
                gate = rig.Controller.ArmMoveGate();
                await c.Recenter();
                break;
            default:
                rig.Mount.SetGotoSpeed(10);
                await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
                await WaitFor("the slew to start", () => c.State.Activity == MountActivity.Slewing("Deneb"));
                break;
        }
        if (gate is not null) await rig.Controller.MoveEntered.Task.WaitAsync(Patience);
        int stops = rig.Controller.Calls("StopAsync:done");
        await c.Stop();
        Assert.False(c.IsAutomating);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        gate?.SetResult(); // the move in flight now reaches the mount; the cancelled pulse must stop it
        if (gate is not null) await WaitFor("the pulse's stop", () => rig.Controller.Calls("StopAsync:done") > stops);
        Assert.True(rig.Controller.Calls("StopAllAsync:done") >= 1);
        await rig.AssertStill();
        Assert.Equal(0, rig.Controller.Calls("StopAsync:cancellable"));
        Assert.False(c.IsAutomating);
    }

    /// <summary>A jog overrides an automation, and an automation ends a jog.</summary>
    [Fact]
    public async Task JogAndAutomationOverrideEachOther()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        await c.SetCalibration(TestCalibration());
        rig.Field.Move(new Point2(-180, 90));
        TaskCompletionSource gate = rig.Controller.ArmMoveGate();
        await c.Recenter();
        await rig.Controller.MoveEntered.Task.WaitAsync(Patience);
        await c.Jog(JogDirection.Left);
        Assert.False(c.IsAutomating);
        Assert.Equal(MountActivityKind.Jogging, c.State.Activity.Kind);
        gate.SetResult();
        int before = rig.AutomationChanges;
        await c.Recenter();
        await WaitFor("the recenter to start", () => rig.AutomationChanges > before);
        Assert.NotEqual(MountActivityKind.Jogging, c.State.Activity.Kind);
        await WaitFor("the recenter", () => !c.IsAutomating);
        // The endless jog ran in virtual time, so the star may be far away now: only the stops matter here.
        Assert.True(rig.Controller.Calls("StopAsync:done") >= 1);
        await rig.AssertStill();
    }

    /// <summary>A link drop invalidates jog moves still queued behind a slow command: they are never sent.</summary>
    [Fact]
    public async Task ADropInvalidatesQueuedJogMoves()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9, ReconnectFor = 1e12 };
        await rig.Connect();
        TaskCompletionSource gate = rig.Controller.ArmMoveGate();
        await c.Jog(JogDirection.Right);
        await rig.Controller.MoveEntered.Task.WaitAsync(Patience);
        await c.Jog(JogDirection.Up); // queues "stop azimuth" and "move altitude" behind the slow move
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting);
        gate.SetResult();
        await WaitFor("the queued stop", () => rig.Controller.Calls("StopAsync") >= 1);
        await Settle(null, 20);
        Assert.Equal(1, rig.Controller.Calls("MoveAsync"));
        await rig.AssertStill();
    }

    // ---------------------------------------------------------------- A mount that may still be moving

    /// <summary>The motor commands that reached the mount, in order.</summary>
    /// <param name="rig">The rig.</param>
    /// <returns>"MoveAsync:done", "StopAsync:done" and "StopAllAsync:done".</returns>
    private static string[] MotorCommands(Rig rig) =>
        rig.Controller.Order.Where(n => n is "MoveAsync:done" or "StopAsync:done" or "StopAllAsync:done").ToArray();

    /// <summary>
    /// A mount whose link dropped while it was moving is stopped by the next connect, whether the user gave up on
    /// reconnecting or the app did. Until then the app says that it may still be moving.
    /// </summary>
    /// <param name="giveUp">Whether the app gave up, instead of the user.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConnectingStopsAMountThatWasLeftMoving(bool giveUp)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = giveUp ? 5 : 1e12, JogTimeout = 1e9 };
        await rig.Connect();
        await c.Jog(JogDirection.Right);
        rig.Controller.StopsUnconfirmed = true;
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        MountConnectionKind expected = giveUp ? MountConnectionKind.Failed : MountConnectionKind.Reconnecting;
        await WaitFor("the drop", () => c.State.Connection.Kind == expected, rig.Clock);
        if (!giveUp) await c.DisconnectAsync();
        Assert.Equal(MountCoordinator.LeftMoving, c.State.Message);

        await rig.Connect(); // fails, so the mount is still moving
        Assert.Equal(MountConnectionKind.Failed, c.State.Connection.Kind);
        Assert.Equal(MountCoordinator.LeftMoving, c.State.Message);

        rig.Controller.StopsUnconfirmed = false;
        rig.Mount.FailNextConnects(0);
        int stops = rig.Controller.Calls("StopAllAsync:done");
        await rig.Connect();
        Assert.Equal(stops + 1, rig.Controller.Calls("StopAllAsync:done"));
        Assert.Null(c.State.Message);
        Assert.True(await c.DisconnectAsync());
        Assert.Null(c.State.Message);
    }

    /// <summary>A connect stops nothing when nothing was left moving: the hand control may be slewing.</summary>
    [Fact]
    public async Task ConnectingLeavesAMountAloneThatWasNotLeftMoving()
    {
        await using var rig = new Rig();
        await rig.Connect();
        await rig.Mount.SimulateConnectionLossAsync();
        await rig.Coordinator.DisconnectAsync();
        int stops = rig.Controller.Calls("StopAllAsync");
        await rig.Connect();
        Assert.Equal(stops, rig.Controller.Calls("StopAllAsync"));
    }

    /// <summary>When the stop at a connect or reconnect is not confirmed, the app says so instead of looking idle.</summary>
    /// <param name="reconnect">Whether the app reconnects by itself.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnconfirmedStopAfterADropIsSaid(bool reconnect)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e12, JogTimeout = 1e9 };
        await rig.Connect(stopTracking: true);
        await c.Jog(JogDirection.Right);
        rig.Controller.StopsUnconfirmed = true;
        if (!reconnect) rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        if (!reconnect)
        {
            await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting);
            await c.DisconnectAsync();
            rig.Mount.FailNextConnects(0);
            await rig.Connect(stopTracking: true);
        }
        await WaitFor("the warning", () => c.State.Connection.IsConnected && c.State.Message == MountCoordinator.MayBeMoving, rig.Clock);
        rig.Controller.StopsUnconfirmed = false;
        await c.Stop();
        await WaitFor("the warning to go", () => c.State.Message is null);
    }

    /// <summary>Stopping the simulated mount says nothing about the real one, which is stopped once it is back.</summary>
    [Fact]
    public async Task TheSimulatedMountDoesNotSettleTheRealOnesStop()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e12, JogTimeout = 1e9 };
        await c.ConnectAsync(rig.Controller, simulated: false, stopTracking: false);
        await c.Jog(JogDirection.Right);
        rig.Controller.StopsUnconfirmed = true;
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting);
        await c.DisconnectAsync();
        rig.Controller.StopsUnconfirmed = false;
        rig.Mount.FailNextConnects(0);

        var simulated = new RecordingController(new SimulatedMount(_ => Task.CompletedTask, clock: rig.Clock, tickInterval: null));
        await c.ConnectAsync(simulated, simulated: true, stopTracking: false);
        Assert.Equal(0, simulated.Calls("StopAllAsync"));
        Assert.False(await c.DisconnectAsync());

        int stops = rig.Controller.Calls("StopAllAsync:done");
        await c.ConnectAsync(rig.Controller, simulated: false, stopTracking: false);
        Assert.Equal(stops + 1, rig.Controller.Calls("StopAllAsync:done"));
        Assert.True(await c.DisconnectAsync());
    }

    /// <summary>An arrow held during an automation moves the mount until it is let go: the automation's last stop comes first.</summary>
    /// <param name="what">recenter or slew.</param>
    [Theory]
    [InlineData("recenter")]
    [InlineData("slew")]
    public async Task AnArrowDuringAnAutomationKeepsMoving(string what)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        await c.SetCalibration(TestCalibration());
        TaskCompletionSource gate;
        if (what == "recenter")
        {
            rig.Field.Move(new Point2(-180, 90));
            gate = rig.Controller.ArmMoveGate();
            await c.Recenter();
            await rig.Controller.MoveEntered.Task.WaitAsync(Patience);
        }
        else
        {
            gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            rig.Controller.OnGoto = () => gate.Task;
            await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
            await WaitFor("the first goto", () => rig.Controller.Calls("GotoAsync") == 1);
        }
        string stop = what == "recenter" ? "StopAsync:done" : "StopAllAsync:done";
        int stops = rig.Controller.Calls(stop);
        await c.Jog(JogDirection.Left);
        gate.SetResult();
        await WaitFor("the automation's stop", () => rig.Controller.Calls(stop) > stops);
        for (int i = 0; i < 5; i++) await c.Jog(JogDirection.Left); // still held
        await Settle(null);
        Assert.Equal(MountActivityKind.Jogging, c.State.Activity.Kind);
        Assert.Equal("MoveAsync:done", MotorCommands(rig)[^1]);
        Point2 before = (await rig.Measure()).Offset;
        rig.Clock.Advance(1);
        Assert.True(((await rig.Measure()).Offset - before).Length > 5, "the arrow should move the star");
        await c.Jog(null);
        await WaitFor("the arrow's stop", () => MotorCommands(rig)[^1] == "StopAsync:done");
        await rig.AssertStill();
    }

    /// <summary>An automation started right after Stop waits for the stopped one's last command, which could cut its first move short.</summary>
    [Fact]
    public async Task AnAutomationAfterStopWaitsForTheStoppedOne()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        await c.SetCalibration(TestCalibration());
        rig.Field.Move(new Point2(-180, 90));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Controller.OnGoto = () => gate.Task;
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.4, [MountAxis.Altitude] = 0.2 }, "Deneb");
        await WaitFor("the first goto", () => rig.Controller.Calls("GotoAsync") == 1);
        await c.Stop();
        await c.Recenter();
        await Settle(null);
        Assert.Equal(0, rig.Controller.Calls("MoveAsync"));
        gate.SetResult();
        await WaitFor("the recenter", () => !c.IsAutomating);
        Assert.True(rig.Controller.Calls("MoveAsync") > 0);
        await rig.AssertStill();
    }

    /// <summary>Stop also drops arrow moves that wait behind a slow command.</summary>
    [Fact]
    public async Task StopDropsQueuedJogMoves()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { JogTimeout = 1e9 };
        await rig.Connect();
        TaskCompletionSource gate = rig.Controller.ArmMoveGate();
        await c.Jog(JogDirection.Right);
        await rig.Controller.MoveEntered.Task.WaitAsync(Patience);
        await c.Jog(JogDirection.Up);
        await c.Stop();
        gate.SetResult();
        await WaitFor("the queued stops", () => rig.Controller.Calls("StopAsync:done") >= 2);
        await Settle(null, 20);
        Assert.Equal(1, rig.Controller.Calls("MoveAsync"));
        await rig.AssertStill();
    }

    // ---------------------------------------------------------------- Review fixes

    /// <summary>A slew with a NaN or infinite target is refused before any goto: a clear message and nothing moves.</summary>
    /// <param name="badAxis">The axis with the bad target (the other gets 0.1).</param>
    /// <param name="value">nan, inf or -inf.</param>
    [Theory]
    [InlineData("azimuth", "nan")]
    [InlineData("azimuth", "inf")]
    [InlineData("azimuth", "-inf")]
    [InlineData("altitude", "nan")]
    [InlineData("altitude", "inf")]
    [InlineData("altitude", "-inf")]
    public async Task ASlewToANonFiniteTargetMovesNothing(string badAxis, string value)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        double bad = value switch { "nan" => double.NaN, "inf" => double.PositiveInfinity, _ => double.NegativeInfinity };
        var targets = new Dictionary<MountAxis, double>
        {
            [MountAxis.Azimuth] = badAxis == "azimuth" ? bad : 0.1,
            [MountAxis.Altitude] = badAxis == "altitude" ? bad : 0.1,
        };
        await c.Slew(targets, "Vega");
        await WaitFor("the slew to be refused", () => !c.IsAutomating);
        Assert.Equal("Could not work out where Vega is.", c.State.Message);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Equal(0, rig.Controller.Calls("GotoAsync"));
        Assert.Equal(0, rig.Controller.Calls("MoveAsync"));
        IReadOnlyDictionary<MountAxis, double> at = (await c.AxisPositionsAsync())!;
        Assert.Equal(0, at[MountAxis.Azimuth]);
        Assert.Equal(0, at[MountAxis.Altitude]);
        await rig.AssertStill();
    }

    /// <summary>
    /// A drop while a calibration pulse's motion is in flight: the coordinator itself asks for the axis to stop
    /// (with CancellationToken.None), the activity ends and the state is Reconnecting.
    /// </summary>
    [Fact]
    public async Task ADropMidPulseStopsTheAxis()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { ReconnectFor = 1e12 };
        await rig.Connect();
        TaskCompletionSource gate = rig.CheckedClock.ArmSleepGate(0.8); // the first calibration pulse
        await c.Calibrate();
        await rig.CheckedClock.SleepEntered.Task.WaitAsync(Patience);
        Assert.Equal(1, rig.Controller.Calls("MoveAsync:done")); // the motor is running
        int stops = rig.Controller.Calls("StopAsync") + rig.Controller.Calls("StopAllAsync");
        rig.Mount.FailNextConnects(int.MaxValue);
        await rig.Mount.SimulateConnectionLossAsync();
        await WaitFor("the drop", () => c.State.Connection.Kind == MountConnectionKind.Reconnecting && !c.IsAutomating);
        gate.SetResult();
        await WaitFor("the pulse's stop", () => rig.Controller.Calls("StopAsync") + rig.Controller.Calls("StopAllAsync") > stops);
        Assert.Equal(0, rig.Controller.Calls("StopAsync:cancellable"));
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Equal(MountConnectionKind.Reconnecting, c.State.Connection.Kind);
        Assert.False(c.IsAutomating);
        await rig.AssertStill();
    }

    /// <summary>A calibration whose moves fail: the error message, a stop-all, and the activity cleared.</summary>
    [Fact]
    public async Task ACalibrationWithFailingMovesStopsAndReports()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailMoves = true;
        await c.Calibrate();
        await WaitFor("the calibration to end", () => !c.IsAutomating);
        Assert.Equal("The motor refused to move.", c.State.Message);
        Assert.True(rig.Controller.Calls("StopAllAsync") >= 1);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.Null(c.Calibration);
        await rig.AssertStill();
    }

    /// <summary>A slew whose goto or slew-done query fails: the error message, a stop-all, and the activity cleared.</summary>
    /// <param name="failure">goto or slewDone.</param>
    [Theory]
    [InlineData("goto")]
    [InlineData("slewDone")]
    public async Task ASlewWithAFailingMountStopsAndReports(string failure)
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        if (failure == "goto") rig.Controller.FailGotos = true;
        else rig.Controller.FailSlewDone = true;
        await c.Slew(new Dictionary<MountAxis, double> { [MountAxis.Azimuth] = 0.1, [MountAxis.Altitude] = 0.2 }, "Vega");
        await WaitFor("the slew to end", () => !c.IsAutomating);
        Assert.Equal(failure == "goto" ? "The mount did not answer (goto)." : "The mount did not answer (slew done).", c.State.Message);
        Assert.True(rig.Controller.Calls("StopAllAsync") >= 1);
        Assert.Equal(MountActivity.Idle, c.State.Activity);
        Assert.DoesNotContain(c.Log, e => e.Text == "Arrived at Vega");
        await rig.AssertStill();
    }

    /// <summary>Axis positions that cannot be read give null and the error message.</summary>
    [Fact]
    public async Task FailingAxisPositionsGiveNullAndAMessage()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        await rig.Connect();
        rig.Controller.FailPositions = true;
        Assert.Null(await c.AxisPositionsAsync());
        Assert.Equal("The mount did not answer (position).", c.State.Message);
        Assert.False(c.IsAutomating);
    }

    /// <summary>A search with widely spaced places reaches the 30 s pulse cap and never asks for more.</summary>
    [Fact]
    public async Task ASearchCapsItsPulsesAt30Seconds()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        c.Tuning = c.Tuning with { SearchStep = 10 }; // 5400 px apart: about 45 s at rate 5
        await rig.Connect();
        await c.SetCalibration(TestCalibration());
        await c.Observe(await rig.Seen()); // seen in the middle
        rig.Field.Move(new Point2(1e6, 1e6)); // never found
        await c.Recenter();
        await WaitFor("the search to give up", () => !c.IsAutomating);
        Assert.Equal("Could not find the star nearby. Move it back into view and try again.", c.State.Message);
        IReadOnlyList<double> sleeps = rig.CheckedClock.Sleeps;
        Assert.Contains(30.0, sleeps);
        Assert.All(sleeps, s => Assert.True(s <= 30, $"{s}"));
        await rig.AssertStill();
    }

    /// <summary>
    /// A ConnectionLost raised while the controller is still inside its ConnectAsync (state Connecting, then
    /// Reconnecting) is not dropped: it is replayed once the connect succeeds, both for the first connect and for
    /// a reconnect attempt, so the coordinator reconnects again and ends up really connected.
    /// </summary>
    [Fact]
    public async Task ConnectionLostDuringConnectIsReplayed()
    {
        await using var rig = new Rig();
        MountCoordinator c = rig.Coordinator;
        var dropping = new LostDuringConnectController(rig.Mount, dropOnConnects: 2);
        await c.ConnectAsync(dropping, simulated: true, stopTracking: false);
        // The reconnect shows Connected before it logs "Reconnected after…", stops the axes and sets the message,
        // so wait for the message too: it is the reconnect's last step.
        await WaitFor("the replayed drops to be handled", () => dropping.Connects == 3
            && c.State.Connection.Kind == MountConnectionKind.Connected
            && c.State.Message == "Reconnected to the mount.", rig.Clock);
        Assert.Equal(2, rig.LogCount("Connection lost: Fake drop. Reconnecting\u2026"));
        Assert.Equal(2, rig.LogCount("Reconnected after 1 attempt"));
        Assert.Equal("Reconnected to the mount.", c.State.Message);
        await Settle(rig.Clock);
        Assert.Equal(3, dropping.Connects);
        Assert.Equal(MountConnectionKind.Connected, c.State.Connection.Kind);
    }

    /// <summary>
    /// Wraps a controller; during each of its first connects it raises ConnectionLost and returns only after the
    /// coordinator's reader has handled that item (it asked for the next one), so the drop is always seen while
    /// the coordinator is still connecting.
    /// </summary>
    internal sealed class LostDuringConnectController : IMountController
    {
        /// <summary>The real controller.</summary>
        private readonly IMountController inner;

        /// <summary>The hand-off ConnectionLost stream.</summary>
        private readonly HandOffStream lost = new();

        /// <summary>How many of the first connects raise a drop; 0 or more.</summary>
        private readonly int dropOnConnects;

        /// <summary>Backing field of <see cref="Connects"/>.</summary>
        private int connects;

        /// <summary>Wraps a controller.</summary>
        /// <param name="inner">The controller.</param>
        /// <param name="dropOnConnects">How many of the first connects raise a drop; 0 or more.</param>
        public LostDuringConnectController(IMountController inner, int dropOnConnects)
        {
            this.inner = inner;
            this.dropOnConnects = dropOnConnects;
        }

        /// <summary>How many connects succeeded so far.</summary>
        public int Connects => Volatile.Read(ref connects);

        /// <inheritdoc/>
        public IAsyncEnumerable<MountLogEntry> Log => inner.Log;

        /// <inheritdoc/>
        public IAsyncEnumerable<string> ConnectionLost => lost;

        /// <inheritdoc/>
        public async Task<string> ConnectAsync(CancellationToken cancellationToken)
        {
            string description = await inner.ConnectAsync(cancellationToken);
            if (Interlocked.Increment(ref connects) <= dropOnConnects) await lost.HandOverAsync("Fake drop.");
            return description;
        }

        /// <inheritdoc/>
        public Task DisconnectAsync() => inner.DisconnectAsync();

        /// <inheritdoc/>
        public Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken) =>
            inner.MoveAsync(axis, direction, rate, cancellationToken);

        /// <inheritdoc/>
        public Task StopAsync(MountAxis axis, CancellationToken cancellationToken) => inner.StopAsync(axis, cancellationToken);

        /// <inheritdoc/>
        public Task<bool> StopAllAsync() => inner.StopAllAsync();

        /// <inheritdoc/>
        public Task StopTrackingAsync(CancellationToken cancellationToken) => inner.StopTrackingAsync(cancellationToken);

        /// <inheritdoc/>
        public Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken) => inner.PositionsAsync(cancellationToken);

        /// <inheritdoc/>
        public Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken) => inner.GotoAsync(axis, position, cancellationToken);

        /// <inheritdoc/>
        public Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken) => inner.IsSlewDoneAsync(axis, cancellationToken);

        /// <inheritdoc/>
        public Task PingAsync(CancellationToken cancellationToken) => inner.PingAsync(cancellationToken);
    }

    /// <summary>
    /// A single-reader stream whose <see cref="HandOverAsync"/> completes only once the reader has handled the
    /// item (it asked for the next one, or stopped reading).
    /// </summary>
    internal sealed class HandOffStream : IAsyncEnumerable<string>
    {
        /// <summary>Guards the fields below.</summary>
        private readonly object gate = new();

        /// <summary>An item handed over before the reader asked for it, or null.</summary>
        private string? pending;

        /// <summary>Completed once <see cref="pending"/> has been handled, or null.</summary>
        private TaskCompletionSource? pendingHandled;

        /// <summary>The reader waiting for an item, or null.</summary>
        private TaskCompletionSource<bool>? waiter;

        /// <summary>The item given to the reader last, or null.</summary>
        private string? current;

        /// <summary>Completed once the item given out last has been handled, or null.</summary>
        private TaskCompletionSource? handled;

        /// <summary>Gives the reader an item and waits until it has handled it. One hand-over at a time.</summary>
        /// <param name="item">The item.</param>
        /// <returns>A task that completes once the reader asks for the next item or stops reading.</returns>
        public Task HandOverAsync(string item)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool>? reader;
            lock (gate)
            {
                reader = waiter;
                waiter = null;
                if (reader is null)
                {
                    pending = item;
                    pendingHandled = done;
                }
                else
                {
                    current = item;
                    handled = done;
                }
            }
            reader?.TrySetResult(true);
            return done.Task;
        }

        /// <inheritdoc/>
        public IAsyncEnumerator<string> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Reader(this, cancellationToken);

        /// <summary>Asks for the next item; the previous one counts as handled.</summary>
        /// <param name="token">Cancels the wait.</param>
        /// <returns>True with an item; cancelled when <paramref name="token"/> fires first.</returns>
        private ValueTask<bool> NextAsync(CancellationToken token)
        {
            TaskCompletionSource? previous;
            TaskCompletionSource<bool>? wait = null;
            lock (gate)
            {
                previous = handled;
                handled = null;
                if (pending is string item)
                {
                    current = item;
                    handled = pendingHandled;
                    pending = null;
                    pendingHandled = null;
                }
                else
                {
                    wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    waiter = wait;
                }
            }
            previous?.TrySetResult();
            if (wait is null) return new ValueTask<bool>(true);
            token.Register(() => wait.TrySetCanceled(token));
            return new ValueTask<bool>(wait.Task);
        }

        /// <summary>Stops reading: an item in hand counts as handled.</summary>
        private void Finish()
        {
            TaskCompletionSource? previous;
            lock (gate)
            {
                previous = handled;
                handled = null;
                waiter = null;
            }
            previous?.TrySetResult();
        }

        /// <summary>The item given to the reader last.</summary>
        private string Current => current ?? "";

        /// <summary>The enumerator of one read.</summary>
        /// <param name="owner">The stream.</param>
        /// <param name="token">Cancels the read.</param>
        private sealed class Reader(HandOffStream owner, CancellationToken token) : IAsyncEnumerator<string>
        {
            /// <inheritdoc/>
            public string Current => owner.Current;

            /// <inheritdoc/>
            public ValueTask<bool> MoveNextAsync() => owner.NextAsync(token);

            /// <inheritdoc/>
            public ValueTask DisposeAsync()
            {
                owner.Finish();
                return ValueTask.CompletedTask;
            }
        }
    }
}
