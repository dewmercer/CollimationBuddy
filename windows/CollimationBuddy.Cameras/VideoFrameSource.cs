// windows/CollimationBuddy.Cameras/VideoFrameSource.cs
// Purpose:
//   Captures frames from an ordinary USB camera and applies zoom, exposure and gain. Port of VideoCaptureSource.swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using CollimationBuddy.Core;

namespace CollimationBuddy.Cameras;

/// <summary>An ordinary USB camera. Only the newest frame is kept, so a slow reader never falls behind.</summary>
/// <param name="driver">The camera.</param>
/// <param name="silence">How long the camera may send nothing before it counts as gone; null for 10 seconds.</param>
public sealed class VideoFrameSource(IVideoDriver driver, TimeSpan? silence = null) : IFrameSource, ICameraErrorReporting
{
    /// <summary>The longest exposure step offered, 4 seconds; longer ones are no use for collimating.</summary>
    private const int LongestStep = 2;

    /// <summary>The exposure shown for a camera that sets its own.</summary>
    private const double FixedExposure = 1.0 / 30;

    /// <summary>The ISO equivalent of the lowest gain, and of a camera without gain.</summary>
    private const double LowestIso = 100;

    /// <summary>How long the camera may send nothing; more than twice the longest exposure.</summary>
    private readonly TimeSpan silence = silence ?? TimeSpan.FromSeconds(10);

    /// <summary>One call at a time, so the camera is let go before it is opened again. Guards everything but <see cref="run"/>'s own state.</summary>
    private readonly SemaphoreSlim lifecycle = new(1);

    /// <summary>The run started last, or null when stopped.</summary>
    private volatile Run? run;

    /// <inheritdoc/>
    public Exception? LastError => run?.Error;

    /// <inheritdoc/>
    public async Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EndAsync().ConfigureAwait(false);
            var starting = new Run(silence);
            starting.Failed += () => _ = CloseFailedAsync(starting);
            try
            {
                starting.Info = await driver.OpenAsync(starting.Take, starting.Fail).ConfigureAwait(false);
                starting.IsOpen = true;
                CameraCapabilities can = CapabilitiesOf(starting.Info);
                CameraSettings applied = Use(starting, can.Clamped(settings));
                run = starting;
                starting.Watch();
                return new FrameStreamStart(starting.Frames, can, applied);
            }
            catch
            {
                starting.End();
                if (starting.IsOpen) await driver.CloseAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally { lifecycle.Release(); }
    }

