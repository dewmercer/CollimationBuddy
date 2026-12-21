// windows/CollimationBuddy.Core.Tests/MountControllerTests.cs
// Purpose:
//   Tests for MountException (Swift MountError) and MountEventStream (the bounded drop-oldest stand-in
//   for Swift's AsyncStream with a bufferingNewest policy).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="MountException"/> and <see cref="MountEventStream{T}"/>.</summary>
public class MountControllerTests
{
    /// <summary>Generous bound so a hung reader fails the test instead of the run.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>Reads up to <paramref name="count"/> items from the stream, failing after a generous timeout.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="count">How many items to read.</param>
    /// <returns>The items read (fewer if the stream completed).</returns>
    private static async Task<List<T>> ReadAsync<T>(MountEventStream<T> stream, int count)
    {
        using var cts = new CancellationTokenSource(Patience);
        var items = new List<T>();
        if (count == 0) return items;
        await foreach (T item in stream.WithCancellation(cts.Token))
        {
            items.Add(item);
            if (items.Count == count) break;
        }
        return items;
    }

    /// <summary>Error texts match Swift's errorDescription.</summary>
    [Fact]
    public void ErrorMessagesMatchSwift()
    {
        Assert.Equal("The mount is not connected.", MountException.NotConnected().Message);
        Assert.Equal("Could not connect to SkyPortal: no route", MountException.ConnectionFailed("no route").Message);
        Assert.Equal("The mount did not answer (AZM).", MountException.Timeout("AZM").Message);
    }

    /// <summary>Kind and Detail are exposed.</summary>
    [Fact]
    public void ErrorKindAndDetail()
    {
        Assert.Equal(MountErrorKind.NotConnected, MountException.NotConnected().Kind);
        Assert.Null(MountException.NotConnected().Detail);
        var e = MountException.Timeout("x");
        Assert.Equal(MountErrorKind.Timeout, e.Kind);
        Assert.Equal("x", e.Detail);
    }

    /// <summary>Equality follows Swift's Equatable on the enum.</summary>
    [Fact]
    public void ErrorValueEquality()
    {
        Assert.True(MountException.Timeout("a").Equals(MountException.Timeout("a")));
        Assert.Equal(MountException.Timeout("a").GetHashCode(), MountException.Timeout("a").GetHashCode());
        Assert.False(MountException.Timeout("a").Equals(MountException.Timeout("b")));
        Assert.False(MountException.Timeout("a").Equals(MountException.ConnectionFailed("a")));
        Assert.True(MountException.NotConnected().Equals(MountException.NotConnected()));
        Assert.False(MountException.NotConnected().Equals(null));
        Assert.False(MountException.NotConnected().Equals("x"));
    }

    /// <summary>With no reader only the newest N are kept, in order.</summary>
    [Fact]
    public async Task KeepsNewestWithNoReader()
    {
        var s = new MountEventStream<int>(3);
        for (int i = 1; i <= 10; i++) s.Publish(i);
        s.Complete();
        Assert.Equal(new[] { 8, 9, 10 }, await ReadAsync(s, 10));
    }

    /// <summary>A reader started after publication gets the buffered items in order, then live ones.</summary>
    [Fact]
    public async Task LateReaderGetsBufferedThenLive()
    {
        var s = new MountEventStream<int>(4);
        s.Publish(1);
        s.Publish(2);
        Task<List<int>> reader = ReadAsync(s, 4);
        s.Publish(3);
        s.Publish(4);
        Assert.Equal(new[] { 1, 2, 3, 4 }, await reader);
    }

    /// <summary>Complete lets the reader finish after draining.</summary>
    [Fact]
    public async Task CompletionEndsAfterDraining()
    {
        var s = new MountEventStream<string>(5);
        s.Publish("a");
        s.Complete();
        s.Complete();
        Assert.Equal(new[] { "a" }, await ReadAsync(s, 10));
    }

    /// <summary>A reader waiting on an empty stream finishes when Complete is called.</summary>
    [Fact]
    public async Task CompletionWakesWaitingReader()
    {
        var s = new MountEventStream<int>(5);
        Task<List<int>> reader = ReadAsync(s, 10);
        s.Complete();
        Assert.Empty(await reader);
    }

    /// <summary>Publishing after Complete is ignored and never throws.</summary>
    [Fact]
    public async Task PublishAfterCompleteIgnored()
    {
        var s = new MountEventStream<int>(5);
        s.Publish(1);
        s.Complete();
        s.Publish(2);
        Assert.Equal(new[] { 1 }, await ReadAsync(s, 10));
    }

    /// <summary>A cancelled reader stops cleanly and later items go to the next reader.</summary>
    [Fact]
    public async Task CancelledReaderStopsCleanlyWithoutLosingItems()
    {
        var s = new MountEventStream<int>(10);
        using var cts = new CancellationTokenSource();
        var seen = new List<int>();
        Task first = Task.Run(async () =>
        {
            await foreach (int i in s.WithCancellation(cts.Token)) seen.Add(i);
        });
        cts.Cancel();
        await first.WaitAsync(Patience);
        Assert.Empty(seen);

        s.Publish(1);
        s.Publish(2);
        Assert.Equal(new[] { 1, 2 }, await ReadAsync(s, 2));
    }

    /// <summary>An already-cancelled token ends enumeration at once and leaves buffered items.</summary>
    [Fact]
    public async Task PreCancelledReaderLeavesItems()
    {
        var s = new MountEventStream<int>(10);
        s.Publish(7);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await foreach (int _ in s.WithCancellation(cts.Token)) Assert.Fail("should not yield");
        Assert.Equal(new[] { 7 }, await ReadAsync(s, 1));
    }

    /// <summary>A reader that stops mid-way leaves the rest for the next reader.</summary>
    [Fact]
    public async Task BreakingReaderLeavesRest()
    {
        var s = new MountEventStream<int>(10);
        for (int i = 1; i <= 5; i++) s.Publish(i);
        Assert.Equal(new[] { 1, 2 }, await ReadAsync(s, 2));
        Assert.Equal(new[] { 3, 4, 5 }, await ReadAsync(s, 3));
    }

    /// <summary>Concurrent publishers lose nothing when capacity suffices.</summary>
    [Fact]
    public async Task ConcurrentPublishers()
    {
        var s = new MountEventStream<int>(10_000);
        Task[] tasks = Enumerable.Range(0, 8)
            .Select(t => Task.Run(() => { for (int i = 0; i < 500; i++) s.Publish(t * 1000 + i); }))
            .ToArray();
        await Task.WhenAll(tasks);
        s.Complete();
        List<int> got = await ReadAsync(s, 10_000);
        Assert.Equal(4000, got.Count);
        Assert.Equal(4000, got.Distinct().Count());
        for (int t = 0; t < 8; t++)
        {
            int[] mine = got.Where(x => x / 1000 == t).ToArray();
            Assert.Equal(mine.OrderBy(x => x), mine);
        }
    }

    /// <summary>Concurrent publishers beyond capacity keep exactly the capacity and never throw.</summary>
    [Fact]
    public async Task ConcurrentPublishersOverflowKeepsCapacity()
    {
        var s = new MountEventStream<int>(50);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() => { for (int i = 0; i < 500; i++) s.Publish(i); })));
        s.Complete();
        Assert.Equal(50, (await ReadAsync(s, 10_000)).Count);
    }

    /// <summary>A non-positive capacity is rejected.</summary>
    [Fact]
    public void RejectsBadCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MountEventStream<int>(0));
    }
}
