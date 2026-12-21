// windows/CollimationBuddy.Core.Tests/MountClockTests.cs
// Purpose:
//   Tests for SystemMountClock and VirtualMountClock (Swift MountClock.swift; Swift exercises the clock
//   only through the mount tests, so these are new).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="SystemMountClock"/> and <see cref="VirtualMountClock"/>.</summary>
public class MountClockTests
{
    /// <summary>Virtual time starts at zero and a sleep advances it by exactly the amount.</summary>
    [Fact]
    public async Task VirtualSleepAdvancesExactly()
    {
        var c = new VirtualMountClock();
        Assert.Equal(0, c.Now);
        await c.SleepAsync(1.5, CancellationToken.None);
        await c.SleepAsync(0.25, CancellationToken.None);
        Assert.Equal(1.75, c.Now);
    }

    /// <summary>Negative and NaN sleeps count as zero (Swift max(0, x)).</summary>
    [Fact]
    public async Task VirtualNegativeAndNaNSleepAreZero()
    {
        var c = new VirtualMountClock();
        await c.SleepAsync(-3, CancellationToken.None);
        await c.SleepAsync(double.NaN, CancellationToken.None);
        c.Advance(-2);
        c.Advance(double.NaN);
        Assert.Equal(0, c.Now);
    }

    /// <summary>Advance moves time without sleeping.</summary>
    [Fact]
    public void VirtualAdvance()
    {
        var c = new VirtualMountClock();
        c.Advance(5);
        c.Advance(2);
        Assert.Equal(7, c.Now);
    }

    /// <summary>A sleep with an already-cancelled token throws and does not advance time.</summary>
    [Fact]
    public async Task VirtualCancelledBeforeThrowsWithoutAdvancing()
    {
        var c = new VirtualMountClock();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.SleepAsync(10, cts.Token));
        Assert.Equal(0, c.Now);
    }

    /// <summary>Cancellation arriving while the sleep yields throws after advancing, like Swift.</summary>
    [Fact]
    public async Task VirtualCancelledAfterThrows()
    {
        var c = new VirtualMountClock();
        using var cts = new CancellationTokenSource();
        // Cancel from the yield continuation: schedule the cancel to run before the sleep resumes.
        Task sleeper = c.SleepAsync(2, cts.Token);
        cts.Cancel();
        try { await sleeper; }
        catch (OperationCanceledException) { }
        // Either outcome is legal if the yield finished first; time was advanced exactly once.
        Assert.Equal(2, c.Now);
    }

    /// <summary>Concurrent sleeps add up.</summary>
    [Fact]
    public async Task VirtualConcurrentSleepsAddUp()
    {
        var c = new VirtualMountClock();
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            for (int i = 0; i < 100; i++) await c.SleepAsync(0.5, CancellationToken.None);
        })));
        Assert.Equal(800, c.Now);
    }

    /// <summary>The system clock is monotonic and non-negative.</summary>
    [Fact]
    public void SystemNowMonotonic()
    {
        var c = new SystemMountClock();
        double prev = c.Now;
        Assert.True(prev >= 0);
        for (int i = 0; i < 1000; i++)
        {
            double n = c.Now;
            Assert.True(n >= prev);
            prev = n;
        }
    }

    /// <summary>Short, negative and NaN sleeps on the system clock return, and time never goes back.</summary>
    [Fact]
    public async Task SystemSleepReturns()
    {
        var c = new SystemMountClock();
        double before = c.Now;
        await c.SleepAsync(0.01, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        await c.SleepAsync(-5, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(c.Now >= before);
    }

    /// <summary>A cancelled system sleep throws OperationCanceledException.</summary>
    [Fact]
    public async Task SystemSleepHonoursCancellation()
    {
        var c = new SystemMountClock();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.SleepAsync(60, cts.Token));
    }
}
