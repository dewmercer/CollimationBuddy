// windows/CollimationBuddy.App/MainWindow.xaml.cs
// Purpose:
//   The app's window: its size and icon, and ending the session before it closes.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
using CollimationBuddy.App.Services;
using CollimationBuddy.App.Themes;
using CollimationBuddy.App.Views;
using CollimationBuddy.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace CollimationBuddy.App;

/// <summary>The app's window.</summary>
public sealed partial class MainWindow : Window
{
    /// <summary>The smallest width, in units of 1/96 inch.</summary>
    private const int MinimumWidth = 720;

    /// <summary>The smallest height, in units of 1/96 inch.</summary>
    private const int MinimumHeight = 480;

    /// <summary>Windows' setting for the color of a window's edge.</summary>
    private const uint BorderColor = 34;

    /// <summary>The window's handle.</summary>
    private readonly IntPtr handle;

    /// <summary>Holds a sign-out until the session has ended.</summary>
    private readonly SystemEvents systemEvents;

    /// <summary>Keeps the display on.</summary>
    private readonly DisplayAwake awake = new();

    /// <summary>Ends the session; null until there is one.</summary>
    private ClosingGuard? guard;

    /// <summary>Stops the mount before the PC sleeps; null until there is a session.</summary>
    private Action? prepareForSleep;

    /// <summary>True when the session has ended and the window may go.</summary>
    private bool mayClose;

    /// <summary>Creates the window, not shown yet.</summary>
    public MainWindow()
    {
        InitializeComponent();
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "CollimationBuddy.ico"));
        double scale = GetDpiForWindow(handle) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1200 * scale), (int)(800 * scale)));
        SetMinimumSize(scale);
        Root.Loaded += (_, _) => Root.XamlRoot.Changed += (root, _) => SetMinimumSize(root.RasterizationScale);
        NightTheme.Changed += ApplyTheme;
        ApplyTheme();
        AppWindow.Closing += (_, e) =>
        {
            if (mayClose || guard is null) return;
            e.Cancel = true;
            CloseSafely(quietly: false);
        };
        VisibilityChanged += (_, e) => awake.Set(e.Visible && guard is not null);
        systemEvents = new SystemEvents(handle, needsTime: () =>
        {
            if (mayClose || guard is null) return false;
            CloseSafely(quietly: true);
            return true;
        }, sleeping: () => prepareForSleep?.Invoke());
    }

    /// <summary>Shows the session and starts it.</summary>
    /// <param name="session">The session.</param>
    internal void Show(ScopeSession session)
    {
        prepareForSleep = session.PrepareForSleep;
        guard = new ClosingGuard(session.ShutdownAsync, text => Dialogs.TellAsync("Before You Go", text, Root));
        NightTheme.Set(session.ObservingMode == Core.ObservingMode.Night);
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ScopeSession.ObservingMode)) NightTheme.Set(session.ObservingMode == Core.ObservingMode.Night);
        };
        Root.Children.Clear();
        var page = new SessionPage(session);
        Root.Children.Add(page);
        // Without the focus the window does not hear that a key or button went up.
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) page.EndJog(); };
        session.Activate();
        awake.Set(Visible);
    }

    /// <summary>Shows the current theme everywhere, also in the parts of the window that Windows draws.</summary>
    private void ApplyTheme()
    {
        Root.RequestedTheme = NightTheme.Current;
        AppWindowTitleBar bar = AppWindow.TitleBar;
        Windows.UI.Color back = NightTheme.Now(new Rgba(0, 0, 0)), text = NightTheme.Now(new Rgba(255, 255, 255)),
            faint = NightTheme.Now(new Rgba(150, 150, 150)), hover = NightTheme.Now(new Rgba(60, 60, 60));
        bar.BackgroundColor = bar.InactiveBackgroundColor = bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = back;
        bar.ForegroundColor = bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = text;
        bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = faint;
        bar.ButtonHoverBackgroundColor = bar.ButtonPressedBackgroundColor = hover;
        uint edge = (uint)(hover.R | hover.G << 8 | hover.B << 16);
        _ = DwmSetWindowAttribute(handle, BorderColor, ref edge, sizeof(uint)); // Windows 11 only
    }

    /// <summary>Ends the session without a word.</summary>
    /// <returns>A task that completes when it has ended; it never faults.</returns>
    internal Task EndSessionAsync() => guard?.CloseAsync(quietly: true) ?? Task.CompletedTask;

    /// <summary>Ends the session, tells the user what happened and closes.</summary>
    /// <param name="message">What happened.</param>
    /// <returns>A task that completes when the window has closed.</returns>
    internal async Task CloseAfterErrorAsync(string message)
    {
        if (guard is not null) await guard.CloseAsync();
        try { await Dialogs.TellAsync("Collimation Buddy", message, Root); }
        finally { CloseNow(); }
    }

    /// <summary>Ends the session, then closes. Never throws.</summary>
    /// <param name="quietly">Whether to show no message.</param>
    private async void CloseSafely(bool quietly)
    {
        if (guard is not null) await guard.CloseAsync(quietly);
        CloseNow();
    }

    /// <summary>Closes the window, which ends the app.</summary>
    private void CloseNow()
    {
        if (mayClose) return;
        mayClose = true;
        awake.Set(false);
        Close();
    }

    /// <summary>Shows the window in front of the others, restored if it was minimized.</summary>
    public void ComeForward()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SetForegroundWindow(handle);
    }

    /// <summary>Applies the smallest size, which Windows counts in the monitor's own pixels.</summary>
    /// <param name="scale">The monitor's scaling; 1.5 for 150%.</param>
    private void SetMinimumSize(double scale)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        presenter.PreferredMinimumWidth = (int)(MinimumWidth * scale);
        presenter.PreferredMinimumHeight = (int)(MinimumHeight * scale);
    }

    /// <summary>Changes how Windows draws a window's frame.</summary>
    /// <param name="window">The window.</param>
    /// <param name="attribute">Which setting.</param>
    /// <param name="value">Its value.</param>
    /// <param name="size">The size of the value in bytes.</param>
    /// <returns>0 when done; an error on a Windows without the setting.</returns>
    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref uint value, int size);

    /// <summary>The scaling of the monitor a window is on.</summary>
    /// <param name="window">The window.</param>
    /// <returns>Dots per inch; 96 at 100%.</returns>
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetDpiForWindow(IntPtr window);

    /// <summary>Gives a window the keyboard and shows it in front.</summary>
    /// <param name="window">The window.</param>
    /// <returns>False when Windows refused.</returns>
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
