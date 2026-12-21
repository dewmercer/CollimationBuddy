// windows/CollimationBuddy.Core.Tests/FakeSkyPortal.cs
// Purpose:
//   A minimal in-process SkyPortal stand-in for the AuxMount tests (port of the FakeSkyPortal class in
//   MountTests.swift, with extra knobs): a TcpListener on 127.0.0.1 that parses AUX requests, echoes each
//   one back like the real WiFi module and answers as the addressed motor. Knobs make it silent, slow,
//   chatty, noisy or rude so the tests can drive every failure the real mount can show.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>
/// A fake SkyPortal module on a loopback port. Each request is echoed at once (unless <see cref="Echo"/> is
/// off); the reply is written by a separate task after the request's delay, so a client that sends a second
/// request before the first reply shows up in <see cref="MaxOutstanding"/>.
/// </summary>
internal sealed class FakeSkyPortal : IAsyncDisposable
{
    /// <summary>The default GetVersion reply: 7.11.5000, as in the Swift fake.</summary>
    public static readonly byte[] DefaultVersion = { 7, 11, 0x13, 0x88 };

    /// <summary>The default GetPosition reply: a quarter turn, as in the Swift fake.</summary>
    public static readonly byte[] DefaultPosition = { 0x40, 0x00, 0x00 };

    /// <summary>Generous bound for the polling helpers so a hung wait fails the test instead of the run.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Guards every mutable field below.</summary>
    private readonly object gate = new();

    /// <summary>The listening socket.</summary>
    private readonly TcpListener listener;

    /// <summary>Cancelled by <see cref="DisposeAsync"/> to end every loop.</summary>
    private readonly CancellationTokenSource stop = new();

    /// <summary>Every request parsed, in arrival order.</summary>
    private readonly List<AuxPacket> received = new();

    /// <summary>Accepted clients still open.</summary>
    private readonly List<TcpClient> clients = new();

    /// <summary>The per-client loops and reply tasks, awaited on dispose.</summary>
    private readonly List<Task> tasks = new();

    /// <summary>The accept loop.</summary>
    private readonly Task acceptLoop;

    /// <summary>Requests received so far, 1-based index of the last one.</summary>
    private int requestIndex;

    /// <summary>Requests received whose reply has not been written (or dropped) yet.</summary>
    private int outstanding;

    /// <summary>The most requests ever outstanding at once.</summary>
    private int maxOutstanding;

    /// <summary>Connections accepted so far.</summary>
    private int connections;

    /// <summary>Connections that have ended (the client closed, a read failed, or the fake closed it).</summary>
    private int closed;

    /// <summary>Backing field of <see cref="Echo"/>.</summary>
    private bool echo = true;

    /// <summary>Backing field of <see cref="Silent"/>.</summary>
    private bool silent;

    /// <summary>Backing field of <see cref="ReplyTwice"/>.</summary>
    private bool replyTwice;

    /// <summary>Backing field of <see cref="Garbage"/>.</summary>
    private bool garbage;

    /// <summary>Backing field of <see cref="Split"/>.</summary>
    private bool split;

    /// <summary>Backing field of <see cref="CloseOnNextRequest"/>.</summary>
    private bool closeOnNextRequest;

    /// <summary>Backing field of <see cref="Answers"/>.</summary>
    private Func<byte, bool>? answers;

    /// <summary>Backing field of <see cref="ReplyData"/>.</summary>
    private Func<AuxPacket, int, byte[]?>? replyData;

    /// <summary>Backing field of <see cref="Rewrite"/>.</summary>
    private Func<AuxPacket, AuxPacket>? rewrite;

    /// <summary>Set once <see cref="DisposeAsync"/> has run.</summary>
    private bool disposed;

    /// <summary>Starts listening on 127.0.0.1 on a free port.</summary>
    public FakeSkyPortal()
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The port the fake listens on, 1 to 65535.</summary>
    public int Port { get; }

    /// <summary>Per-request reply delays, consumed one per request in arrival order; empty means no delay.</summary>
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    /// <summary>Echo every request back before replying, like the real module. Default true.</summary>
    public bool Echo
    {
        get { lock (gate) return echo; }
        set { lock (gate) echo = value; }
    }

    /// <summary>Never reply (the echo still comes when <see cref="Echo"/> is on). Default false.</summary>
    public bool Silent
    {
        get { lock (gate) return silent; }
        set { lock (gate) silent = value; }
    }

    /// <summary>Write every reply twice. Default false.</summary>
    public bool ReplyTwice
    {
        get { lock (gate) return replyTwice; }
        set { lock (gate) replyTwice = value; }
    }

    /// <summary>Write garbage and half a packet before every reply. Default false.</summary>
    public bool Garbage
    {
        get { lock (gate) return garbage; }
        set { lock (gate) garbage = value; }
    }

