// windows/CollimationBuddy.ViewModels/ScopeSession.Camera.cs
// Purpose:
//   The session's camera: starting, stopping, retrying, settings, frame analysis and auto exposure.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>The camera and the frames it sends.</content>
public sealed partial class ScopeSession
{
    /// <summary>Seconds between attempts to start a missing camera.</summary>
    private const double RetrySeconds = 3;

    /// <summary>Seconds between automatic exposure changes, so each is seen in the image before the next.</summary>
    private const double ExposureInterval = 0.7;

    /// <summary>Smooths the measurements.</summary>
    private readonly RollingEstimator estimator = new();

    /// <summary>The longest a new source waits for the old one to stop, seconds.</summary>
    private const double SourceReleaseSeconds = 5;

    /// <summary>The camera or simulated star.</summary>
    private IFrameSource source;

    /// <summary>The last call made to a source; the next waits for it, so calls never overlap.</summary>
    private Task sourceCalls = Task.CompletedTask;

    /// <summary>Cancels the current run; null when stopped or waiting to retry.</summary>
    private CancellationTokenSource? runCancel;

    /// <summary>Cancels the wait before the next attempt to start; null when not waiting.</summary>
    private CancellationTokenSource? retryCancel;

    /// <summary>True while the source has a stream open, so it can take settings.</summary>
    private bool isOpen;

    /// <summary>True while <see cref="StatusMessage"/> says why the camera isn't running; the first frame clears it.</summary>
    private bool statusIsCameraProblem;

    /// <summary>
    /// Goes up on every stop, so work from an earlier run (a frame still being analysed, settings being applied) is
    /// dropped instead of reaching the screen.
    /// </summary>
    private int generation;

    /// <summary>Settings waiting for the camera, or null.</summary>
    private CameraSettings? pendingSettings;

    /// <summary>Why the camera refused the last settings, until it takes some; null when it did not.</summary>
    private string? settingsProblem;

    /// <summary>The generation whose settings are being applied, or null.</summary>
    private int? applyingIn;

    /// <summary>When auto exposure last changed the exposure, <see cref="Elapsed"/> seconds.</summary>
    private double lastExposureChange = double.NegativeInfinity;

    /// <summary>When the last frame was handled, <see cref="Elapsed"/> seconds.</summary>
    private double? lastFrameTime;

    /// <summary>Backs <see cref="LatestImage"/>.</summary>
    private LumaImage? latestImage;

    /// <summary>Backs <see cref="LatestResult"/>.</summary>
    private AnalysisResult? latestResult;

    /// <summary>Backs <see cref="Estimate"/>.</summary>
    private RollingEstimator.Estimate? estimate;

    /// <summary>Backs <see cref="AnalysisMode"/>.</summary>
    private AnalysisMode analysisMode = AnalysisMode.Coarse;

    /// <summary>Backs <see cref="CameraSettings"/>.</summary>
    private CameraSettings cameraSettings;

    /// <summary>Backs <see cref="CameraCapabilities"/>.</summary>
    private CameraCapabilities? cameraCapabilities;

    /// <summary>Backs <see cref="UsesSimulatedStar"/>.</summary>
    private bool usesSimulatedStar;

    /// <summary>Backs <see cref="FramesPerSecond"/>.</summary>
    private double framesPerSecond;

    /// <summary>The picture on screen, turned and mirrored; null when there is none.</summary>
    public LumaImage? LatestImage { get => latestImage; private set => SetProperty(ref latestImage, value); }

    /// <summary>The analysis of <see cref="LatestImage"/>.</summary>
    public AnalysisResult? LatestResult { get => latestResult; private set => SetProperty(ref latestResult, value); }

    /// <summary>The smoothed measurement, or null while there is none.</summary>
    public RollingEstimator.Estimate? Estimate { get => estimate; private set => SetProperty(ref estimate, value); }

    /// <summary>Coarse (defocused star) or Fine (near focus).</summary>
    public AnalysisMode AnalysisMode { get => analysisMode; private set => SetProperty(ref analysisMode, value); }

    /// <summary>The camera settings in use or asked for.</summary>
    public CameraSettings CameraSettings { get => cameraSettings; private set => SetProperty(ref cameraSettings, value); }

    /// <summary>What the camera can do; null until it has started.</summary>
    public CameraCapabilities? CameraCapabilities { get => cameraCapabilities; private set => SetProperty(ref cameraCapabilities, value); }

