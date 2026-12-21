// windows/CollimationBuddy.Core.Tests/SyntheticFrameSourceTests.cs
// Purpose:
//   Tests for SyntheticFrameSource: the Swift frame sequences in Parity/starrender, the scene
//   defaults, screw and star movement, start/stop behaviour, and ports of the Swift
//   SyntheticFrameSourceTests, SimulatedStarSettingsTests and convergesOnSyntheticStar.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;
using Xunit.Abstractions;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="SyntheticFrameSource"/>.</summary>
public class SyntheticFrameSourceTests
{
    /// <summary>Longest a test waits for one frame before failing, milliseconds.</summary>
    private const int FrameTimeoutMs = 30_000;

    /// <summary>Receives the largest pixel difference of each frame.</summary>
    private readonly ITestOutputHelper output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">xUnit output.</param>
    public SyntheticFrameSourceTests(ITestOutputHelper output) => this.output = output;

    /// <summary>The synthetic case ids as theory data.</summary>
    public static IEnumerable<object[]> SyntheticIds => StarRendererTests.Ids("synthetic").Select(id => new object[] { id });

    /// <summary>Reads camera settings written by the exporter.</summary>
    /// <param name="e">The settings object.</param>
    /// <returns>The settings.</returns>
    private static CameraSettings ReadSettings(JsonElement e) => new()
    {
        Lens = e.GetProperty("lens").GetString() == "telephoto" ? CameraLens.Telephoto : CameraLens.Wide,
        ExposureDuration = e.GetProperty("exposureDuration").GetDouble(),
        Iso = e.GetProperty("iso").GetDouble(),
        Zoom = e.GetProperty("zoom").GetDouble(),
        LensPosition = e.GetProperty("lensPosition").GetDouble(),
    };

    /// <summary>Reads the next frame, failing the test when none arrives in time or the stream ends.</summary>
    /// <param name="frames">The frame enumerator.</param>
    /// <returns>The frame.</returns>
    internal static async Task<CapturedFrame> NextFrame(IAsyncEnumerator<CapturedFrame> frames)
    {
        var move = frames.MoveNextAsync().AsTask();
        var done = await Task.WhenAny(move, Task.Delay(FrameTimeoutMs));
        Assert.True(done == move, "no frame in time");
        Assert.True(await move, "the frame stream ended");
        return frames.Current;
    }

    /// <summary>The first frame of a default source started with the given settings, analysed.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The analysis.</returns>
    private static async Task<AnalysisResult> FirstFrame(CameraSettings settings)
    {
        var source = new SyntheticFrameSource();
        var started = await source.StartAsync(settings);
        await using var frames = started.Frames.GetAsyncEnumerator();
        var frame = await NextFrame(frames);
        await source.StopAsync();
        return RingAnalyzer.Analyze(frame.Image);
    }

    /// <summary>
    /// Each recorded synthetic run: a fresh source with the same scene and settings gives the same applied settings,
    /// timestamps and frames (image parity rule), with the same screw turns and moves between frames. Swift recorded
    /// them from its frame stream (checking no frame was skipped); here the source is stepped frame by frame.
    /// </summary>
    /// <param name="id">The case id.</param>
    [Theory]
    [MemberData(nameof(SyntheticIds))]
    public async Task Synthetic_MatchesSwift(string id)
    {
        using var doc = StarRendererTests.Case(id);
        var root = doc.RootElement;
        var sc = root.GetProperty("scene");
        var scene = new SyntheticFrameSource.SceneSettings
        {
            Width = sc.GetProperty("width").GetInt32(),
            Height = sc.GetProperty("height").GetInt32(),
            StarOffset = StarRendererTests.ReadPoint(sc.GetProperty("starOffset")),
            ShadowOffset = StarRendererTests.ReadPoint(sc.GetProperty("shadowOffset")),
            OuterRadius = sc.GetProperty("outerRadius").GetDouble(),
            InnerRadius = sc.GetProperty("innerRadius").GetDouble(),
            SeeingJitter = sc.GetProperty("seeingJitter").GetDouble(),
            Noise = sc.GetProperty("noise").GetDouble(),
            FramesPerSecond = sc.GetProperty("framesPerSecond").GetDouble(),
        };
        // Start clamps the settings like apply does; stepping the source frame by frame keeps the test free of timing.
        var source = new SyntheticFrameSource(scene);
        var (applied, _) = await source.ApplyAsync(ReadSettings(root.GetProperty("settings")));
        Assert.Equal(ReadSettings(root.GetProperty("appliedSettings")), applied);
        foreach (var f in root.GetProperty("frames").EnumerateArray())
        {
            var (frame, interval) = source.RenderFrame()!.Value;
            string file = f.GetProperty("file").GetString()!;
            Assert.Equal(Math.Max(1 / scene.FramesPerSecond, applied.ExposureDuration), interval);
            Assert.True(f.GetProperty("timestamp").GetDouble() == frame.Timestamp, $"{file}: timestamp {frame.Timestamp}");
            ImageParity.AssertMatches(file, Pgm.Load(Path.Combine(StarRendererTests.Dir, file)), frame.Image, output);
            foreach (var a in f.GetProperty("actionsAfter").EnumerateArray())
            {
                switch (a.GetProperty("action").GetString())
                {
                    case "turnScrew":
                        var screw = a.GetProperty("screw").GetString() switch { "a" => ScrewID.A, "b" => ScrewID.B, _ => ScrewID.C };
                        source.TurnScrew(screw, a.GetProperty("turns").GetDouble());
                        break;
                    case "moveStar":
                        source.MoveStar(StarRendererTests.ReadPoint(a.GetProperty("delta")));
                        break;
                    default:
                        source.MoveShadow(StarRendererTests.ReadPoint(a.GetProperty("delta")));
                        break;
                }
            }
        }
    }

