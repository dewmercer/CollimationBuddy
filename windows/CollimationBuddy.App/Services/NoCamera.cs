// windows/CollimationBuddy.App/Services/NoCamera.cs
// Purpose:
//   Stands in for the camera until the app supports one.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.App.Services;

/// <summary>A camera source that is never there.</summary>
internal sealed class NoCamera : IFrameSource
{
    /// <summary>What the user is told.</summary>
    private const string Message = "This version cannot use a camera yet. Turn on Simulated Star in Settings to try the app.";

    /// <inheritdoc/>
    public Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromException<FrameStreamStart>(new CameraMissingException(Message));

    /// <inheritdoc/>
    public Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(CameraSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromException<(CameraSettings, CameraCapabilities)>(new CameraMissingException(Message));

    /// <inheritdoc/>
    public Task StopAsync() => Task.CompletedTask;
}