    /// <summary>Write replies one byte per TCP write, with a short pause between bytes. Default false.</summary>
    public bool Split
    {
        get { lock (gate) return split; }
        set { lock (gate) split = value; }
    }

    /// <summary>Close the connection when the next request arrives (after its echo), without replying. Resets itself.</summary>
    public bool CloseOnNextRequest
    {
        get { lock (gate) return closeOnNextRequest; }
        set { lock (gate) closeOnNextRequest = value; }
    }

    /// <summary>Which device addresses answer; null means all.</summary>
    public Func<byte, bool>? Answers
    {
        get { lock (gate) return answers; }
        set { lock (gate) answers = value; }
    }

    /// <summary>
    /// Overrides the reply data: called with the request and its 1-based index; returning null keeps the
    /// default (version, quarter-turn position, 0xFF slew done, nothing for other commands).
    /// </summary>
    public Func<AuxPacket, int, byte[]?>? ReplyData
    {
        get { lock (gate) return replyData; }
        set { lock (gate) replyData = value; }
    }

    /// <summary>Rewrites each reply packet before it is sent (for example to answer from the wrong device); null sends it as is.</summary>
    public Func<AuxPacket, AuxPacket>? Rewrite
    {
        get { lock (gate) return rewrite; }
        set { lock (gate) rewrite = value; }
    }

    /// <summary>A copy of every request received, in order.</summary>
    public IReadOnlyList<AuxPacket> Packets
    {
        get { lock (gate) return received.ToList(); }
    }

    /// <summary>The summaries of every request received, in order.</summary>
    public IReadOnlyList<string> Summaries => Packets.Select(p => p.Summary).ToList();

    /// <summary>The most requests that were ever waiting for their reply at once.</summary>
    public int MaxOutstanding
    {
        get { lock (gate) return maxOutstanding; }
    }

    /// <summary>Connections accepted so far.</summary>
    public int Connections
    {
        get { lock (gate) return connections; }
    }

    /// <summary>Connections that have ended so far.</summary>
    public int Closed
    {
        get { lock (gate) return closed; }
    }

    /// <summary>Waits until at least <paramref name="count"/> requests have arrived.</summary>
    /// <param name="count">The number of requests, 0 or more.</param>
    /// <returns>A task that completes when they have arrived.</returns>
    /// <exception cref="TimeoutException">When they do not arrive within 30 seconds.</exception>
    public Task WaitForPacketsAsync(int count) => WaitUntilAsync(() => Packets.Count >= count, $"{count} packets");

    /// <summary>Waits until at least <paramref name="count"/> connections have been accepted.</summary>
    /// <param name="count">The number of connections, 0 or more.</param>
    /// <returns>A task that completes when they have been accepted.</returns>
    /// <exception cref="TimeoutException">When they are not accepted within 30 seconds.</exception>
    public Task WaitForConnectionsAsync(int count) => WaitUntilAsync(() => Connections >= count, $"{count} connections");

    /// <summary>Waits until at least <paramref name="count"/> connections have ended.</summary>
    /// <param name="count">The number of connections, 0 or more.</param>
    /// <returns>A task that completes when they have ended.</returns>
    /// <exception cref="TimeoutException">When they do not end within 30 seconds.</exception>
    public Task WaitForClosedAsync(int count) => WaitUntilAsync(() => Closed >= count, $"{count} closed connections");

