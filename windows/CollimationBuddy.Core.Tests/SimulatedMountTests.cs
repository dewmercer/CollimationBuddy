// windows/CollimationBuddy.Core.Tests/SimulatedMountTests.cs
// Purpose:
//   Tests for SimulatedMount on a VirtualMountClock with no ticker: motion integration, goto, position
//   wrapping, error cases, test hooks and concurrency. Swift tests this class only through the
//   coordinator tests, so these are new.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="SimulatedMount"/>.</summary>
public class SimulatedMountTests
{
    /// <summary>No cancellation.</summary>
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Generous bound so a hung read fails the test instead of the run.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>A mount plus the virtual clock and the star offsets it reported.</summary>
    private sealed class Rig
    {
        /// <summary>The clock.</summary>
        public VirtualMountClock Clock { get; } = new();

        /// <summary>Every offset passed to moveStar, in order.</summary>
        public List<Point2> Moves { get; } = new();

        /// <summary>The mount under test.</summary>
        public SimulatedMount Mount { get; }

        /// <summary>Creates the rig.</summary>
        /// <param name="moveStar">Replaces the recording callback when given (it still receives nothing recorded).</param>
        public Rig(Func<Point2, Task>? moveStar = null)
        {
            Mount = new SimulatedMount(moveStar ?? (p => { lock (Moves) Moves.Add(p); return Task.CompletedTask; }),
                clock: Clock, tickInterval: null);
        }

        /// <summary>Sum of the offsets so far.</summary>
        public Point2 Total
        {
            get
            {
                lock (Moves) return Moves.Aggregate(Point2.Zero, (a, b) => a + b);
            }
        }

        /// <summary>Connects.</summary>
        /// <returns>A task.</returns>
        public async Task ConnectAsync() => await Mount.ConnectAsync(None);
    }

    /// <summary>Asserts two doubles are within the parity tolerance.</summary>
    /// <param name="expected">Expected.</param>
    /// <param name="actual">Actual.</param>
    private static void Near(double expected, double actual) =>
        Assert.True(Math.Abs(actual - expected) <= 1e-6 + 1e-9 * Math.Abs(expected), $"expected {expected:R}, got {actual:R}");

    /// <summary>Reads exactly <paramref name="count"/> log texts.</summary>
    /// <param name="mount">The mount.</param>
    /// <param name="count">How many entries are already buffered.</param>
    /// <returns>The texts.</returns>
    private static async Task<List<MountLogEntry>> LogAsync(SimulatedMount mount, int count)
    {
        using var cts = new CancellationTokenSource(Patience);
        var items = new List<MountLogEntry>();
        await foreach (var e in mount.Log.WithCancellation(cts.Token))
        {
            items.Add(e);
            if (items.Count == count) break;
        }
        return items;
    }

