// windows/CollimationBuddy.App/App.xaml.cs
// Purpose:
//   The application object: opens the window and brings it forward when a second copy is started.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace CollimationBuddy.App;

/// <summary>The application.</summary>
public partial class App : Application
{
    /// <summary>The only window; null until launched.</summary>
    private MainWindow? window;

    /// <summary>Loads the app-wide resources.</summary>
    public App() => InitializeComponent();

    /// <inheritdoc/>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        // Raised on another thread when a second copy was started and gave way to this one.
        AppInstance.GetCurrent().Activated += (_, _) => window.DispatcherQueue.TryEnqueue(window.ComeForward);
        window.Activate();
    }
}
