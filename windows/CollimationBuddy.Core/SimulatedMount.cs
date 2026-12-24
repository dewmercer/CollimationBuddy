// windows/CollimationBuddy.Core/SimulatedMount.cs
// Purpose:
//   A mount that moves the simulated star, for demos and tests (port of SimulatedMount.swift). Motion is
//   integrated on the injected clock at every command, so the star moves exactly speed x time between a
//   move and its stop however late the periodic ticks run.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace CollimationBuddy.Core;

/// <summary>
/// A mount that moves the simulated star (port of Swift <c>SimulatedMount</c>, an actor).
/// <para>
/// Concurrency: the Swift actor serialises its state but is re-entrant at every <c>await</c>, in particular
/// at the <c>await moveStar(image)</c> inside <c>sync()</c>. This port keeps exactly that shape. All state is
/// guarded by a private lock that is only ever held for synchronous code, never across an await. A command
/// first integrates the motion since the last update under the lock (<see cref="SyncAsync"/>), releases the
/// lock, and only then awaits <c>moveStar</c>; it then takes the lock again to change state, as Swift's
/// actor does after its await returns. Because <c>moveStar</c> is never awaited under the lock, it may call
/// back into the mount (for example <see cref="SyncAsync"/> or <see cref="PositionsAsync"/>) without
/// deadlocking. For sequential use the observable order of <c>moveStar</c> calls is identical to Swift's;
/// with concurrent callers the offsets are still each computed exactly once under the lock, so none is lost
/// or duplicated, but two <c>moveStar</c> awaits may overlap (as they may in Swift).
/// </para>
/// </summary>
public sealed class SimulatedMount : IMountController
{
    /// <summary>One full turn of an axis, in arcseconds.</summary>
    private const double FullTurn = 1_296_000.0;

    /// <summary>Guards all mutable state below; held only for synchronous code, never across an await.</summary>
    private readonly object gate = new();

    /// <summary>The log buffer, newest 500 entries.</summary>
    private readonly MountEventStream<MountLogEntry> log = new(500);

    /// <summary>The connection-lost buffer, newest 4 reasons.</summary>
    private readonly MountEventStream<string> lost = new(4);

    /// <summary>Moves the star by an image offset at zoom 1 (for example <c>SyntheticFrameSource.MoveStar</c>).</summary>
    private readonly Func<Point2, Task> moveStar;

    /// <summary>Star motion (pixels per arcsecond of turn) per axis, indexed by <see cref="MountAxis"/>; deliberately rotated and non-orthogonal.</summary>
    private readonly Point2[] axisVectors;

    /// <summary>Image pixels per arcsecond of axis turn; 0.25 by default.</summary>
    private readonly double pixelsPerArcsec;

    /// <summary>Slack in the gears per axis, arcseconds, indexed by <see cref="MountAxis"/>.</summary>
    private readonly double[] backlash;

    /// <summary>Where in the slack the gears stand: 0 when they push the negative way, the full slack the positive way.</summary>
    private readonly double[] play = new double[2];

    /// <summary>Time source.</summary>
    private readonly IMountClock clock;

    /// <summary>Seconds between updates while moving, or null to move the star only at commands and sync.</summary>
    private readonly double? tickInterval;

    /// <summary>Axis angles in arcseconds (unwrapped), indexed by <see cref="MountAxis"/>.</summary>
    private readonly double[] angles = new double[2];

    /// <summary>Axis rates in arcseconds per second, signed; 0 when the axis is stopped.</summary>
    private readonly double[] rates = new double[2];

    /// <summary>Goto targets in arcseconds, or null when the axis has none.</summary>
    private readonly double?[] gotoTargets = new double?[2];

    /// <summary>Goto speed in arcseconds per second (the fastest hand-control rate by default).</summary>
    private double gotoSpeed = SlewRate.Speed(9);

    /// <summary>Clock time of the last integration.</summary>
    private double lastUpdate;

    /// <summary>Cancels the tick loop; null when none is running.</summary>
    private CancellationTokenSource? tickerCancel;

    /// <summary>True between a successful connect and a disconnect or connection loss.</summary>
    private bool connected;

    /// <summary>The last log id used; ids increment from 1.</summary>
    private int logId;

