// windows/CollimationBuddy.Core/AuxMount.cs
// Purpose:
//   Drives a Celestron mount through the SkyPortal WiFi module: the AUX bus over TCP (port of
//   AUXMount.swift). Requests go on the bus one at a time; each waits for the reply from the addressed
//   motor, skipping our own packets that the module echoes back.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net.Sockets;

namespace CollimationBuddy.Core;

/// <summary>
/// Drives a Celestron mount through the SkyPortal WiFi module (port of Swift <c>AUXMount</c>, an actor).
/// <para>
/// Concurrency: all state (the current connection, the pending request, the stale-reply key, the bus
/// queue, the quiet flag and the log id) is guarded by one private lock that is only held for
/// synchronous code, never across an await. Requests are queued strictly first in, first out. Each
/// connection has one reader loop that feeds an <see cref="AuxParser"/> and answers the pending request;
/// background work (the reader loop, request timers, cancellation callbacks) never throws out.
/// </para>
/// <para>
/// Callers must call <see cref="DisconnectAsync"/> after a failed <see cref="ConnectAsync"/>: as in Swift, a
/// connect that fails because a motor does not answer leaves the TCP connection open.
/// </para>
/// <para>
/// Not ported: Swift's <c>requireWiFi</c> (no cellular fallback, via <c>NWParameters</c>). Windows has no
/// such parameter on a socket; the Windows app supplies a <c>connector</c> that binds the socket to the
/// Wi-Fi interface (plan 4). The default connector is a plain <see cref="TcpClient"/> with <c>NoDelay</c>.
/// </para>
/// </summary>
public sealed class AuxMount : IMountController, IAsyncDisposable
{
    /// <summary>The error text when the TCP connect times out (Swift says "this iPhone").</summary>
    internal const string ConnectTimeoutText = "timed out. Is this PC joined to the SkyPortal WiFi?";

    /// <summary>The reason <see cref="ConnectionLost"/> yields when the connection drops by itself.</summary>
    internal const string LostText = "The SkyPortal connection closed.";

    /// <summary>Seconds a <see cref="PingAsync"/> waits for its reply (Swift's fixed 2 s).</summary>
    private const double PingTimeout = 2;

    /// <summary>The longest timeout accepted, in seconds (one day); a timer cannot run much longer than 24 days.</summary>
    private const double MaxTimeout = 86_400;

    /// <summary>How long <see cref="DisconnectAsync"/> waits for the reader loop to end after closing its stream.</summary>
    private static readonly TimeSpan ReaderStopWait = TimeSpan.FromSeconds(1);

    /// <summary>Both axes in Swift's <c>allCases</c> order.</summary>
    private static readonly MountAxis[] AllAxes = { MountAxis.Azimuth, MountAxis.Altitude };

    /// <summary>Guards all mutable state below; held only for synchronous code, never across an await.</summary>
    private readonly object gate = new();

    /// <summary>The log buffer, newest 500 entries.</summary>
    private readonly MountEventStream<MountLogEntry> log = new(500);

    /// <summary>The connection-lost buffer, newest 4 reasons.</summary>
    private readonly MountEventStream<string> lost = new(4);

    /// <summary>The SkyPortal host name or address.</summary>
    private readonly string host;

    /// <summary>The SkyPortal TCP port, 1 to 65535.</summary>
    private readonly int port;

    /// <summary>Opens the byte stream to the module.</summary>
    private readonly Func<string, int, CancellationToken, Task<Stream>> connector;

    /// <summary>Default seconds a request waits for its reply; positive and at most one day.</summary>
    private readonly double requestTimeout;

    /// <summary>Seconds the connector may take; positive and at most one day.</summary>
    private readonly double connectTimeout;

    /// <summary>Requests waiting for the bus, oldest first; cancelled ones are skipped when dequeued.</summary>
    private readonly Queue<TaskCompletionSource<bool>> waiters = new();