    /// <summary>The frame stream sends the same frames as stepping the source: the first streamed frame equals the first rendered one.</summary>
    [Fact]
    public async Task StreamMatchesSteppedFrames()
    {
        var scene = new SyntheticFrameSource.SceneSettings { Width = 64, Height = 48, OuterRadius = 10, InnerRadius = 4 };
        var settings = new CameraSettings { Iso = 800, LensPosition = 0.95 };
        var streamed = new SyntheticFrameSource(scene);
        var start = await streamed.StartAsync(settings);
        await using var it = start.Frames.GetAsyncEnumerator();
        var frame = await NextFrame(it);
        await streamed.StopAsync();
        var stepped = new SyntheticFrameSource(scene);
        await stepped.ApplyAsync(settings);
        var expected = stepped.RenderFrame()!.Value.Frame;
        Assert.Equal(expected.Timestamp, frame.Timestamp);
        Assert.Equal(expected.Image.Pixels, frame.Image.Pixels);
        Assert.Null(stepped.RenderFrame(new CancellationToken(canceled: true)));
    }

    /// <summary>The scene defaults and the capabilities equal Swift's.</summary>
    [Fact]
    public void Defaults_MatchSwift()
    {
        var s = new SyntheticFrameSource.SceneSettings();
        Assert.Equal((960, 540), (s.Width, s.Height));
        Assert.Equal(Point2.Zero, s.StarOffset);
        Assert.Equal(new Point2(6, -3), s.ShadowOffset);
        Assert.Equal((70.0, 25.0, 0.6, 3.0, 10.0), (s.OuterRadius, s.InnerRadius, s.SeeingJitter, s.Noise, s.FramesPerSecond));
        Assert.Equal(3, s.ScrewResponses.Count);
        for (int k = 0; k < 3; k++)
        {
            double a = 100.0 * Math.PI / 180 + (double)k * 2 * Math.PI / 3;
            var r = SyntheticFrameSource.SceneSettings.DefaultScrewResponses[ScrewIDs.AllCases[k]];
            Assert.Equal(new Point2(Math.Cos(a), Math.Sin(a)) * 16.0, r);
            Assert.Equal(r, s.ScrewResponses[ScrewIDs.AllCases[k]]);
        }
        var source = new SyntheticFrameSource();
        Assert.Equal(new SyntheticFrameSource.SceneSettings(), source.Scene);
        var caps = source.Capabilities;
        Assert.Equal(new[] { CameraLens.Wide, CameraLens.Telephoto }, caps.Lenses);
        Assert.Equal(new ClosedRange(0.001, 1), caps.ExposureRange);
        Assert.Equal(new ClosedRange(50, 3200), caps.IsoRange);
        Assert.Equal(new ClosedRange(1, 5), caps.ZoomRange);
        Assert.True(caps.SupportsFocusLock);
    }

    /// <summary>Scenes compare by value (responses by content), copy the responses they are given and reject null.</summary>
    [Fact]
    public void Scene_HasValueSemantics()
    {
        var responses = new Dictionary<ScrewID, Point2> { [ScrewID.A] = new Point2(1, 0) };
        var a = new SyntheticFrameSource.SceneSettings { ScrewResponses = responses };
        var b = new SyntheticFrameSource.SceneSettings { ScrewResponses = new Dictionary<ScrewID, Point2> { [ScrewID.A] = new Point2(1, 0) } };
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        responses[ScrewID.B] = new Point2(0, 1);
        Assert.Single(a.ScrewResponses);
        Assert.NotEqual(new SyntheticFrameSource.SceneSettings(), a);
        Assert.Throws<ArgumentNullException>(() => new SyntheticFrameSource.SceneSettings { ScrewResponses = null! });
        Assert.Throws<ArgumentNullException>(() => new SyntheticFrameSource(null!));
        Assert.Throws<ArgumentNullException>(() => new SyntheticFrameSource().SetScene(null!));
    }

