// windows/CollimationBuddy.Core/SessionLog.cs
// Purpose:
//   The collimation history records (port of SessionLog.swift): a logged reading, a session log entry,
//   and SessionLogger, which decides when readings become history.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>One measurement kept in the history. JSON has the Swift shape.</summary>
public sealed record LoggedReading
{
    /// <summary>Creates a reading.</summary>
    /// <param name="mode">The analysis mode.</param>
    /// <param name="error">As shown on screen: 0.095 is 9.5%.</param>
    /// <param name="seeing">The seeing at the time, or null.</param>
    public LoggedReading(AnalysisMode mode, double error, SeeingRating? seeing)
    {
        Mode = mode;
        Error = error;
        Seeing = seeing;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing key can be rejected, as Swift does).</summary>
    [JsonConstructor]
    private LoggedReading() { }

    /// <summary>The analysis mode.</summary>
    [JsonRequired]
    public AnalysisMode Mode { get; init; }

    /// <summary>As shown on screen: 0.095 is 9.5%.</summary>
    [JsonRequired]
    public double Error { get; init; }

    /// <summary>The seeing at the time, or null.</summary>
    public SeeingRating? Seeing { get; init; }
}

/// <summary>
/// One collimation session on a telescope: how far off it was on arrival, and where it ended.
/// Immutable (use <c>with</c>). JSON has the Swift shape: dates are seconds since 2001-01-01 UTC.
/// </summary>
public sealed record SessionLogEntry
{
    /// <summary>Creates an entry.</summary>
    /// <param name="id">The entry id.</param>
    /// <param name="profileID">The telescope profile it belongs to.</param>
    /// <param name="started">When the "before" reading was taken.</param>
    /// <param name="before">The reading on arrival.</param>
    /// <param name="after">The reading when the scope became collimated; null if it never did.</param>
    /// <param name="collimatedAt">When it became collimated, or null.</param>
    /// <param name="hasBeforePicture">Whether a "before" picture is saved.</param>
    /// <param name="hasAfterPicture">Whether an "after" picture is saved.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="before"/> is null.</exception>
    public SessionLogEntry(Guid id, Guid profileID, DateTimeOffset started, LoggedReading before, LoggedReading? after = null,
        DateTimeOffset? collimatedAt = null, bool hasBeforePicture = false, bool hasAfterPicture = false)
    {
        Id = id;
        ProfileID = profileID;
        Started = started;
        Before = before;
        After = after;
        CollimatedAt = collimatedAt;
        HasBeforePicture = hasBeforePicture;
        HasAfterPicture = hasAfterPicture;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing key can be rejected, as Swift does).</summary>
    [JsonConstructor]
    private SessionLogEntry() { }

    /// <summary>The entry id.</summary>
    [JsonRequired]
    public Guid Id { get; init; }

    /// <summary>The telescope profile it belongs to.</summary>
    [JsonRequired]
    [JsonPropertyName("profileID")]
    public Guid ProfileID { get; init; }

    /// <summary>When the "before" reading was taken.</summary>
    [JsonRequired]
    public DateTimeOffset Started { get; init; }

    /// <summary>Backing store of <see cref="Before"/>; never null.</summary>
    private LoggedReading before = new(AnalysisMode.Coarse, 0, null);

    /// <summary>The reading on arrival.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has a null "before").</exception>
    [JsonRequired]
    public LoggedReading Before
    {
        get => before;
        init => before = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>The reading when the scope became collimated; null if it never did.</summary>
    public LoggedReading? After { get; init; }

    /// <summary>When the scope became collimated, or null.</summary>
    public DateTimeOffset? CollimatedAt { get; init; }

    /// <summary>Whether a "before" picture is saved with the entry.</summary>
    [JsonRequired]
    public bool HasBeforePicture { get; init; }

    /// <summary>Whether an "after" picture is saved with the entry.</summary>
    [JsonRequired]
    public bool HasAfterPicture { get; init; }
}

/// <summary>Which kind of <see cref="SessionLogAction"/> this is.</summary>
public enum SessionLogActionKind
{
    /// <summary>The "before" reading was taken: save the new entry.</summary>
    Began,

