// windows/CollimationBuddy.ViewModels/ScopeSession.History.cs
// Purpose:
//   The session's collimation history: what is logged, and reading and deleting it.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using CollimationBuddy.Core;

namespace CollimationBuddy.ViewModels;

/// <content>How far off each telescope was, session by session.</content>
public sealed partial class ScopeSession
{
    /// <summary>JPEG quality of history pictures, 0 to 1.</summary>
    private const double PictureQuality = 0.7;

    /// <summary>The longer side of history pictures, pixels.</summary>
    private const int PictureSize = 480;

    /// <summary>The history on disk; used only through <see cref="saver"/>.</summary>
    private readonly HistoryStore history;

    /// <summary>Decides which readings become history.</summary>
    private readonly SessionLogger logger = new();

    /// <summary>Backs <see cref="HistoryRevision"/>.</summary>
    private int historyRevision;

    /// <summary>Goes up whenever the history on disk has changed, so an open History page reloads.</summary>
    public int HistoryRevision { get => historyRevision; private set => SetProperty(ref historyRevision, value); }

    /// <summary>Reads a telescope's sessions.</summary>
    /// <param name="profileId">The profile.</param>
    /// <returns>The sessions, newest first.</returns>
    public Task<IReadOnlyList<SessionLogEntry>> HistoryAsync(Guid profileId) => saver.RunAsync(() => history.Entries(profileId));

    /// <summary>Reads a session's picture.</summary>
    /// <param name="entryId">The session.</param>
    /// <param name="after">True for the collimated picture, false for the first one.</param>
    /// <returns>The JPEG, or null when there is none.</returns>
    public Task<byte[]?> HistoryPictureAsync(Guid entryId, bool after) => saver.RunAsync(() => history.Picture(entryId, after));

    /// <summary>Deletes a session. If it is the one in progress, it is not logged again.</summary>
    /// <param name="id">The session.</param>
    public void DeleteHistoryEntry(Guid id)
    {
        services.Ui.VerifyAccess();
        logger.Discard(id);
        _ = ChangeHistoryAsync(h => h.Delete(id));
    }

    /// <summary>Logs the current reading when it is the session's first steady or its collimated one.</summary>
    private void LogHistory()
    {
        // A stand-in profile's id is never seen again, so nothing is logged under it.
        bool canLog = !UsesSimulatedStar && calibrator is null && MountIsIdle && canSaveProfiles;
        foreach (SessionLogAction action in logger.Observe(Estimate, Seeing?.Rating, calibrator is null && detector.IsCollimated, canLog, services.Time.GetUtcNow()))
        {
            SessionLogEntry entry = action.Entry;
            bool after = action.Kind == SessionLogActionKind.Collimated;
            LumaImage? image = LatestImage;
            _ = ChangeHistoryAsync(h =>
            {
                if (!h.Save(entry)) services.Ui.Post(ShowHistoryProblem);
                if (image is not null && services.Jpeg.Encode(image, PictureQuality, PictureSize) is { } jpeg) h.SetPicture(jpeg, entry.Id, after);
            });
        }
    }

    /// <summary>Tells the user that a reading could not be written.</summary>
    private void ShowHistoryProblem()
    {
        if (!IsClosing) StatusMessage = "This session could not be saved in History.";
    }

    /// <summary>Changes the history off the UI thread, then announces it. Never faults.</summary>
    /// <param name="change">The change.</param>
    /// <returns>A task that completes when it is announced.</returns>
    private async Task ChangeHistoryAsync(Action<HistoryStore> change)
    {
        try
        {
            await saver.RunAsync(() =>
            {
                change(history);
                return true;
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { } // for example no picture; the reading itself is saved first
        HistoryRevision++;
    }
}
