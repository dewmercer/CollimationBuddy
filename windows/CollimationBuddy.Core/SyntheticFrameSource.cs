// windows/CollimationBuddy.Core/SyntheticFrameSource.cs
// Purpose:
//   A simulated defocused star that behaves like a camera (exposure, ISO, zoom, focus, seeing
//   jitter), whose star the mount moves and whose shadow the screws move; used by the simulated
//   camera mode, demos and tests (port of SyntheticFrameSource.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;
using System.Threading.Channels;

namespace CollimationBuddy.Core;

/// <summary>
/// A simulated defocused star for demos and tests. It responds to exposure, ISO, zoom and focus like a real camera would,
/// and adds seeing jitter; the simulated mount moves the star and the screws move the shadow. Thread-safe (a Swift actor).
/// </summary>
public sealed class SyntheticFrameSource : IFrameSource
{
    /// <summary>
    /// What the simulated camera sees. Swift's <c>SyntheticFrameSource.Scene</c>, renamed because C# cannot have a nested
    /// type and a property both named Scene. Swift's defaults; compares by value.
    /// </summary>
    public sealed record SceneSettings
    {
        /// <summary>The screw responses (a read-only copy).</summary>
        private readonly ReadOnlyDictionary<ScrewID, Point2> screwResponses = DefaultScrewResponses;

        /// <summary>
        /// Shadow movement per full turn of tightening each screw, pixels at zoom 1: three directions 120 degrees apart
        /// (from 100 degrees), 16 pixels each (1/8 turn is about 2 pixels).
        /// </summary>
        public static ReadOnlyDictionary<ScrewID, Point2> DefaultScrewResponses { get; } = MakeDefaultScrewResponses();

        /// <summary>Frame width, pixels; must be positive or the stream ends. Default 960.</summary>
        public int Width { get; init; } = 960;

        /// <summary>Frame height, pixels; must be positive or the stream ends. Default 540.</summary>
        public int Height { get; init; } = 540;

        /// <summary>Star center relative to the frame center, pixels at zoom 1. Default zero.</summary>
        public Point2 StarOffset { get; init; } = new(0, 0);

        /// <summary>Shadow offset at zoom 1, pixels. Zero = collimated. Default (6, -3).</summary>
        public Point2 ShadowOffset { get; init; } = new(6, -3);

        /// <summary>Outer radius at zoom 1, pixels. Default 70.</summary>
        public double OuterRadius { get; init; } = 70.0;

        /// <summary>Shadow radius at zoom 1, pixels. Default 25.</summary>
        public double InnerRadius { get; init; } = 25.0;

        /// <summary>RMS image motion from seeing, pixels. Default 0.6.</summary>
        public double SeeingJitter { get; init; } = 0.6;

        /// <summary>Read noise sigma at ISO 400, levels. Default 3.</summary>
        public double Noise { get; init; } = 3.0;

        /// <summary>Frame rate, frames per second; the frame interval is the longer of 1 / rate and the exposure. Default 10.</summary>
        public double FramesPerSecond { get; init; } = 10.0;

        /// <summary>
        /// Shadow movement per full turn of tightening each secondary screw, pixels at zoom 1. A screw missing here does
        /// nothing. The setter keeps its own copy (Swift dictionaries are values).
        /// </summary>
        /// <exception cref="ArgumentNullException">When set to null.</exception>
        public IReadOnlyDictionary<ScrewID, Point2> ScrewResponses
        {
            get => screwResponses;
            init => screwResponses = new ReadOnlyDictionary<ScrewID, Point2>(
                new Dictionary<ScrewID, Point2>(value ?? throw new ArgumentNullException(nameof(ScrewResponses))));
        }

        /// <summary>Value equality, comparing the screw responses by content like Swift's Equatable.</summary>
        /// <param name="other">The other scene.</param>
        /// <returns>True when every field is equal.</returns>
        public bool Equals(SceneSettings? other) =>
            other is not null && Width == other.Width && Height == other.Height && StarOffset.Equals(other.StarOffset)
            && ShadowOffset.Equals(other.ShadowOffset) && OuterRadius.Equals(other.OuterRadius)
            && InnerRadius.Equals(other.InnerRadius) && SeeingJitter.Equals(other.SeeingJitter) && Noise.Equals(other.Noise)
            && FramesPerSecond.Equals(other.FramesPerSecond) && screwResponses.Count == other.screwResponses.Count
            && screwResponses.All(kv => other.screwResponses.TryGetValue(kv.Key, out var v) && v.Equals(kv.Value));