    /// <summary>The scope became collimated: save the entry with its "after" reading.</summary>
    Collimated,
}

/// <summary>What <see cref="SessionLogger.Observe"/> asks the caller to do (Swift's <c>SessionLogger.Action</c>).</summary>
/// <param name="Kind">Began or collimated.</param>
/// <param name="Entry">The entry to save.</param>
public readonly record struct SessionLogAction(SessionLogActionKind Kind, SessionLogEntry Entry)
{
    /// <summary>Swift's <c>.began(entry)</c>.</summary>
    /// <param name="entry">The new entry.</param>
    /// <returns>The action.</returns>
    public static SessionLogAction Began(SessionLogEntry entry) => new(SessionLogActionKind.Began, entry);

    /// <summary>Swift's <c>.collimated(entry)</c>.</summary>
    /// <param name="entry">The finished entry.</param>
    /// <returns>The action.</returns>
    public static SessionLogAction Collimated(SessionLogEntry entry) => new(SessionLogActionKind.Collimated, entry);
}

/// <summary>
/// Decides when readings become history: the first steady reading of a session is "before", the first
/// reading while the scope is collimated (from then on) is "after". A class standing in for Swift's
/// struct: use <see cref="Clone"/> where Swift would copy.
/// </summary>
public sealed class SessionLogger
{
    /// <summary>Samples an estimate needs to be steady: the same bar screw calibration uses.</summary>
    internal const int SteadySamples = 10;

    /// <summary>Confidence an estimate needs to be steady, 0 to 1.</summary>
    internal const double SteadyConfidence = 0.35;

    /// <summary>The profile of the session in progress, or null.</summary>
    private Guid? profileID;

    /// <summary>The entry begun in this session, or null.</summary>
    private SessionLogEntry? entry;

    /// <summary>True once the session logged its "after" or the user discarded the entry.</summary>
    private bool finished;

    /// <summary>
    /// The scope camera started, or another telescope profile was chosen. Starting again for the profile
    /// already in use keeps the session (the camera can reactivate without having stopped).
    /// </summary>
    /// <param name="profileID">The profile now in use.</param>
    public void StartSession(Guid profileID)
    {
        if (profileID == this.profileID) return;
        this.profileID = profileID;
        entry = null;
        finished = false;
    }

    /// <summary>The user deleted the entry in progress: record nothing more this session.</summary>
    /// <param name="entryID">The deleted entry's id; ignored unless it is the entry in progress.</param>
    public void Discard(Guid entryID)
    {
        if (entry?.Id != entryID) return;
        finished = true;
    }

    /// <summary>Ends the session; nothing is logged until the next <see cref="StartSession"/>.</summary>
    public void EndSession()
    {
        profileID = null;
        entry = null;
        finished = false;
    }

    /// <summary>Feeds one reading.</summary>
    /// <param name="estimate">The current estimate, or null.</param>
    /// <param name="seeing">The current seeing rating, or null.</param>
    /// <param name="isCollimated">Whether the detector calls the scope collimated.</param>
    /// <param name="canLog">Whether logging is allowed right now.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The entries to save, in order: zero, one, or both began and collimated.</returns>
    public IReadOnlyList<SessionLogAction> Observe(RollingEstimator.Estimate? estimate, SeeingRating? seeing, bool isCollimated, bool canLog, DateTimeOffset now)
    {
        var actions = new List<SessionLogAction>();
        if (profileID is not { } profile || !canLog || estimate is null) return actions;
        var reading = new LoggedReading(estimate.Mode, estimate.Error, seeing);
        if (entry is null && !finished && estimate.SampleCount >= SteadySamples && estimate.Confidence >= SteadyConfidence)
        {
            var began = new SessionLogEntry(Guid.NewGuid(), profile, now, reading);
            entry = began;
            actions.Add(SessionLogAction.Began(began));
        }
        if (isCollimated && !finished && entry is { } current)
        {
            var done = current with { After = reading, CollimatedAt = now };
            entry = done;
            finished = true;
            actions.Add(SessionLogAction.Collimated(done));
        }
        return actions;
    }

    /// <summary>A copy that continues independently.</summary>
    /// <returns>The copy.</returns>
    public SessionLogger Clone() => (SessionLogger)MemberwiseClone();
}
