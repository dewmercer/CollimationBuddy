// windows/CollimationBuddy.Cameras.Tests/VideoFrameSourceTests.cs
// Purpose:
//   Starting, changing and stopping an ordinary USB camera.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras.Tests;

/// <summary>The capture of a USB camera, with a fake driver.</summary>
public class VideoFrameSourceTests
{
    /// <summary>The longest any wait may take before the test fails.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>A full HD camera with exposure and gain.</summary>
    private static readonly VideoCameraInfo Full = new("Cam", 1920, (-11, 4), (16, 255));

    /// <summary>Without a camera, starting fails with the error that makes the session look again.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NoCamera()
    {
        var source = new VideoFrameSource(new FakeVideoDriver(Full) { OpenError = new CameraMissingException("none") });
        await Assert.ThrowsAsync<CameraMissingException>(() => source.StartAsync(CameraSettings.Default));
        await Assert.ThrowsAsync<CameraMissingException>(() => source.ApplyAsync(CameraSettings.Default));
        await source.StopAsync();
    }

    /// <summary>Exposure and gain come from the camera, with exposures of at most 4 s.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Capabilities()
    {
        var source = new VideoFrameSource(new FakeVideoDriver(Full));
        CameraCapabilities caps = (await source.StartAsync(CameraSettings.Default)).Capabilities;
        Assert.Equal(new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(1.0 / 2048, 4),
            new ClosedRange(100, ZWOGain.IsoEquivalent(239)), new ClosedRange(1, 2), false, Sensitivity.Gain), caps);
        await source.StopAsync();
    }

    /// <summary>A camera without exposure control sets its own; nothing is sent to it and the controls are hidden.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task NoManualExposure()
    {
        var driver = new FakeVideoDriver(new VideoCameraInfo("Cam", 640, null, (0, 100)));
        var source = new VideoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default with { ExposureDuration = 0.3, Iso = 900, Zoom = 2 });
        Assert.Equal(new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(1.0 / 30, 1.0 / 30),
            new ClosedRange(100, 100), new ClosedRange(1, 1), false, Sensitivity.Gain, manualExposure: false), start.Capabilities);
        Assert.Equal((1.0 / 30, 100, 1), (start.Settings.ExposureDuration, start.Settings.Iso, start.Settings.Zoom));
        await using var frames = Read(start);
        driver.Send(90, 480);
        CapturedFrame frame = await Next(frames);
        Assert.Equal((640, 480, 90), (frame.Image.Width, frame.Image.Height, frame.Image.Pixels[0]));
        await source.StopAsync();
        Assert.Equal(new[] { "open", "close" }, driver.Seen());
    }

    /// <summary>Pictures are scaled down, zoomed, and keep their size; the zoom snaps.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task FramesAndZoom()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default with { ExposureDuration = 1.0 / 64, Zoom = 1.8 });
        Assert.Equal(2, start.Settings.Zoom);
        await using var frames = Read(start);
        driver.Send(100);
        CapturedFrame first = await Next(frames);
        Assert.Equal((960, 540, 100), (first.Image.Width, first.Image.Height, first.Image.Pixels[0]));
        Assert.Equal(1, (await source.ApplyAsync(start.Settings with { Zoom = 1.2 })).Settings.Zoom);
        driver.Send(235, isVideoRange: true);
        CapturedFrame second = await Next(frames);
        Assert.Equal((960, 540, 255), (second.Image.Width, second.Image.Height, second.Image.Pixels[0]));
        Assert.True(second.Timestamp > first.Timestamp);
        await source.StopAsync();
    }

    /// <summary>The camera gets the exposure step and the gain; the picture is brightened for the rest, and the settings stay as asked for.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ExposureAndGain()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default with { ExposureDuration = 1.0 / 64, Iso = 100 });
        await using var frames = Read(start);
        Assert.Equal((-6, 16), (driver.Step, driver.Gain));
        CameraSettings wanted = start.Settings with { ExposureDuration = 1.5 / 32, Iso = 1000 };
        Assert.Equal(wanted, (await source.ApplyAsync(wanted)).Settings);
        Assert.Equal((-5, 216), (driver.Step, driver.Gain));
        driver.Send(100);
        Assert.Equal(150, (await Next(frames)).Image.Pixels[0]);
        int calls = driver.Seen().Length;
        await source.ApplyAsync(wanted with { ExposureDuration = 1.6 / 32, Zoom = 2 });
        Assert.Equal(calls, driver.Seen().Length); // the same step and gain are not sent again
        await source.StopAsync();
    }

    /// <summary>Only the newest picture waits for a slow reader.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task OnlyTheNewestFrameWaits()
    {
        var driver = new FakeVideoDriver(new VideoCameraInfo("Cam", 640, (-6, -6), null));
        var source = new VideoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default);
        Assert.Equal(new ClosedRange(100, 100), start.Capabilities.IsoRange); // no gain
        await using var frames = Read(start);
        foreach (byte value in new byte[] { 1, 2, 3 }) driver.Send(value, 480);
        Assert.Equal(3, (await Next(frames)).Image.Pixels[0]);
        await source.StopAsync();
        Assert.DoesNotContain(driver.Seen(), e => e.StartsWith("gain", StringComparison.Ordinal));
    }

    /// <summary>Unplugging ends the stream, keeps the reason, and lets the camera go without being asked.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Unplugged()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver);
        await using var frames = Read(await source.StartAsync(CameraSettings.Default));
        driver.Fail(new CameraMissingException("gone"));
        driver.Fail(new VideoException("and again"));
        Assert.False(await frames.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.Equal("gone", Assert.IsType<CameraMissingException>(source.LastError).Message);
        await Until(() => driver.Seen()[^1] == "close");
        Assert.NotNull(source.LastError);
        await Assert.ThrowsAsync<CameraMissingException>(() => source.ApplyAsync(CameraSettings.Default));
        await source.StopAsync();
        Assert.Single(driver.Seen(), "close");
        Assert.Null(source.LastError);
        await using var again = Read(await source.StartAsync(CameraSettings.Default));
        driver.Send(50);
        await Next(again);
        await source.StopAsync();
    }

    /// <summary>A camera that goes quiet counts as gone, but not while its pictures arrive.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ASilentCamera()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver, TimeSpan.FromMilliseconds(600));
        await using var frames = Read(await source.StartAsync(CameraSettings.Default));
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(100);
            driver.Send(50);
            await Next(frames);
        }
        Assert.False(await frames.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.IsType<CameraMissingException>(source.LastError);
        await source.StopAsync();
    }

    /// <summary>A refused exposure or gain is not shown as in use, and is tried again.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ARefusedSettingKeepsTheOldOne()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver);
        CameraSettings old = (await source.StartAsync(CameraSettings.Default with { ExposureDuration = 1.0 / 60, Iso = 200 })).Settings;
        CameraSettings wanted = old with { ExposureDuration = 0.25, Iso = 400, Zoom = 2 };
        driver.Refuses = true;
        Assert.Equal(old with { Zoom = 2 }, (await source.ApplyAsync(wanted)).Settings);
        driver.Refuses = false;
        Assert.Equal(wanted, (await source.ApplyAsync(wanted)).Settings);
        Assert.Equal(-2, driver.Step);
        await source.StopAsync();
    }

    /// <summary>A camera that refuses its first settings runs with its own, and the next change is tried.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ACameraThatRefusesItsFirstSettingsStillRuns()
    {
        var driver = new FakeVideoDriver(Full) { Refuses = true };
        var source = new VideoFrameSource(driver);
        CameraSettings first = (await source.StartAsync(CameraSettings.Default)).Settings;
        driver.Refuses = false;
        Assert.Equal(first, (await source.ApplyAsync(first)).Settings);
        Assert.Contains(driver.Seen(), e => e.StartsWith("exposure", StringComparison.Ordinal));
        Assert.Contains(driver.Seen(), e => e.StartsWith("gain", StringComparison.Ordinal));
        await source.StopAsync();
    }

    /// <summary>A camera that opens but then fails is let go.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task AFailedStartClosesTheCamera()
    {
        var driver = new FakeVideoDriver(Full) { SetError = new VideoException("no") };
        var source = new VideoFrameSource(driver);
        await Assert.ThrowsAsync<VideoException>(() => source.StartAsync(CameraSettings.Default));
        Assert.Equal(new[] { "open", "close" }, driver.Seen());
        await source.StopAsync();
        Assert.Equal(2, driver.Seen().Length);
    }

    /// <summary>Stopping ends the stream; late pictures and failures of the old run do nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task StopAndRestart()
    {
        var driver = new FakeVideoDriver(Full);
        var source = new VideoFrameSource(driver);
        await using var first = Read(await source.StartAsync(CameraSettings.Default));
        await source.StopAsync();
        Assert.False(await first.MoveNextAsync());
        driver.Send(50);
        driver.Fail(new CameraMissingException("late"));
        Assert.Null(source.LastError);
        await using var second = Read(await source.StartAsync(CameraSettings.Default));
        await using var third = Read(await source.StartAsync(CameraSettings.Default)); // without a stop between
        Assert.False(await second.MoveNextAsync());
        driver.Send(60);
        await Next(third);
        await source.StopAsync();
        Assert.Equal(new[] { "open", "close", "open", "close", "open", "close" }, driver.Seen().Where(e => e is "open" or "close"));
    }

    /// <summary>
    /// Auto exposure finds a good brightness and then leaves it alone, with and without gain, for an even sensor and one
    /// that brightens shadows as webcams do.
    /// </summary>
    /// <param name="light">The star's light: its brightness at 1 s and the lowest gain, where 1 is white.</param>
    /// <param name="hasGain">Whether the camera has gain.</param>
    /// <param name="gamma">The sensor's curve.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(200, true, 1)]
    [InlineData(200, false, 1)]
    [InlineData(29, false, 1)]
    [InlineData(37, false, 1)]
    [InlineData(37, false, 0.45)]
    [InlineData(6, true, 0.45)]
    [InlineData(4.4, false, 0.45)]
    [InlineData(1500, false, 0.45)]
    public async Task AutoExposureSettles(double light, bool hasGain, double gamma)
    {
        var driver = new FakeVideoDriver(new VideoCameraInfo("Cam", 64, (-11, -2), hasGain ? (0, 255) : null));
        var source = new VideoFrameSource(driver);
        FrameStreamStart start = await source.StartAsync(CameraSettings.Default);
        await using var frames = Read(start);
        CameraSettings settings = start.Settings;
        var peaks = new List<double>();
        int lastChange = 0;
        for (int i = 0; i < 40; i++)
        {
            double exposed = light * Math.Pow(2, driver.Step) * (hasGain ? Math.Pow(10, driver.Gain / 200.0) : 1);
            driver.Send((byte)Math.Min(255, 255 * Math.Pow(exposed, gamma)), 48);
            double peak = (await Next(frames)).Image.Pixels[0];
            peaks.Add(peak);
            var result = new AnalysisResult(AnalysisMode.Coarse, peak >= 254 ? AnalysisQuality.Saturated : default, 64, 48, 0, peak,
                null, null, 0, null, null, null);
            if (ExposureAssistant.Suggest(settings, start.Capabilities, result) is not { } next) continue;
            settings = (await source.ApplyAsync(next)).Settings;
            lastChange = i;
        }
        Assert.True(lastChange < 20, $"still changing at {lastChange}: {string.Join(' ', peaks)}");
        Assert.InRange(peaks[^1], 170, 249);
        await source.StopAsync();
    }

    /// <summary>Reads a stream.</summary>
    /// <param name="start">The started camera.</param>
    /// <returns>Its frames.</returns>
    private static IAsyncEnumerator<CapturedFrame> Read(FrameStreamStart start) => start.Frames.GetAsyncEnumerator();

    /// <summary>The next picture.</summary>
    /// <param name="frames">The pictures.</param>
    /// <returns>The picture.</returns>
    private static async Task<CapturedFrame> Next(IAsyncEnumerator<CapturedFrame> frames)
    {
        Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(Limit), "the stream ended early");
        return frames.Current;
    }

    /// <summary>Waits until something is true.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>A task.</returns>
    private static async Task Until(Func<bool> condition)
    {
        for (DateTime end = DateTime.UtcNow + Limit; !condition(); await Task.Delay(5))
            Assert.True(DateTime.UtcNow < end, "the condition was not met");
    }
}
