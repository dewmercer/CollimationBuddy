// windows/CollimationBuddy.App/Program.cs
// Purpose:
//   The entry point: allows one running copy per data folder and starts the app.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace CollimationBuddy.App;

/// <summary>Starts the app, or brings the copy that is already running to the front.</summary>
public static class Program
{
    /// <summary>
    /// Where profiles, settings and history are kept. <c>--data-folder PATH</c> chooses another folder, so the app can
    /// be tried without touching the real data.
    /// </summary>
    public static string DataFolder { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CollimationBuddy");

    /// <summary>Whether <see cref="DataFolder"/> was chosen on the command line.</summary>
    public static bool HasOwnDataFolder { get; private set; }

    /// <summary>The entry point; XAML's generated one is turned off.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The exit code, always 0.</returns>
    [STAThread]
    private static Task<int> Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        int option = Array.IndexOf(args, "--data-folder");
        if (option >= 0 && option + 1 < args.Length)
        {
            DataFolder = Path.GetFullPath(args[option + 1]);
            HasOwnDataFolder = true;
        }

        // Two copies would overwrite each other's settings and fight over the mount.
        AppInstance main = AppInstance.FindOrRegisterForKey(KeyFor(DataFolder));
        if (!main.IsCurrent) return HandOverAsync(main);

        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return Task.FromResult(0);
    }

    /// <summary>The name a running copy is found by.</summary>
    /// <param name="folder">Its data folder.</param>
    /// <returns>A short key, the same for every spelling of the folder that differs only in case.</returns>
    private static string KeyFor(string folder) =>
        "CollimationBuddy-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())))[..16];

    /// <summary>Asks the running copy to come to the front.</summary>
    /// <param name="running">The running copy.</param>
    /// <returns>The exit code of this one.</returns>
    private static async Task<int> HandOverAsync(AppInstance running)
    {
        await running.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
        return 0;
    }
}
