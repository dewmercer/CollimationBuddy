// windows/CollimationBuddy.ViewModels/ScopeSession.Mount.cs
// Purpose:
//   The session's mount control, keeping its calibration with the right telescope, and shutting down safely.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>Moving the telescope.</content>
public sealed partial class ScopeSession
{
    /// <summary>
    /// While collimating, recenter when the star is this far off centre (fraction of the frame): off-axis stars show
    /// coma that biases the measurement.
    /// </summary>
    private const double CollimatingRecenterBeyond = 0.06;

    /// <summary>New frames a star measurement waits for; the camera may hold one or two older ones.</summary>
    private const int FreshFrames = 3;

    /// <summary>The shortest time between updates of <see cref="MountLog"/>, seconds.</summary>
    private const double LogInterval = 0.1;

    /// <summary>The longest <see cref="ShutdownAsync"/> takes, seconds.</summary>
    private const double ShutdownSeconds = 5;

    /// <summary>The longest <see cref="PrepareForSleep"/> takes, seconds.</summary>
    private const double SleepStopSeconds = 1.5;

    /// <summary>Drives the mount; its state is touched only on the UI thread.</summary>
    private readonly MountCoordinator coordinator;

    /// <summary>Star measurements waiting for a fresh frame that shows the star.</summary>
    private readonly List<(int From, TaskCompletionSource<StarFix?> Done)> starWaiters = new();

    /// <summary>Frames taken from the camera so far.</summary>
    private int framesDequeued;

    /// <summary>The mount calibration saved in the active profile.</summary>
    private MountCalibration? savedMountCalibration;

    /// <summary>
    /// Calibration changes the coordinator has been asked for but not made yet. Until then it still holds the previous
    /// calibration, perhaps another telescope's, so nothing it holds may be saved.
    /// </summary>
    private int calibrationChanges;

    /// <summary>When <see cref="MountLog"/> was last updated, <see cref="Elapsed"/> seconds.</summary>
    private double lastLogUpdate = double.NegativeInfinity;

    /// <summary>True while a later update of <see cref="MountLog"/> is on its way.</summary>
    private bool logUpdateWaiting;

    /// <summary>The shutdown, once asked for.</summary>
    private Task<ShutdownProblems>? shutdown;

    /// <summary>The last stop before the PC slept, or null.</summary>
    private Task<bool>? sleepStop;

    /// <summary>Backs <see cref="Mount"/>.</summary>
    private MountState mount = new();

    /// <summary>Backs <see cref="MountLog"/>.</summary>
    private IReadOnlyList<MountLogEntry> mountLog = Array.Empty<MountLogEntry>();

    /// <summary>The mount's connection, activity and settings.</summary>
    public MountState Mount { get => mount; private set => SetProperty(ref mount, value); }

    /// <summary>The newest SkyPortal protocol lines, oldest first; updated at most ten times a second.</summary>
    public IReadOnlyList<MountLogEntry> MountLog { get => mountLog; private set => SetProperty(ref mountLog, value); }

    /// <summary>Night sky, or an artificial star by day.</summary>
    public ObservingMode ObservingMode => preferences.ObservingMode;

    /// <summary>The coordinator, for tests.</summary>
    internal MountCoordinator Coordinator => coordinator;

    /// <summary>The mount calibration kept with the active profile, for tests.</summary>
    internal MountCalibration? ProfileMountCalibration => profileStore.Active.MountCalibration;

    /// <summary>True once <see cref="ShutdownAsync"/> was called; nothing may be started any more.</summary>
    private bool IsClosing => shutdown is not null;

    /// <summary>True when the mount is not moving the scope.</summary>
    private bool MountIsIdle => Mount.Activity.Kind == MountActivityKind.Idle;

    /// <summary>Collimating by the screws (the wizard, or calibrated instructions) and not done yet.</summary>
    private bool IsCollimating => calibrator is not null || (calibrations.ContainsKey(AnalysisMode) && !detector.IsCollimated);