    /// <summary>The app sets the exposure itself in Coarse mode.</summary>
    public bool AutoExposure => preferences.AutoExposure;

    /// <summary>The simulated star is shown instead of a camera.</summary>
    public bool UsesSimulatedStar { get => usesSimulatedStar; private set => SetProperty(ref usesSimulatedStar, value); }

    /// <summary>The smoothed frame rate; 0 when no frames arrive.</summary>
    public double FramesPerSecond { get => framesPerSecond; private set => SetProperty(ref framesPerSecond, value); }

    /// <summary>Starts the camera; does nothing when it is running.</summary>
    public void Start()
    {
        services.Ui.VerifyAccess();
        if (runCancel is not null || IsClosing) return;
        CancelRetry();
        // A retry keeps showing why the camera isn't running until frames arrive.
        if (!statusIsCameraProblem) ClearStatus();
        runCancel = new CancellationTokenSource();
        _ = RunAsync(source, CameraSettings, generation, runCancel.Token);
    }

    /// <summary>Stops the camera and clears everything it put on screen.</summary>
    public void Stop()
    {
        services.Ui.VerifyAccess();
        generation++;
        runCancel?.Cancel();
        runCancel = null;
        CancelRetry();
        isOpen = false;
        pendingSettings = null; // the next start uses CameraSettings
        statusIsCameraProblem = false; // the next start clears the message
        _ = StopSourceAsync(source); // before anything on screen changes, so a failing screen cannot leave it running
        ClearPicture();
        ResetMeasurements();
    }

    /// <summary>Changes the camera settings.</summary>
    /// <param name="settings">The wanted settings; brought within what the camera can do.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="settings"/> is null.</exception>
    public void SetCameraSettings(CameraSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        services.Ui.VerifyAccess();
        CameraSettings s = CameraCapabilities?.Clamped(settings) ?? settings;
        bool opticsChanged = s.Zoom != CameraSettings.Zoom || s.Lens != CameraSettings.Lens;
        CameraSettings = s;
        if (opticsChanged) OpticsChanged();
        PersistCameraSettings();
        if (runCancel is null) return; // the next start uses them
        pendingSettings = s;
        ApplyPendingSettings();
    }

