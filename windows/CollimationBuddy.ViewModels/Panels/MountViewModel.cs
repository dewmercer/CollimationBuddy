// windows/CollimationBuddy.ViewModels/Panels/MountViewModel.cs
// Purpose:
//   The mount panel: connecting, moving, centering and the protocol log.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>The mount panel and the arrows over the picture.</summary>
public sealed class MountViewModel : PanelViewModel
{
    /// <summary>Explains the centering switches.</summary>
    public const string CenteringText = "Recenter While Collimating puts the star back in the middle before each screw-calibration measurement and whenever it wanders off center while you adjust the screws (an off-center star shows coma that skews the reading). Calibrating moves each axis briefly and watches the star, so start with the star in view. Recalibrate after changing zoom a lot, the lens, or how the camera sits on the telescope.";

    /// <summary>Explains the star guide's button.</summary>
    public const string StarsText = "Suggests bright stars that are up now and, once the mount is synced on one, slews to them.";

    /// <summary>How often a held arrow repeats. The mount stops by itself when the repeats stop coming.</summary>
    private static readonly TimeSpan JogRepeat = TimeSpan.FromMilliseconds(250);

    /// <summary>The most log lines shown.</summary>
    private const int LogLength = 60;

    /// <summary>The held arrow, or null.</summary>
    private CancellationTokenSource? held;

    /// <summary>Backs <see cref="LogLines"/>.</summary>
    private IReadOnlyList<MountLogEntry> logLines = Array.Empty<MountLogEntry>();

