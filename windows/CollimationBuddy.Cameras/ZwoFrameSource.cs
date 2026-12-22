// windows/CollimationBuddy.Cameras/ZwoFrameSource.cs
// Purpose:
//   Captures frames from a ZWO camera and applies zoom, exposure and gain. Port of ZWOFrameSource.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Threading.Channels;
using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>Reads a ZWO camera on a thread of its own. Only the newest frame is kept, so a slow reader never falls behind.</summary>
/// <param name="driver">The camera.</param>
public sealed class ZwoFrameSource(IZwoDriver driver) : IFrameSource, ICameraErrorReporting
{
    /// <summary>The longest exposure offered, in seconds; longer ones are no use for collimating.</summary>
    private const double LongestExposure = 5;

    /// <summary>One start or stop at a time, so the camera is closed before it is opened again.</summary>
    private readonly SemaphoreSlim lifecycle = new(1);

    /// <summary>Guards the fields below.</summary>
    private readonly object gate = new();

    /// <summary>The opened camera, or null before the first start.</summary>
    private ZwoCameraInfo? info;

    /// <summary>The settings in use.</summary>
    private CameraSettings settings = CameraSettings.Default;

    /// <summary>The running capture, or null.</summary>
    private Capture? capture;

    /// <inheritdoc/>
    public Exception? LastError
    {
        get { lock (gate) return capture?.Error; }
    }

