// windows/CollimationBuddy.ViewModels/Panels/HistoryViewModel.cs
// Purpose:
//   A telescope's collimation sessions: how far off it was on arrival, over time.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using CollimationBuddy.Core;
using CommunityToolkit.Mvvm.Input;

namespace CollimationBuddy.ViewModels.Panels;

/// <summary>A point of the history chart.</summary>
/// <param name="Date">When the session began.</param>
/// <param name="Percent">How far off the telescope was, percent.</param>
public readonly record struct HistoryPoint(DateTimeOffset Date, double Percent);

/// <summary>One session.</summary>
/// <param name="Entry">What was logged.</param>
public sealed record HistoryRow(SessionLogEntry Entry)
{
    /// <summary>The day it began, as the user writes dates.</summary>
    public string Date => Entry.Started.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    /// <summary>The day and time it began.</summary>
    public string DateAndTime => Entry.Started.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>"Coarse 12.3% → 1.1%".</summary>
    public string Readings => Entry.After is { } after ? $"{Before} → {Display.Percent(after.Error)}" : Before;

    /// <summary>How long it took, or "not collimated".</summary>
    public string Status => Entry.CollimatedAt is { } done ? $"✓ {Display.Minutes((done - Entry.Started).TotalSeconds)}" : "not collimated";

    /// <summary>The first reading.</summary>
    public string Before => TextOf(Entry.Before);

    /// <summary>The collimated reading, or null.</summary>
    public string? After => Entry.After is { } after ? TextOf(after) : null;

    /// <summary>The seeing at the first reading, or null.</summary>
    public string? Seeing => SeeingOf(Entry.Before);

    /// <summary>The seeing at the collimated reading, or null.</summary>
    public string? SeeingAfter => Entry.After is { } after ? SeeingOf(after) : null;

    /// <summary>A mode's name.</summary>
    /// <param name="mode">The mode.</param>
    /// <returns>"Coarse" or "Fine".</returns>
    internal static string TitleOf(AnalysisMode mode) => mode == AnalysisMode.Coarse ? "Coarse" : "Fine";

    /// <summary>A reading's text.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns>"Coarse 12.3%".</returns>
    private static string TextOf(LoggedReading reading) => $"{TitleOf(reading.Mode)} {Display.Percent(reading.Error)}";

    /// <summary>A reading's seeing.</summary>
    /// <param name="reading">The reading.</param>
    /// <returns>"Seeing fair", or null.</returns>
    private static string? SeeingOf(LoggedReading reading) => reading.Seeing is { } s ? $"Seeing {s.Title().ToLowerInvariant()}" : null;
}

/// <summary>The history of the telescope in use.</summary>
public sealed class HistoryViewModel : PanelViewModel
{
    /// <summary>The chart's title.</summary>
    public const string ChartTitle = "Error on Arrival (Coarse)";

    /// <summary>Goes up with every load, so that a late answer to an older one is dropped.</summary>
    private int loads;

    /// <summary>Creates the page and loads it.</summary>
    /// <param name="session">The session.</param>
    public HistoryViewModel(ScopeSession session)
        : base(session, nameof(ScopeSession.HistoryRevision), nameof(ScopeSession.ActiveProfileId), nameof(ScopeSession.Profiles))
    {
        DeleteCommand = Add(new RelayCommand<HistoryRow>(row => { if (row is not null) session.DeleteHistoryEntry(row.Entry.Id); }));
        _ = LoadAsync();
    }

    /// <summary>The telescope.</summary>
    public string ProfileName => Session.Profiles.FirstOrDefault(p => p.Id == Session.ActiveProfileId)?.Name ?? "";

    /// <summary>The sessions, newest first.</summary>
    public IReadOnlyList<HistoryRow> Rows { get; private set; } = Array.Empty<HistoryRow>();

    /// <summary>The chart, oldest first; empty when there is too little to draw.</summary>
    public IReadOnlyList<HistoryPoint> Chart { get; private set; } = Array.Empty<HistoryPoint>();

    /// <summary>Shown when there are no sessions or they cannot be read; null otherwise and while loading.</summary>
    public string? Message { get; private set; }

    /// <summary>Deletes a session.</summary>
    public IRelayCommand<HistoryRow> DeleteCommand { get; }

    /// <summary>A session's picture.</summary>
    /// <param name="row">The session.</param>
    /// <param name="after">True for the collimated picture, false for the first.</param>
    /// <returns>The JPEG, or null when there is none or it cannot be read.</returns>
    public async Task<byte[]?> PictureAsync(HistoryRow row, bool after)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!(after ? row.Entry.HasAfterPicture : row.Entry.HasBeforePicture)) return null;
        try { return await Session.HistoryPictureAsync(row.Entry.Id, after); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>The chart's points: Coarse only, as Fine measures something else.</summary>
    /// <param name="entries">The sessions, in any order.</param>
    /// <returns>The points, oldest first; empty when fewer than two.</returns>
    internal static IReadOnlyList<HistoryPoint> ChartOf(IEnumerable<SessionLogEntry> entries)
    {
        HistoryPoint[] points = entries.Where(e => e.Before.Mode == AnalysisMode.Coarse && double.IsFinite(e.Before.Error))
            .OrderBy(e => e.Started).Select(e => new HistoryPoint(e.Started, e.Before.Error * 100)).ToArray();
        return points.Length >= 2 ? points : Array.Empty<HistoryPoint>();
    }

    /// <inheritdoc/>
    private protected override void OnSessionChanged(string property)
    {
        if (property == nameof(ScopeSession.ActiveProfileId))
        {
            Rows = Array.Empty<HistoryRow>(); // another telescope's sessions
            Chart = Array.Empty<HistoryPoint>();
            Message = null;
        }
        if (property != nameof(ScopeSession.Profiles)) _ = LoadAsync();
    }

    /// <summary>Reads the sessions and shows them. Never faults.</summary>
    /// <returns>A task that completes when they are shown.</returns>
    private async Task LoadAsync()
    {
        int load = ++loads;
        IReadOnlyList<SessionLogEntry>? entries = null;
        try { entries = await Session.HistoryAsync(Session.ActiveProfileId); }
        catch (Exception e) when (e is not OutOfMemoryException) { } // said below; rows already shown stay
        if (load != loads || IsDisposed) return;
        if (entries is not null)
        {
            Rows = entries.Select(e => new HistoryRow(e)).ToArray();
            Chart = ChartOf(entries);
        }
        Message = entries is null ? "Couldn't load the history."
            : entries.Count == 0 ? "No sessions yet. Each time you collimate this telescope, the app records how far off it was when you started."
            : null;
        Refresh();
    }
}
