// windows/CollimationBuddy.App/Services/AppServices.cs
// Purpose:
//   Gives the session what it needs from Windows: folders, sounds, location and pictures.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Reflection;
using CollimationBuddy.Cameras;
using CollimationBuddy.Core;
using CollimationBuddy.ViewModels;

namespace CollimationBuddy.App.Services;

/// <summary>Opens the session with the app's services.</summary>
internal static class AppServices
{
    /// <summary>The app's version.</summary>
    public static string Version { get; } =
        typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Where recordings are saved. A trial data folder keeps everything together, away from the user's documents.</summary>
    public static string RecordingsFolder => Program.HasOwnDataFolder ? Path.Combine(Program.DataFolder, "Recordings")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Collimation Buddy");

    /// <summary>Opens the session. Call on the UI thread.</summary>
    /// <returns>The session, with the camera off.</returns>
    public static Task<ScopeSession> OpenSessionAsync()
    {
        return ScopeSession.CreateAsync(new SessionServices
        {
            Ui = new UiContext(SynchronizationContext.Current!),
            Store = new FileKeyValueStore(Program.DataFolder),
            HistoryDirectory = Path.Combine(Program.DataFolder, "History"),
            RecordingsDirectory = RecordingsFolder,
            AppVersion = Version,
            CreateCamera = () => new PcCameraSource(
                AsiDriver.HasCamera, new ZwoFrameSource(new AsiDriver()), new VideoFrameSource(new WindowsVideoDriver())),
            Feedback = new SoundFeedback(),
            Jpeg = new JpegEncoder(),
            Location = new WindowsLocation(),
        });
    }

    /// <summary>Notes an unexpected error, for a bug report. Never throws.</summary>
    /// <param name="error">The error.</param>
    /// <returns>The file it was noted in, or null when that failed.</returns>
    public static string? NoteCrash(Exception? error)
    {
        try
        {
            Directory.CreateDirectory(Program.DataFolder);
            string file = Path.Combine(Program.DataFolder, "last-error.txt");
            File.WriteAllText(file, $"Collimation Buddy {Version}, {DateTimeOffset.Now:u}{Environment.NewLine}{error}");
            return file;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }
}
