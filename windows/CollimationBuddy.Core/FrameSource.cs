// windows/CollimationBuddy.Core/FrameSource.cs
// Purpose:
//   Camera frame and frame-source abstractions (port of FrameSource.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>One luminance frame from a camera (already downscaled for analysis).</summary>
/// <param name="Image">The frame.</param>
/// <param name="Timestamp">Seconds, monotonic within one stream.</param>
public sealed record CapturedFrame(LumaImage Image, double Timestamp);

/// <summary>What a frame source returns when it starts.</summary>
/// <param name="Frames">The frames. A source keeps only the newest pending frame, so a slow consumer never falls behind.</param>
/// <param name="Capabilities">What the camera supports.</param>
/// <param name="Settings">Settings actually applied (clamped to capabilities).</param>
public sealed record FrameStreamStart(IAsyncEnumerable<CapturedFrame> Frames, CameraCapabilities Capabilities, CameraSettings Settings);

/// <summary>A camera (real or simulated) that produces luminance frames.</summary>
public interface IFrameSource
{
    /// <summary>Starts capturing. Each call returns a new stream; the previous one finishes.</summary>
    /// <param name="settings">Requested settings.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The stream, capabilities and the settings actually applied.</returns>
    /// <exception cref="Exception">Implementations throw when the camera cannot be opened or refuses the settings.</exception>
    Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Applies new settings.</summary>
    /// <param name="settings">Requested settings.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The settings actually used and the (possibly changed) capabilities.</returns>
    /// <exception cref="Exception">Implementations throw when the camera refuses a setting or is not running.</exception>
    Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(CameraSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Stops capturing and finishes the frame stream.</summary>
    /// <returns>A task that completes when the camera is released.</returns>
    Task StopAsync();
}

/// <summary>A frame source that can say why its frame stream ended.</summary>
public interface ICameraErrorReporting
{
    /// <summary>
    /// Why the current stream ended (the camera failed, was unplugged or refused a setting), or null
    /// while it runs, after stop, or before any start. Read it once the stream ends.
    /// </summary>
    Exception? LastError { get; }
}
