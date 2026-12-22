// windows/CollimationBuddy.Cameras.Tests/FakeVideoDriver.cs
// Purpose:
//   A USB camera for tests: pictures on demand, calls recorded, failures on request.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Cameras.Tests;

/// <summary>A driver that sends a picture when the test says so.</summary>
/// <param name="info">What the camera can do.</param>
internal sealed class FakeVideoDriver(VideoCameraInfo info) : IVideoDriver
{
    /// <summary>Takes the pictures.</summary>
    private VideoFrameHandler? onFrame;

    /// <summary>Takes failures.</summary>
    private Action<Exception>? onFailure;

    /// <summary>The time of the last picture.</summary>
    private double time;

    /// <summary>Thrown when the camera is opened.</summary>
    public Exception? OpenError { get; set; }

    /// <summary>Thrown when the exposure is set.</summary>
    public Exception? SetError { get; init; }

    /// <summary>When true, the camera takes no exposure or gain.</summary>
    public bool Refuses { get; set; }

    /// <summary>"open", "close", "exposure -6" and "gain 40" in order.</summary>
    public List<string> Events { get; } = new();

    /// <summary>The exposure set last.</summary>
    public int Step { get; private set; }

    /// <summary>The gain set last.</summary>
    public int Gain { get; private set; }

    /// <inheritdoc/>
    public Task<VideoCameraInfo> OpenAsync(VideoFrameHandler onFrame, Action<Exception> onFailure)
    {
        if (OpenError is { } error) return Task.FromException<VideoCameraInfo>(error);
        Note("open");
        (this.onFrame, this.onFailure) = (onFrame, onFailure);
        return Task.FromResult(info);
    }

    /// <inheritdoc/>
    public bool SetExposure(int step)
    {
        if (SetError is { } error) throw error;
        if (Refuses) return false;
        Step = step;
        Note($"exposure {step}");
        return true;
    }

    /// <inheritdoc/>
    public bool SetGain(int gain)
    {
        if (Refuses) return false;
        Gain = gain;
        Note($"gain {gain}");
        return true;
    }

    /// <inheritdoc/>
    public Task CloseAsync()
    {
        Note("close");
        return Task.CompletedTask;
    }

    /// <summary>Sends a picture of one brightness, in rows with 8 bytes of padding; also after closing, as late pictures do.</summary>
    /// <param name="value">The brightness.</param>
    /// <param name="height">The height.</param>
    /// <param name="isVideoRange">Whether black is 16 and white 235.</param>
    public void Send(byte value, int height = 1080, bool isVideoRange = false)
    {
        int stride = info.FrameWidth + 8;
        var luma = new byte[stride * height];
        Array.Fill(luma, value);
        onFrame!(new VideoFrame(luma, info.FrameWidth, height, stride, isVideoRange, time += 0.1));
    }

    /// <summary>Reports a failure.</summary>
    /// <param name="error">The failure.</param>
    public void Fail(Exception error) => onFailure!(error);

    /// <summary>What has happened so far.</summary>
    /// <returns>A copy of <see cref="Events"/>.</returns>
    public string[] Seen()
    {
        lock (Events) return Events.ToArray();
    }

    /// <summary>Records a call.</summary>
    /// <param name="what">The call.</param>
    private void Note(string what)
    {
        lock (Events) Events.Add(what);
    }
}
