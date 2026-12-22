// windows/CollimationBuddy.Core.Tests/AuxMountTests.cs
// Purpose:
//   Tests for AuxMount against the in-process FakeSkyPortal: the two Swift AUXMountTests (talksToFakeSkyPortal,
//   connectFailsWhenNothingListens) plus request serialisation, timeouts and late replies, echo skipping,
//   fragmented and noisy streams, connection loss, disconnect, reconnect, cancellation, the connector and the
//   exact bytes of every command. Real time is used only against the fake, with explicit generous timeouts.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using System.Threading.Channels;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="AuxMount"/>.</summary>
public class AuxMountTests
{
    /// <summary>No cancellation.</summary>
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Generous bound so a hung wait fails the test instead of the run.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How long to watch a stream to show nothing (more) arrives.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(400);

    /// <summary>Request timeout for tests that must see a timeout: short, but far above loopback latency.</summary>
    private const double ShortTimeout = 0.3;

    /// <summary>Request timeout for success paths: generous for slow runners.</summary>
    private const double LongTimeout = 10;

    /// <summary>A mount on the fake's port with the default TCP connector.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="requestTimeout">Seconds per request.</param>
    /// <returns>The mount.</returns>
    private static AuxMount MountFor(FakeSkyPortal fake, double requestTimeout = LongTimeout) =>
        new("127.0.0.1", fake.Port, requestTimeout: requestTimeout);

    /// <summary>Collects everything a stream yields within a window.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="window">How long to listen.</param>
    /// <returns>The items.</returns>
    private static async Task<List<T>> CollectAsync<T>(IAsyncEnumerable<T> stream, TimeSpan window)
    {
        using var cts = new CancellationTokenSource(window);
        var items = new List<T>();
        await foreach (T item in stream.WithCancellation(cts.Token)) items.Add(item);
        return items;
    }

    /// <summary>Reads log entries up to and including the first that matches.</summary>
    /// <param name="mount">The mount.</param>
    /// <param name="last">The entry to stop at.</param>
    /// <returns>The entries read, the match last.</returns>
    /// <exception cref="TimeoutException">When no entry matches within 30 seconds.</exception>
    private static async Task<List<MountLogEntry>> ReadLogUntilAsync(AuxMount mount, Func<MountLogEntry, bool> last)
    {
        using var cts = new CancellationTokenSource(Patience);
        var items = new List<MountLogEntry>();
        await foreach (MountLogEntry entry in mount.Log.WithCancellation(cts.Token))
        {
            items.Add(entry);
            if (last(entry)) return items;
        }
        throw new TimeoutException("The log entry never came. Read: " + string.Join(" | ", items.Select(e => e.Text)));
    }

    /// <summary>Asserts a task fails with a mount error of a kind.</summary>
    /// <param name="kind">The expected kind.</param>
    /// <param name="action">The task.</param>
    /// <returns>The error.</returns>
    private static async Task<MountException> ThrowsKindAsync(MountErrorKind kind, Func<Task> action)
    {
        MountException error = await Assert.ThrowsAsync<MountException>(() => action().WaitAsync(Patience));
        Assert.Equal(kind, error.Kind);
        return error;
    }