    /// <inheritdoc/>
    public async Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCaptureAsync().ConfigureAwait(false);
            return await Task.Run(() => Open(settings), CancellationToken.None).ConfigureAwait(false); // the SDK blocks
        }
        finally { lifecycle.Release(); }
    }

    /// <inheritdoc/>
    public Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(
        CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (gate)
        {
            if (info is null) return Task.FromException<(CameraSettings, CameraCapabilities)>(new CameraMissingException("The camera is not running."));
            CameraCapabilities can = CapabilitiesOf(info);
            CameraSettings applied = Snapped(can.Clamped(settings));
            capture?.Queue(RegionFor(applied), ExposureFor(applied));
            this.settings = applied;
            return Task.FromResult((applied, can));
        }
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { await StopCaptureAsync().ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }

    /// <summary>What a camera offers.</summary>
    /// <param name="camera">The camera.</param>
    /// <returns>The ranges.</returns>
    private static CameraCapabilities CapabilitiesOf(ZwoCameraInfo camera)
    {
        double longest = Math.Min(camera.MaxExposure, LongestExposure);
        return new CameraCapabilities(
            new[] { CameraLens.Wide }, new ClosedRange(Math.Min(camera.MinExposure, longest), longest),
            new ClosedRange(ZWOGain.IsoEquivalent(camera.MinGain), ZWOGain.IsoEquivalent(camera.MaxGain)),
            ZwoRegion.ZoomRange, supportsFocusLock: false, Sensitivity.Gain);
    }

    /// <summary>Settings with a zoom there is.</summary>
    /// <param name="wanted">The settings, within the camera's ranges.</param>
    /// <returns>The settings to use.</returns>
    private static CameraSettings Snapped(CameraSettings wanted) => wanted with { Zoom = ZwoRegion.SnappedZoom(wanted.Zoom) };

    /// <summary>The part of the sensor for some settings.</summary>
    /// <param name="wanted">The settings.</param>
    /// <returns>The part.</returns>
    private ZwoRegion RegionFor(CameraSettings wanted) => ZwoRegion.Centered(info!.SensorWidth, info.SensorHeight, wanted.Zoom);

    /// <summary>The exposure for some settings.</summary>
    /// <param name="wanted">The settings.</param>
    /// <returns>Seconds, and gain in 0.1 dB.</returns>
    private (double Seconds, int Gain) ExposureFor(CameraSettings wanted) =>
        (wanted.ExposureDuration, Math.Clamp(ZWOGain.Gain(wanted.Iso), info!.MinGain, info.MaxGain));

    /// <summary>Opens the camera and starts reading it.</summary>
    /// <param name="wanted">The settings asked for.</param>
    /// <returns>The frames, and what is really used.</returns>
    private FrameStreamStart Open(CameraSettings wanted)
    {
        ZwoCameraInfo opened = driver.Open();
        try
        {
            lock (gate)
            {
                info = opened;
                CameraCapabilities can = CapabilitiesOf(opened);
                settings = Snapped(can.Clamped(wanted));
                ZwoRegion region = RegionFor(settings);
                (double Seconds, int Gain) exposure = ExposureFor(settings);
                driver.SetRegion(region);
                driver.SetExposure(exposure.Seconds, exposure.Gain);
                driver.StartVideo();
                capture = new Capture(driver, region, exposure);
                return new FrameStreamStart(capture.Frames, can, settings);
            }
        }
        catch
        {
            driver.Close();
            throw;
        }
    }

    /// <summary>Ends the running capture, if any, and waits until the camera is closed.</summary>
    /// <returns>A task.</returns>
    private async Task StopCaptureAsync()
    {
        Capture? running;
        lock (gate) running = capture;
        if (running is null) return;
        await running.StopAsync().ConfigureAwait(false);
        lock (gate) capture = null;
    }

    /// <summary>One run of the camera, from its start until it is closed.</summary>
    private sealed class Capture
    {
        /// <summary>The camera.</summary>
        private readonly IZwoDriver driver;

        /// <summary>The newest frame, until it is read.</summary>
        private readonly Channel<CapturedFrame> frames = Channel.CreateBounded<CapturedFrame>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });

        /// <summary>Ends the thread. Not disposed: the thread may still look at it.</summary>
        private readonly CancellationTokenSource stop = new();

        /// <summary>Completes when the camera is closed.</summary>
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Guards <see cref="wanted"/>.</summary>
        private readonly object gate = new();

        /// <summary>What the thread should use from the next frame on.</summary>
        private (ZwoRegion Region, (double Seconds, int Gain) Exposure) wanted;

        /// <summary>Backs <see cref="Error"/>.</summary>
        private volatile Exception? error;

        /// <summary>Starts reading.</summary>
        /// <param name="driver">The camera, with its video running.</param>
        /// <param name="region">The region in use.</param>
        /// <param name="exposure">The exposure in use.</param>
        public Capture(IZwoDriver driver, ZwoRegion region, (double Seconds, int Gain) exposure)
        {
            this.driver = driver;
            wanted = (region, exposure);
            new Thread(() => Run(region, exposure)) { Name = "ZWO capture", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        /// <summary>Why the capture ended by itself, or null.</summary>
        public Exception? Error => error;

        /// <summary>The frames.</summary>
        public IAsyncEnumerable<CapturedFrame> Frames => frames.Reader.ReadAllAsync();

        /// <summary>Changes the settings from the next frame on.</summary>
        /// <param name="region">The region.</param>
        /// <param name="exposure">The exposure.</param>
        public void Queue(ZwoRegion region, (double Seconds, int Gain) exposure)
        {
            lock (gate) wanted = (region, exposure);
        }

        /// <summary>Ends the frames at once, then waits until the camera is closed.</summary>
        /// <returns>A task.</returns>
        public Task StopAsync()
        {
            frames.Writer.TryComplete();
            stop.Cancel();
            return closed.Task;
        }

        /// <summary>Reads frames until told to stop or the camera fails, then closes the camera.</summary>
        /// <param name="region">The region in use.</param>
        /// <param name="exposure">The exposure in use.</param>
        private void Run(ZwoRegion region, (double Seconds, int Gain) exposure)
        {
            try
            {
                var buffer = new ushort[region.Width * region.Height];
                while (!stop.IsCancellationRequested)
                {
                    (ZwoRegion Region, (double Seconds, int Gain) Exposure) next;
                    lock (gate) next = wanted;
                    if (next.Region != region)
                    {
                        driver.SetRegion(next.Region);
                        region = next.Region;
                        buffer = new ushort[region.Width * region.Height];
                    }
                    if (next.Exposure != exposure)
                    {
                        driver.SetExposure(next.Exposure.Seconds, next.Exposure.Gain);
                        exposure = next.Exposure;
                    }
                    if (!driver.ReadFrame(buffer, exposure.Seconds * 2 + 0.5, stop.Token)) continue;
                    double time = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    frames.Writer.TryWrite(new CapturedFrame(ZwoFrameConverter.Luma(buffer, region.Width, region.Height, region.Downscale), time));
                }
            }
            catch (Exception e) { error = e; } // reported by the source; nothing may escape from a thread
            finally
            {
                driver.Close();
                frames.Writer.TryComplete();
                closed.TrySetResult();
            }
        }
    }
}