    /// <summary>Connects to SkyPortal, or to the simulated mount when the simulated star is on.</summary>
    public void ConnectMount()
    {
        services.Ui.VerifyAccess();
        if (IsClosing) return;
        ForgetStarSyncs();
        IMountController controller = source is SyntheticFrameSource star
            ? new SimulatedMount(delta =>
            {
                star.MoveStar(delta);
                return Task.CompletedTask;
            }, clock: services.MountClock)
            : services.CreateMount();
        _ = coordinator.ConnectAsync(controller, UsesSimulatedStar, stopTracking: ObservingMode == ObservingMode.Day);
    }

    /// <summary>Stops the motors and disconnects.</summary>
    public void DisconnectMount()
    {
        services.Ui.VerifyAccess();
        ForgetStarSyncs();
        _ = coordinator.DisconnectAsync();
    }

    /// <summary>
    /// Moves the star on screen. Repeat the call every 0.25 seconds while the arrow is held: the mount stops by itself
    /// when the calls stop coming.
    /// </summary>
    /// <param name="direction">The direction on screen; null stops.</param>
    public void Jog(JogDirection? direction)
    {
        services.Ui.VerifyAccess();
        if (IsClosing) return;
        _ = coordinator.Jog(direction);
    }

    /// <summary>Sets the jog speed.</summary>
    /// <param name="rate">1 to 9; other values are brought into range.</param>
    public void SetJogRate(int rate)
    {
        services.Ui.VerifyAccess();
        int clamped = Math.Clamp(rate, SlewRate.Min, SlewRate.Max);
        UpdatePreferences(p => p with { JogRate = clamped });
        _ = coordinator.SetJogRate(clamped);
    }

    /// <summary>Stops all motion and whatever was moving the mount.</summary>
    public void StopMount()
    {
        services.Ui.VerifyAccess();
        _ = coordinator.Stop();
    }

    /// <summary>Learns how each axis moves the star, then recenters.</summary>
    public void CalibrateMount()
    {
        services.Ui.VerifyAccess();
        if (!IsClosing) _ = coordinator.Calibrate();
    }

    /// <summary>Forgets the mount calibration.</summary>
    public void ClearMountCalibration()
    {
        services.Ui.VerifyAccess();
        _ = ChangeMountCalibrationAsync(null, coordinator.ClearCalibration);
    }

    /// <summary>Puts the star back in the middle.</summary>
    public void Recenter()
    {
        services.Ui.VerifyAccess();
        if (!IsClosing) _ = coordinator.Recenter();
    }

    /// <summary>Recenters whenever the star drifts.</summary>
    /// <param name="enabled">Whether to.</param>
    public void SetKeepCentered(bool enabled)
    {
        services.Ui.VerifyAccess();
        _ = coordinator.SetKeepCentered(enabled);
    }

    /// <summary>Reads the axis positions into the log.</summary>
    public void ProbeMount()
    {
        services.Ui.VerifyAccess();
        _ = coordinator.ProbeAsync();
    }

    /// <summary>Changes between night and day. By day the star stands still, so the mount's tracking is turned off.</summary>
    /// <param name="mode">The mode.</param>
    public void SetObservingMode(ObservingMode mode)
    {
        services.Ui.VerifyAccess();
        UpdatePreferences(p => p with { ObservingMode = mode });
        OnPropertyChanged(nameof(ObservingMode));
        _ = coordinator.SetTrackingAsync(mode != ObservingMode.Day); // kept for a reconnect
    }