    /// <summary>Test hook: this many of the next connection attempts fail.</summary>
    private int failingConnects;

    /// <summary>Test hook: false makes every request fail as if the mount went silent.</summary>
    private bool answering = true;

    /// <summary>Creates a simulated mount.</summary>
    /// <param name="moveStar">Moves the star by an image offset at zoom 1; awaited by commands, never while the internal lock is held.</param>
    /// <param name="pixelsPerArcsec">Image pixels per arcsecond of turn; default 0.25.</param>
    /// <param name="azimuthAngle">Direction of the azimuth axis in the image, radians; default 200 degrees.</param>
    /// <param name="altitudeAngle">Direction of the altitude axis in the image, radians; default 115 degrees.</param>
    /// <param name="clock">The time source; null means <see cref="SystemMountClock"/>.</param>
    /// <param name="tickInterval">Seconds between background updates (default 0.02), or null for none (tests). The ticker waits in real time.</param>
    /// <param name="backlash">How far each axis turns after a reversal before the star follows, arcseconds, 0 or more; an axis that is missing has none.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="moveStar"/> is null.</exception>
    public SimulatedMount(
        Func<Point2, Task> moveStar,
        double pixelsPerArcsec = 0.25,
        double azimuthAngle = 200 * Math.PI / 180,
        double altitudeAngle = 115 * Math.PI / 180,
        IMountClock? clock = null,
        double? tickInterval = 0.02,
        IReadOnlyDictionary<MountAxis, double>? backlash = null)
    {
        this.moveStar = moveStar ?? throw new ArgumentNullException(nameof(moveStar));
        this.pixelsPerArcsec = pixelsPerArcsec;
        this.clock = clock ?? new SystemMountClock();
        this.tickInterval = tickInterval;
        this.backlash = AllAxes.Select(axis => backlash?.GetValueOrDefault(axis) ?? 0).ToArray();
        axisVectors = new[]
        {
            new Point2(Math.Cos(azimuthAngle), Math.Sin(azimuthAngle)),
            new Point2(Math.Cos(altitudeAngle), Math.Sin(altitudeAngle)),
        };
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<MountLogEntry> Log => log;

    /// <inheritdoc/>
    public IAsyncEnumerable<string> ConnectionLost => lost;

    /// <inheritdoc/>
    /// <remarks>
    /// Fails with "timed out" when not answering, and with "simulated failure" while <see cref="FailNextConnects"/> attempts remain.
    /// </remarks>
    public Task<string> ConnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!answering) throw MountException.ConnectionFailed("timed out");
            if (failingConnects > 0)
            {
                failingConnects--;
                Note("Simulated mount: connection refused");
                throw MountException.ConnectionFailed("simulated failure");
            }
            connected = true;
            // Deviation from Swift: a fresh connection starts at rest, even if a command that raced a disconnect left motion behind.
            ClearMotion();
            lastUpdate = clock.Now;
            Note("Simulated mount connected");
            if (tickInterval is double interval && tickerCancel is null)
            {
                tickerCancel = new CancellationTokenSource();
                CancellationToken token = tickerCancel.Token;
                _ = Task.Run(() => TickLoopAsync(interval, token));
            }
        }
        return Task.FromResult("Simulated");
    }

    /// <inheritdoc/>
    /// <remarks>Applies the motion so far, stops the ticker and clears all motion. A failing <c>moveStar</c> is ignored.</remarks>
    public async Task DisconnectAsync()
    {
        await SafeSyncAsync().ConfigureAwait(false);
        lock (gate)
        {
            connected = false;
            ClearMotion();
            tickerCancel?.Cancel();
            tickerCancel = null;
            Note("Simulated mount disconnected");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A rate of 0 stops the axis. Any goto on the axis is cancelled. The motion is applied even when the
    /// <c>moveStar</c> callback fails (so a stop always takes effect); the failure is then rethrown.
    /// Deviation from Swift: when a disconnect raced the command, it throws NotConnected instead of setting motion on a disconnected mount.
    /// Pass <see cref="CancellationToken.None"/> for stop calls: a cancelled token throws before stopping.
    /// </remarks>
    public Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireConnected();
        return SyncThenApplyAsync(() =>
        {
            int i = (int)axis;
            gotoTargets[i] = null;
            rates[i] = rate == 0 ? 0 : SlewRate.Speed(rate) * (int)direction;
            string what = rate == 0 ? "stop" : $"{(direction == MoveDirection.Positive ? "+" : "\u2212")} rate {rate.ToString(CultureInfo.InvariantCulture)}";
            Note($"{axis.ShortName()} {what}");
        });
    }

    /// <inheritdoc/>
    /// <remarks>Pass <see cref="CancellationToken.None"/>: a cancelled token makes this throw before stopping.</remarks>
    public Task StopAsync(MountAxis axis, CancellationToken cancellationToken) =>
        MoveAsync(axis, MoveDirection.Positive, 0, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> StopAllAsync()
    {
        await SafeSyncAsync().ConfigureAwait(false);
        lock (gate)
        {
            ClearMotion();
            Note("Stop all");
        }
        return true;
    }

    /// <inheritdoc/>
    public Task StopTrackingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!connected) throw MountException.NotConnected();
            Note("Tracking off");
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireConnected();
        await SyncAsync().ConfigureAwait(false);
        lock (gate)
        {
            var result = new Dictionary<MountAxis, double>();
            foreach (MountAxis axis in AllAxes)
            {
                double f = angles[(int)axis] / FullTurn;
                result[axis] = f - Math.Floor(f);
            }
            return result;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Deviation from Swift: a NaN or infinite <paramref name="position"/> is ignored apart from the log line
    /// (Swift would turn the axis forever); the axis keeps its motion cancelled and the goto never starts.
    /// </remarks>
    public Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireConnected();
        return SyncThenApplyAsync(() =>
        {
            int i = (int)axis;
            rates[i] = 0;
            gotoTargets[i] = double.IsFinite(position) ? position * FullTurn : null;
            Note($"{axis.ShortName()} goto {position.ToString("F4", CultureInfo.InvariantCulture)}");
        });
    }

    /// <inheritdoc/>
    public async Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireConnected();
        await SyncAsync().ConfigureAwait(false);
        lock (gate) return gotoTargets[(int)axis] is null;
    }

    /// <inheritdoc/>
    public Task PingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (!connected) throw MountException.NotConnected();
            if (!answering) throw MountException.Timeout("ping");
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies the motion since the last update to the star: integrates under the lock, then (lock released)
    /// awaits <c>moveStar</c> with the offset, but only when it is not zero.
    /// </summary>
    /// <returns>A task that completes when <c>moveStar</c> has returned.</returns>
    /// <exception cref="Exception">Whatever the <c>moveStar</c> callback throws.</exception>
    public async Task SyncAsync()
    {
        Point2 image;
        lock (gate) image = Integrate();
        if (image != Point2.Zero) await moveStar(image).ConfigureAwait(false);
    }

    /// <summary>Test hook: drops the connection as if the WiFi went away; the motors stop and <see cref="ConnectionLost"/> yields once.</summary>
    /// <returns>A task that completes when done.</returns>
    public async Task SimulateConnectionLossAsync()
    {
        await SafeSyncAsync().ConfigureAwait(false);
        lock (gate)
        {
            connected = false;
            ClearMotion();
            Note("Simulated mount: connection lost");
            lost.Publish("Simulated connection loss");
        }
    }

    /// <summary>Test hook: false makes requests time out without the connection being reported closed (a silent WiFi drop).</summary>
    /// <param name="on">Whether the mount answers.</param>
    public void SetAnswering(bool on)
    {
        lock (gate) answering = on;
    }

    /// <summary>Test hook: sets the goto speed, so a test can stop one partway.</summary>
    /// <param name="arcsecPerSecond">Arcseconds per second; should be positive and finite (a non-finite speed makes a goto stand still).</param>
    public void SetGotoSpeed(double arcsecPerSecond)
    {
        lock (gate) gotoSpeed = arcsecPerSecond;
    }

    /// <summary>Test hook: makes the next <paramref name="count"/> connection attempts fail.</summary>
    /// <param name="count">How many attempts fail; 0 or less means none.</param>
    public void FailNextConnects(int count)
    {
        lock (gate) failingConnects = count;
    }

    /// <summary>Both axes in Swift's <c>allCases</c> order.</summary>
    private static readonly MountAxis[] AllAxes = { MountAxis.Azimuth, MountAxis.Altitude };

    /// <summary>
    /// Swift's "sync, then change state" for a command: integrates the motion, then (even when <c>moveStar</c> failed)
    /// applies <paramref name="apply"/> under the lock, then rethrows the callback's failure.
    /// </summary>
    /// <param name="apply">The state change; runs under the lock.</param>
    /// <returns>A task that completes when done.</returns>
    /// <exception cref="MountException">NotConnected, when a disconnect raced the command (deviation from Swift).</exception>
    private async Task SyncThenApplyAsync(Action apply)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        try
        {
            await SyncAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
        }
        lock (gate)
        {
            if (!connected) throw MountException.NotConnected();
            apply();
        }
        failure?.Throw();
    }

    /// <summary>Throws when not connected.</summary>
    /// <exception cref="MountException">NotConnected, when there is no connection.</exception>
    private void RequireConnected()
    {
        lock (gate)
        {
            if (!connected) throw MountException.NotConnected();
        }
    }

    /// <summary>Stops every axis and cancels every goto. Call with the lock held.</summary>
    private void ClearMotion()
    {
        Array.Clear(rates);
        Array.Clear(gotoTargets);
    }

    /// <summary>Appends an info line to the log. Call with the lock held.</summary>
    /// <param name="text">The text.</param>
    private void Note(string text)
    {
        logId++;
        log.Publish(new MountLogEntry(logId, MountLogEntry.LineKind.Info, text));
    }

    /// <summary><see cref="SyncAsync"/> that swallows a failing <c>moveStar</c>, for the methods that must not throw.</summary>
    /// <returns>A task that completes when done.</returns>
    private async Task SafeSyncAsync()
    {
        try
        {
            await SyncAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The callback's failure must not stop a disconnect or stop; the offset is already applied to the angles.
        }
    }

    /// <summary>The background update loop; ends when cancelled and never throws.</summary>
    /// <param name="interval">Real seconds between updates.</param>
    /// <param name="token">Cancelled by <see cref="DisconnectAsync"/>.</param>
    /// <returns>A task that completes when the loop ends.</returns>
    private async Task TickLoopAsync(double interval, CancellationToken token)
    {
        TimeSpan delay = double.IsFinite(interval) && interval > 0 && interval < int.MaxValue / 1000.0
            ? TimeSpan.FromSeconds(interval) : TimeSpan.Zero;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                await SyncAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A failing moveStar must not end the loop or escape the background task.
            }
        }
    }

    /// <summary>
    /// Integrates the motion since the last update into the axis angles. Call with the lock held.
    /// Deviation from Swift: a non-finite turn (only possible with a non-finite goto speed) counts as 0, so a
    /// NaN never reaches the angles or <c>moveStar</c>.
    /// </summary>
    /// <returns>The star offset in image pixels at zoom 1; zero when nothing moved.</returns>
    private Point2 Integrate()
    {
        double now = clock.Now;
        double dt = now - lastUpdate;
        lastUpdate = now;
        if (!(dt > 0)) return Point2.Zero;
        Point2 image = Point2.Zero;
        foreach (MountAxis axis in AllAxes)
        {
            int i = (int)axis;
            double turn = rates[i] * dt;
            if (gotoTargets[i] is double target)
            {
                // The short way round to the target, at full speed.
                double remaining = (target - angles[i]) % FullTurn;
                if (remaining > FullTurn / 2) remaining -= FullTurn;
                if (remaining < -FullTurn / 2) remaining += FullTurn;
                double step = gotoSpeed * dt;
                if (Math.Abs(remaining) <= step)
                {
                    turn = remaining;
                    gotoTargets[i] = null;
                }
                else
                {
                    turn = remaining > 0 ? step : -step;
                }
            }
            if (!double.IsFinite(turn)) turn = 0;
            angles[i] += turn;
            // The gears cross their slack first; only the rest of the turn moves the star.
            double before = play[i];
            play[i] = Math.Clamp(before + turn, 0, backlash[i]);
            image = image + axisVectors[i] * (pixelsPerArcsec * (turn - (play[i] - before)));
        }
        return image;
    }
}