    /// <summary>Creates the panel.</summary>
    /// <param name="session">The session.</param>
    public MountViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.Mount), nameof(ScopeSession.MountLog), nameof(ScopeSession.UsesSimulatedStar), nameof(ScopeSession.AutoRecenter))
    {
        Jogging = session.Jog;
        ConnectCommand = Command(session.ConnectMount, () => Mount.Connection.Kind is MountConnectionKind.Disconnected or MountConnectionKind.Failed);
        DisconnectCommand = Command(session.DisconnectMount, () => Mount.Connection.Kind is MountConnectionKind.Connected or MountConnectionKind.Reconnecting);
        StopCommand = Command(session.StopMount);
        CalibrateCommand = Command(session.CalibrateMount, () => IsConnected && !IsBusy);
        RecenterCommand = Command(session.Recenter, () => IsConnected && !IsBusy && IsCalibrated);
        RecenterOrStopCommand = Command(() => { if (IsRecentering) session.StopMount(); else session.Recenter(); }, () => IsConnected && IsCalibrated);
        ClearCalibrationCommand = Command(session.ClearMountCalibration, () => IsConnected && IsCalibrated && !IsBusy);
        ProbeCommand = Command(session.ProbeMount, () => IsConnected);
    }

    /// <summary>The connection.</summary>
    public string ConnectionTitle => TitleOf(Mount);

    /// <summary>The motors' versions or what went wrong, or null.</summary>
    public string? ConnectionDetail => DetailOf(Mount);

    /// <summary>How to connect.</summary>
    public string ConnectionHint => Mount.IsSimulated || Session.UsesSimulatedStar
        ? "The simulated mount moves the simulated star."
        : "Join this PC to the SkyPortal WiFi (Direct mode). SkyPortal accepts one device.";

    /// <summary>True when the mount can be moved.</summary>
    public bool IsConnected => Mount.Connection.IsConnected;

    /// <summary>True while a connection is being made.</summary>
    public bool IsConnecting => Mount.Connection.Kind is MountConnectionKind.Connecting or MountConnectionKind.Reconnecting;

    /// <summary>The disconnect button: "Cancel" while reconnecting.</summary>
    public string DisconnectTitle => Mount.Connection.Kind == MountConnectionKind.Reconnecting ? "Cancel" : "Disconnect";

    /// <summary>The mount's last message, or null.</summary>
    public string? Message => Mount.Message;

    /// <summary>True while anything moves the mount.</summary>
    public bool IsMoving => Mount.Activity.Kind != MountActivityKind.Idle;

    /// <summary>True while an arrow moves the mount. Shown beside the arrows' title, so that they stay in place.</summary>
    public bool IsJogging => Mount.Activity.Kind == MountActivityKind.Jogging;

    /// <summary>True while the app itself moves the mount: calibrating, recentering, searching or slewing.</summary>
    public bool IsAutomating => IsMoving && !IsJogging;

    /// <summary>What the mount is doing; empty when idle.</summary>
    public string Activity => TextOf(Mount.Activity);

    /// <summary>Whether the app knows how the axes move the star.</summary>
    public bool IsCalibrated => Mount.IsCalibrated;

    /// <summary>The calibrate button's title.</summary>
    public string CalibrateTitle => IsCalibrated ? "Recalibrate Mount" : "Calibrate Mount";

    /// <summary>What the arrows do.</summary>
    public string MoveHint => IsCalibrated
        ? "Hold an arrow to move the star that way on screen."
        : "Before the mount is calibrated, left/right drive azimuth and up/down drive altitude.";

    /// <summary>The arrows' speed, 1 to 9.</summary>
    public int JogRate
    {
        get => Mount.JogRate;
        set { if (value != Mount.JogRate) Session.SetJogRate(value); }
    }

    /// <summary>Whether the star is recentered whenever it drifts. Needs the calibration.</summary>
    public bool KeepCentered
    {
        get => Mount.KeepCentered;
        set { if (value != Mount.KeepCentered) Session.SetKeepCentered(value); }
    }

    /// <summary>Whether the star is recentered while collimating. Needs the calibration.</summary>
    public bool AutoRecenter
    {
        get => Session.AutoRecenter;
        set => Session.SetAutoRecenter(value);
    }

    /// <summary>The title of the button over the picture.</summary>
    public string RecenterOrStopTitle => IsRecentering ? "Stop" : "Recenter";

    /// <summary>"12 messages".</summary>
    public string LogTitle => $"{Session.MountLog.Count} messages";

    /// <summary>The newest log lines, newest first; show each with <see cref="Display.LogLine"/>.</summary>
    public IReadOnlyList<MountLogEntry> LogLines => Keep(ref logLines, Session.MountLog.TakeLast(LogLength).Reverse());

    /// <summary>Connects.</summary>
    public IRelayCommand ConnectCommand { get; }

    /// <summary>Disconnects, or gives up reconnecting.</summary>
    public IRelayCommand DisconnectCommand { get; }

    /// <summary>Stops all motion; always on.</summary>
    public IRelayCommand StopCommand { get; }

    /// <summary>Learns how the axes move the star.</summary>
    public IRelayCommand CalibrateCommand { get; }

    /// <summary>Puts the star in the middle.</summary>
    public IRelayCommand RecenterCommand { get; }

    /// <summary>Puts the star in the middle, or stops doing so.</summary>
    public IRelayCommand RecenterOrStopCommand { get; }

    /// <summary>Forgets the calibration.</summary>
    public IRelayCommand ClearCalibrationCommand { get; }

    /// <summary>Reads the positions into the log.</summary>
    public IRelayCommand ProbeCommand { get; }

    /// <summary>Sends a jog; tests listen in.</summary>
    internal Action<JogDirection?> Jogging { get; set; }

    /// <summary>The mount's state.</summary>
    private MountState Mount => Session.Mount;

    /// <summary>True while the mount moves by itself.</summary>
    private bool IsBusy => IsRecentering || Mount.Activity.Kind == MountActivityKind.Calibrating;

    /// <summary>True while the mount brings the star to the middle or goes to one.</summary>
    private bool IsRecentering => Mount.Activity.Kind is MountActivityKind.Recentering or MountActivityKind.Searching or MountActivityKind.Slewing;

    /// <summary>An arrow is pressed: moves the star until <see cref="EndJog"/>. Another arrow takes its place.</summary>
    /// <param name="direction">The arrow.</param>
    public void BeginJog(JogDirection direction)
    {
        if (IsDisposed) return;
        held?.Cancel();
        held = new CancellationTokenSource();
        _ = RepeatAsync(direction, held.Token);
    }

    /// <summary>The arrow is released, or its release was lost (the window lost focus). Does nothing when none is held.</summary>
    public void EndJog()
    {
        if (held is null) return;
        held.Cancel();
        held = null;
        Jogging(null);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        EndJog();
        base.Dispose();
    }

    /// <summary>The connection's title.</summary>
    /// <param name="mount">The state.</param>
    /// <returns>The text.</returns>
    internal static string TitleOf(MountState mount) => mount.Connection.Kind switch
    {
        MountConnectionKind.Connecting => "Connecting…",
        MountConnectionKind.Reconnecting => "Reconnecting…",
        MountConnectionKind.Connected => mount.IsSimulated ? "Simulated mount" : "SkyPortal connected",
        MountConnectionKind.Failed => "Connection failed",
        _ => "Not connected",
    };

    /// <summary>The connection's detail.</summary>
    /// <param name="mount">The state.</param>
    /// <returns>The text, or null.</returns>
    internal static string? DetailOf(MountState mount) => mount.Connection.Kind switch
    {
        MountConnectionKind.Connected => mount.IsSimulated ? null : $"Motors {mount.Connection.Text}",
        MountConnectionKind.Failed or MountConnectionKind.Reconnecting => mount.Connection.Text,
        _ => null,
    };

    /// <summary>What an activity is called.</summary>
    /// <param name="activity">The activity.</param>
    /// <returns>The text; empty when idle.</returns>
    internal static string TextOf(MountActivity activity) => activity.Kind switch
    {
        MountActivityKind.Jogging => "Moving…",
        MountActivityKind.Calibrating => $"Calibrating: {activity.Text}",
        MountActivityKind.Recentering => $"Recentering (move {activity.Number})…",
        MountActivityKind.Searching => $"Searching for the star ({activity.Number} of {activity.Of})…",
        MountActivityKind.Slewing => $"Going to {activity.Text}…",
        _ => "",
    };

    /// <summary>Repeats a jog until cancelled. Never faults.</summary>
    /// <param name="direction">The arrow.</param>
    /// <param name="token">Ends it.</param>
    /// <returns>A task that completes when it has ended.</returns>
    private async Task RepeatAsync(JogDirection direction, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                Jogging(direction);
                await Task.Delay(JogRepeat, Session.Time, token);
            }
        }
        catch (OperationCanceledException) { }
    }
}
