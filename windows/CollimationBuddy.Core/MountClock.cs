// windows/CollimationBuddy.Core/MountClock.cs
// Purpose:
//   Time for the mount automation: the real monotonic clock and a virtual clock for tests (port of
//   MountClock.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Diagnostics;

namespace CollimationBuddy.Core;

/// <summary>
/// Time for the mount automation: real time in the app, virtual time in tests so that timed moves are
/// exact and the tests do not depend on how busy the machine is.
/// </summary>
public interface IMountClock
{
    /// <summary>Seconds since an arbitrary origin.</summary>
    double Now { get; }

    /// <summary>Waits for a time.</summary>
    /// <param name="seconds">How long; negative or NaN counts as 0.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes after the wait.</returns>
    /// <exception cref="OperationCanceledException">When cancelled.</exception>
    Task SleepAsync(double seconds, CancellationToken cancellationToken);
}

/// <summary>The real, monotonic clock.</summary>
public sealed class SystemMountClock : IMountClock
{
    /// <summary>The Stopwatch timestamp at creation (the origin).</summary>
    private readonly long origin = Stopwatch.GetTimestamp();

    /// <inheritdoc/>
    public double Now => Stopwatch.GetElapsedTime(origin).TotalSeconds;

    /// <inheritdoc/>
    /// <remarks>Deviation from Swift: an infinite or enormous wait is clamped to an infinite delay instead of trapping.</remarks>
    public Task SleepAsync(double seconds, CancellationToken cancellationToken)
    {
        double s = SwiftMath.Max(0, seconds);
        TimeSpan delay = s >= int.MaxValue / 1000.0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(s);
        return Task.Delay(delay, cancellationToken);
    }
}

/// <summary>
/// Virtual time for tests: <see cref="SleepAsync"/> advances the clock by exactly the time asked for and
/// returns at once, so a timed move lasts exactly as long as requested. Thread-safe.
/// </summary>
public sealed class VirtualMountClock : IMountClock
{
    /// <summary>Guards <see cref="time"/>; never held across an await.</summary>
    private readonly object gate = new();

    /// <summary>The virtual time in seconds.</summary>
    private double time;

    /// <inheritdoc/>
    public double Now
    {
        get { lock (gate) return time; }
    }

    /// <inheritdoc/>
    public async Task SleepAsync(double seconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Add(seconds);
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Moves time on without sleeping (e.g. to let a jog's dead-man timeout expire).</summary>
    /// <param name="seconds">How far; negative or NaN counts as 0.</param>
    public void Advance(double seconds) => Add(seconds);

    /// <summary>Adds <c>max(0, seconds)</c> atomically.</summary>
    /// <param name="seconds">The time to add.</param>
    private void Add(double seconds)
    {
        double s = SwiftMath.Max(0, seconds);
        lock (gate) time += s;
    }
}
