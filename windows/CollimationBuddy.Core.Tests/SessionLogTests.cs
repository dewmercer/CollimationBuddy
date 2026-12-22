// windows/CollimationBuddy.Core.Tests/SessionLogTests.cs
// Purpose:
//   Tests for SessionLog.cs: SessionLogger (ported from SessionLoggerTests.swift) and the JSON of
//   LoggedReading and SessionLogEntry, including Swift's numeric date.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for the session logger and the session log JSON.</summary>
public class SessionLogTests
{
    /// <summary>First profile id.</summary>
    private static readonly Guid A = Guid.NewGuid();

    /// <summary>Second profile id.</summary>
    private static readonly Guid B = Guid.NewGuid();

    /// <summary>The first observation time.</summary>
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_000_000);

    /// <summary>Builds an estimate.</summary>
    /// <param name="error">Error metric.</param>
    /// <param name="samples">Sample count.</param>
    /// <param name="confidence">Confidence 0 to 1.</param>
    /// <param name="mode">Mode.</param>
    /// <returns>The estimate.</returns>
    private static RollingEstimator.Estimate Est(double error = 0.095, int samples = 10, double confidence = 0.5, AnalysisMode mode = AnalysisMode.Coarse) =>
        new(mode, new Point2(0, 0), error, 80, confidence, samples);

    /// <summary>A logger with a session started.</summary>
    /// <param name="profile">The profile id.</param>
    /// <returns>The logger.</returns>
    private static SessionLogger Started(Guid profile)
    {
        var logger = new SessionLogger();
        logger.StartSession(profile);
        return logger;
    }

    /// <summary>Observes with the common defaults.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="estimate">The estimate.</param>
    /// <param name="seeing">The seeing.</param>
    /// <param name="collimated">Whether collimated.</param>
    /// <param name="canLog">Whether logging is allowed.</param>
    /// <param name="now">The time.</param>
    /// <returns>The actions.</returns>
    private static IReadOnlyList<SessionLogAction> Observe(SessionLogger logger, RollingEstimator.Estimate? estimate, SeeingRating? seeing = null,
        bool collimated = false, bool canLog = true, DateTimeOffset? now = null) =>
        logger.Observe(estimate, seeing, collimated, canLog, now ?? T0);

    /// <summary>No entry without a steady reading.</summary>
    [Fact]
    public void Observe_NoEntryWithoutSteadyReading()
    {
        var logger = Started(A);
        Assert.Empty(Observe(logger, Est(samples: 9), SeeingRating.Fair));
        Assert.Empty(Observe(logger, Est(confidence: 0.3), SeeingRating.Fair));
        Assert.Empty(Observe(logger, null));
    }

    /// <summary>The first steady reading begins the entry, once.</summary>
    [Fact]
    public void Observe_BeginsOnceOnFirstSteadyReading()
    {
        var logger = Started(A);
        var actions = Observe(logger, Est(), SeeingRating.Fair);
        var began = Assert.Single(actions);
        Assert.Equal(SessionLogActionKind.Began, began.Kind);
        Assert.Equal(new LoggedReading(AnalysisMode.Coarse, 0.095, SeeingRating.Fair), began.Entry.Before);
        Assert.Equal(A, began.Entry.ProfileID);
        Assert.Equal(T0, began.Entry.Started);
        Assert.Null(began.Entry.After);
        Assert.Empty(Observe(logger, Est(), SeeingRating.Fair));
    }

    /// <summary>Nothing is logged when logging is not allowed.</summary>
    [Fact]
    public void Observe_SkipsWhenCannotLog()
    {
        var logger = Started(A);
        Assert.Empty(Observe(logger, Est(), canLog: false));
        Assert.Equal(SessionLogActionKind.Began, Assert.Single(Observe(logger, Est())).Kind);
    }

    /// <summary>The collimated action comes once, after the entry began.</summary>
    [Fact]
    public void Observe_CollimatedOnlyOnceAfterBegin()
    {
        var logger = Started(A);
        Assert.Empty(Observe(logger, Est(samples: 3), collimated: true));
        var began = Assert.Single(Observe(logger, Est())).Entry;
        var t1 = T0.AddSeconds(600);
        var done = Assert.Single(Observe(logger, Est(0.008), SeeingRating.Good, true, now: t1));
        Assert.Equal(SessionLogActionKind.Collimated, done.Kind);
        Assert.Equal(began.Id, done.Entry.Id);
        Assert.Equal(began.Before, done.Entry.Before);
        Assert.Equal(new LoggedReading(AnalysisMode.Coarse, 0.008, SeeingRating.Good), done.Entry.After);
        Assert.Equal(t1, done.Entry.CollimatedAt);
        Assert.Empty(Observe(logger, Est(0.005), SeeingRating.Good, true, now: t1));
    }

    /// <summary>Steady and collimated in one frame gives both actions.</summary>
    [Fact]
    public void Observe_SteadyAndCollimatedInOneFrame()
    {
        var logger = Started(A);
        var actions = Observe(logger, Est(0.004), collimated: true);
        Assert.Equal(2, actions.Count);
        Assert.Equal(SessionLogActionKind.Began, actions[0].Kind);
        Assert.Equal(SessionLogActionKind.Collimated, actions[1].Kind);
        Assert.Equal(actions[0].Entry.Id, actions[1].Entry.Id);
        Assert.Equal(0.004, actions[1].Entry.After!.Error);
    }

    /// <summary>A different profile starts a new session.</summary>
    [Fact]
    public void StartSession_NewProfile_StartsNewSession()
    {
        var logger = Started(A);
        Observe(logger, Est());
        logger.StartSession(B);
        Assert.Empty(Observe(logger, Est(samples: 2), collimated: true));
        Assert.Equal(B, Assert.Single(Observe(logger, Est())).Entry.ProfileID);
    }

    /// <summary>Starting again for the same profile keeps the session.</summary>
    [Fact]
    public void StartSession_SameProfile_KeepsTheSession()
    {
        var logger = Started(A);
        var began = Assert.Single(Observe(logger, Est())).Entry;
        logger.StartSession(A);
        Assert.Empty(Observe(logger, Est(0.03)));
        var done = Assert.Single(Observe(logger, Est(0.005), collimated: true));
        Assert.Equal(began.Id, done.Entry.Id);
        Assert.Equal(0.095, done.Entry.Before.Error);
    }

    /// <summary>An entry already collimated by the detector records "after" once steady.</summary>
    [Fact]
    public void Observe_AlreadyCollimatedWhenSteady_RecordsAfter()
    {
        var logger = Started(A);
        Assert.Empty(Observe(logger, Est(samples: 6), collimated: true));
        Assert.Equal(2, Observe(logger, Est(0.004), collimated: true).Count);
    }

    /// <summary>A discarded entry is not logged again.</summary>
    [Fact]
    public void Discard_StopsFurtherLogging()
    {
        var logger = Started(A);
        var began = Assert.Single(Observe(logger, Est())).Entry;
        logger.Discard(began.Id);
        Assert.Empty(Observe(logger, Est(), collimated: true));
    }

    /// <summary>Discarding some other id changes nothing.</summary>
    [Fact]
    public void Discard_OtherId_IsIgnored()
    {
        var logger = Started(A);
        Assert.Single(Observe(logger, Est()));
        logger.Discard(Guid.NewGuid());
        Assert.Single(Observe(logger, Est(0.004), collimated: true));
    }

    /// <summary>Nothing is logged after the session ended, or before one started.</summary>
    [Fact]
    public void Observe_NothingAfterEndSessionOrBeforeStart()
    {
        var logger = Started(A);
        logger.EndSession();
        Assert.Empty(Observe(logger, Est(), collimated: true));
        Assert.Empty(Observe(new SessionLogger(), Est(), collimated: true));
    }

    /// <summary>A clone carries on independently.</summary>
    [Fact]
    public void Clone_IsIndependent()
    {
        var logger = Started(A);
        var copy = logger.Clone();
        Assert.Single(Observe(logger, Est()));
        Assert.Single(Observe(copy, Est()));
    }

    /// <summary>The entry JSON has Swift's keys, numeric date and uppercase ids; null optionals are omitted.</summary>
    [Fact]
    public void Json_HasSwiftShape()
    {
        var id = Guid.Parse("aaaaaaaa-2222-3333-4444-555555555555");
        var e = new SessionLogEntry(id, Guid.Parse("11111111-2222-3333-4444-555555555555"), SwiftDateJsonConverter.ReferenceDate.AddSeconds(800000000.25),
            new LoggedReading(AnalysisMode.Coarse, 0.05, SeeingRating.Fair), new LoggedReading(AnalysisMode.Fine, 0.007, null),
            SwiftDateJsonConverter.ReferenceDate.AddSeconds(800000600.25), true, false);
        var json = JsonSerializer.Serialize(e, SwiftJson.Options);
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        Assert.Equal("AAAAAAAA-2222-3333-4444-555555555555", r.GetProperty("id").GetString());
        Assert.Equal("11111111-2222-3333-4444-555555555555", r.GetProperty("profileID").GetString());
        Assert.Equal(800000000.25, r.GetProperty("started").GetDouble());
        Assert.Equal(800000600.25, r.GetProperty("collimatedAt").GetDouble());
        Assert.True(r.GetProperty("hasBeforePicture").GetBoolean());
        Assert.False(r.GetProperty("hasAfterPicture").GetBoolean());
        Assert.Equal("fair", r.GetProperty("before").GetProperty("seeing").GetString());
        Assert.False(r.GetProperty("after").TryGetProperty("seeing", out _));
        Assert.Equal(e, JsonSerializer.Deserialize<SessionLogEntry>(json, SwiftJson.Options));
    }

    /// <summary>A Swift-written entry reads with the same instant (checked against a real run).</summary>
    [Fact]
    public void Json_ReadsSwiftEntryWithSameInstant()
    {
        // A history entry as Swift writes it.
        const string swift = "{\"collimatedAt\":800000600.25,\"before\":{\"mode\":\"coarse\",\"error\":0.05,\"seeing\":\"fair\"},\"started\":800000000.25,"
            + "\"id\":\"AAAAAAAA-2222-3333-4444-555555555555\",\"hasAfterPicture\":false,\"profileID\":\"11111111-2222-3333-4444-555555555555\","
            + "\"after\":{\"mode\":\"fine\",\"error\":0.007},\"hasBeforePicture\":true}";
        var e = JsonSerializer.Deserialize<SessionLogEntry>(swift, SwiftJson.Options)!;
        // Swift dates count seconds from 2001-01-01 UTC, which is Unix time 978307200.
        Assert.Equal(978307200.0 + 800000000.25, e.Started.ToUnixTimeMilliseconds() / 1000.0);
        Assert.Equal(e.Started.AddSeconds(600), e.CollimatedAt);
        Assert.True(e.HasBeforePicture);
        Assert.Null(e.After!.Seeing);
    }

    /// <summary>A missing required key (a picture flag) is an error, as in Swift.</summary>
    [Fact]
    public void Json_MissingRequiredKey_Throws()
    {
        // An entry without the flags that say which pictures exist.
        const string noFlags = "{\"before\":{\"mode\":\"coarse\",\"error\":0.05},\"started\":1,\"id\":\"AAAAAAAA-2222-3333-4444-555555555555\","
            + "\"profileID\":\"11111111-2222-3333-4444-555555555555\"}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SessionLogEntry>(noFlags, SwiftJson.Options));
    }
}