    /// <inheritdoc/>
    public async Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(
        CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (run is not { IsOpen: true, Error: null } current) throw new CameraMissingException("The camera is not running.");
            CameraCapabilities can = CapabilitiesOf(current.Info!);
            return (Use(current, can.Clamped(settings)), can);
        }
        finally { lifecycle.Release(); }
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        run?.End(); // the frames end at once, also while another call is still busy
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try { await EndAsync().ConfigureAwait(false); }
        finally { lifecycle.Release(); }
    }

    /// <summary>What a camera offers.</summary>
    /// <param name="camera">The camera.</param>
    /// <returns>The ranges.</returns>
    private static CameraCapabilities CapabilitiesOf(VideoCameraInfo camera)
    {
        ClosedRange zoom = UvcConversions.ZoomRange(camera.FrameWidth), lowest = new(LowestIso, LowestIso);
        if (camera.ExposureSteps is not { } steps)
            return new CameraCapabilities(new[] { CameraLens.Wide }, new ClosedRange(FixedExposure, FixedExposure), lowest, zoom,
                supportsFocusLock: false, Sensitivity.Gain, manualExposure: false);
        int longest = Math.Min(steps.Longest, LongestStep);
        return new CameraCapabilities(
            new[] { CameraLens.Wide },
            new ClosedRange(UvcConversions.Seconds(Math.Min(steps.Shortest, longest)), UvcConversions.Seconds(longest)),
            camera.Gain is { } gain ? new ClosedRange(LowestIso, UvcConversions.IsoEquivalent(gain.Highest, gain.Lowest, gain.Highest)) : lowest,
            zoom, supportsFocusLock: false, Sensitivity.Gain);
    }

    /// <summary>Uses settings from the next frame on.</summary>
    /// <param name="current">The running camera.</param>
    /// <param name="wanted">The settings, within the camera's ranges.</param>
    /// <returns>The settings, with a zoom there is. The exposure stays as asked for: the picture is brightened to match it. What the camera refuses stays as it was.</returns>
    private CameraSettings Use(Run current, CameraSettings wanted)
    {
        VideoCameraInfo info = current.Info!;
        if (UvcConversions.ZoomRange(info.FrameWidth).Upper >= 2) wanted = wanted with { Zoom = ZwoRegion.SnappedZoom(wanted.Zoom) };
        double brighten = 1;
        if (info.ExposureSteps is { } steps)
        {
            int longest = Math.Min(steps.Longest, LongestStep), step;
            (step, brighten) = UvcConversions.ExposureStep(wanted.ExposureDuration, Math.Min(steps.Shortest, longest), longest);
            if (step == current.Step || driver.SetExposure(step)) current.Step = step;
            else if (current is { Used: { } old, View: { } look, Step: not null }) // refused: the old exposure is still in use
                (wanted, brighten) = (wanted with { ExposureDuration = old.ExposureDuration }, look.Brighten);
            if (info.Gain is { } range)
            {
                int gain = UvcConversions.Gain(wanted.Iso, range.Lowest, range.Highest);
                if (gain == current.Gain || driver.SetGain(gain)) current.Gain = gain;
                else if (current is { Used: { } old, Gain: not null }) wanted = wanted with { Iso = old.Iso };
            }
        }
        current.View = new Look(wanted.Zoom, brighten);
        current.Used = wanted;
        return wanted;
    }

    /// <summary>Ends the run, if any, and lets the camera go. Call with <see cref="lifecycle"/> held.</summary>
    /// <returns>A task.</returns>
    private async Task EndAsync()
    {
        if (run is not { } old) return;
        old.End();
        await CloseAsync(old).ConfigureAwait(false);
        run = null;
    }

    /// <summary>Lets a camera go that failed, so that other programs can use it. Its error stays. Never faults.</summary>
    /// <param name="failed">The run that failed.</param>
    /// <returns>A task.</returns>
    private async Task CloseFailedAsync(Run failed)
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(run, failed)) await CloseAsync(failed).ConfigureAwait(false);
        }
        finally { lifecycle.Release(); }
    }

    /// <summary>Closes the camera of a run, once.</summary>
    /// <param name="old">The run.</param>
    /// <returns>A task.</returns>
    private Task CloseAsync(Run old)
    {
        if (!old.IsOpen) return Task.CompletedTask;
        old.IsOpen = false;
        return driver.CloseAsync();
    }

    /// <summary>How pictures are made from the camera's.</summary>
    /// <param name="Zoom">The zoom.</param>
    /// <param name="Brighten">The factor for what the exposure step is too short.</param>
    private sealed record Look(double Zoom, double Brighten);

    /// <summary>One run of the camera, from its start until it is stopped or fails.</summary>
    /// <param name="silence">How long the camera may send nothing.</param>
    private sealed class Run(TimeSpan silence)
    {
        /// <summary>The newest frame, until it is read.</summary>
        private readonly Channel<CapturedFrame> frames = Channel.CreateBounded<CapturedFrame>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });

        /// <summary>Guards the fields below.</summary>
        private readonly object gate = new();

        /// <summary>Goes off when the camera has been silent for too long.</summary>
        private Timer? watch;

        /// <summary>Whether the frames have ended.</summary>
        private bool hasEnded;

        /// <summary>Raised once, when the camera failed by itself.</summary>
        public event Action? Failed;

        /// <summary>What the camera can do; set once it is open.</summary>
        public VideoCameraInfo? Info { get; set; }

        /// <summary>Whether the camera is open.</summary>
        public bool IsOpen { get; set; }

        /// <summary>The settings in use, or null before the first.</summary>
        public CameraSettings? Used { get; set; }

        /// <summary>The exposure step the camera took last, or null.</summary>
        public int? Step { get; set; }

        /// <summary>The gain the camera took last, or null.</summary>
        public int? Gain { get; set; }

        /// <summary>How pictures are made now, or null until the settings are known.</summary>
        public Look? View { get => Volatile.Read(ref view); set => Volatile.Write(ref view, value); }

        /// <summary>Backs <see cref="View"/>.</summary>
        private Look? view;

        /// <summary>Why the run ended by itself, or null.</summary>
        public Exception? Error { get; private set; }

        /// <summary>The frames.</summary>
        public IAsyncEnumerable<CapturedFrame> Frames => frames.Reader.ReadAllAsync();

        /// <summary>Starts looking out for silence.</summary>
        public void Watch()
        {
            lock (gate)
            {
                if (hasEnded) return;
                watch = new Timer(_ => Fail(new CameraMissingException("The camera stopped sending pictures. Unplug it and plug it in again.")),
                    null, silence, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>Takes a picture from the camera; does nothing after the end. Never throws.</summary>
        /// <param name="frame">The picture.</param>
        public void Take(VideoFrame frame)
        {
            if (View is not { } look) return;
            try
            {
                ZwoRegion part = UvcConversions.Crop(frame.Width, frame.Height, look.Zoom);
                LumaImage image = UvcConversions.Luma(frame.Luma, frame.Stride, part, frame.IsVideoRange, look.Brighten);
                lock (gate)
                {
                    if (hasEnded) return;
                    watch?.Change(silence, Timeout.InfiniteTimeSpan);
                    frames.Writer.TryWrite(new CapturedFrame(image, frame.Time));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Fail(e); } // Windows called this; nothing may escape
        }

        /// <summary>Ends the run because the camera failed; only the first failure counts.</summary>
        /// <param name="error">The failure.</param>
        public void Fail(Exception error)
        {
            lock (gate)
            {
                if (hasEnded) return;
                Error = error;
                End();
            }
            Failed?.Invoke();
        }

        /// <summary>Ends the frames.</summary>
        public void End()
        {
            lock (gate)
            {
                if (hasEnded) return;
                hasEnded = true;
                watch?.Dispose();
                frames.Writer.TryComplete();
            }
        }
    }
}