    /// <summary>Port of Swift <c>talksToFakeSkyPortal</c>.</summary>
    [Fact]
    public async Task TalksToFakeSkyPortal()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);

        string description = await mount.ConnectAsync(None);
        Assert.Equal("AZM 7.11.5000, ALT 7.11.5000", description);
        await mount.MoveAsync(MountAxis.Altitude, MoveDirection.Negative, 5, None);
        await mount.StopAsync(MountAxis.Altitude, None);
        IReadOnlyDictionary<MountAxis, double> positions = await mount.PositionsAsync(None);
        Assert.Equal(0.25, positions[MountAxis.Azimuth]);
        await mount.DisconnectAsync();

        IReadOnlyList<string> sent = fake.Summaries;
        Assert.Contains("APP→ALT MOVE_NEG [05]", sent);
        Assert.Contains("APP→ALT MOVE_POS [00]", sent);
    }

    /// <summary>Port of Swift <c>connectFailsWhenNothingListens</c>.</summary>
    [Fact]
    public async Task ConnectFailsWhenNothingListens()
    {
        var mount = new AuxMount("127.0.0.1", 1);
        await Assert.ThrowsAsync<MountException>(() => mount.ConnectAsync(None).WaitAsync(Patience));
    }

    /// <summary>The connect log lines, ids from 1, the exact texts and the request order.</summary>
    [Fact]
    public async Task ConnectLogsAndAsksBothMotors()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));

        Assert.Equal(Enumerable.Range(1, log.Count), log.Select(e => e.Id));
        var lines = log.Select(e => (e.Kind, e.Text)).ToList();
        Assert.Equal(
            new[]
            {
                (MountLogEntry.LineKind.Info, $"Connecting to 127.0.0.1:{fake.Port}…"),
                (MountLogEntry.LineKind.Info, "TCP connected"),
                (MountLogEntry.LineKind.Sent, "APP→AZM GET_VER"),
                (MountLogEntry.LineKind.Echo, "APP→AZM GET_VER"),
                (MountLogEntry.LineKind.Received, "AZM→APP GET_VER [07 0B 13 88]"),
                (MountLogEntry.LineKind.Sent, "APP→ALT GET_VER"),
                (MountLogEntry.LineKind.Echo, "APP→ALT GET_VER"),
                (MountLogEntry.LineKind.Received, "ALT→APP GET_VER [07 0B 13 88]"),
                (MountLogEntry.LineKind.Info, "Motors: AZM 7.11.5000, ALT 7.11.5000"),
            },
            lines);
        Assert.Equal(new[] { "APP→AZM GET_VER", "APP→ALT GET_VER" }, fake.Summaries);
        await mount.DisconnectAsync();
    }

    /// <summary>Version text by data length: "?" for 0-1 bytes, "a.b" for 2-3, "a.b.c" otherwise.</summary>
    /// <param name="length">Bytes of version data, 0 to 5.</param>
    /// <param name="expected">The expected text.</param>
    [Theory]
    [InlineData(0, "?")]
    [InlineData(1, "?")]
    [InlineData(2, "7.11")]
    [InlineData(3, "7.11")]
    [InlineData(4, "7.11.5000")]
    [InlineData(5, "7.11.5000")]
    public async Task VersionTextByDataLength(int length, string expected)
    {
        byte[] full = { 7, 11, 0x13, 0x88, 9 };
        await using var fake = new FakeSkyPortal();
        fake.ReplyData = (p, _) => p.Command == (byte)AuxCommand.GetVersion ? full.Take(length).ToArray() : null;
        var mount = MountFor(fake);
        Assert.Equal($"AZM {expected}, ALT {expected}", await mount.ConnectAsync(None));
        Assert.Equal(expected, AuxMount.VersionText(full.Take(length).ToArray()));
        await mount.DisconnectAsync();
    }

    /// <summary>Exact bytes for move (rate clamped to 0...9), stop, goto, stop tracking; decoded replies.</summary>
    [Fact]
    public async Task CommandsSendTheExactBytes()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        int before = fake.Packets.Count;

        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Negative, 12, None);
        await mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, -3, None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 9, None);
        await mount.StopAsync(MountAxis.Azimuth, None);
        await mount.GotoAsync(MountAxis.Altitude, 0.25, None);
        await mount.GotoAsync(MountAxis.Azimuth, -0.25, None);
        await mount.StopTrackingAsync(None);
        await mount.StopAllAsync();

        Assert.Equal(
            new[]
            {
                "APP→AZM MOVE_NEG [09]",
                "APP→ALT MOVE_POS [00]",
                "APP→AZM MOVE_POS [09]",
                "APP→AZM MOVE_POS [00]",
                "APP→ALT GOTO_FAST [40 00 00]",
                "APP→AZM GOTO_FAST [C0 00 00]",
                "APP→AZM SET_POS_GUIDERATE [00 00 00]",
                "APP→ALT SET_POS_GUIDERATE [00 00 00]",
                "APP→AZM MOVE_POS [00]",
                "APP→ALT MOVE_POS [00]",
            },
            fake.Summaries.Skip(before));
        Assert.Equal(AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.GotoFast, 0x40, 0, 0).Bytes, fake.Packets[before + 4].Bytes);
        await mount.DisconnectAsync();
    }

    /// <summary>Positions decode 24-bit big-endian / 2^24 and skip replies with fewer than 3 bytes.</summary>
    [Fact]
    public async Task PositionsDecodeAndSkipShortReplies()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);

        fake.ReplyData = (p, _) => p.Command != (byte)AuxCommand.GetPosition ? null
            : p.Destination == (byte)AuxDevice.AzimuthMotor ? new byte[] { 0x80, 0x00, 0x01 } : new byte[] { 0x12, 0x34 };
        IReadOnlyDictionary<MountAxis, double> positions = await mount.PositionsAsync(None);
        Assert.Equal((0x800001) / 16777216.0, positions[MountAxis.Azimuth]);
        Assert.False(positions.ContainsKey(MountAxis.Altitude));
        Assert.Equal(new[] { "APP→AZM GET_POSITION", "APP→ALT GET_POSITION" }, fake.Summaries.TakeLast(2));
        await mount.DisconnectAsync();
    }

    /// <summary>IsSlewDone: 0x00 means moving, anything else done, no data counts as done.</summary>
    /// <param name="data">The reply data, as hex pairs ("" for none).</param>
    /// <param name="expected">The expected answer.</param>
    [Theory]
    [InlineData("00", false)]
    [InlineData("FF", true)]
    [InlineData("01", true)]
    [InlineData("", true)]
    [InlineData("0001", false)]
    public async Task IsSlewDoneReadsTheFirstByte(string data, bool expected)
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        byte[] bytes = Convert.FromHexString(data);
        fake.ReplyData = (p, _) => p.Command == (byte)AuxCommand.MoveSwitchCheck ? bytes : null;
        Assert.Equal(expected, await mount.IsSlewDoneAsync(MountAxis.Altitude, None));
        Assert.Equal("APP→ALT SLEW_DONE", fake.Summaries[^1]);
        await mount.DisconnectAsync();
    }

    /// <summary>Ping and IsSlewDone are quiet: no log lines at all; the next normal request logs sent, echo, received in order.</summary>
    [Fact]
    public async Task QuietRequestsLeaveNoLogLines()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));

        await mount.PingAsync(None);
        await mount.IsSlewDoneAsync(MountAxis.Azimuth, None);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None);

        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Received);
        Assert.Equal(
            new[]
            {
                (MountLogEntry.LineKind.Sent, "APP→AZM MOVE_POS [01]"),
                (MountLogEntry.LineKind.Echo, "APP→AZM MOVE_POS [01]"),
                (MountLogEntry.LineKind.Received, "AZM→APP MOVE_POS"),
            },
            log.Select(e => (e.Kind, e.Text)));
        Assert.Equal(new[] { "APP→AZM GET_VER", "APP→AZM SLEW_DONE", "APP→AZM MOVE_POS [01]" }, fake.Summaries.TakeLast(3));
        await mount.DisconnectAsync();
    }

    /// <summary>A quiet request that times out still logs its error.</summary>
    [Fact]
    public async Task QuietTimeoutStillLogsTheError()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));
        fake.Silent = true;

        MountException error = await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.IsSlewDoneAsync(MountAxis.Azimuth, None));
        Assert.Equal(MountException.Timeout("APP→AZM SLEW_DONE"), error);
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Error);
        Assert.Equal(new[] { (MountLogEntry.LineKind.Error, "Timeout: APP→AZM SLEW_DONE") }, log.Select(e => (e.Kind, e.Text)));
        await mount.DisconnectAsync();
    }

    /// <summary>A silent mount times out with Timeout(summary); a request with another key still works afterwards.</summary>
    [Fact]
    public async Task SilentMountTimesOutAndTheNextRequestWorks()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        fake.Silent = true;

        MountException error = await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.PositionsAsync(None));
        Assert.Equal(MountException.Timeout("APP→AZM GET_POSITION"), error);

        fake.Silent = false;
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 2, None).WaitAsync(Patience);
        await mount.DisconnectAsync();
    }

    /// <summary>
    /// After a quiet spell the stale marker eats at most one reply: the first same-key request after the mount
    /// comes back may time out, but the marker is not re-armed, so the next one is answered with no reconnect.
    /// (The Swift original re-armed it on every timeout and stayed poisoned until a reconnect.)
    /// </summary>
    [Fact]
    public async Task RecoversAfterTheMountGoesQuietAndComesBack()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        fake.Silent = true;
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.PingAsync(None));
        fake.Silent = false;

        AuxPacket getVersion = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetVersion);
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.RequestAsync(getVersion, ShortTimeout, false, None));
        AuxPacket reply = await mount.RequestAsync(getVersion, LongTimeout, false, None).WaitAsync(Patience);
        Assert.Equal(FakeSkyPortal.DefaultVersion, reply.Data);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None).WaitAsync(Patience);
        await mount.DisconnectAsync();
    }

    /// <summary>A reply that comes after its request timed out is dropped and does not answer the next request.</summary>
    [Fact]
    public async Task LateReplyIsDroppedNotGivenToTheNextRequest()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        fake.ReplyData = (p, i) => p.Command == (byte)AuxCommand.GetPosition ? new byte[] { 0x40, 0x00, (byte)i } : null;
        AuxPacket getPosition = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetPosition);

        // First request: answered after 0.9 s, long after its 0.3 s timeout.
        fake.Delays.Enqueue(TimeSpan.FromSeconds(0.9));
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.RequestAsync(getPosition, ShortTimeout, false, None));
        int firstIndex = fake.Packets.Count;

        // Second request, same key, answered at 1.5 s: the late reply (at 0.9 s) arrives while it waits and must be dropped.
        fake.Delays.Enqueue(TimeSpan.FromSeconds(1.2));
        AuxPacket reply = await mount.RequestAsync(getPosition, LongTimeout, false, None).WaitAsync(Patience);
        Assert.Equal(firstIndex + 1, reply.Data[2]);
        await mount.DisconnectAsync();
    }

    /// <summary>
    /// The mount's answer to the hand control isn't mistaken for our own late reply, which would let that late reply
    /// answer the next request.
    /// </summary>
    [Fact]
    public async Task AReplyToTheHandControlIsNotTheLateReply()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        fake.ReplyData = (p, i) => p.Command == (byte)AuxCommand.GetPosition ? new byte[] { 0x40, 0x00, (byte)i } : null;
        AuxPacket getPosition = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetPosition);

        // The first request is answered after 0.9 s, long after its 0.3 s timeout.
        fake.Delays.Enqueue(TimeSpan.FromSeconds(0.9));
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.RequestAsync(getPosition, ShortTimeout, false, None));
        int first = fake.Packets.Count;

        // The second gets no answer; the hand control gets one, with the same source and command.
        fake.Rewrite = p => p.Data.Length == 3 && p.Data[2] == first + 1 ? new AuxPacket(p.Source, (byte)AuxDevice.HandControl, p.Command, p.Data.ToArray()) : p;
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.RequestAsync(getPosition, ShortTimeout, false, None));

        // The third is waiting when the first one's late reply comes.
        fake.Delays.Enqueue(TimeSpan.FromSeconds(1.2));
        AuxPacket reply = await mount.RequestAsync(getPosition, LongTimeout, false, None).WaitAsync(Patience);
        Assert.Equal(first + 2, reply.Data[2]);
        await mount.DisconnectAsync();
    }

    /// <summary>
    /// The lesson of Swift's PendingRepliesTests: an answered request's timer must not expire a later request.
    /// </summary>
    [Fact]
    public async Task AnsweredRequestsTimerLeavesTheNextRequestAlone()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        AuxPacket getVersion = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetVersion);

        await mount.RequestAsync(getVersion, ShortTimeout, false, None).WaitAsync(Patience);
        fake.Delays.Enqueue(TimeSpan.FromSeconds(0.6));
        AuxPacket reply = await mount.RequestAsync(getVersion, LongTimeout, false, None).WaitAsync(Patience);
        Assert.Equal(FakeSkyPortal.DefaultVersion, reply.Data);
        await mount.DisconnectAsync();
    }

    /// <summary>Concurrent requests go on the bus one at a time, in call order, and each gets its own reply.</summary>
    [Fact]
    public async Task ConcurrentRequestsAreSerialisedInOrder()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        int before = fake.Packets.Count;
        fake.ReplyData = (p, i) => p.Command == (byte)AuxCommand.GetPosition ? new byte[] { 0x40, 0x00, (byte)i } : null;
        for (int i = 0; i < 3; i++) fake.Delays.Enqueue(TimeSpan.FromSeconds(0.15));

        Task<AuxPacket> a = mount.RequestAsync(AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetPosition), LongTimeout, false, None);
        Task<AuxPacket> b = mount.RequestAsync(AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.GetPosition), LongTimeout, false, None);
        Task<AuxPacket> c = mount.RequestAsync(AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.MoveSwitchCheck), LongTimeout, false, None);
        AuxPacket[] replies = await Task.WhenAll(a, b, c).WaitAsync(Patience);

        Assert.Equal(1, fake.MaxOutstanding);
        Assert.Equal(
            new[] { "APP→AZM GET_POSITION", "APP→ALT GET_POSITION", "APP→AZM SLEW_DONE" },
            fake.Summaries.Skip(before));
        Assert.Equal($"AZM→APP GET_POSITION [40 00 {before + 1:X2}]", replies[0].Summary);
        Assert.Equal($"ALT→APP GET_POSITION [40 00 {before + 2:X2}]", replies[1].Summary);
        Assert.Equal("AZM→APP SLEW_DONE [FF]", replies[2].Summary);
        await mount.DisconnectAsync();
    }

    /// <summary>A request cancelled while queued never reaches the bus and frees its place; the queue goes on.</summary>
    [Fact]
    public async Task CancelWhileQueuedReleasesTheSlot()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        int before = fake.Packets.Count;
        fake.Delays.Enqueue(TimeSpan.FromSeconds(0.4));

        Task first = mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None);
        await fake.WaitForPacketsAsync(before + 1);
        using var cts = new CancellationTokenSource();
        Task queued = mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 2, cts.Token);
        Task third = mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 3, None);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Patience));
        await Task.WhenAll(first, third).WaitAsync(Patience);
        Assert.Equal(new[] { "APP→AZM MOVE_POS [01]", "APP→AZM MOVE_POS [03]" }, fake.Summaries.Skip(before));
        await mount.DisconnectAsync();
    }

    /// <summary>A request cancelled while waiting frees the bus at once and its late reply does not answer the next request.</summary>
    [Fact]
    public async Task CancelWhileWaitingDropsItsLateReply()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        int before = fake.Packets.Count;
        fake.ReplyData = (p, i) => p.Command == (byte)AuxCommand.GetPosition ? new byte[] { 0x40, 0x00, (byte)i } : null;
        AuxPacket getPosition = AuxPacket.To(AuxDevice.AzimuthMotor, AuxCommand.GetPosition);

        fake.Delays.Enqueue(TimeSpan.FromSeconds(0.5));
        using var cts = new CancellationTokenSource();
        Task<AuxPacket> cancelled = mount.RequestAsync(getPosition, LongTimeout, false, cts.Token);
        await fake.WaitForPacketsAsync(before + 1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Patience));

        fake.Delays.Enqueue(TimeSpan.FromSeconds(1.0));
        AuxPacket reply = await mount.RequestAsync(getPosition, LongTimeout, false, None).WaitAsync(Patience);
        Assert.Equal(before + 2, reply.Data[2]);
        await mount.DisconnectAsync();
    }

    /// <summary>A reply written one byte per TCP segment is reassembled.</summary>
    [Fact]
    public async Task ReplySplitAcrossChunks()
    {
        await using var fake = new FakeSkyPortal { Split = true };
        var mount = MountFor(fake);
        Assert.Equal("AZM 7.11.5000, ALT 7.11.5000", await mount.ConnectAsync(None).WaitAsync(Patience));
        Assert.Equal(0.25, (await mount.PositionsAsync(None))[MountAxis.Altitude]);
        await mount.DisconnectAsync();
    }

    /// <summary>Garbage, a lone preamble and half a packet before each reply are skipped.</summary>
    [Fact]
    public async Task GarbageAndHalfPacketsAreSkipped()
    {
        await using var fake = new FakeSkyPortal { Garbage = true };
        var mount = MountFor(fake);
        Assert.Equal("AZM 7.11.5000, ALT 7.11.5000", await mount.ConnectAsync(None).WaitAsync(Patience));
        IReadOnlyDictionary<MountAxis, double> positions = await mount.PositionsAsync(None);
        Assert.Equal(0.25, positions[MountAxis.Azimuth]);
        Assert.Equal(0.25, positions[MountAxis.Altitude]);
        await mount.DisconnectAsync();
    }

    /// <summary>A reply sent twice answers once; the duplicate is only logged and does not answer the next request.</summary>
    [Fact]
    public async Task DuplicateReplyAnswersOnlyOnce()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));
        fake.ReplyTwice = true;
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 4, None);
        fake.ReplyTwice = false;
        fake.Answers = _ => false;
        // Wait until the duplicate has been read (and only logged); then a request with the same key, which the
        // fake never answers, must time out rather than take it.
        int seen = 0;
        await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Received && ++seen == 2);
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 4, None));
        await mount.DisconnectAsync();
    }

    /// <summary>Our own packets echoed back are logged as echo and never taken as the reply.</summary>
    [Fact]
    public async Task EchoIsSkipped()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));
        fake.Silent = true;

        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 3, None));
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Error);
        Assert.Equal(
            new[]
            {
                (MountLogEntry.LineKind.Sent, "APP→ALT MOVE_POS [03]"),
                (MountLogEntry.LineKind.Echo, "APP→ALT MOVE_POS [03]"),
                (MountLogEntry.LineKind.Error, "Timeout: APP→ALT MOVE_POS [03]"),
            },
            log.Select(e => (e.Kind, e.Text)));
        await mount.DisconnectAsync();
    }

    /// <summary>Only the addressed motor's reply counts: an answer from the other motor does not.</summary>
    [Fact]
    public async Task ReplyMustComeFromTheAddressedMotor()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, ShortTimeout);
        await mount.ConnectAsync(None);
        // The fake answers as the wrong motor, then to the wrong destination: neither is the reply.
        fake.Rewrite = r => new AuxPacket((byte)AuxDevice.AzimuthMotor, r.Destination, r.Command, r.Data);
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.MoveAsync(MountAxis.Altitude, MoveDirection.Positive, 3, None));
        fake.Rewrite = r => new AuxPacket(r.Source, (byte)AuxDevice.HandControl, r.Command, r.Data);
        await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.MoveAsync(MountAxis.Altitude, MoveDirection.Negative, 3, None));
        fake.Rewrite = null;
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 3, None).WaitAsync(Patience);
        await mount.DisconnectAsync();
    }

    /// <summary>The server closing mid-request fails it with NotConnected and yields ConnectionLost exactly once.</summary>
    [Fact]
    public async Task ServerClosesMidRequest()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        fake.CloseOnNextRequest = true;

        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.PositionsAsync(None));
        List<string> lost = await CollectAsync(mount.ConnectionLost, TimeSpan.FromSeconds(1));
        Assert.Equal(new[] { "The SkyPortal connection closed." }, lost);
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Error);
        Assert.Equal("Connection lost", log[^1].Text);

        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.PingAsync(None));
        await mount.DisconnectAsync(); // nothing to do: no "Disconnected" line, no second loss
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
    }

    /// <summary>The server closing while idle yields ConnectionLost once and stops the reader.</summary>
    [Fact]
    public async Task ServerClosesWhileIdle()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        Task reader = mount.ReaderTask!;
        await fake.DisposeAsync();

        Assert.Equal(new[] { "The SkyPortal connection closed." }, await CollectAsync(mount.ConnectionLost, TimeSpan.FromSeconds(1)));
        await reader.WaitAsync(Patience);
        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.PingAsync(None));
    }

    /// <summary>Disconnect during a pending request fails it with NotConnected and does not yield ConnectionLost.</summary>
    [Fact]
    public async Task DisconnectDuringPendingRequest()
    {
        await using var fake = new FakeSkyPortal { Silent = false };
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        int before = fake.Packets.Count;
        fake.Silent = true;

        Task request = mount.PositionsAsync(None);
        await fake.WaitForPacketsAsync(before + 1);
        Task reader = mount.ReaderTask!;
        await mount.DisconnectAsync();

        await ThrowsKindAsync(MountErrorKind.NotConnected, () => request);
        Assert.True(reader.IsCompleted, "the reader loop must have ended when DisconnectAsync returns");
        await fake.WaitForClosedAsync(1);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Text == "Disconnected");
        Assert.Equal(MountLogEntry.LineKind.Info, log[^1].Kind);
    }

    /// <summary>Disconnect stops the reader and closes the socket; a second disconnect does nothing.</summary>
    [Fact]
    public async Task DisconnectStopsTheReaderAndClosesTheSocket()
    {
        await using var fake = new FakeSkyPortal();
        await using var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        Task reader = mount.ReaderTask!;
        await mount.DisconnectAsync();
        Assert.True(reader.IsCompleted);
        await fake.WaitForClosedAsync(1);
        await mount.DisconnectAsync();
        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None));
    }

    /// <summary>Reconnect after a drop: a new session works with no stale state.</summary>
    [Fact]
    public async Task ReconnectAfterADrop()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        fake.CloseOnNextRequest = true;
        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.PositionsAsync(None));

        Assert.Equal("AZM 7.11.5000, ALT 7.11.5000", await mount.ConnectAsync(None).WaitAsync(Patience));
        Assert.Equal(0.25, (await mount.PositionsAsync(None))[MountAxis.Azimuth]);
        Assert.Equal(2, fake.Connections);
        await mount.DisconnectAsync();
    }

    /// <summary>Connecting again while connected closes the old socket first.</summary>
    [Fact]
    public async Task ConnectWhileConnectedReplacesTheConnection()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        await mount.ConnectAsync(None);
        await fake.WaitForClosedAsync(1);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None).WaitAsync(Patience);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
        await mount.DisconnectAsync();
    }

    /// <summary>
    /// Bytes from an older connection are ignored: a stream that keeps delivering after it was replaced
    /// can neither answer a request on the new connection nor raise ConnectionLost when it ends.
    /// </summary>
    [Fact]
    public async Task OldConnectionsLateBytesAreIgnored()
    {
        var old = new StubStream(ignoresCancel: true);
        var fresh = new StubStream(ignoresCancel: false);
        var streams = new Queue<StubStream>(new[] { old, fresh });
        var mount = new AuxMount("stub", 1, (_, _, _) => Task.FromResult<Stream>(streams.Dequeue()), requestTimeout: 0.5);
        await mount.ConnectAsync(None).WaitAsync(Patience);
        await mount.ConnectAsync(None).WaitAsync(Patience);
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));
        await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Motors:", StringComparison.Ordinal));

        fresh.Answering = false;
        Task<IReadOnlyDictionary<MountAxis, double>> request = mount.PositionsAsync(None);
        await fresh.WaitForWritesAsync(3);
        old.Push(AuxPacket.From(AuxDevice.AzimuthMotor, AuxDevice.App, AuxCommand.GetPosition, 0x40, 0, 0).Bytes);
        await ThrowsKindAsync(MountErrorKind.Timeout, () => request);

        old.End();
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Kind == MountLogEntry.LineKind.Error);
        Assert.DoesNotContain(log, e => e.Kind == MountLogEntry.LineKind.Received);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
        await mount.DisconnectAsync();
    }

    /// <summary>Both stops are in the queue at once, so nothing asked for later goes between them, and a silent axis is reported.</summary>
    [Fact]
    public async Task StopAllAsksForBothStopsAtOnce()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake, requestTimeout: 0.3);
        await mount.ConnectAsync(None);
        Assert.True(await mount.StopAllAsync());
        int before = fake.Packets.Count;
        fake.Silent = true;
        Task slewing = mount.IsSlewDoneAsync(MountAxis.Azimuth, None);
        Task<bool> stopping = mount.StopAllAsync();
        Task later = mount.StopTrackingAsync(None);
        Assert.False(await stopping.WaitAsync(Patience));
        await Assert.ThrowsAsync<MountException>(() => slewing);
        await Assert.ThrowsAsync<MountException>(() => later);
        Assert.Equal(new[] { "APP→AZM MOVE_POS [00]", "APP→ALT MOVE_POS [00]", "APP→AZM SET_POS_GUIDERATE [00 00 00]" },
            fake.Summaries.Skip(before + 1).Take(3));
        await mount.DisconnectAsync();
    }

    /// <summary>StopAll after a failed connect does not throw and logs each axis's failure.</summary>
    [Fact]
    public async Task StopAllAfterAFailedConnectDoesNotThrow()
    {
        var mount = new AuxMount("127.0.0.1", 1);
        await Assert.ThrowsAsync<MountException>(() => mount.ConnectAsync(None).WaitAsync(Patience));
        Assert.False(await mount.StopAllAsync().WaitAsync(Patience));
        List<MountLogEntry> log = await ReadLogUntilAsync(mount, e => e.Text.StartsWith("Stop ALT", StringComparison.Ordinal));
        Assert.Equal(
            new[] { "Stop AZ failed: The mount is not connected.", "Stop ALT failed: The mount is not connected." },
            log.Where(e => e.Kind == MountLogEntry.LineKind.Error).Select(e => e.Text));
    }

    /// <summary>A connector that throws (at once or later) fails with ConnectionFailed carrying its message.</summary>
    [Fact]
    public async Task ConnectorThatThrowsFailsTheConnect()
    {
        var sync = new AuxMount("h", 1, (_, _, _) => throw new SocketException((int)SocketError.HostUnreachable));
        MountException e1 = await ThrowsKindAsync(MountErrorKind.ConnectionFailed, () => sync.ConnectAsync(None));
        Assert.Equal(new SocketException((int)SocketError.HostUnreachable).Message, e1.Detail);

        var late = new AuxMount("h", 1, async (_, _, _) =>
        {
            await Task.Yield();
            throw new IOException("no route");
        });
        MountException e2 = await ThrowsKindAsync(MountErrorKind.ConnectionFailed, () => late.ConnectAsync(None));
        Assert.Equal(MountException.ConnectionFailed("no route"), e2);
    }

    /// <summary>A connector that never finishes fails with the Swift timeout text after connectTimeout.</summary>
    [Fact]
    public async Task ConnectorThatHangsTimesOut()
    {
        var never = new TaskCompletionSource<Stream>();
        var mount = new AuxMount("h", 1, (_, _, _) => never.Task, connectTimeout: 0.2);
        MountException error = await ThrowsKindAsync(MountErrorKind.ConnectionFailed, () => mount.ConnectAsync(None));
        Assert.Equal(MountException.ConnectionFailed("timed out. Is this PC joined to the SkyPortal WiFi?"), error);

        // A stream that turns up after the timeout is disposed, not leaked.
        var stream = new StubStream(ignoresCancel: false);
        never.SetResult(stream);
        await stream.Disposed.WaitAsync(Patience);
    }

    /// <summary>Cancelling ConnectAsync while it reads the motor versions closes the socket.</summary>
    [Fact]
    public async Task CancelDuringVersionCheckClosesTheSocket()
    {
        await using var fake = new FakeSkyPortal { Silent = true };
        var mount = MountFor(fake);
        using var cts = new CancellationTokenSource();
        Task connect = mount.ConnectAsync(cts.Token);
        await fake.WaitForPacketsAsync(1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(Patience));
        await fake.WaitForClosedAsync(1);
        Assert.True(mount.ReaderTask!.IsCompleted);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
    }

    /// <summary>Cancelling ConnectAsync while the connector runs disposes the stream it produces.</summary>
    [Fact]
    public async Task CancelDuringConnectorDisposesTheStream()
    {
        await using var fake = new FakeSkyPortal();
        var gate = new TaskCompletionSource();
        var mount = new AuxMount("127.0.0.1", fake.Port, async (h, p, _) =>
        {
            await gate.Task;
            var client = new TcpClient();
            await client.ConnectAsync(h, p);
            return new NetworkStream(client.Client, ownsSocket: true);
        });
        using var cts = new CancellationTokenSource();
        Task connect = mount.ConnectAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect.WaitAsync(Patience));
        gate.SetResult();
        await fake.WaitForConnectionsAsync(1);
        await fake.WaitForClosedAsync(1);
    }

    /// <summary>An already cancelled token fails ConnectAsync before it connects.</summary>
    [Fact]
    public async Task ConnectWithCancelledTokenThrows()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mount.ConnectAsync(new CancellationToken(true)));
        Assert.Equal(0, fake.Connections);
    }

    /// <summary>
    /// Two concurrent connects while connected: the later one wins, the earlier fails with
    /// ConnectionFailed("cancelled"), and every other socket is closed (none leaked).
    /// </summary>
    [Fact]
    public async Task ConcurrentConnectsLeaveExactlyOneSocket()
    {
        await using var fake = new FakeSkyPortal();
        var mount = MountFor(fake);
        await mount.ConnectAsync(None);
        Task oldReader = mount.ReaderTask!;

        Task<string> a = mount.ConnectAsync(None);
        Task<string> b = mount.ConnectAsync(None);
        MountException lostRace = await Assert.ThrowsAsync<MountException>(() => a.WaitAsync(Patience));
        Assert.Equal(MountException.ConnectionFailed("cancelled"), lostRace);
        Assert.Equal("AZM 7.11.5000, ALT 7.11.5000", await b.WaitAsync(Patience));

        await fake.WaitForClosedAsync(fake.Connections - 1);
        await Task.Delay(Quiet); // nothing else closes: the winner stays open
        Assert.Equal(fake.Connections - 1, fake.Closed);
        Assert.True(oldReader.IsCompleted);
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None).WaitAsync(Patience);

        Task winnerReader = mount.ReaderTask!;
        await mount.DisconnectAsync();
        Assert.True(winnerReader.IsCompleted);
        await fake.WaitForClosedAsync(fake.Connections);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
    }

    /// <summary>A write that never completes: the request times out, and the caller's cancellation ends it too.</summary>
    [Fact]
    public async Task StalledWriteTimesOutOrCancels()
    {
        var stub = new StubStream(ignoresCancel: false);
        var mount = new AuxMount("stub", 1, (_, _, _) => Task.FromResult<Stream>(stub), requestTimeout: ShortTimeout);
        await mount.ConnectAsync(None).WaitAsync(Patience);
        stub.StallWrites = true;

        MountException error = await ThrowsKindAsync(MountErrorKind.Timeout, () => mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None));
        Assert.Equal(MountException.Timeout("APP→AZM MOVE_POS [01]"), error);

        using var cts = new CancellationTokenSource();
        Task cancelled = mount.RequestAsync(AuxPacket.To(AuxDevice.AltitudeMotor, AuxCommand.GetPosition), LongTimeout, false, cts.Token);
        await Task.Delay(50);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WaitAsync(Patience));

        stub.StallWrites = false;
        await mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Negative, 2, None).WaitAsync(Patience);
        Assert.Empty(await CollectAsync(mount.ConnectionLost, Quiet));
        await mount.DisconnectAsync();
    }

    /// <summary>A write that fails gives NotConnected and exactly one ConnectionLost.</summary>
    [Fact]
    public async Task WriteFailureIsAConnectionLoss()
    {
        var stub = new StubStream(ignoresCancel: false);
        var mount = new AuxMount("stub", 1, (_, _, _) => Task.FromResult<Stream>(stub));
        await mount.ConnectAsync(None).WaitAsync(Patience);
        stub.FailWrites = true;

        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.MoveAsync(MountAxis.Azimuth, MoveDirection.Positive, 1, None));
        Assert.Equal(new[] { "The SkyPortal connection closed." }, await CollectAsync(mount.ConnectionLost, TimeSpan.FromSeconds(1)));
        await stub.Disposed.WaitAsync(Patience);
        await ThrowsKindAsync(MountErrorKind.NotConnected, () => mount.PingAsync(None));
    }

    /// <summary>A disconnect while the connector runs fails the connect with "cancelled" and disposes the stream.</summary>
    [Fact]
    public async Task DisconnectDuringConnectorCancelsTheConnect()
    {
        var release = new TaskCompletionSource();
        var stub = new StubStream(ignoresCancel: false);
        var mount = new AuxMount("stub", 1, async (_, _, _) =>
        {
            await release.Task;
            return stub;
        });
        Task<string> connect = mount.ConnectAsync(None);
        await mount.DisconnectAsync();
        release.SetResult();

        MountException error = await Assert.ThrowsAsync<MountException>(() => connect.WaitAsync(Patience));
        Assert.Equal(MountException.ConnectionFailed("cancelled"), error);
        await stub.Disposed.WaitAsync(Patience);
        Assert.Null(mount.ReaderTask);
    }

    /// <summary>A connector that completes at the very moment the connect timeout fires: its stream is disposed, not leaked.</summary>
    [Fact]
    public async Task ConnectorCompletingAtTheTimeoutIsDisposed()
    {
        var stub = new StubStream(ignoresCancel: false);
        var done = new TaskCompletionSource<Stream>();
        var mount = new AuxMount("stub", 1, (_, _, token) =>
        {
            // Completes (successfully) from inside the limit's cancellation, so the stream exists by the time
            // the connect handles its timeout.
            token.Register(() => done.TrySetResult(stub));
            return done.Task;
        }, connectTimeout: 0.2);

        MountException error = await ThrowsKindAsync(MountErrorKind.ConnectionFailed, () => mount.ConnectAsync(None));
        Assert.Equal(MountException.ConnectionFailed("timed out. Is this PC joined to the SkyPortal WiFi?"), error);
        await stub.Disposed.WaitAsync(Patience);
    }

    /// <summary>Constructor arguments are checked.</summary>
    [Fact]
    public void ConstructorRejectsBadArguments()
    {
        Assert.Throws<ArgumentNullException>(() => new AuxMount(null!, 2000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 65536));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 1, requestTimeout: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 1, requestTimeout: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 1, connectTimeout: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AuxMount("h", 1, connectTimeout: -1));
    }

    /// <summary>
    /// An in-memory stream that answers AUX requests like a motor (when <see cref="Answering"/>), and can be
    /// made to ignore cancellation and disposal so that its reader keeps running after it was replaced.
    /// </summary>
    private sealed class StubStream : Stream
    {
        /// <summary>Bytes for the reader, one array per read.</summary>
        private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();

        /// <summary>Parses what the mount writes.</summary>
        private readonly AuxParser parser = new();

        /// <summary>Whether reads ignore cancellation and disposal.</summary>
        private readonly bool ignoresCancel;

        /// <summary>Completed on the first dispose.</summary>
        private readonly TaskCompletionSource disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Requests written so far.</summary>
        private int writes;

        /// <summary>Creates a stub.</summary>
        /// <param name="ignoresCancel">True: reads ignore cancellation and disposal (a misbehaving stream).</param>
        public StubStream(bool ignoresCancel) => this.ignoresCancel = ignoresCancel;

        /// <summary>Whether requests are answered. Default true.</summary>
        public volatile bool Answering = true;

        /// <summary>When true, writes throw <see cref="IOException"/> (a dead socket). Default false.</summary>
        public volatile bool FailWrites;

        /// <summary>When true, writes never complete until their token is cancelled. Default false.</summary>
        public volatile bool StallWrites;

        /// <summary>Completes when the stream is disposed.</summary>
        public Task Disposed => disposed.Task;

        /// <inheritdoc/>
        public override bool CanRead => true;

        /// <inheritdoc/>
        public override bool CanSeek => false;

        /// <inheritdoc/>
        public override bool CanWrite => true;

        /// <inheritdoc/>
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc/>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>Delivers bytes to the reader.</summary>
        /// <param name="bytes">The bytes.</param>
        public void Push(byte[] bytes) => incoming.Writer.TryWrite(bytes);

        /// <summary>Ends the stream: the reader sees end of stream.</summary>
        public void End() => incoming.Writer.TryComplete();

        /// <summary>Waits until at least <paramref name="count"/> requests were written.</summary>
        /// <param name="count">The count.</param>
        /// <returns>A task.</returns>
        /// <exception cref="TimeoutException">After 30 seconds.</exception>
        public async Task WaitForWritesAsync(int count)
        {
            DateTime deadline = DateTime.UtcNow + Patience;
            while (Volatile.Read(ref writes) < count)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("StubStream: no write.");
                await Task.Delay(10);
            }
        }

        /// <inheritdoc/>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] next;
            try
            {
                next = await incoming.Reader.ReadAsync(ignoresCancel ? CancellationToken.None : cancellationToken);
            }
            catch (ChannelClosedException)
            {
                return 0;
            }
            next.CopyTo(buffer);
            return next.Length;
        }

        /// <inheritdoc/>
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (FailWrites) return ValueTask.FromException(new IOException("broken pipe"));
            if (StallWrites) return new ValueTask(Task.Delay(Timeout.Infinite, cancellationToken));
            foreach (AuxPacket p in parser.Feed(buffer.Span))
            {
                Interlocked.Increment(ref writes);
                if (!Answering) continue;
                byte[] data = (AuxCommand)p.Command == AuxCommand.GetVersion ? FakeSkyPortal.DefaultVersion : Array.Empty<byte>();
                Push(new AuxPacket(p.Destination, p.Source, p.Command, data).Bytes);
            }
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc/>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        /// <inheritdoc/>
        public override void Flush() { }

        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc/>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            disposed.TrySetResult();
            if (!ignoresCancel) End();
            base.Dispose(disposing);
        }
    }
}
