// windows/CollimationBuddy.Cameras.Tests/ZwoFrameSourceTests.cs
// Purpose:
//   Starting, changing and stopping a ZWO camera, as in ZWOTests.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>The capture of a ZWO camera, with a fake driver.</summary>
public class ZwoFrameSourceTests
{
    /// <summary>The longest any wait may take before the test fails.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>Without a camera, starting fails with the error that makes the session look again.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NoCamera()
    {
        var source = new ZwoFrameSource(new FakeZwoDriver { OpenError = new CameraMissingException("none") });
        await Assert.ThrowsAsync<CameraMissingException>(() => source.StartAsync(CameraSettings.Default));
        await Assert.ThrowsAsync<CameraMissingException>(() => source.ApplyAsync(CameraSettings.Default));
        await source.StopAsync();
    }

    /// <summary>The camera has gain, no lens or focus, and exposures of at most 5 s.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Capabilities()
    {
        var source = new ZwoFrameSource(new FakeZwoDriver());
        CameraCapabilities caps = (await source.StartAsync(CameraSettings.Default)).Capabilities;
        Assert.Equal(new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(0.000032, 5),
            new ClosedRange(100, ZWOGain.IsoEquivalent(600)), new ClosedRange(1, 2), false, Sensitivity.Gain), caps);
        await source.StopAsync();
    }

    /// <summary>Frames have the analyser's size and rising times.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Frames()
    {
        var source = new ZwoFrameSource(new FakeZwoDriver(3840, 2160));
        await using var frames = Read(await source.StartAsync(CameraSettings.Default));
        CapturedFrame first = await Next(frames), second = await Next(frames);
        Assert.Equal((960, 540, 128), (first.Image.Width, first.Image.Height, first.Image.Pixels[0]));
        Assert.True(second.Timestamp >= first.Timestamp);
        Assert.Null(source.LastError);
        await source.StopAsync();
        Assert.Null(source.LastError);
    }

    /// <summary>Zoom snaps, changes the region, and keeps the picture's size.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Zoom()
    {
        var driver = new FakeZwoDriver(3840, 2160);
        var source = new ZwoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default with { Zoom = 1.8 });
        Assert.Equal(2, start.Settings.Zoom);
        await using var frames = Read(start);
        Assert.Equal(2, (await source.ApplyAsync(CameraSettings.Default with { Zoom = 1.9 })).Settings.Zoom);
        await Next(frames);
        await Next(frames);
        Assert.Single(driver.Ask(d => d.Regions.ToArray()));
        Assert.Equal(1, (await source.ApplyAsync(CameraSettings.Default with { Zoom = 1.3 })).Settings.Zoom);
        await Next(frames, () => driver.Ask(d => d.Regions[^1].Width == 3840));
        CapturedFrame full = await Next(frames);
        Assert.Equal((960, 540), (full.Image.Width, full.Image.Height));
        await source.StopAsync();
        Assert.False(driver.Overlapped);
    }

    /// <summary>Exposure and gain reach the camera without touching the region.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ExposureAndGain()
    {
        var driver = new FakeZwoDriver();
        var source = new ZwoFrameSource(driver);
        await using var frames = Read(await source.StartAsync(CameraSettings.Default));
        CameraSettings wanted = CameraSettings.Default with { ExposureDuration = 0.5, Iso = 1000 };
        Assert.Equal(wanted, (await source.ApplyAsync(wanted)).Settings);
        await Next(frames, () => driver.Ask(d => d.Exposures[^1] == (0.5, 200)));
        await Next(frames);
        await Next(frames);
        Assert.Single(driver.Ask(d => d.Regions.ToArray()));
        Assert.Equal(1.5, driver.Ask(d => d.LastTimeout)); // twice the exposure and half a second
        await source.StopAsync();
    }

    /// <summary>Settings outside the camera's range are limited.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task SettingsAreLimited()
    {
        var driver = new FakeZwoDriver(maxGain: 100);
        var source = new ZwoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default with { Iso = 100_000, ExposureDuration = 60 });
        Assert.Equal((5, start.Capabilities.IsoRange.Upper), (start.Settings.ExposureDuration, start.Settings.Iso));
        Assert.Equal((5, 100), driver.Ask(d => d.Exposures[^1]));
        await source.StopAsync();
    }

    /// <summary>When the camera goes away the stream ends, the reason stays, and the camera is closed once.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Unplugged()
    {
        var driver = new FakeZwoDriver { FailingRead = 3, ReadError = new CameraMissingException("gone") };
        var source = new ZwoFrameSource(driver);
        int count = 0;
        await foreach (CapturedFrame _ in (await source.StartAsync(CameraSettings.Default)).Frames) count++;
        Assert.InRange(count, 1, 2);
        Assert.IsType<CameraMissingException>(source.LastError);
        await source.StopAsync();
        Assert.Equal(new[] { "open", "close" }, driver.Events);
        Assert.Null(source.LastError);
    }

    /// <summary>A camera that opens but does not start is closed again.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AFailedStartClosesTheCamera()
    {
        var driver = new FakeZwoDriver { FailsToStart = true };
        await Assert.ThrowsAsync<ZwoException>(() => new ZwoFrameSource(driver).StartAsync(CameraSettings.Default));
        Assert.Equal(new[] { "open", "close" }, driver.Events);
    }

    /// <summary>Stopping interrupts a read, so a long exposure does not hold up closing the app.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task StoppingInterruptsARead()
    {
        var driver = new FakeZwoDriver { Gated = true };
        var source = new ZwoFrameSource(driver);
        await using var frames = Read(await source.StartAsync(CameraSettings.Default));
        Assert.True(await driver.ReadStarted.WaitAsync(Limit));
        await source.StopAsync().WaitAsync(Limit);
        Assert.False(await frames.MoveNextAsync());
        Assert.Equal(new[] { "open", "close" }, driver.Events);
        await source.StopAsync(); // again does nothing
        Assert.Equal(2, driver.Events.Count);
    }

    /// <summary>Starting again ends the old stream and opens the camera anew.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Restart()
    {
        var driver = new FakeZwoDriver();
        var source = new ZwoFrameSource(driver);
        FrameStreamStart first = await source.StartAsync(CameraSettings.Default), second = await source.StartAsync(CameraSettings.Default);
        int old = 0;
        await foreach (CapturedFrame _ in first.Frames) old++;
        Assert.InRange(old, 0, 1);
        await using (var frames = Read(second)) await Next(frames);
        await source.StopAsync();
        Assert.Equal(new[] { "open", "close", "open", "close" }, driver.Events);
        Assert.False(driver.Overlapped);
    }

    /// <summary>A start waits until a stop that is stuck in a read has closed the camera.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AStartWaitsForAStop()
    {
        var driver = new FakeZwoDriver { Gated = true, IsStubborn = true };
        var source = new ZwoFrameSource(driver);
        await using var old = Read(await source.StartAsync(CameraSettings.Default));
        Assert.True(await driver.ReadStarted.WaitAsync(Limit));
        Task stopping = source.StopAsync();
        Assert.False(await old.MoveNextAsync()); // ended before the read returns
        Task<FrameStreamStart> starting = source.StartAsync(CameraSettings.Default);
        await Task.Delay(50);
        Assert.Equal(new[] { "open" }, driver.Ask(d => d.Events.ToArray()));
        driver.Release();
        await stopping.WaitAsync(Limit);
        await using (var frames = Read(await starting.WaitAsync(Limit))) await Next(frames);
        await source.StopAsync();
        Assert.Equal(new[] { "open", "close", "open", "close" }, driver.Events);
        Assert.False(driver.Overlapped);
    }

    /// <summary>Reads a stream.</summary>
    /// <param name="start">The started camera.</param>
    /// <returns>Its frames.</returns>
    private static IAsyncEnumerator<CapturedFrame> Read(FrameStreamStart start) => start.Frames.GetAsyncEnumerator();

    /// <summary>The next frame for which a condition holds.</summary>
    /// <param name="frames">The frames.</param>
    /// <param name="condition">The condition, or null.</param>
    /// <returns>The frame.</returns>
    /// <exception cref="TimeoutException">When the condition does not hold within the time limit.</exception>
    private static async Task<CapturedFrame> Next(IAsyncEnumerator<CapturedFrame> frames, Func<bool>? condition = null)
    {
        DateTime end = DateTime.UtcNow + Limit;
        while (DateTime.UtcNow < end)
        {
            Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(Limit), "the stream ended early");
            if (condition?.Invoke() ?? true) return frames.Current;
        }
        throw new TimeoutException("the condition was not met");
    }
}