    /// <summary>Turns auto exposure on or off.</summary>
    /// <param name="enabled">Whether the app sets the exposure.</param>
    public void SetAutoExposure(bool enabled)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { AutoExposure = enabled });
        OnPropertyChanged(nameof(AutoExposure));
    }

    /// <summary>Switches between the camera and the simulated star, each with its own settings.</summary>
    /// <param name="enabled">True for the simulated star.</param>
    public void SetUsesSimulatedStar(bool enabled)
    {
        services.Ui.VerifyAccess();
        if (enabled == UsesSimulatedStar) return;
        if (Mount.Connection.Kind != MountConnectionKind.Disconnected) DisconnectMount(); // the mount kind follows the star
        bool wasRunning = runCancel is not null || retryCancel is not null;
        Stop();
        // A driver that hangs may keep the old source from ever stopping; the new one does not wait for that.
        sourceCalls = Task.WhenAny(sourceCalls, Task.Delay(TimeSpan.FromSeconds(SourceReleaseSeconds), services.Time));
        PersistCameraSettings(); // under the source being left
        UsesSimulatedStar = enabled;
        UpdatePreferences(p => p with { UsesSimulatedStar = enabled });
        CameraSettings = enabled ? preferences.SimulatedCamera : profileStore.Active.CameraSettings;
        CameraCapabilities = null;
        _ = coordinator.RefreshCalibrationState(); // zoom and lens may differ
        source = MakeSource();
        calibrationMonitor.DoubtAll(); // a calibration for the simulated star doesn't fit the real one
        LoadScrewPlacement();
        RefreshGuidance();
        if (wasRunning) Start();
    }

    /// <summary>Makes the source for the current choice of star.</summary>
    /// <returns>A new source, not started.</returns>
    private IFrameSource MakeSource() => usesSimulatedStar ? services.CreateSimulatedStar() : services.CreateCamera();

    /// <summary>One run of the camera, from its start to the end of its frames. Never faults.</summary>
    /// <param name="camera">The source.</param>
    /// <param name="settings">The settings to start with.</param>
    /// <param name="gen">The generation it belongs to.</param>
    /// <param name="token">Cancelled when the run is stopped.</param>
    /// <returns>A task that completes when the run is over.</returns>
    private async Task RunAsync(IFrameSource camera, CameraSettings settings, int gen, CancellationToken token)
    {
        try
        {
            FrameStreamStart started = await CallSource(() =>
            {
                token.ThrowIfCancellationRequested(); // stopped again while waiting
                return camera.StartAsync(settings, token);
            });
            if (gen != generation) return; // the stop that did this also closes the camera
            isOpen = true;
            CameraCapabilities = started.Capabilities;
            if (pendingSettings is null) CameraSettings = started.Settings;
            else ApplyPendingSettings(); // changed while the camera was starting
            await foreach (CapturedFrame frame in started.Frames.WithCancellation(token))
            {
                if (gen != generation) return;
                if (statusIsCameraProblem)
                {
                    statusIsCameraProblem = false;
                    ClearStatus();
                }
                await ProcessAsync(frame, gen);
                if (gen != generation) return;
            }
            if (gen != generation) return;
            if ((camera as ICameraErrorReporting)?.LastError is { } error) CameraFailed(error.Message, error is CameraMissingException);
            else CameraFailed("The camera stopped sending frames.", retry: false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (gen == generation) CameraFailed(e.Message, e is CameraMissingException);
        }
    }

    /// <summary>
    /// Shows why the camera stopped. A missing or unplugged camera is tried again every few seconds, so plugging it in
    /// starts it. After any other error the message stays until the user starts the camera again.
    /// </summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="retry">Whether to keep trying.</param>
    private void CameraFailed(string message, bool retry)
    {
        isOpen = false;
        pendingSettings = null;
        StatusMessage = message;
        if (UsesSimulatedStar) return;
        statusIsCameraProblem = true;
        ClearPicture(); // no frozen frame and stale rate under the message
        if (!retry)
        {
            StatusMessage = message + " To try again, turn Simulated Star on and off in Settings.";
            return; // runCancel stays set, so nothing restarts the camera until it is stopped
        }
        runCancel = null;
        CancelRetry();
        retryCancel = new CancellationTokenSource();
        _ = RetryAsync(retryCancel.Token);
    }

    /// <summary>Waits, then starts the camera again. Never faults.</summary>
    /// <param name="token">Cancelled when the camera is started or stopped by other means.</param>
    /// <returns>A task that completes when done.</returns>
    private async Task RetryAsync(CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(RetrySeconds), services.Time, token); }
        catch (OperationCanceledException) { return; }
        if (!token.IsCancellationRequested) Start();
    }

    /// <summary>Ends the wait for the next attempt, if any.</summary>
    private void CancelRetry()
    {
        retryCancel?.Cancel();
        retryCancel = null;
    }

    /// <summary>Clears the picture and the frame rate.</summary>
    private void ClearPicture()
    {
        LatestImage = null;
        LatestResult = null;
        FramesPerSecond = 0;
        lastFrameTime = null;
    }

    /// <summary>Calls the source off the UI thread, after every earlier call has finished.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="call">The call.</param>
    /// <returns>Its result, or its exception.</returns>
    private Task<T> CallSource<T>(Func<Task<T>> call)
    {
        Task<T> result = After(sourceCalls, call);
        sourceCalls = result;
        return result;

        // Runs a call once the previous one has ended, however it ended. Returns the call's result.
        static async Task<T> After(Task previous, Func<Task<T>> next)
        {
            try { await previous; }
            catch (Exception e) when (e is not OutOfMemoryException) { } // reported by its own caller
            return await Task.Run(next);
        }
    }

    /// <summary>Stops a source after its earlier calls. Never faults.</summary>
    /// <param name="camera">The source.</param>
    /// <returns>A task that completes when it has stopped.</returns>
    private async Task StopSourceAsync(IFrameSource camera)
    {
        try
        {
            await CallSource(async () =>
            {
                await camera.StopAsync().ConfigureAwait(false);
                return true;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { } // it is being let go; nothing to tell the user
    }

    /// <summary>Starts sending waiting settings to the camera, unless that is already happening.</summary>
    private void ApplyPendingSettings()
    {
        if (!isOpen || runCancel is null || pendingSettings is null || applyingIn == generation) return;
        applyingIn = generation;
        _ = ApplyAsync(source, generation, runCancel.Token);
    }

    /// <summary>Sends settings until none are waiting; those replaced in the meantime are skipped. Never faults.</summary>
    /// <param name="camera">The source.</param>
    /// <param name="gen">The generation it belongs to.</param>
    /// <param name="token">Cancelled when the run is stopped.</param>
    /// <returns>A task that completes when done.</returns>
    private async Task ApplyAsync(IFrameSource camera, int gen, CancellationToken token)
    {
        while (gen == generation && isOpen && pendingSettings is { } next)
        {
            pendingSettings = null;
            try
            {
                var (applied, capabilities) = await CallSource(() => camera.ApplyAsync(next, token));
                if (gen != generation) return;
                CameraCapabilities = capabilities;
                if (settingsProblem is not null && StatusMessage == settingsProblem) ClearStatus();
                settingsProblem = null;
                if (pendingSettings is null)
                {
                    CameraSettings = applied;
                    PersistCameraSettings();
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (gen != generation) return;
                StatusMessage = settingsProblem = e.Message;
            }
        }
        if (applyingIn == gen) applyingIn = null;
    }

    /// <summary>Saves the camera settings with the simulated star or in the profile, whichever is in use.</summary>
    private void PersistCameraSettings()
    {
        CameraSettings settings = CameraSettings;
        if (UsesSimulatedStar) UpdatePreferences(p => p with { SimulatedCamera = settings });
        else UpdateActiveProfile(p => p with { CameraSettings = settings });
    }

    /// <summary>Analyses a frame off the UI thread, then shows and uses it.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="gen">The generation it belongs to.</param>
    /// <returns>A task that completes when the frame has been handled.</returns>
    private async Task ProcessAsync(CapturedFrame frame, int gen)
    {
        int number = ++framesDequeued;
        AnalysisMode mode = AnalysisMode;
        ImageOrientation orientation = ImageOrientation;
        var analyze = services.Analyze ?? Analyze;
        var (image, result) = await Task.Run(() => analyze(frame.Image, orientation, mode));
        // Drop it if the camera was stopped or switched, or the mode or orientation changed, during the analysis.
        if (gen != generation || mode != AnalysisMode || orientation != ImageOrientation) return;

        double now = Elapsed;
        LatestImage = image;
        if (MountIsIdle)
        {
            estimator.Add(result);
            Estimate = estimator.Current;
        }
        else ResetEstimate(); // the scope is moving, so the frame is smeared
        ReportStar(result, number);
        if (lastFrameTime is { } last)
        {
            double fps = 1 / Math.Max(now - last, 0.001);
            FramesPerSecond = FramesPerSecond == 0 ? fps : 0.9 * FramesPerSecond + 0.1 * fps;
        }
        lastFrameTime = now;
        LatestResult = result;
        if (MountIsIdle)
        {
            MeasureFocusAndSeeing(result, frame.Timestamp);
            Record(image, result);
        }
        UpdateGuidance(result.IsUsable);
        RunAutoExposure(result, now);
    }

    /// <summary>Turns and analyses a frame.</summary>
    /// <param name="raw">The frame as the camera gave it.</param>
    /// <param name="orientation">How to turn it.</param>
    /// <param name="mode">The analysis mode.</param>
    /// <returns>The turned picture and its analysis.</returns>
    private static (LumaImage Image, AnalysisResult Result) Analyze(LumaImage raw, ImageOrientation orientation, AnalysisMode mode)
    {
        LumaImage image = raw.Oriented(orientation);
        return (image, RingAnalyzer.Analyze(image, mode));
    }

    /// <summary>Improves the exposure in Coarse mode. Fine mode overexposes the core on purpose, so it is left alone.</summary>
    /// <param name="result">The newest analysis.</param>
    /// <param name="now">The time, <see cref="Elapsed"/> seconds.</param>
    private void RunAutoExposure(AnalysisResult result, double now)
    {
        if (!AutoExposure || AnalysisMode != AnalysisMode.Coarse || applyingIn == generation || !(now - lastExposureChange > ExposureInterval)) return;
        if (CameraCapabilities is not { ManualExposure: true } capabilities) return;
        if (ExposureAssistant.Suggest(CameraSettings, capabilities, result) is not { } next) return;
        lastExposureChange = now;
        SetCameraSettings(next);
    }

    /// <summary>The zoom or lens changed, so the pixel scale did.</summary>
    private void OpticsChanged()
    {
        ResetEstimate();
        ResetFocusAndSeeing();
        _ = coordinator.RefreshCalibrationState();
    }

    /// <summary>Forgets the smoothed measurement, so only later frames count.</summary>
    private void ResetEstimate()
    {
        estimator.Reset();
        Estimate = null;
    }
}