        /// <summary>Hash consistent with <see cref="Equals(SceneSettings?)"/> (responses in screw order).</summary>
        /// <returns>The hash code.</returns>
        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(Width); h.Add(Height); h.Add(StarOffset); h.Add(ShadowOffset); h.Add(OuterRadius); h.Add(InnerRadius);
            h.Add(SeeingJitter); h.Add(Noise); h.Add(FramesPerSecond);
            foreach (var kv in screwResponses.OrderBy(kv => kv.Key)) { h.Add(kv.Key); h.Add(kv.Value); }
            return h.ToHashCode();
        }

        /// <summary>Builds <see cref="DefaultScrewResponses"/> with Swift's operations.</summary>
        /// <returns>One response per screw.</returns>
        private static ReadOnlyDictionary<ScrewID, Point2> MakeDefaultScrewResponses()
        {
            // How far a full turn moves the pattern, in pixels.
            const double magnitude = 16.0; // 1/8 turn is about 2 px
            // Direction of the first screw's response, in radians.
            const double baseAngle = 100.0 * Math.PI / 180;
            var r = new Dictionary<ScrewID, Point2>();
            for (int k = 0; k < ScrewIDs.AllCases.Count; k++)
            {
                double a = baseAngle + (double)k * 2 * Math.PI / 3;
                r[ScrewIDs.AllCases[k]] = new Point2(Math.Cos(a), Math.Sin(a)) * magnitude;
            }
            return new ReadOnlyDictionary<ScrewID, Point2>(r);
        }
    }

    /// <summary>Longest wait between frames, seconds; longer (or infinite) intervals are cut to this. Swift has no limit.</summary>
    private const double MaxIntervalSeconds = 3600;

    /// <summary>Frame interval used when both the frame rate and the exposure give none (NaN or not positive), seconds.</summary>
    private const double FallbackIntervalSeconds = 0.1;

    /// <summary>Guards every field below; frames are rendered and published while holding it, like a Swift actor.</summary>
    private readonly object gate = new();

    /// <summary>Seeing and noise-seed generator; seeded with 42 like Swift and never reset.</summary>
    private readonly SplitMix64 rng = new(42);

    /// <summary>The current scene.</summary>
    private SceneSettings scene;

    /// <summary>The applied (clamped) camera settings.</summary>
    private CameraSettings settings = new();

    /// <summary>The current stream; null when stopped.</summary>
    private Channel<CapturedFrame>? channel;

    /// <summary>Cancels the current frame loop; null when stopped.</summary>
    private CancellationTokenSource? loopCancel;

    /// <summary>The current frame loop; null when stopped.</summary>
    private Task? loop;

    /// <summary>Frames rendered since creation (never reset); timestamps are this over the frame rate.</summary>
    private ulong frameIndex;

    /// <summary>Creates a source with the default scene.</summary>
    public SyntheticFrameSource()
        : this(new SceneSettings())
    {
    }

    /// <summary>Creates a source.</summary>
    /// <param name="scene">The starting scene.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="scene"/> is null.</exception>
    public SyntheticFrameSource(SceneSettings scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        this.scene = scene;
    }

    /// <summary>What the simulated camera supports: both lenses, 1 ms to 1 s, ISO 50 to 3200, zoom 1 to 5, focus lock.</summary>
    public CameraCapabilities Capabilities { get; } = new(
        Array.AsReadOnly(new[] { CameraLens.Wide, CameraLens.Telephoto }),
        new ClosedRange(0.001, 1), new ClosedRange(50, 3200), new ClosedRange(1, 5), supportsFocusLock: true);

    /// <summary>The current scene (read-only; change it with the methods below).</summary>
    public SceneSettings Scene
    {
        get { lock (gate) return scene; }
    }

    /// <summary>Replaces the scene.</summary>
    /// <param name="scene">The new scene.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="scene"/> is null.</exception>
    public void SetScene(SceneSettings scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        lock (gate) this.scene = scene;
    }

    /// <summary>Moves the star in the field (used by the simulated mount).</summary>
    /// <param name="delta">Movement at zoom 1, pixels.</param>
    public void MoveStar(Point2 delta)
    {
        lock (gate) scene = scene with { StarOffset = scene.StarOffset + delta };
    }

    /// <summary>Moves the shadow directly.</summary>
    /// <param name="delta">Movement at zoom 1, pixels.</param>
    public void MoveShadow(Point2 delta)
    {
        lock (gate) scene = scene with { ShadowOffset = scene.ShadowOffset + delta };
    }

    /// <summary>Simulates turning a secondary screw; does nothing for a screw with no response.</summary>
    /// <param name="screw">The screw.</param>
    /// <param name="turns">Turns; positive tightens.</param>
    public void TurnScrew(ScrewID screw, double turns)
    {
        lock (gate)
        {
            if (!scene.ScrewResponses.TryGetValue(screw, out var r)) return;
            scene = scene with { ShadowOffset = scene.ShadowOffset + r * turns };
        }
    }

    /// <summary>
    /// Starts rendering frames: the first at once, then one per frame interval. Ends any previous stream. The stream keeps
    /// only the newest unread frame. It also ends when the scene cannot be rendered (a size that is not positive), where
    /// Swift would trap.
    /// </summary>
    /// <param name="settings">Requested settings; clamped to <see cref="Capabilities"/>.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <returns>The stream, the capabilities and the clamped settings.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="settings"/> is null.</exception>
    /// <exception cref="OperationCanceledException">When <paramref name="cancellationToken"/> is already cancelled.</exception>
    public async Task<FrameStreamStart> StartAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        Task? previous;
        FrameStreamStart start;
        lock (gate)
        {
            previous = StopLoop();
            var ch = Channel.CreateBounded<CapturedFrame>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = true,
            });
            channel = ch;
            this.settings = Capabilities.Clamped(settings);
            var cts = new CancellationTokenSource();
            loopCancel = cts;
            loop = Task.Run(() => RunLoop(ch, cts.Token), CancellationToken.None);
            start = new FrameStreamStart(ch.Reader.ReadAllAsync(CancellationToken.None), Capabilities, this.settings);
        }
        if (previous is not null) await previous.ConfigureAwait(false);
        return start;
    }

    /// <summary>Applies new settings (also while stopped); the next frame uses them.</summary>
    /// <param name="settings">Requested settings; clamped to <see cref="Capabilities"/>.</param>
    /// <param name="cancellationToken">Not used; the call completes at once.</param>
    /// <returns>The clamped settings and the (unchanged) capabilities.</returns>
    /// <exception cref="ArgumentNullException">When <paramref name="settings"/> is null.</exception>
    public Task<(CameraSettings Settings, CameraCapabilities Capabilities)> ApplyAsync(CameraSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (gate)
        {
            this.settings = Capabilities.Clamped(settings);
            return Task.FromResult((this.settings, Capabilities));
        }
    }

    /// <summary>Stops rendering and ends the stream (a frame already sent can still be read). Harmless when stopped.</summary>
    /// <returns>A task that completes when the frame loop has finished.</returns>
    public async Task StopAsync()
    {
        Task? previous;
        lock (gate) previous = StopLoop();
        if (previous is not null) await previous.ConfigureAwait(false);
    }

    /// <summary>Cancels the frame loop and ends the stream. Call with <see cref="gate"/> held.</summary>
    /// <returns>The loop that was running, to wait for outside the lock; null when none was.</returns>
    private Task? StopLoop()
    {
        var previous = loop;
        loopCancel?.Cancel();
        loopCancel?.Dispose();
        loopCancel = null;
        loop = null;
        channel?.Writer.TryComplete();
        channel = null;
        return previous;
    }

    /// <summary>Renders frames until cancelled, waiting the frame interval between them.</summary>
    /// <param name="ch">The stream to write to.</param>
    /// <param name="token">Cancels the loop.</param>
    /// <returns>A task that completes when the loop ends; it never faults.</returns>
    private async Task RunLoop(Channel<CapturedFrame> ch, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            double interval;
            try
            {
                if (EmitFrame(ch, token) is not { } next) return;
                interval = next;
            }
            catch (Exception)
            {
                // The scene cannot be rendered (an ArgumentOutOfRangeException for a bad size, where Swift traps):
                // end the stream rather than fault a loop nobody awaits.
                ch.Writer.TryComplete();
                return;
            }
            try
            {
                await Task.Delay(Delay(interval), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>The wait for a frame interval: NaN or not positive is no wait (RenderFrame never returns one), and the wait is at most <see cref="MaxIntervalSeconds"/>.</summary>
    /// <param name="seconds">The interval; any value.</param>
    /// <returns>A delay Task.Delay accepts.</returns>
    private static TimeSpan Delay(double seconds) =>
        !(seconds > 0) ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(seconds, MaxIntervalSeconds));

    /// <summary>Renders and publishes one frame (see <see cref="RenderFrame(CancellationToken)"/>), holding the lock throughout.</summary>
    /// <param name="ch">The stream to write to.</param>
    /// <param name="token">The loop's token; nothing is drawn or sent once it is cancelled.</param>
    /// <returns>The delay until the next frame, seconds (Swift's <c>max(1 / fps, exposure)</c>); null when cancelled.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When the scene size is not positive or too large.</exception>
    private double? EmitFrame(Channel<CapturedFrame> ch, CancellationToken token)
    {
        // Render and publish under the lock, like Swift's actor: a change to the scene or settings waits for the frame
        // being rendered, so once it returns at most one frame from before it (the one in the buffer) can still be read.
        lock (gate)
        {
            if (RenderFrame(token) is not { } rendered) return null;
            ch.Writer.TryWrite(rendered.Frame);
            return rendered.Interval;
        }
    }

    /// <summary>
    /// Renders the next frame from the current scene and settings without publishing it, drawing the seeing jitter and
    /// noise seed and advancing the frame count exactly as Swift's <c>emitFrame</c> does. The frame loop uses it; tests
    /// call it to step the source without depending on timing.
    /// </summary>
    /// <param name="token">Nothing is drawn when it is cancelled. Default: none.</param>
    /// <returns>
    /// The frame and the delay until the next one, seconds: Swift's <c>max(1 / fps, exposure)</c>, or when that is NaN or
    /// not positive the exposure, or <see cref="FallbackIntervalSeconds"/> when the exposure is NaN or not positive too.
    /// Null when <paramref name="token"/> is cancelled.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">When the scene size is not positive or too large.</exception>
    internal (CapturedFrame Frame, double Interval)? RenderFrame(CancellationToken token = default)
    {
        lock (gate)
        {
            if (token.IsCancellationRequested) return null;
            var s = settings;
            double lensScale = s.Lens == CameraLens.Telephoto ? 2.0 : 1.0;
            double zoom = s.Zoom * lensScale;
            double jx = rng.NextGaussian();
            double jy = rng.NextGaussian();
            var jitter = new Point2(jx, jy) * scene.SeeingJitter;
            var center = new Point2((double)(scene.Width - 1) / 2, (double)(scene.Height - 1) / 2)
                         + scene.StarOffset * zoom + jitter;
            double outerRadius = scene.OuterRadius * zoom;
            double innerRadius = scene.InnerRadius * zoom;
            double sx = rng.NextGaussian();
            double sy = rng.NextGaussian();
            var shadowOffset = scene.ShadowOffset * zoom + new Point2(sx, sy) * (scene.SeeingJitter * 0.3);
            // Same light spread over a larger disk when zoomed in.
            double brightness = 170 * (s.ExposureDuration * s.Iso) / (400.0 / 30) / (zoom * zoom);
            double edgeWidth = 1.5 + 25 * Math.Abs(1 - s.LensPosition);
            double noise = scene.Noise * Math.Sqrt(s.Iso / 400);
            ulong seed = rng.Next();
            var star = new StarRenderer.Defocused
            {
                Width = scene.Width,
                Height = scene.Height,
                Center = center,
                OuterRadius = outerRadius,
                InnerRadius = innerRadius,
                ShadowOffset = shadowOffset,
                Brightness = brightness,
                EdgeWidth = edgeWidth,
                Noise = noise,
                Seed = seed,
            };
            var image = StarRenderer.Render(star);
            frameIndex = unchecked(frameIndex + 1);
            double timestamp = (double)frameIndex / scene.FramesPerSecond;
            double interval = SwiftMath.Max(1 / scene.FramesPerSecond, s.ExposureDuration);
            // A NaN or zero interval (a NaN or infinite frame rate) would make the loop spin; Swift sleeps NaN seconds or traps.
            if (!(interval > 0)) interval = s.ExposureDuration > 0 ? s.ExposureDuration : FallbackIntervalSeconds;
            return (new CapturedFrame(image, timestamp), interval);
        }
    }
}