    /// <summary>
    /// Call when Windows says that the PC goes to sleep: once it sleeps nothing can stop a moving mount. Stops whatever
    /// moves the mount, turns Keep Centered off, and holds up the window for up to 1.5 seconds until the mount has
    /// confirmed, because Windows waits no longer than the call (and 2 seconds at most).
    /// </summary>
    public void PrepareForSleep()
    {
        services.Ui.VerifyAccess();
        if (IsClosing || sleepStop is { IsCompleted: false }) return; // Windows may tell a window twice
        sleepStop = coordinator.StopForSleep();
        if (Mount.IsSimulated) return;
        try { sleepStop.Wait(TimeSpan.FromSeconds(SleepStopSeconds)); } // in real time, like Windows' limit
        catch (AggregateException) { } // the mount may still be moving, and the message says so
    }

    /// <summary>
    /// Call when the window closes or the app exits, and wait for it before letting the process end: once the link is
    /// gone nothing can stop a moving mount. Stops the motors, disconnects, stops the camera, ends a recording and
    /// saves. Afterwards the session changes nothing more. Further calls give the same task.
    /// </summary>
    /// <returns>What did not end cleanly within 5 seconds. Show <see cref="ShutdownProblems.Mount"/> before closing.</returns>
    public Task<ShutdownProblems> ShutdownAsync()
    {
        services.Ui.VerifyAccess();
        if (shutdown is not null) return shutdown;
        var done = new TaskCompletionSource<ShutdownProblems>(TaskCreationOptions.RunContinuationsAsynchronously);
        shutdown = done.Task;
        _ = CloseAsync(done);
        return shutdown;
    }

