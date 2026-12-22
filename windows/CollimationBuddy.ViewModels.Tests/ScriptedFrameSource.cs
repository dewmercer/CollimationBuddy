// windows/CollimationBuddy.ViewModels.Tests/ScriptedFrameSource.cs
// Purpose:
//   A camera the tests drive frame by frame, which records every call made to it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>A camera that sends only the frames it is told to.</summary>
internal sealed class ScriptedFrameSource : IFrameSource, ICameraErrorReporting
{
    /// <summary>The running stream, or null.</summary>
    private Channel<CapturedFrame>? channel;

    /// <summary>Frames sent, for their timestamps.</summary>
    private int sent;

    /// <summary>Backs <see cref="Calls"/>; also its lock, because the session calls cameras from other threads.</summary>
    private readonly List<string> calls = new();

    /// <summary>A copy of the calls so far, in order: "start", "apply ISO", "stop".</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (calls) return calls.ToArray(); }
    }

    /// <summary>The settings of the last start or apply.</summary>
    public CameraSettings? Applied { get; private set; }

    /// <summary>What the camera can do.</summary>
    public CameraCapabilities Capabilities { get; set; } = new(
        new[] { CameraLens.Wide }, new ClosedRange(0.001, 1), new ClosedRange(50, 3200), new ClosedRange(1, 2), supportsFocusLock: false);

    /// <summary>When set, starting fails with it.</summary>
    public Exception? StartError { get; set; }

    /// <summary>When set, applying fails with it.</summary>
    public Exception? ApplyError { get; set; }

    /// <summary>When set, applying waits for it.</summary>
    public TaskCompletionSource? ApplyGate { get; set; }

    /// <summary>When true, a gated apply cannot be cancelled: the driver hangs.</summary>
    public bool IgnoresCancellation { get; set; }

    /// <summary>When set, stopping fails with it.</summary>
    public Exception? StopError { get; set; }

    /// <inheritdoc/>
    public Exception? LastError { get; private set; }

    /// <summary>True while a stream is open.</summary>
    public bool IsRunning => channel is not null;

    /// <summary>How many times it was started.</summary>
    public int Starts => Calls.Count(c => c == "start");

    /// <inheritdoc/>
    public Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        Record("start");
        if (StartError is { } e) return Task.FromException<FrameStreamStart>(e);
        LastError = null;
        channel = Channel.CreateUnbounded<CapturedFrame>();
        Applied = Capabilities.Clamped(settings);
        return Task.FromResult(new FrameStreamStart(channel.Reader.ReadAllAsync(CancellationToken.None), Capabilities, Applied));
    }

    /// <inheritdoc/>
    public async Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        Record($"apply {settings.Iso}");
        if (ApplyGate is { } gate) await gate.Task.WaitAsync(IgnoresCancellation ? CancellationToken.None : cancellationToken);
        if (ApplyError is { } e) throw e;
        Applied = Capabilities.Clamped(settings);
        return (Applied, Capabilities);
    }

    /// <inheritdoc/>
    public Task StopAsync()
    {
        Record("stop");
        channel?.Writer.TryComplete();
        channel = null;
        return StopError is { } e ? Task.FromException(e) : Task.CompletedTask;
    }

    /// <summary>Notes a call.</summary>
    /// <param name="call">The call.</param>
    private void Record(string call)
    {
        lock (calls) calls.Add(call);
    }

    /// <summary>Sends a frame.</summary>
    /// <param name="image">The picture.</param>
    /// <param name="timestamp">Its time in seconds; by default frames are 0.1 seconds apart.</param>
    /// <exception cref="InvalidOperationException">When the camera is not running.</exception>
    public void Push(LumaImage image, double? timestamp = null)
    {
        if (channel is null) throw new InvalidOperationException("The camera is not running.");
        channel.Writer.TryWrite(new CapturedFrame(image, timestamp ?? 0.1 * sent));
        sent++;
    }

    /// <summary>Ends the stream by itself, as when the camera is unplugged.</summary>
    /// <param name="error">The reason, or null for none.</param>
    public void End(Exception? error)
    {
        LastError = error;
        channel?.Writer.TryComplete();
    }
}
