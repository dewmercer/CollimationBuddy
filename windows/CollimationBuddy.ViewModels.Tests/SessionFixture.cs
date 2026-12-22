// windows/CollimationBuddy.ViewModels.Tests/SessionFixture.cs
// Purpose:
//   A session with scripted cameras, fake time and recorded feedback, plus star pictures to feed it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;
using Microsoft.Extensions.Time.Testing;

namespace CollimationBuddy.ViewModels.Tests;

/// <summary>Everything a session needs, under the test's control. Dispose removes its folders.</summary>
internal sealed class SessionFixture : IDisposable, IFeedback, IJpegEncoder, ILocationProvider
{
    /// <summary>This fixture's own folder.</summary>
    private readonly string folder = Directory.CreateTempSubdirectory("cbuddy-").FullName;

    /// <summary>Creates a fixture on the UI thread.</summary>
    /// <param name="ui">The UI thread.</param>
    public SessionFixture(UiContext ui) => Ui = ui;

    /// <summary>The UI thread.</summary>
    public UiContext Ui { get; }

    /// <summary>The session's clock.</summary>
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 21, 22, 0, 0, TimeSpan.Zero));

    /// <summary>The mount's clock.</summary>
    public IMountClock MountClock { get; set; } = new VirtualMountClock();

    /// <summary>The saved settings.</summary>
    public MemoryStore Store { get; } = new();

    /// <summary>The real camera.</summary>
    public ScriptedFrameSource Camera { get; set; } = new();

    /// <summary>What the simulated star is; scripted unless a test wants the real one.</summary>
    public IFrameSource Star { get; set; } = new ScriptedFrameSource();

    /// <summary>The simulated star as a scripted source.</summary>
    public ScriptedFrameSource ScriptedStar => (ScriptedFrameSource)Star;

    /// <summary>The real mount.</summary>
    public Func<IMountController> Mount { get; set; } = () => throw new InvalidOperationException("No mount in this test.");

    /// <summary>Replaces the analysis.</summary>
    public Func<LumaImage, ImageOrientation, AnalysisMode, (LumaImage, AnalysisResult)>? Analyze { get; set; }

    /// <summary>Feedback given, in order.</summary>
    public List<string> Feedback { get; } = new();

    /// <summary>Pictures asked for: quality and size.</summary>
    public List<(double Quality, int MaxDimension)> Encoded { get; } = new();

    /// <summary>What the encoder returns.</summary>
    public Func<byte[]?> Jpeg { get; set; } = () => new byte[] { 1, 2, 3 };

    /// <summary>What a location request gives.</summary>
    public Func<Task<(GeoLocation? Location, string? Problem)>> Locate { get; set; } =
        () => Task.FromResult<(GeoLocation?, string?)>((new GeoLocation(51.5, -0.1), null));

    /// <summary>Told the token of each location request.</summary>
    public Action<CancellationToken>? OnLocate { get; set; }

    /// <summary>Where history is kept.</summary>
    public string HistoryDirectory => Path.Combine(folder, "History");

    /// <summary>Where recordings go.</summary>
    public string RecordingsDirectory { get; set; } = "";

    /// <summary>Opens a session.</summary>
    /// <param name="simulated">The first-start choice of star.</param>
    /// <returns>The session, not started.</returns>
    public Task<ScopeSession> CreateAsync(bool simulated = false)
    {
        if (RecordingsDirectory.Length == 0) RecordingsDirectory = Path.Combine(folder, "Recordings");
        return ScopeSession.CreateAsync(new SessionServices
        {
            Ui = Ui, Store = Store, HistoryDirectory = HistoryDirectory, RecordingsDirectory = RecordingsDirectory, AppVersion = "1.2",
            CreateCamera = () => Camera, CreateSimulatedStar = () => Star, SimulatedByDefault = simulated, Time = Time,
            MountClock = MountClock, CreateMount = () => Mount(), Feedback = this, Jpeg = this, Location = this, Analyze = Analyze,
        });
    }

    /// <summary>Opens a session and starts its camera.</summary>
    /// <param name="simulated">Use the simulated star.</param>
    /// <returns>The running session.</returns>
    public async Task<ScopeSession> StartAsync(bool simulated = false)
    {
        ScopeSession session = await CreateAsync(simulated);
        session.Activate();
        await UiThread.WaitFor(() => (simulated ? ScriptedStar : Camera).IsRunning, "the camera to start");
        await UiThread.WaitFor(() => session.CameraCapabilities is not null, "the camera's capabilities");
        return session;
    }

    /// <summary>Sends frames one at a time and waits until each has been handled.</summary>
    /// <param name="session">The session.</param>
    /// <param name="count">How many.</param>
    /// <param name="shadow">The shadow's offset, pixels.</param>
    /// <param name="star">The star's offset from the middle, pixels.</param>
    /// <param name="interval">Seconds between frames.</param>
    /// <param name="fine">Send near-focus stars.</param>
    /// <returns>A task that completes when all are on screen.</returns>
    public async Task Feed(ScopeSession session, int count, Point2 shadow = default, Point2 star = default, double interval = 0.1, bool fine = false)
    {
        for (int i = 0; i < count; i++)
        {
            Time.Advance(TimeSpan.FromSeconds(interval));
            await FeedOne(session, fine ? Fine() : Coarse(shadow, star));
        }
    }

    /// <summary>Sends one picture and waits until it has been handled.</summary>
    /// <param name="session">The session.</param>
    /// <param name="image">The picture.</param>
    /// <returns>A task that completes when it is on screen.</returns>
    public async Task FeedOne(ScopeSession session, LumaImage image)
    {
        // Equal results keep their object, but every picture is new, so the picture tells when the frame was handled.
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Notes that a new picture is shown.
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScopeSession.LatestImage)) shown.TrySetResult();
        }
        session.PropertyChanged += Changed;
        try
        {
            (session.UsesSimulatedStar ? ScriptedStar : Camera).Push(image, Time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0);
            await shown.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { session.PropertyChanged -= Changed; }
    }

    /// <summary>A defocused star.</summary>
    /// <param name="shadow">The shadow's offset, pixels.</param>
    /// <param name="star">The star's offset from the middle, pixels.</param>
    /// <returns>A 320 by 240 picture.</returns>
    public static LumaImage Coarse(Point2 shadow = default, Point2 star = default) => StarRenderer.Render(new StarRenderer.Defocused
    {
        Width = 320, Height = 240, Center = new Point2(159.5, 119.5) + star, OuterRadius = 60, InnerRadius = 22, ShadowOffset = shadow, Noise = 0,
    });

    /// <summary>A star near focus.</summary>
    /// <returns>A 320 by 320 picture.</returns>
    public static LumaImage Fine() => StarRenderer.Render(new StarRenderer.NearFocus { Noise = 0 });

    /// <summary>An empty sky.</summary>
    /// <returns>A 320 by 240 picture.</returns>
    public static LumaImage Dark() => new(320, 240, 12);

    /// <inheritdoc/>
    public void Step() => Feedback.Add("step");

    /// <inheritdoc/>
    public void CalibrationFinished() => Feedback.Add("calibrated");

    /// <inheritdoc/>
    public void Collimated(bool withSound) => Feedback.Add(withSound ? "collimated with sound" : "collimated");

    /// <inheritdoc/>
    public byte[]? Encode(LumaImage image, double quality, int maxDimension)
    {
        lock (Encoded) Encoded.Add((quality, maxDimension));
        return Jpeg();
    }

    /// <inheritdoc/>
    public Task<(GeoLocation? Location, string? Problem)> RequestAsync(CancellationToken cancellationToken)
    {
        OnLocate?.Invoke(cancellationToken);
        return Locate();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { } // a late background write; the temp folder is cleaned by Windows
        catch (UnauthorizedAccessException) { }
    }
}
