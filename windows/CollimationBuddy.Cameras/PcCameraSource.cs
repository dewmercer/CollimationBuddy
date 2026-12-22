// windows/CollimationBuddy.Cameras/PcCameraSource.cs
// Purpose:
//   The PC's scope camera: a ZWO camera when one is plugged in, otherwise a USB camera. Port of MacCameraSource.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>
/// Chooses the camera at every start and passes the calls on, so plugging in either kind while the app waits for a
/// camera is enough. Calls must not overlap; the session sees to that.
/// </summary>
/// <param name="hasZwo">Whether a ZWO camera is plugged in; may throw <see cref="ZwoException"/> when that cannot be told.</param>
/// <param name="zwo">The ZWO camera.</param>
/// <param name="usb">The USB camera; throws <see cref="CameraMissingException"/> from its start when there is none.</param>
public sealed class PcCameraSource(Func<bool> hasZwo, IFrameSource zwo, IFrameSource usb) : IFrameSource, ICameraErrorReporting
{
    /// <summary>What the user is told when there is no camera of any kind.</summary>
    public const string NoCamera = "No camera found. Plug in a ZWO or USB camera, or turn on Simulated Star in Settings.";

    /// <summary>The camera started last, or null before any start.</summary>
    private volatile IFrameSource? active;

    /// <inheritdoc/>
    public Exception? LastError => (active as ICameraErrorReporting)?.LastError;

    /// <inheritdoc/>
    public async Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        await StopAsync().ConfigureAwait(false);
        ZwoException? problem = null;
        IFrameSource chosen = usb;
        try
        {
            if (hasZwo()) chosen = zwo;
        }
        catch (ZwoException e) { problem = e; } // a USB camera works without ZWO's library
        active = chosen;
        try { return await chosen.StartAsync(settings, cancellationToken).ConfigureAwait(false); }
        catch (CameraMissingException e) when (problem is not null) { throw new CameraMissingException($"{e.Message} {problem.Message}"); }
    }

    /// <inheritdoc/>
    public Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(
        CameraSettings settings, CancellationToken cancellationToken = default) =>
        active?.ApplyAsync(settings, cancellationToken)
        ?? Task.FromException<(CameraSettings, CameraCapabilities)>(new CameraMissingException("The camera is not running."));

    /// <inheritdoc/>
    public Task StopAsync() => active?.StopAsync() ?? Task.CompletedTask;
}
