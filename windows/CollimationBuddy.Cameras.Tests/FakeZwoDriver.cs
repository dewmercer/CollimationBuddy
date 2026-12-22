// windows/CollimationBuddy.Cameras.Tests/FakeZwoDriver.cs
// Purpose:
//   A ZWO camera for tests: frames at once, calls recorded, failures on request.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>A driver that returns frames immediately. With <see cref="Gated"/>, reads wait until they are told to stop or released.</summary>
internal sealed class FakeZwoDriver(int width = 640, int height = 360, int maxGain = 600) : IZwoDriver
{
    /// <summary>Guards everything below.</summary>
    private readonly object gate = new();

    /// <summary>Lets gated reads through.</summary>
    private readonly ManualResetEventSlim released = new();

    /// <summary>Set while a call runs.</summary>
    private bool busy;

    /// <summary>Thrown by <see cref="Open"/>.</summary>
    public Exception? OpenError { get; init; }

    /// <summary>The number of the read that fails.</summary>
    public int? FailingRead { get; init; }

    /// <summary>What it fails with.</summary>
    public Exception ReadError { get; init; } = new ZwoException("camera removed");

    /// <summary>Whether starting the video fails.</summary>
    public bool FailsToStart { get; init; }

    /// <summary>Whether reads wait.</summary>
    public bool Gated { get; init; }

    /// <summary>Whether a waiting read ignores the request to stop, as a slow driver does.</summary>
    public bool IsStubborn { get; init; }

    /// <summary>Set when a read begins.</summary>
    public SemaphoreSlim ReadStarted { get; } = new(0);

    /// <summary>"open" and "close" in order.</summary>
    public List<string> Events { get; } = new();

    /// <summary>The regions set.</summary>
    public List<ZwoRegion> Regions { get; } = new();

    /// <summary>The exposures set.</summary>
    public List<(double Seconds, int Gain)> Exposures { get; } = new();

    /// <summary>The longest wait of the last read.</summary>
    public double LastTimeout { get; private set; }

    /// <summary>How many reads there were.</summary>
    public int Reads { get; private set; }

    /// <summary>Whether two calls ever ran at once.</summary>
    public bool Overlapped { get; private set; }

    /// <summary>Lets gated reads through.</summary>
    public void Release() => released.Set();

    /// <summary>Reads the records safely.</summary>
    /// <typeparam name="T">The type of the answer.</typeparam>
    /// <param name="question">What to read.</param>
    /// <returns>The answer.</returns>
    public T Ask<T>(Func<FakeZwoDriver, T> question)
    {
        lock (gate) return question(this);
    }

    /// <inheritdoc/>
    public ZwoCameraInfo Open() => Call(() =>
    {
        Events.Add("open");
        if (OpenError is not null) throw OpenError;
        return new ZwoCameraInfo("Fake ASI", width, height, 0, maxGain, 0.000032, 2000);
    });

    /// <inheritdoc/>
    public void SetRegion(ZwoRegion region) => Call(() => { Regions.Add(region); return 0; });

    /// <inheritdoc/>
    public void SetExposure(double seconds, int gain) => Call(() => { Exposures.Add((seconds, gain)); return 0; });

    /// <inheritdoc/>
    public void StartVideo() => Call(() => FailsToStart ? throw new ZwoException("no video") : 0);

    /// <inheritdoc/>
    public bool ReadFrame(ushort[] buffer, double timeout, CancellationToken stop) => Call(() =>
    {
        ReadStarted.Release();
        if (Gated)
        {
            try { released.Wait(IsStubborn ? CancellationToken.None : stop); }
            catch (OperationCanceledException) { return false; }
        }
        lock (gate)
        {
            Reads++;
            LastTimeout = timeout;
            if (Reads >= FailingRead) throw ReadError;
        }
        Array.Fill(buffer, (ushort)0x8000);
        return true;
    });

    /// <inheritdoc/>
    public void Close() => Call(() => { Events.Add("close"); return 0; });

    /// <summary>Runs a call, noting whether another one was still running.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="call">The call.</param>
    /// <returns>Its result.</returns>
    private T Call<T>(Func<T> call)
    {
        lock (gate)
        {
            Overlapped |= busy;
            busy = true;
        }
        try { return call(); }
        finally { lock (gate) busy = false; }
    }
}