    /// <summary>Move then stop moves the star by exactly speed x time along the axis vector.</summary>
    [Fact]
    public async Task MoveThenStopMovesStarBySpeedTimesTime()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        rig.Clock.Advance(2);
        await rig.Mount.StopAsync(MountAxis.Azimuth, None);
        double turn = SlewRate.Speed(5) * 2 * 0.25;
        double a = 200 * Math.PI / 180;
        Near(Math.Cos(a) * turn, rig.Total.X);
        Near(Math.Sin(a) * turn, rig.Total.Y);
        Assert.Single(rig.Moves);
        // Time after the stop moves nothing.
        rig.Clock.Advance(5);
        await rig.Mount.SyncAsync();
        Assert.Single(rig.Moves);
    }

    /// <summary>The altitude axis uses its own vector and a negative direction reverses it.</summary>
    [Fact]
    public async Task AltitudeNegativeUsesItsVector()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Altitude, MoveDirection.Negative, 3, None);
        rig.Clock.Advance(1.5);
        await rig.Mount.SyncAsync();
        double turn = -SlewRate.Speed(3) * 1.5 * 0.25;
        double a = 115 * Math.PI / 180;
        Near(Math.Cos(a) * turn, rig.Total.X);
        Near(Math.Sin(a) * turn, rig.Total.Y);
    }

    /// <summary>Reversing direction returns the star part of the way back.</summary>
    [Fact]
    public async Task ReversingDirectionNetsOut()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 4, None);
        rig.Clock.Advance(1);
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Negative, 4, None);
        rig.Clock.Advance(1);
        await rig.Mount.StopAsync(MountAxis.Azimuth, None);
        Near(0, rig.Total.X);
        Near(0, rig.Total.Y);
        Assert.Equal(2, rig.Moves.Count);
    }

    /// <summary>moveStar is called only for a non-zero offset: no time, no call.</summary>
    [Fact]
    public async Task NoMoveStarWhenNothingMoved()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.SyncAsync();
        rig.Clock.Advance(3);
        await rig.Mount.SyncAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 0, None);
        Assert.Empty(rig.Moves);
    }

    /// <summary>A goto takes the short way round, here backwards across the 0/1 boundary, and stops on target.</summary>
    [Fact]
    public async Task GotoShortWayBackwardsAcrossBoundary()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.GotoAsync(MountAxis.Azimuth, 0.98, None);
        Assert.False(await rig.Mount.IsSlewDoneAsync(MountAxis.Azimuth, None));
        rig.Clock.Advance(1);
        Assert.False(await rig.Mount.IsSlewDoneAsync(MountAxis.Azimuth, None));
        rig.Clock.Advance(1);
        Assert.True(await rig.Mount.IsSlewDoneAsync(MountAxis.Azimuth, None));
        var p = await rig.Mount.PositionsAsync(None);
        Near(0.98, p[MountAxis.Azimuth]);
        // 0.02 of a turn backwards, 25920 arcsec, in the azimuth direction.
        double turn = -0.02 * 1_296_000 * 0.25;
        double a = 200 * Math.PI / 180;
        Near(Math.Cos(a) * turn, rig.Total.X);
        Near(Math.Sin(a) * turn, rig.Total.Y);
    }

    /// <summary>A goto from 0.98 to 0.02 goes forwards across the boundary.</summary>
    [Fact]
    public async Task GotoShortWayForwardsAcrossBoundary()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.GotoAsync(MountAxis.Altitude, 0.98, None);
        rig.Clock.Advance(10);
        await rig.Mount.GotoAsync(MountAxis.Altitude, 0.02, None);
        rig.Clock.Advance(10);
        Assert.True(await rig.Mount.IsSlewDoneAsync(MountAxis.Altitude, None));
        Near(0.02, (await rig.Mount.PositionsAsync(None))[MountAxis.Altitude]);
    }

    /// <summary>A goto stopped partway leaves the axis there and done.</summary>
    [Fact]
    public async Task PartialGotoStoppedByStop()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        rig.Mount.SetGotoSpeed(1000);
        await rig.Mount.GotoAsync(MountAxis.Altitude, 0.25, None);
        rig.Clock.Advance(100);
        Assert.False(await rig.Mount.IsSlewDoneAsync(MountAxis.Altitude, None));
        await rig.Mount.StopAsync(MountAxis.Altitude, None);
        Assert.True(await rig.Mount.IsSlewDoneAsync(MountAxis.Altitude, None));
        rig.Clock.Advance(100);
        Near(100_000.0 / 1_296_000, (await rig.Mount.PositionsAsync(None))[MountAxis.Altitude]);
    }

    /// <summary>Positions wrap into [0, 1), including negative angles.</summary>
    [Fact]
    public async Task PositionsWrapIncludingNegative()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Negative, 9, None);
        rig.Clock.Advance(0.25);
        await rig.Mount.StopAsync(MountAxis.Azimuth, None);
        var p = await rig.Mount.PositionsAsync(None);
        Near(1 - 3600.0 / 1_296_000, p[MountAxis.Azimuth]);
        Near(0, p[MountAxis.Altitude]);
        await rig.Mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 9, None);
        rig.Clock.Advance(90 + 0.5);
        p = await rig.Mount.PositionsAsync(None);
        Assert.InRange(p[MountAxis.Altitude], 0, 1 - 1e-12);
        Near((14400.0 * 90.5 / 1_296_000) % 1, p[MountAxis.Altitude]);
    }

    /// <summary>Every command except connect, disconnect and StopAll throws NotConnected when not connected.</summary>
    [Fact]
    public async Task NotConnectedThrows()
    {
        var m = new Rig().Mount;
        // Checks that a call fails because the mount is not connected.
        async Task Expect(Func<Task> call)
        {
            var e = await Assert.ThrowsAsync<MountException>(call);
            Assert.Equal(MountErrorKind.NotConnected, e.Kind);
        }
        await Expect(() => m.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 3, None));
        await Expect(() => m.StopAsync(MountAxis.Azimuth, None));
        await Expect(() => m.PositionsAsync(None));
        await Expect(() => m.GotoAsync(MountAxis.Azimuth, 0.5, None));
        await Expect(() => m.IsSlewDoneAsync(MountAxis.Azimuth, None));
        await Expect(() => m.PingAsync(None));
        await Expect(() => m.StopTrackingAsync(None));
    }

    /// <summary>FailNextConnects(n) fails n attempts, then a connect succeeds.</summary>
    [Fact]
    public async Task FailNextConnectsThenSucceeds()
    {
        var m = new Rig().Mount;
        m.FailNextConnects(2);
        for (int i = 0; i < 2; i++)
        {
            var e = await Assert.ThrowsAsync<MountException>(() => m.ConnectAsync(None));
            Assert.Equal(MountException.ConnectionFailed("simulated failure"), e);
        }
        Assert.Equal("Simulated", await m.ConnectAsync(None));
        await m.PingAsync(None);
        var log = await LogAsync(m, 5);
        Assert.Equal(new[]
        {
            "Simulated mount: connection refused", "Simulated mount: connection refused", "Simulated mount connected",
        }, log.Take(3).Select(l => l.Text));
        Assert.Equal(new[] { 1, 2, 3 }, log.Take(3).Select(l => l.Id));
        Assert.All(log, l => Assert.Equal(MountLogEntry.LineKind.Info, l.Kind));
    }

    /// <summary>Silent mode: connect fails with "timed out" and ping times out.</summary>
    [Fact]
    public async Task SilentModeTimesOut()
    {
        var m = new Rig().Mount;
        m.SetAnswering(false);
        var e = await Assert.ThrowsAsync<MountException>(() => m.ConnectAsync(None));
        Assert.Equal(MountException.ConnectionFailed("timed out"), e);
        m.SetAnswering(true);
        await m.ConnectAsync(None);
        m.SetAnswering(false);
        var t = await Assert.ThrowsAsync<MountException>(() => m.PingAsync(None));
        Assert.Equal(MountException.Timeout("ping"), t);
        m.SetAnswering(true);
        await m.PingAsync(None);
    }

    /// <summary>Connection loss yields once and stops the motors.</summary>
    [Fact]
    public async Task ConnectionLossYieldsOnceAndStopsMotors()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        rig.Clock.Advance(1);
        await rig.Mount.SimulateConnectionLossAsync();
        int calls = rig.Moves.Count;
        Assert.Equal(1, calls);
        using var cts = new CancellationTokenSource(Patience);
        string? reason = null;
        await foreach (string r in rig.Mount.ConnectionLost.WithCancellation(cts.Token)) { reason = r; break; }
        Assert.Equal("Simulated connection loss", reason);
        rig.Clock.Advance(5);
        await Assert.ThrowsAsync<MountException>(() => rig.Mount.PingAsync(None));
        await rig.ConnectAsync();
        rig.Clock.Advance(5);
        await rig.Mount.SyncAsync();
        Assert.Equal(calls, rig.Moves.Count);
        // Nothing further was yielded.
        using var brief = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        int extra = 0;
        await foreach (string _ in rig.Mount.ConnectionLost.WithCancellation(brief.Token)) extra++;
        Assert.Equal(0, extra);
    }

    /// <summary>Disconnect applies the motion so far, clears it and logs.</summary>
    [Fact]
    public async Task DisconnectSyncsAndClears()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 6, None);
        rig.Clock.Advance(2);
        await rig.Mount.DisconnectAsync();
        Assert.Single(rig.Moves);
        rig.Clock.Advance(2);
        await rig.ConnectAsync();
        await rig.Mount.SyncAsync();
        Assert.Single(rig.Moves);
        var log = await LogAsync(rig.Mount, 3);
        Assert.Equal("Simulated mount disconnected", log[2].Text);
    }

    /// <summary>StopAll never throws, even when not connected.</summary>
    [Fact]
    public async Task StopAllNeverThrows()
    {
        var rig = new Rig();
        await rig.Mount.StopAllAsync();
        await rig.Mount.DisconnectAsync();
        var throwing = new SimulatedMount(_ => throw new InvalidOperationException("boom"), clock: rig.Clock, tickInterval: null);
        await throwing.ConnectAsync(None);
        await throwing.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 9, None);
        rig.Clock.Advance(1);
        await throwing.StopAllAsync();
        // The swallowed failure must still have cleared the motion.
        await throwing.PingAsync(None);
        double before = (await throwing.PositionsAsync(None))[MountAxis.Azimuth];
        rig.Clock.Advance(5);
        Assert.Equal(before, (await throwing.PositionsAsync(None))[MountAxis.Azimuth]);
        await throwing.DisconnectAsync();
    }

    /// <summary>Log texts, including the minus sign, rates, goto format, tracking and stop all.</summary>
    [Fact]
    public async Task LogTextsMatchSwift()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 3, None);
        await rig.Mount.MoveAsync(MountAxis.Altitude, MoveDirection.Negative, 7, None);
        await rig.Mount.StopAsync(MountAxis.Altitude, None);
        await rig.Mount.GotoAsync(MountAxis.Altitude, 0.123456, None);
        await rig.Mount.StopTrackingAsync(None);
        await rig.Mount.StopAllAsync();
        await rig.Mount.DisconnectAsync();
        var log = await LogAsync(rig.Mount, 8);
        Assert.Equal(new[]
        {
            "Simulated mount connected", "AZ + rate 3", "ALT \u2212 rate 7", "ALT stop", "ALT goto 0.1235",
            "Tracking off", "Stop all", "Simulated mount disconnected",
        }, log.Select(l => l.Text));
        Assert.Equal(Enumerable.Range(1, 8), log.Select(l => l.Id));
    }

    /// <summary>The log keeps only the newest 500 entries.</summary>
    [Fact]
    public async Task LogCapacityIs500()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        for (int i = 0; i < 600; i++) await rig.Mount.StopAllAsync();
        var log = await LogAsync(rig.Mount, 500);
        Assert.Equal(102, log[0].Id);
        Assert.Equal(601, log[^1].Id);
    }

    /// <summary>moveStar may call back into the mount without deadlocking, and concurrent commands lose no motion.</summary>
    [Fact]
    public async Task ConcurrentCommandsAndReentrantMoveStar()
    {
        var clock = new VirtualMountClock();
        SimulatedMount? mount = null;
        var total = Point2.Zero;
        int active = 0, maxActive = 0;
        var gate = new object();
        mount = new SimulatedMount(async p =>
        {
            lock (gate) { total += p; active++; maxActive = Math.Max(maxActive, active); }
            await mount!.SyncAsync();
            await mount.PositionsAsync(None);
            await Task.Yield();
            lock (gate) active--;
        }, clock: clock, tickInterval: null);
        await mount.ConnectAsync(None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        await mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 5, None);
        using var cts = new CancellationTokenSource(Patience);
        var work = Task.WhenAll(Enumerable.Range(0, 50).Select(async i =>
        {
            await Task.Yield();
            clock.Advance(0.01);
            await mount.SyncAsync();
            await mount.PositionsAsync(None);
            await mount.IsSlewDoneAsync(MountAxis.Azimuth, None);
        }));
        await work.WaitAsync(cts.Token);
        await mount.StopAllAsync();
        // Everything integrated exactly once: 0.5 s of motion on both axes.
        double a = 200 * Math.PI / 180, b = 115 * Math.PI / 180;
        double turn = SlewRate.Speed(5) * 0.5 * 0.25;
        Near((Math.Cos(a) + Math.Cos(b)) * turn, total.X);
        Near((Math.Sin(a) + Math.Sin(b)) * turn, total.Y);
    }

    /// <summary>Non-finite goto speed or goto position never throws and never sends NaN to moveStar.</summary>
    /// <param name="bad">A value that is not a finite number.</param>
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task NonFiniteInputsNeverReachMoveStar(double bad)
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        rig.Mount.SetGotoSpeed(bad);
        await rig.Mount.GotoAsync(MountAxis.Azimuth, 0.5, None);
        rig.Clock.Advance(1);
        await rig.Mount.SyncAsync();
        await rig.Mount.GotoAsync(MountAxis.Altitude, bad, None);
        rig.Clock.Advance(1);
        await rig.Mount.SyncAsync();
        await rig.Mount.PositionsAsync(None);
        Assert.All(rig.Moves, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        var pos = await rig.Mount.PositionsAsync(None);
        Assert.All(pos.Values, v => Assert.True(double.IsFinite(v)));
    }

    /// <summary>The ticker moves the star by itself and stops at disconnect (real time, short and generous).</summary>
    [Fact]
    public async Task TickerRunsAndStopsAtDisconnect()
    {
        var clock = new VirtualMountClock();
        int calls = 0;
        var mount = new SimulatedMount(_ => { Interlocked.Increment(ref calls); return Task.CompletedTask; }, clock: clock, tickInterval: 0.005);
        await mount.ConnectAsync(None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        var deadline = DateTime.UtcNow + Patience;
        while (Volatile.Read(ref calls) < 3 && DateTime.UtcNow < deadline)
        {
            clock.Advance(0.1);
            await Task.Delay(10);
        }
        Assert.True(Volatile.Read(ref calls) >= 3);
        await mount.DisconnectAsync();
        int after = Volatile.Read(ref calls);
        clock.Advance(1);
        await Task.Delay(100);
        Assert.Equal(after, Volatile.Read(ref calls));
    }

    /// <summary>A throwing moveStar does not end the ticker or throw out of it.</summary>
    [Fact]
    public async Task TickerSurvivesThrowingMoveStar()
    {
        var clock = new VirtualMountClock();
        int calls = 0;
        var mount = new SimulatedMount(_ => { Interlocked.Increment(ref calls); throw new InvalidOperationException("x"); },
            clock: clock, tickInterval: 0.005);
        await mount.ConnectAsync(None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None).ContinueWith(_ => { });
        var deadline = DateTime.UtcNow + Patience;
        while (Volatile.Read(ref calls) < 3 && DateTime.UtcNow < deadline)
        {
            clock.Advance(0.1);
            await Task.Delay(10);
        }
        Assert.True(Volatile.Read(ref calls) >= 3);
        await mount.DisconnectAsync();
    }

    /// <summary>Stop takes effect even though moveStar throws, then rethrows the failure.</summary>
    [Fact]
    public async Task StopWorksWhenMoveStarThrows()
    {
        var clock = new VirtualMountClock();
        bool fail = false;
        var mount = new SimulatedMount(_ => fail ? throw new InvalidOperationException("boom") : Task.CompletedTask,
            clock: clock, tickInterval: null);
        await mount.ConnectAsync(None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        clock.Advance(1);
        fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => mount.StopAsync(MountAxis.Azimuth, None));
        fail = false;
        double a = (await mount.PositionsAsync(None))[MountAxis.Azimuth];
        clock.Advance(10);
        Assert.Equal(a, (await mount.PositionsAsync(None))[MountAxis.Azimuth]);
        Near(480.0 / 1_296_000, a);
    }

    /// <summary>A Disconnect that interleaves with a suspended Move leaves no motion behind, Move throws NotConnected, and a reconnect starts at rest.</summary>
    [Fact]
    public async Task DisconnectRacingMoveLeavesNoMotion()
    {
        var clock = new VirtualMountClock();
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        int moves = 0;
        var mount = new SimulatedMount(async _ =>
        {
            Interlocked.Increment(ref moves);
            entered.TrySetResult();
            await gate.Task;
        }, clock: clock, tickInterval: null);
        await mount.ConnectAsync(None);
        await mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 9, None);
        clock.Advance(1);
        // Suspends inside moveStar (the sync of the second move).
        Task move = mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 5, None);
        await entered.Task.WaitAsync(Patience);
        // Disconnect while the move is suspended in moveStar (dt is 0 for it, so it does not block on the gate).
        await mount.DisconnectAsync();
        gate.SetResult();
        var e = await Assert.ThrowsAsync<MountException>(() => move.WaitAsync(Patience));
        Assert.Equal(MountErrorKind.NotConnected, e.Kind);
        await mount.ConnectAsync(None);
        clock.Advance(10);
        int before = Volatile.Read(ref moves);
        await mount.SyncAsync();
        Assert.Equal(before, Volatile.Read(ref moves));
    }

    /// <summary>Goto, Advance, StopAll: the star moved by exactly the elapsed time (Goto and StopAll both sync).</summary>
    [Fact]
    public async Task CommandsIntegrateTheElapsedTime()
    {
        var rig = new Rig();
        await rig.ConnectAsync();
        await rig.Mount.GotoAsync(MountAxis.Azimuth, 0.5, None);
        rig.Clock.Advance(1);
        await rig.Mount.StopAllAsync();
        double turn = SlewRate.Speed(9) * 0.25;
        double a = 200 * Math.PI / 180;
        Near(Math.Cos(a) * turn, rig.Total.X);
        Near(Math.Sin(a) * turn, rig.Total.Y);
        // A following Goto also integrates what elapsed before it.
        await rig.Mount.GotoAsync(MountAxis.Altitude, 0.5, None);
        rig.Clock.Advance(1);
        await rig.Mount.GotoAsync(MountAxis.Azimuth, 0.1, None);
        double b = 115 * Math.PI / 180;
        Near(Math.Cos(a) * turn + Math.Cos(b) * turn, rig.Total.X);
        Near(Math.Sin(a) * turn + Math.Sin(b) * turn, rig.Total.Y);
    }
}
