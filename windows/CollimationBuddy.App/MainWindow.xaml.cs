// windows/CollimationBuddy.App/MainWindow.xaml.cs
// Purpose:
//   The app's window: its size, icon and title bar.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;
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

    /// <summary>The window's handle.</summary>
    private readonly IntPtr handle;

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

    /// <summary>The scaling of the monitor a window is on.</summary>
    /// <param name="window">The window.</param>
    /// <returns>Dots per inch; 96 at 100%.</returns>
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    /// <summary>Gives a window the keyboard and shows it in front.</summary>
    /// <param name="window">The window.</param>
    /// <returns>False when Windows refused.</returns>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
