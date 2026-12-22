// windows/CollimationBuddy.Cameras.Tests/PcCameraSourceTests.cs
// Purpose:
//   Which camera is used: ZWO first, then USB.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>The choice between a ZWO and a USB camera.</summary>
public class PcCameraSourceTests
{
    /// <summary>A ZWO camera is used when there is one, otherwise a USB camera; decided anew at every start.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ZwoComesFirst()
    {
        bool hasZwo = true;
        Named zwo = new(), usb = new();
        var source = new PcCameraSource(() => hasZwo, zwo, usb);
        await source.StartAsync(CameraSettings.Default);
        await source.ApplyAsync(CameraSettings.Default);
        Assert.Equal(new[] { "start", "apply" }, zwo.Calls);
        Assert.Empty(usb.Calls);
        zwo.LastError = new CameraMissingException("gone");
        Assert.Same(zwo.LastError, source.LastError);
        hasZwo = false;
        await source.StartAsync(CameraSettings.Default);
        Assert.Equal("stop", zwo.Calls[^1]); // let go before the other one opens
        Assert.Equal(new[] { "start" }, usb.Calls);
        Assert.Null(source.LastError);
        await source.StopAsync();
        Assert.Equal(new[] { "start", "stop" }, usb.Calls);
        Assert.Equal(3, zwo.Calls.Count);
    }

    /// <summary>Nothing works before a start, and stopping is harmless.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task BeforeAStart()
    {
        var source = new PcCameraSource(() => false, new Named(), new Named());
        await Assert.ThrowsAsync<CameraMissingException>(() => source.ApplyAsync(CameraSettings.Default));
        await source.StopAsync();
        Assert.Null(source.LastError);
    }

    /// <summary>A missing ZWO library does not stop a USB camera.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AMissingLibraryDoesNotStopAUsbCamera()
    {
        var usb = new Named();
        await new PcCameraSource(() => throw new ZwoException("no library"), new Named(), usb).StartAsync(CameraSettings.Default);
        Assert.Equal(new[] { "start" }, usb.Calls);
    }

    /// <summary>With no USB camera either, the missing library is what the user hears about; the search goes on.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AMissingLibraryIsReported()
    {
        var usb = new Named { StartError = new CameraMissingException("No camera found.") };
        CameraMissingException error = await Assert.ThrowsAsync<CameraMissingException>(
            () => new PcCameraSource(() => throw new ZwoException("no library"), new Named(), usb).StartAsync(CameraSettings.Default));
        Assert.Equal("No camera found. no library", error.Message);
    }

    /// <summary>A USB camera's own problem is not blamed on the library.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AUsbProblemStaysItself()
    {
        var usb = new Named { StartError = new VideoException("odd camera") };
        await Assert.ThrowsAsync<VideoException>(
            () => new PcCameraSource(() => throw new ZwoException("no library"), new Named(), usb).StartAsync(CameraSettings.Default));
    }

    /// <summary>A source that records its calls.</summary>
    private sealed class Named : IFrameSource, ICameraErrorReporting
    {
        /// <summary>The calls in order.</summary>
        public List<string> Calls { get; } = new();

        /// <summary>Thrown by a start.</summary>
        public Exception? StartError { get; init; }

        /// <inheritdoc/>
        public Exception? LastError { get; set; }

        /// <inheritdoc/>
        public Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
        {
            Calls.Add("start");
            return StartError is { } error ? Task.FromException<FrameStreamStart>(error) : Task.FromResult<FrameStreamStart>(null!);
        }

        /// <inheritdoc/>
        public Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(CameraSettings settings, CancellationToken cancellationToken = default)
        {
            Calls.Add("apply");
            return Task.FromResult<(CameraSettings, CameraCapabilities)>((settings, null!));
        }

        /// <inheritdoc/>
        public Task StopAsync()
        {
            Calls.Add("stop");
            return Task.CompletedTask;
        }
    }
}