    /// <summary>The shutdown. Never faults.</summary>
    /// <param name="done">Completed with the result.</param>
    /// <returns>A task that completes when done.</returns>
    private async Task CloseAsync(TaskCompletionSource<ShutdownProblems> done)
    {
        // First, because the motors matter most. Nothing below may keep this from running, so each step fails alone.
        Task<bool> mountStopped = coordinator.DisconnectAsync();
        Attempt(starsCancel.Cancel);
        Attempt(logger.EndSession);
        Attempt(Stop);
        _ = SetRecordingAsync(false); // it cannot throw here; only the files count, not the counter on screen
        Task<bool> recorded = Succeeds(recordingsEnded);
        Task<bool> cameraStopped = Succeeds(sourceCalls);
        Task<bool> saved = saver.FlushAsync();

        using var limit = new CancellationTokenSource();
        Task timeUp = Task.Delay(TimeSpan.FromSeconds(ShutdownSeconds), services.Time, limit.Token);
        await Task.WhenAny(Task.WhenAll(mountStopped, recorded, cameraStopped, saved), timeUp);
        // What stopping the mount may have changed.
        if (!timeUp.IsCompleted) await Task.WhenAny(saved = saver.FlushAsync(), timeUp);
        limit.Cancel();

        ShutdownProblems problems = Unless(mountStopped, ShutdownProblems.Mount) | Unless(cameraStopped, ShutdownProblems.Camera)
            | Unless(recorded, ShutdownProblems.Recording) | Unless(saved, ShutdownProblems.Saving);
        coordinator.OnChange -= MountChanged;
        done.SetResult(problems);

        // Runs a step and ignores its failure.
        static void Attempt(Action step)
        {
            try { step(); }
            catch (Exception e) when (e is not OutOfMemoryException) { } // a failing screen, for example
        }

        // Waits for some work. Returns whether it ended without an error.
        static async Task<bool> Succeeds(Task work)
        {
            try
            {
                await work;
                return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }

        // No problem when the work ended well; otherwise the given problem.
        static ShutdownProblems Unless(Task<bool> ended, ShutdownProblems problem) =>
            ended is { IsCompletedSuccessfully: true, Result: true } ? ShutdownProblems.None : problem;
    }

    /// <summary>The coordinator's state, calibration or log changed. Called on the UI thread, for every log line.</summary>
    private void MountChanged()
    {
        bool wasMoving = !MountIsIdle;
        if (coordinator.State.Connection.Kind == MountConnectionKind.Reconnecting && Mount.Connection.IsConnected) LoseStarSyncs();
        Mount = coordinator.State;
        if (wasMoving && MountIsIdle) ResetEstimate(); // measure only frames taken after the move
        if (!ReferenceEquals(coordinator.Log, MountLog)) UpdateMountLog();
        SaveMountCalibration();
    }

    /// <summary>Shows the log now, or a little later when it was just updated.</summary>
    private void UpdateMountLog()
    {
        if (logUpdateWaiting) return;
        double wait = lastLogUpdate + LogInterval - Elapsed;
        if (wait > 0)
        {
            logUpdateWaiting = true;
            _ = UpdateLaterAsync(TimeSpan.FromSeconds(wait));
            return;
        }
        lastLogUpdate = Elapsed;
        MountLog = coordinator.Log;

        // Shows the log after a delay, unless the session is closing.
        async Task UpdateLaterAsync(TimeSpan delay)
        {
            await Task.Delay(delay, services.Time);
            logUpdateWaiting = false;
            if (IsClosing) return;
            lastLogUpdate = Elapsed;
            MountLog = coordinator.Log;
        }
    }

    /// <summary>Saves a calibration the coordinator has learned, unless it may still hold an older one.</summary>
    private void SaveMountCalibration()
    {
        if (calibrationChanges > 0 || coordinator.Calibration == savedMountCalibration) return;
        MountCalibration? learned = coordinator.Calibration;
        savedMountCalibration = learned;
        UpdateActiveProfile(p => p with { MountCalibration = learned });
    }

    /// <summary>
    /// Changes the calibration in the active profile at once and in the coordinator when it gets to it. Never faults.
    /// </summary>
    /// <param name="calibration">What the calibration will be.</param>
    /// <param name="change">Asks the coordinator for the same change.</param>
    /// <returns>A task that completes when the coordinator has made it.</returns>
    private async Task ChangeMountCalibrationAsync(MountCalibration? calibration, Func<Task> change)
    {
        savedMountCalibration = calibration;
        UpdateActiveProfile(p => p with { MountCalibration = calibration });
        calibrationChanges++;
        bool changed = false;
        try
        {
            await change();
            changed = true;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        calibrationChanges--;
        if (changed) SaveMountCalibration(); // one that finished just before the change
    }

    /// <summary>Recenters before a screw-calibration measurement, when the mount can. Frames taken while it moves are not measured.</summary>
    private void RecenterForScrewStep()
    {
        if (AutoRecenter && !IsClosing && coordinator.CanRecenter) _ = coordinator.Recenter();
    }

    /// <summary>Finds the star in frames taken after this call.</summary>
    /// <returns>Where it is, or null when it was not found in time.</returns>
    internal async Task<StarFix?> MeasureStarAsync()
    {
        if (IsClosing) return null;
        var waiter = (From: framesDequeued + FreshFrames, Done: new TaskCompletionSource<StarFix?>(TaskCreationOptions.RunContinuationsAsynchronously));
        starWaiters.Add(waiter);
        using var limit = new CancellationTokenSource();
        Task timeout = Task.Delay(TimeSpan.FromSeconds(3 + 4 * CameraSettings.ExposureDuration), services.Time, limit.Token);
        Task first = await Task.WhenAny(waiter.Done.Task, timeout);
        limit.Cancel();
        starWaiters.Remove(waiter);
        return first == waiter.Done.Task ? await waiter.Done.Task : null;
    }

    /// <summary>Hands a frame's star position to those waiting for one and to the coordinator.</summary>
    /// <param name="result">The analysis.</param>
    /// <param name="frame">The frame's number.</param>
    private void ReportStar(AnalysisResult result, int frame)
    {
        StarFix? fix = result.StarOffsetFromFrameCenter is { } offset ? new StarFix(offset, result.ImageWidth, result.ImageHeight) : null;
        if (fix is not null)
        {
            foreach (var (from, done) in starWaiters)
                if (frame >= from) done.TrySetResult(fix);
        }
        _ = coordinator.Observe(fix, AutoRecenter && IsCollimating ? CollimatingRecenterBeyond : null);
    }
}