    /// <summary>Turning a screw moves the shadow by its response times the turns; a screw with no response does nothing.</summary>
    [Fact]
    public async Task Synthetic_TurnScrew_MovesShadow()
    {
        var scene = new SyntheticFrameSource.SceneSettings { ShadowOffset = Point2.Zero, SeeingJitter = 0, FramesPerSecond = 100 };
        var source = new SyntheticFrameSource(scene);
        source.TurnScrew(ScrewID.B, 0.25);
        var expected = SyntheticFrameSource.SceneSettings.DefaultScrewResponses[ScrewID.B] * 0.25;
        Assert.Equal(Point2.Zero + expected, source.Scene.ShadowOffset);
        source.MoveStar(new Point2(2, 3));
        source.MoveShadow(new Point2(1, -1));
        Assert.Equal(new Point2(2, 3), source.Scene.StarOffset);
        Assert.Equal(expected + new Point2(1, -1), source.Scene.ShadowOffset);

        source.SetScene(scene with { ScrewResponses = new Dictionary<ScrewID, Point2> { [ScrewID.A] = new Point2(8, 0) } });
        source.TurnScrew(ScrewID.C, 1);
        Assert.Equal(Point2.Zero, source.Scene.ShadowOffset);
        source.TurnScrew(ScrewID.A, 0.5);
        Assert.Equal(new Point2(4, 0), source.Scene.ShadowOffset);

        // The frames show it.
        var started = await source.StartAsync(CameraSettings.Default);
        await using var frames = started.Frames.GetAsyncEnumerator();
        var r = RingAnalyzer.Analyze((await NextFrame(frames)).Image);
        await source.StopAsync();
        Assert.True((r.Coarse!.Offset - new Point2(4, 0)).Length < 0.5, $"offset {r.Coarse.Offset}");
    }

    /// <summary>Port of Swift producesAnalyzableFramesThatFollowTheScene.</summary>
    [Fact]
    public async Task ProducesAnalyzableFramesThatFollowTheScene()
    {
        var scene = new SyntheticFrameSource.SceneSettings { ShadowOffset = new Point2(5, 0), SeeingJitter = 0, FramesPerSecond = 100 };
        var source = new SyntheticFrameSource(scene);
        var start = await source.StartAsync(CameraSettings.Default);
        await using var it = start.Frames.GetAsyncEnumerator();
        var r1 = RingAnalyzer.Analyze((await NextFrame(it)).Image);
        Assert.NotNull(r1.Coarse);
        Assert.True((r1.Coarse!.Offset - new Point2(5, 0)).Length < 0.5);

        source.MoveShadow(new Point2(-5, 3));
        source.MoveStar(new Point2(40, 0));
        await NextFrame(it);
        var r2 = RingAnalyzer.Analyze((await NextFrame(it)).Image);
        await source.StopAsync();
        Assert.NotNull(r2.Coarse);
        Assert.True((r2.Coarse!.Offset - new Point2(0, 3)).Length < 0.5);
        Assert.NotNull(r2.StarOffsetFromFrameCenter);
        Assert.True((r2.StarOffsetFromFrameCenter!.Value - new Point2(40, 0)).Length < 0.5);
    }

    /// <summary>Port of Swift SimulatedStarSettingsTests.defaultSettingsShowTheStar.</summary>
    [Fact]
    public async Task DefaultSettingsShowTheStar()
    {
        var r = await FirstFrame(CameraSettings.Default);
        Assert.NotNull(r.StarCenter);
        Assert.False(r.Quality.HasFlag(AnalysisQuality.NoStar));
    }

    /// <summary>Port of Swift SimulatedStarSettingsTests.savedDaytimeCameraSettingsWouldHideIt.</summary>
    [Fact]
    public async Task SavedDaytimeCameraSettingsWouldHideIt()
    {
        var s = new CameraSettings { Lens = CameraLens.Telephoto, Zoom = 1.15, LensPosition = 0.58, ExposureDuration = 0.0133, Iso = 207 };
        Assert.True((await FirstFrame(s)).Quality.HasFlag(AnalysisQuality.NoStar));
    }