    /// <summary>Stops listening, closes every client and waits for the loops to end. Never throws.</summary>
    /// <returns>A task that completes when everything has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        stop.Cancel();
        listener.Stop();
        Task[] all;
        lock (gate)
        {
            foreach (TcpClient c in clients) c.Dispose();
            clients.Clear();
            all = tasks.Append(acceptLoop).ToArray();
        }
        try
        {
            await Task.WhenAll(all).WaitAsync(Patience).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The loops catch their own errors; a straggler only delays the test run's end.
        }
    }

    /// <summary>Polls a condition every 10 ms.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="what">What is awaited, for the error message.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    /// <exception cref="TimeoutException">When the condition does not hold within 30 seconds.</exception>
    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"FakeSkyPortal: waited too long for {what}.");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    /// <summary>Accepts clients until disposed.</summary>
    /// <returns>A task that completes when the listener stops.</returns>
    private async Task AcceptLoopAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return;
            }
            client.NoDelay = true;
            lock (gate)
            {
                connections++;
                clients.Add(client);
                tasks.Add(Task.Run(() => HandleAsync(client)));
            }
        }
    }

    /// <summary>Reads requests from one client, echoes them and schedules their replies.</summary>
    /// <param name="client">The client.</param>
    /// <returns>A task that completes when the client is gone.</returns>
    private async Task HandleAsync(TcpClient client)
    {
        var parser = new AuxParser();
        var buffer = new byte[1024];
        var writeLock = new SemaphoreSlim(1, 1);
        try
        {
            NetworkStream stream = client.GetStream();
            while (true)
            {
                int n = await stream.ReadAsync(buffer, stop.Token).ConfigureAwait(false);
                if (n == 0) return;
                foreach (AuxPacket request in parser.Feed(buffer.AsSpan(0, n)))
                {
                    int index;
                    bool closeNow;
                    bool echoNow;
                    lock (gate)
                    {
                        received.Add(request);
                        index = ++requestIndex;
                        outstanding++;
                        maxOutstanding = Math.Max(maxOutstanding, outstanding);
                        closeNow = closeOnNextRequest;
                        closeOnNextRequest = false;
                        echoNow = echo;
                    }
                    if (echoNow) await WriteAsync(stream, writeLock, request.Bytes, false).ConfigureAwait(false);
                    if (closeNow)
                    {
                        lock (gate) outstanding--;
                        client.Dispose();
                        return;
                    }
                    if (!Delays.TryDequeue(out TimeSpan delay)) delay = TimeSpan.Zero;
                    Task reply = Task.Run(() => ReplyAsync(stream, writeLock, request, index, delay));
                    lock (gate) tasks.Add(reply);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The client went away or the fake is stopping.
        }
        finally
        {
            lock (gate)
            {
                closed++;
                clients.Remove(client);
            }
            client.Dispose();
        }
    }

    /// <summary>Writes the reply to one request after its delay, following the knobs. Never throws.</summary>
    /// <param name="stream">The client's stream.</param>
    /// <param name="writeLock">Serialises writes to the stream.</param>
    /// <param name="request">The request.</param>
    /// <param name="index">Its 1-based arrival index.</param>
    /// <param name="delay">How long to wait before replying.</param>
    /// <returns>A task that completes when the reply was written or dropped.</returns>
    private async Task ReplyAsync(NetworkStream stream, SemaphoreSlim writeLock, AuxPacket request, int index, TimeSpan delay)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, stop.Token).ConfigureAwait(false);
            bool quietNow, twice, noise, oneByte;
            Func<byte, bool>? filter;
            Func<AuxPacket, int, byte[]?>? data;
            Func<AuxPacket, AuxPacket>? change;
            lock (gate)
            {
                quietNow = silent;
                twice = replyTwice;
                noise = garbage;
                oneByte = split;
                filter = answers;
                data = replyData;
                change = rewrite;
            }
            if (quietNow || (filter != null && !filter(request.Destination))) return;
            byte[] payload = data?.Invoke(request, index) ?? DefaultData(request);
            var packet = new AuxPacket(request.Destination, request.Source, request.Command, payload);
            byte[] reply = (change?.Invoke(packet) ?? packet).Bytes;
            if (noise)
            {
                // Bytes that are not a packet, a lone preamble, then the first half of a valid packet.
                byte[] junk = { 0x00, 0x3B, 0xFF, 0x12, 0x99 };
                await WriteAsync(stream, writeLock, junk.Concat(reply.Take(3)).ToArray(), oneByte).ConfigureAwait(false);
            }
            await WriteAsync(stream, writeLock, reply, oneByte).ConfigureAwait(false);
            if (twice) await WriteAsync(stream, writeLock, reply, oneByte).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The client went away or the fake is stopping.
        }
        finally
        {
            lock (gate) outstanding--;
        }
    }

    /// <summary>The default reply data for a request, as the Swift fake answers.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The data bytes.</returns>
    private static byte[] DefaultData(AuxPacket request) => (AuxCommand)request.Command switch
    {
        AuxCommand.GetVersion => DefaultVersion,
        AuxCommand.GetPosition => DefaultPosition,
        AuxCommand.MoveSwitchCheck => new byte[] { 0xFF },
        _ => Array.Empty<byte>(),
    };

    /// <summary>Writes bytes, whole or one byte per write.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="writeLock">Serialises writes.</param>
    /// <param name="bytes">The bytes.</param>
    /// <param name="oneByte">Write one byte at a time with a 2 ms pause between.</param>
    /// <returns>A task that completes when written.</returns>
    /// <exception cref="IOException">When the client has gone.</exception>
    private async Task WriteAsync(NetworkStream stream, SemaphoreSlim writeLock, byte[] bytes, bool oneByte)
    {
        await writeLock.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            if (!oneByte)
            {
                await stream.WriteAsync(bytes, stop.Token).ConfigureAwait(false);
                return;
            }
            for (int i = 0; i < bytes.Length; i++)
            {
                await stream.WriteAsync(bytes.AsMemory(i, 1), stop.Token).ConfigureAwait(false);
                await Task.Delay(2, stop.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            writeLock.Release();
        }
    }
}
