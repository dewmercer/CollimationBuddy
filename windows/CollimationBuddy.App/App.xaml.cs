// windows/CollimationBuddy.App/App.xaml.cs
// Purpose:
//   The application object: opens the window and the session, and ends the session when something breaks.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.App.Services;
using CollimationBuddy.App.Themes;
using CollimationBuddy.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace CollimationBuddy.App;

/// <summary>The application.</summary>
public partial class App : Application
{
    /// <summary>The longest a crash on another thread waits for the session to end, seconds; a little over its own limit.</summary>
    private const double CrashSeconds = 6;

    /// <summary>The only window; null until launched.</summary>
    private MainWindow? window;

    /// <summary>True once an unexpected error is being handled.</summary>
    private bool isFailing;

    /// <summary>Loads the app-wide resources.</summary>
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            e.Handled = true; // the app ends below, after the mount has stopped
            Fail(e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => EndAfterCrash(e.ExceptionObject as Exception);
    }

    /// <inheritdoc/>
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        NightTheme.Install(Resources);
        window = new MainWindow();
        // Raised on another thread when a second copy was started and gave way to this one.
        AppInstance.GetCurrent().Activated += (_, _) => window.DispatcherQueue.TryEnqueue(window.ComeForward);
        window.Activate();
        try { window.Show(await AppServices.OpenSessionAsync()); }
        catch (Exception e) when (e is not OutOfMemoryException) { Fail(e); }
    }

    /// <summary>Ends the app after an unexpected error on the UI thread: first the session, then a message.</summary>
    /// <param name="error">The error.</param>
    private async void Fail(Exception error)
    {
        if (isFailing) return;
        isFailing = true;
        string? file = AppServices.NoteCrash(error);
        try
        {
            if (window is null) Exit(); // or it would run on, unseen
            else
                await window.CloseAfterErrorAsync("Collimation Buddy had a problem and has to close."
                    + (file is null ? "" : $" The details are in {file}."));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Exit(); }
    }

    /// <summary>
    /// An error on another thread: the process ends when this returns, so it waits here while the UI thread stops the
    /// mount. On the UI thread itself nothing more can be done.
    /// </summary>
    /// <param name="error">The error.</param>
    private void EndAfterCrash(Exception? error)
    {
        AppServices.NoteCrash(error);
        if (window is not { } w || w.DispatcherQueue.HasThreadAccess) return;
        using var ended = new ManualResetEventSlim();
        if (w.DispatcherQueue.TryEnqueue(async () =>
            {
                await w.EndSessionAsync();
                ended.Set();
            }))
            ended.Wait(TimeSpan.FromSeconds(CrashSeconds));
    }
}