    /// <summary>Port of Swift convergesOnSyntheticStar (CaptureTests): the exposure assistant settles on the simulated star.</summary>
    [Fact]
    public async Task ConvergesOnSyntheticStar()
    {
        var source = new SyntheticFrameSource();
        var settings = CameraSettings.Default with { ExposureDuration = 0.005 };
        var start = await source.StartAsync(settings);
        settings = start.Settings;
        await using var it = start.Frames.GetAsyncEnumerator();
        AnalysisResult? last = null;
        for (int i = 0; i < 15; i++)
        {
            var r = RingAnalyzer.Analyze((await NextFrame(it)).Image);
            last = r;
            if (ExposureAssistant.Suggest(settings, start.Capabilities, r) is { } next)
            {
                settings = (await source.ApplyAsync(next)).Settings;
                await NextFrame(it); // discard a frame rendered with the old settings
            }
            else if (r.IsUsable)
            {
                break;
            }
        }
        await source.StopAsync();
        Assert.NotNull(last);
        Assert.True(last!.IsUsable);
        Assert.True(Math.Abs(last.Peak - 200) < 40, $"peak {last.Peak}");
    }

    /// <summary>Start clamps the settings; a second start finishes the first stream; stop finishes the current one.</summary>
    [Fact]
    public async Task StartAndStopFinishStreams()
    {
        var source = new SyntheticFrameSource(new SyntheticFrameSource.SceneSettings { Width = 64, Height = 48, OuterRadius = 10, InnerRadius = 4, FramesPerSecond = 50 });
        var first = await source.StartAsync(new CameraSettings { Iso = 10_000, Zoom = 0 });
        Assert.Equal(3200, first.Settings.Iso);
        Assert.Equal(1, first.Settings.Zoom);
        await using var a = first.Frames.GetAsyncEnumerator();
        await NextFrame(a);
        var second = await source.StartAsync(CameraSettings.Default);
        await using var b = second.Frames.GetAsyncEnumerator();
        var frame = await NextFrame(b);
        Assert.Equal((64, 48), (frame.Image.Width, frame.Image.Height));
        // The first stream finishes (it may still hold one frame sent before the restart).
        var drain = Task.Run(async () => { while (await a.MoveNextAsync()) { } });
        Assert.True(await Task.WhenAny(drain, Task.Delay(FrameTimeoutMs)) == drain);
        await source.StopAsync();
        var drainB = Task.Run(async () => { while (await b.MoveNextAsync()) { } });
        Assert.True(await Task.WhenAny(drainB, Task.Delay(FrameTimeoutMs)) == drainB);
        await source.StopAsync(); // stopping twice is harmless
        var (applied, caps) = await source.ApplyAsync(new CameraSettings { ExposureDuration = 5 });
        Assert.Equal(1, applied.ExposureDuration);
        Assert.Equal(source.Capabilities, caps);
    }

    /// <summary>
    /// Scenes Swift would trap on (a star moved far out of the frame, a zero or NaN frame rate) keep producing frames,
    /// and a scene the renderer rejects (zero width) ends the stream instead of throwing.
    /// </summary>
    [Fact]
    public async Task OddScenesDoNotThrow()
    {
        var source = new SyntheticFrameSource(new SyntheticFrameSource.SceneSettings { Width = 48, Height = 32, OuterRadius = 8, InnerRadius = 3, FramesPerSecond = 50 });
        source.MoveStar(new Point2(1e6, 0));
        var start = await source.StartAsync(CameraSettings.Default);
        await using (var it = start.Frames.GetAsyncEnumerator())
        {
            Assert.True(RingAnalyzer.Analyze((await NextFrame(it)).Image).Quality.HasFlag(AnalysisQuality.NoStar));
            source.MoveStar(new Point2(double.NaN, 0));
            await NextFrame(it);
            await NextFrame(it);
        }
        await source.StopAsync();

        source.SetScene(new SyntheticFrameSource.SceneSettings { Width = 48, Height = 32, FramesPerSecond = 0 });
        start = await source.StartAsync(CameraSettings.Default);
        await using (var it = start.Frames.GetAsyncEnumerator())
        {
            var f = await NextFrame(it);
            Assert.Equal(double.PositiveInfinity, f.Timestamp);
        }
        await source.StopAsync();

        source.SetScene(new SyntheticFrameSource.SceneSettings { Width = 0 });
        start = await source.StartAsync(CameraSettings.Default);
        await using (var it = start.Frames.GetAsyncEnumerator())
        {
            var ended = it.MoveNextAsync().AsTask();
            Assert.True(await Task.WhenAny(ended, Task.Delay(FrameTimeoutMs)) == ended);
            Assert.False(await ended);
        }
        await source.StopAsync();
    }
}