    /// <summary>The current connection, or null when disconnected.</summary>
    private Connection? current;

    /// <summary>The request waiting for its reply, or null.</summary>
    private Pending? pending;

    /// <summary>
    /// The source and command of a request that timed out (or was cancelled while waiting): its reply may
    /// still come, and the protocol has no request ids, so the next such reply is dropped rather than taken
    /// as the answer to a newer request.
    /// A timeout marks the reply stale unless a late reply was already dropped while that request waited (see
    /// <see cref="droppedStaleThisRequest"/>): the Swift original re-armed the key on every timeout, which kept
    /// a (motor, command) poisoned after a silent spell until a reconnect (fixed in Swift and C# together).
    /// </summary>
    private (byte From, byte Command)? staleReply;

    /// <summary>
    /// True when a late reply was dropped as stale while the current request was waiting. Such a request's own
    /// timeout (or cancellation) does not mark its reply stale again, so a mount that went quiet and came back
    /// loses at most one reply to the stale marker. Reset when each request is sent. Guarded by the lock.
    /// </summary>
    private bool droppedStaleThisRequest;

    /// <summary>True while a request owns the bus.</summary>
    private bool busy;

    /// <summary>Heartbeat requests are kept out of the protocol log: while true only errors are logged.</summary>
    private bool quiet;

    /// <summary>The last log id used; ids increment from 1.</summary>
    private int logId;

    /// <summary>The last request id used.</summary>
    private int requestId;

    /// <summary>Raised by every disconnect, so a connect that was overtaken by one gives up.</summary>
    private int connectGeneration;

    /// <summary>Creates a mount; nothing happens until <see cref="ConnectAsync"/>.</summary>
    /// <param name="host">The SkyPortal host; <see cref="CelestronAux.DefaultHost"/> in Direct mode.</param>
    /// <param name="port">The TCP port, 1 to 65535; <see cref="CelestronAux.DefaultPort"/> by default.</param>
    /// <param name="connector">Opens a stream to (host, port), honouring the token; disposing the stream must
    /// close the connection. Null means a <see cref="TcpClient"/> with <c>NoDelay</c>. The Windows app passes
    /// one that binds to the Wi-Fi interface.</param>
    /// <param name="requestTimeout">Seconds a request waits for its reply, above 0 and at most 86400; default 1.5.</param>
    /// <param name="connectTimeout">Seconds the connector may take, above 0 and at most 86400; default 6.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="host"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">When the port or a timeout is out of range.</exception>
    public AuxMount(
        string host = CelestronAux.DefaultHost,
        int port = CelestronAux.DefaultPort,
        Func<string, int, CancellationToken, Task<Stream>>? connector = null,
        double requestTimeout = 1.5,
        double connectTimeout = 6)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), port, "The port must be 1 to 65535.");
        CheckTimeout(requestTimeout, nameof(requestTimeout));
        CheckTimeout(connectTimeout, nameof(connectTimeout));
        this.host = host;
        this.port = port;
        this.connector = connector ?? ConnectTcpAsync;
        this.requestTimeout = requestTimeout;
        this.connectTimeout = connectTimeout;
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<MountLogEntry> Log => log;

    /// <inheritdoc/>
    public IAsyncEnumerable<string> ConnectionLost => lost;

    /// <summary>The reader loop of the latest connection (tests check it ends); null before the first connect.</summary>
    internal Task? ReaderTask { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// Disconnects first, opens the stream (failing after <c>connectTimeout</c> with Swift's text), then asks
    /// both motors for their versions. As in Swift, when a motor does not answer the error is thrown but the
    /// TCP connection is left open (the next connect or disconnect closes it). Cancelling closes the connection.
    /// </remarks>
    /// <exception cref="MountException">ConnectionFailed when the connector fails, times out or is overtaken by
    /// a disconnect; Timeout or NotConnected when a motor does not answer.</exception>
    /// <exception cref="OperationCanceledException">When <paramref name="cancellationToken"/> is cancelled.</exception>
    public async Task<string> ConnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Claim the generation before any await (Swift sets `connection` before it suspends): a later connect
        // or disconnect raises it, and this connect then gives up instead of installing a second socket.
        int generation;
        Connection? old;
        lock (gate)
        {
            generation = ++connectGeneration;
            old = DetachCurrent();
        }
        if (old is not null) await CloseAsync(old).ConfigureAwait(false);
        lock (gate) Note(MountLogEntry.LineKind.Info, $"Connecting to {host}:{port.ToString(CultureInfo.InvariantCulture)}…");

        Stream stream = await OpenStreamAsync(cancellationToken).ConfigureAwait(false);
        Connection conn;
        Connection? leftover;
        lock (gate)
        {
            if (generation != connectGeneration || cancellationToken.IsCancellationRequested)
            {
                DisposeQuietly(stream);
                cancellationToken.ThrowIfCancellationRequested();
                throw MountException.ConnectionFailed("cancelled");
            }
            // Defensive: the generation check means nothing else can have installed one, but never leak a socket.
            leftover = DetachCurrent();
            conn = new Connection(stream);
            current = conn;
            staleReply = null; // a new connection has a new parser and no late replies
            conn.Reader = Task.Run(() => ReadLoopAsync(conn));
            ReaderTask = conn.Reader;
            Note(MountLogEntry.LineKind.Info, "TCP connected");
        }
        if (leftover is not null) await CloseAsync(leftover).ConfigureAwait(false);

        try
        {
            string azm = await VersionAsync(AuxDevice.AzimuthMotor, cancellationToken).ConfigureAwait(false);
            string alt = await VersionAsync(AuxDevice.AltitudeMotor, cancellationToken).ConfigureAwait(false);
            string description = $"AZM {azm}, ALT {alt}";
            lock (gate) Note(MountLogEntry.LineKind.Info, $"Motors: {description}");
            return description;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Connection? mine;
            lock (gate) mine = current == conn ? DetachCurrent() : null; // never close a newer connection
            if (mine is not null) await CloseAsync(mine).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Fails the pending request with NotConnected, closes the stream and waits (briefly) for the reader loop to
    /// end. A connect still in progress fails with ConnectionFailed("cancelled"). No <see cref="ConnectionLost"/>.
    /// </remarks>
    public async Task DisconnectAsync()
    {
        Connection? conn;
        lock (gate)
        {
            connectGeneration++;
            conn = DetachCurrent();
        }
        if (conn is not null) await CloseAsync(conn).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes the current connection out of service: clears it, fails the pending request with NotConnected and
    /// logs "Disconnected". Call with the lock held.
    /// </summary>
    /// <returns>The connection to close, or null when there was none.</returns>
    private Connection? DetachCurrent()
    {
        Connection? conn = current;
        if (conn is null) return null;
        current = null;
        FailPending(MountException.NotConnected());
        Note(MountLogEntry.LineKind.Info, "Disconnected");
        return conn;
    }

    /// <summary>Closes a detached connection and waits (briefly) for its reader loop to end. Never throws.</summary>
    /// <param name="conn">The connection, no longer current.</param>
    /// <returns>A task that completes when closed.</returns>
    private static async Task CloseAsync(Connection conn)
    {
        conn.Close();
        await WaitForReaderAsync(conn).ConfigureAwait(false);
    }

    /// <summary>Disconnects (see <see cref="DisconnectAsync"/>). Never throws.</summary>
    /// <returns>A task that completes when disconnected.</returns>
    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    /// <inheritdoc/>
    /// <remarks>The rate is clamped to 0...9 (0 stops).</remarks>
    public async Task MoveAsync(MountAxis axis, MoveDirection direction, int rate, CancellationToken cancellationToken)
    {
        AuxCommand cmd = direction == MoveDirection.Positive ? AuxCommand.MovePositive : AuxCommand.MoveNegative;
        await RequestAsync(AuxPacket.To(AuxDeviceExtensions.FromAxis(axis), cmd, (byte)Math.Clamp(rate, 0, 9)), null, false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>A positive move at rate 0, as in Swift. Pass <see cref="CancellationToken.None"/> so the stop always goes out.</remarks>
    public Task StopAsync(MountAxis axis, CancellationToken cancellationToken) =>
        MoveAsync(axis, MoveDirection.Positive, 0, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Tries each axis in turn; a failure is logged as "Stop &lt;axis&gt; failed: &lt;message&gt;".</remarks>
    public async Task<bool> StopAllAsync()
    {
        // Both stops are queued at once, as in Swift: on a silent link other waiting requests could otherwise get
        // between them, and the altitude motor would run on for seconds more.
        bool[] stopped = await Task.WhenAll(TryStopAsync(MountAxis.Azimuth), TryStopAsync(MountAxis.Altitude)).ConfigureAwait(false);
        return stopped.All(s => s);

        // Stops an axis. Returns whether that was confirmed; a failure is logged, not thrown.
        async Task<bool> TryStopAsync(MountAxis axis)
        {
            try
            {
                await StopAsync(axis, CancellationToken.None).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (gate) Note(MountLogEntry.LineKind.Error, $"Stop {axis.ShortName()} failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>Sends SetPositiveGuideRate [0, 0, 0] to each axis; stops at the first failure.</remarks>
    public async Task StopTrackingAsync(CancellationToken cancellationToken)
    {
        foreach (MountAxis axis in AllAxes)
        {
            await RequestAsync(AuxPacket.To(AuxDeviceExtensions.FromAxis(axis), AuxCommand.SetPositiveGuideRate, 0, 0, 0), null, false, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Decodes the 24-bit big-endian position / 2^24; an axis whose reply has fewer than 3 data bytes is left out.</remarks>
    public async Task<IReadOnlyDictionary<MountAxis, double>> PositionsAsync(CancellationToken cancellationToken)
    {
        var result = new Dictionary<MountAxis, double>();
        foreach (MountAxis axis in AllAxes)
        {
            AuxPacket reply = await RequestAsync(AuxPacket.To(AuxDeviceExtensions.FromAxis(axis), AuxCommand.GetPosition), null, false, cancellationToken)
                .ConfigureAwait(false);
            byte[] d = reply.Data;
            if (d.Length < 3) continue;
            int raw = d[0] << 16 | d[1] << 8 | d[2];
            result[axis] = raw / (double)(1 << 24);
        }
        return result;
    }

    /// <inheritdoc/>
    /// <remarks>Sends GotoFast with <see cref="AuxPositions.PositionBytes"/> (a non-finite position becomes 0).</remarks>
    public async Task GotoAsync(MountAxis axis, double position, CancellationToken cancellationToken)
    {
        await RequestAsync(AuxPacket.To(AuxDeviceExtensions.FromAxis(axis), AuxCommand.GotoFast, AuxPositions.PositionBytes(position)), null, false, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>The motor answers 0xFF when its goto is finished, 0x00 while still moving; no data counts as done. Quiet: only errors are logged.</remarks>
    public async Task<bool> IsSlewDoneAsync(MountAxis axis, CancellationToken cancellationToken)
    {
        AuxPacket reply = await RequestAsync(AuxPacket.To(AuxDeviceExtensions.FromAxis(axis), AuxCommand.MoveSwitchCheck), null, true, cancellationToken)
            .ConfigureAwait(false);
        byte[] d = reply.Data;
        return d.Length == 0 || d[0] != 0;
    }

    /// <inheritdoc/>
    /// <remarks>Asks the azimuth motor for its version with a 2 s timeout. Quiet: only errors are logged.</remarks>
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        await RequestAsync(AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetVersion), PingTimeout, true, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>A motor's firmware version text by data length (Swift's <c>version(of:)</c>).</summary>
    /// <param name="d">The GetVersion reply data.</param>
    /// <returns>"?" for 0-1 bytes, "a.b" for 2-3, "a.b.c" with c = d[2] &lt;&lt; 8 | d[3] otherwise.</returns>
    internal static string VersionText(byte[] d) => d.Length switch
    {
        0 or 1 => "?",
        2 or 3 => string.Create(CultureInfo.InvariantCulture, $"{d[0]}.{d[1]}"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{d[0]}.{d[1]}.{d[2] << 8 | d[3]}"),
    };

    /// <summary>Sends a packet and waits for the motor's reply, one request at a time (first in, first out).</summary>
    /// <param name="packet">The request.</param>
    /// <param name="timeout">Seconds to wait for the reply, above 0 and at most 86400; null means the mount's request timeout.</param>
    /// <param name="quiet">True keeps this request's traffic out of the log (errors are still logged).</param>
    /// <param name="cancellationToken">Cancels the request while it waits for the bus or for its reply; a
    /// request cancelled while waiting for its reply marks that reply stale, so it cannot answer a later request.</param>
    /// <returns>The reply: from the addressed device, with the same command, to the app.</returns>
    /// <exception cref="MountException">NotConnected when there is no connection or it ends; Timeout(summary) when no reply comes in time.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    /// <exception cref="ArgumentOutOfRangeException">When <paramref name="timeout"/> is out of range.</exception>
    internal async Task<AuxPacket> RequestAsync(AuxPacket packet, double? timeout, bool quiet, CancellationToken cancellationToken)
    {
        double seconds = timeout ?? requestTimeout;
        CheckTimeout(seconds, nameof(timeout));
        await AcquireBusAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (gate) this.quiet = quiet; // the bus is ours: only this request's traffic is affected
            return await SendAsync(packet, seconds, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                this.quiet = false;
                ReleaseBus();
            }
        }
    }

    /// <summary>Opens the stream with the connector, bounded by the connect timeout.</summary>
    /// <param name="cancellationToken">Cancels the connect.</param>
    /// <returns>The open stream.</returns>
    /// <exception cref="MountException">ConnectionFailed when the connector fails or times out.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<Stream> OpenStreamAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(connectTimeout));
        Task<Stream> connecting;
        try
        {
            connecting = connector(host, port, limit.Token) ?? Task.FromException<Stream>(new InvalidOperationException("The connector returned no task."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            connecting = Task.FromException<Stream>(ex);
        }
        try
        {
            Stream? stream = await connecting.WaitAsync(limit.Token).ConfigureAwait(false);
            return stream ?? throw MountException.ConnectionFailed("the connector returned no stream");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not MountException)
        {
            DisposeWhenDone(connecting); // even if it completed just as the limit fired: nobody else takes the stream
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            if (limit.IsCancellationRequested) throw MountException.ConnectionFailed(ConnectTimeoutText);
            throw MountException.ConnectionFailed(ex.Message);
        }
    }

    /// <summary>Disposes the stream an abandoned connect produces later, and observes its failure. Never throws.</summary>
    /// <param name="connecting">The abandoned connector task.</param>
    private static void DisposeWhenDone(Task<Stream> connecting)
    {
        _ = connecting.ContinueWith(
            t =>
            {
                if (t.Status == TaskStatus.RanToCompletion) DisposeQuietly(t.Result);
                else _ = t.Exception; // observed, so it is never reported as unobserved
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Disposes a stream, ignoring failures. Never throws (except out of memory).</summary>
    /// <param name="stream">The stream, or null.</param>
    private static void DisposeQuietly(Stream? stream)
    {
        try
        {
            stream?.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Closing a broken stream may fail; it is closed either way.
        }
    }

    /// <summary>The default connector: a TCP connection with Nagle off; the returned stream owns the socket.</summary>
    /// <param name="host">The host.</param>
    /// <param name="port">The port, 1 to 65535.</param>
    /// <param name="cancellationToken">Cancels the connect.</param>
    /// <returns>A <see cref="NetworkStream"/> that closes the socket when disposed.</returns>
    /// <exception cref="SocketException">When the connection fails.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private static async Task<Stream> ConnectTcpAsync(string host, int port, CancellationToken cancellationToken)
    {
        var client = new TcpClient { NoDelay = true };
        bool ok = false;
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            var stream = new NetworkStream(client.Client, ownsSocket: true);
            ok = true;
            return stream;
        }
        finally
        {
            if (!ok) client.Dispose();
        }
    }

    /// <summary>Checks a timeout in seconds.</summary>
    /// <param name="seconds">The value.</param>
    /// <param name="name">The parameter name.</param>
    /// <exception cref="ArgumentOutOfRangeException">Unless 0 &lt; seconds &lt;= 86400.</exception>
    private static void CheckTimeout(double seconds, string name)
    {
        if (!(seconds > 0 && seconds <= MaxTimeout))
            throw new ArgumentOutOfRangeException(name, seconds, "A timeout must be above 0 and at most 86400 seconds.");
    }

    /// <summary>Asks a motor for its firmware version.</summary>
    /// <param name="device">The motor.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The version text (see <see cref="VersionText"/>).</returns>
    /// <exception cref="MountException">When the motor does not answer or the connection ends.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<string> VersionAsync(AuxDevice device, CancellationToken cancellationToken)
    {
        AuxPacket reply = await RequestAsync(AuxPacket.To(device, AuxCommand.GetVersion), null, false, cancellationToken).ConfigureAwait(false);
        return VersionText(reply.Data);
    }

    /// <summary>Waits for the bus: at once when free, otherwise in strict arrival order.</summary>
    /// <param name="cancellationToken">Cancels the wait; a cancelled waiter never takes the bus.</param>
    /// <returns>A task that completes when this caller owns the bus.</returns>
    /// <exception cref="OperationCanceledException">When cancelled before the bus was handed over.</exception>
    private async Task AcquireBusAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> waiter;
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!busy)
            {
                busy = true;
                return;
            }
            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Enqueue(waiter);
        }
        // Whichever wins: the hand-over (TrySetResult in ReleaseBus) or the cancellation. A waiter whose hand-over
        // won owns the bus even if its token is cancelled a moment later; SendAsync then sees the token.
        using (cancellationToken.Register(() => waiter.TrySetCanceled(cancellationToken)))
        {
            await waiter.Task.ConfigureAwait(false);
        }
    }

    /// <summary>Hands the bus to the oldest live waiter, or frees it. Call with the lock held.</summary>
    private void ReleaseBus()
    {
        while (waiters.Count > 0)
        {
            if (waiters.Dequeue().TrySetResult(true)) return;
        }
        busy = false;
    }

    /// <summary>Writes a request and waits for its reply (the caller owns the bus).</summary>
    /// <param name="packet">The request.</param>
    /// <param name="seconds">Seconds to wait, above 0 and at most 86400.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="MountException">NotConnected or Timeout.</exception>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    private async Task<AuxPacket> SendAsync(AuxPacket packet, double seconds, CancellationToken cancellationToken)
    {
        string summary = packet.Summary;
        Connection conn;
        Pending p;
        lock (gate)
        {
            if (current is null) throw MountException.NotConnected();
            cancellationToken.ThrowIfCancellationRequested();
            conn = current;
            droppedStaleThisRequest = false;
            p = new Pending(++requestId, packet.Destination, packet.Command, summary);
            Note(MountLogEntry.LineKind.Sent, summary);
            pending = p;
        }

        // The timer starts with the send (as in Swift) and, with the caller's token and the connection's, also
        // ends a write that stalls, so no request waits forever.
        using var timer = new CancellationTokenSource();
        using CancellationTokenRegistration onTimeout = timer.Token.Register(() => Expire(p));
        using CancellationTokenRegistration onCancel = cancellationToken.Register(() => Abandon(p, cancellationToken));
        using var writeLimit = CancellationTokenSource.CreateLinkedTokenSource(conn.Cancel.Token, cancellationToken, timer.Token);
        timer.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            await conn.Stream.WriteAsync(packet.Bytes, writeLimit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when ((timer.IsCancellationRequested || cancellationToken.IsCancellationRequested)
                                                  && !conn.Cancel.IsCancellationRequested)
        {
            // The request timed out or was cancelled mid-write: Expire or Abandon has answered it. The connection
            // stays up; the module's parser resynchronises on a partial packet.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ConnectionEnded(conn, IsExpectedNetworkFailure(ex) ? null : ex);
            lock (gate)
            {
                if (pending == p) pending = null;
            }
            p.Reply.TrySetException(MountException.NotConnected());
        }
        return await p.Reply.Task.ConfigureAwait(false);
    }

    /// <summary>The request timer fired: fails the request if it is still pending and marks its reply stale. Never throws.</summary>
    /// <param name="p">The request.</param>
    private void Expire(Pending p)
    {
        lock (gate)
        {
            if (pending != p) return;
            pending = null;
            if (!droppedStaleThisRequest) staleReply = (p.From, p.Command);
            Note(MountLogEntry.LineKind.Error, $"Timeout: {p.What}");
            p.Reply.TrySetException(MountException.Timeout(p.What));
        }
    }

    /// <summary>The caller cancelled while waiting: frees the request and marks its reply stale. Never throws.</summary>
    /// <param name="p">The request.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    private void Abandon(Pending p, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (pending != p) return;
            pending = null;
            if (!droppedStaleThisRequest) staleReply = (p.From, p.Command);
            p.Reply.TrySetCanceled(cancellationToken);
        }
    }

    /// <summary>Fails the pending request, if any. Call with the lock held.</summary>
    /// <param name="error">The error.</param>
    private void FailPending(Exception error)
    {
        Pending? p = pending;
        if (p is null) return;
        pending = null;
        p.Reply.TrySetException(error);
    }

    /// <summary>Reads one connection until it ends, then reports a drop if it is still the current one. Never throws.</summary>
    /// <param name="conn">The connection.</param>
    /// <returns>A task that completes when the stream has ended.</returns>
    private async Task ReadLoopAsync(Connection conn)
    {
        var buffer = new byte[4096];
        Exception? unexpected = null;
        try
        {
            while (true)
            {
                int n = await conn.Stream.ReadAsync(buffer, conn.Cancel.Token).ConfigureAwait(false);
                if (n <= 0) break;
                Ingest(conn, buffer.AsSpan(0, n));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!IsExpectedNetworkFailure(ex)) unexpected = ex;
        }
        ConnectionEnded(conn, unexpected);
    }

    /// <summary>Whether an exception is an ordinary end of a network stream (closed, reset, cancelled).</summary>
    /// <param name="ex">The exception.</param>
    /// <returns>True for IO, socket, disposed-object and cancellation errors.</returns>
    private static bool IsExpectedNetworkFailure(Exception ex) =>
        ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException;

    /// <summary>The stream ended: if this is still the current connection, it dropped by itself. Never throws.</summary>
    /// <param name="conn">The connection.</param>
    /// <param name="unexpected">An unexpected error that ended it, logged as an extra error line; null for an ordinary end.</param>
    private void ConnectionEnded(Connection conn, Exception? unexpected)
    {
        lock (gate)
        {
            if (current != conn) return; // DisconnectAsync or a newer connection
            current = null;
            FailPending(MountException.NotConnected());
            if (unexpected is not null) Note(MountLogEntry.LineKind.Error, $"Connection error: {unexpected.Message}");
            Note(MountLogEntry.LineKind.Error, "Connection lost");
            lost.Publish(LostText);
        }
        conn.Close();
    }

    /// <summary>Waits a little for a closed connection's reader loop to end. Never throws.</summary>
    /// <param name="conn">The connection, already closed.</param>
    /// <returns>A task that completes when the reader ended or the wait ran out.</returns>
    private static async Task WaitForReaderAsync(Connection conn)
    {
        Task? reader = conn.Reader;
        if (reader is null) return;
        try
        {
            await reader.WaitAsync(ReaderStopWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A stream that ignores both cancellation and disposal: its reader is left to finish on its own,
            // and its bytes are ignored because it is no longer the current connection.
        }
    }

    /// <summary>Parses bytes from the mount and answers the pending request with its reply. Never throws.</summary>
    /// <param name="conn">The connection they came from; bytes from an older connection are ignored.</param>
    /// <param name="data">Bytes as received.</param>
    private void Ingest(Connection conn, ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (current != conn) return;
            foreach (AuxPacket packet in conn.Parser.Feed(data))
            {
                if (packet.Source == (byte)AuxDevice.App)
                {
                    Note(MountLogEntry.LineKind.Echo, packet.Summary);
                    continue;
                }
                Note(MountLogEntry.LineKind.Received, packet.Summary);
                if (packet.Destination != (byte)AuxDevice.App) continue; // an answer to the hand control
                if (staleReply is { } stale && packet.Source == stale.From && packet.Command == stale.Command)
                {
                    staleReply = null; // the late reply to a request that already timed out
                    droppedStaleThisRequest = true;
                    continue;
                }
                if (pending is { } p && packet.Source == p.From && packet.Command == p.Command)
                {
                    pending = null;
                    p.Reply.TrySetResult(packet);
                }
            }
        }
    }

    /// <summary>Appends a log line unless a quiet request owns the bus (errors are always logged). Call with the lock held.</summary>
    /// <param name="kind">The kind of line.</param>
    /// <param name="text">The text.</param>
    private void Note(MountLogEntry.LineKind kind, string text)
    {
        if (quiet && kind != MountLogEntry.LineKind.Error) return;
        logId++;
        log.Publish(new MountLogEntry(logId, kind, text));
    }

    /// <summary>A request waiting for its reply.</summary>
    /// <param name="Id">Unique per mount, from 1.</param>
    /// <param name="From">The device the reply must come from (the request's destination).</param>
    /// <param name="Command">The command the reply must carry.</param>
    /// <param name="What">The request's summary, for the timeout error.</param>
    private sealed record Pending(int Id, byte From, byte Command, string What)
    {
        /// <summary>Completed with the reply or the error; continuations never run inline.</summary>
        public TaskCompletionSource<AuxPacket> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>One TCP connection: its stream, its own parser and its reader loop.</summary>
    private sealed class Connection
    {
        /// <summary>Wraps a newly opened stream.</summary>
        /// <param name="stream">The stream; owned (disposed on close).</param>
        public Connection(Stream stream) => Stream = stream;

        /// <summary>The byte stream to the module.</summary>
        public Stream Stream { get; }

        /// <summary>Parses this connection's bytes only; used under the mount's lock.</summary>
        public AuxParser Parser { get; } = new();

        /// <summary>Cancelled on close to stop pending reads and writes.</summary>
        public CancellationTokenSource Cancel { get; } = new();

        /// <summary>The reader loop; set under the mount's lock when the connection is installed.</summary>
        public Task? Reader { get; set; }

        /// <summary>Stops the reader and closes the stream. Never throws (except out of memory).</summary>
        public void Close()
        {
            try
            {
                Cancel.Cancel();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A callback failed; the stream is still closed below.
            }
            DisposeQuietly(Stream);
        }
    }
}
