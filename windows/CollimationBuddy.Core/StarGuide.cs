// windows/CollimationBuddy.Core/StarGuide.cs
// Purpose:
//   The star guide (port of StarGuide.swift): StarSuggestion, StarFinder, SyncPoint, PointingModel
//   (the sky-to-motor link learned from synced stars) and StarGuideState (what the guide shows).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>A star worth collimating on now, with where it is. Immutable (use <c>with</c>); JSON has the Swift shape.</summary>
public sealed record StarSuggestion
{
    /// <summary>Backing store of <see cref="Name"/>; never null.</summary>
    private string name = "";

    /// <summary>Backing store of <see cref="Constellation"/>; never null.</summary>
    private string constellation = "";

    /// <summary>Creates a suggestion.</summary>
    /// <param name="name">Star name.</param>
    /// <param name="constellation">Constellation name.</param>
    /// <param name="magnitude">Visual magnitude.</param>
    /// <param name="position">Where the star is now.</param>
    /// <param name="note">Shown with the suggestion; null for none.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="name"/> or <paramref name="constellation"/> is null.</exception>
    public StarSuggestion(string name, string constellation, double magnitude, Horizontal position, string? note = null)
    {
        Name = name;
        Constellation = constellation;
        Magnitude = magnitude;
        Position = position;
        Note = note;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing key can be rejected, as Swift does).</summary>
    [JsonConstructor]
    private StarSuggestion() { }

    /// <summary>Star name.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string Name
    {
        get => name;
        init => name = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Constellation name.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string Constellation
    {
        get => constellation;
        init => constellation = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Visual magnitude.</summary>
    [JsonRequired]
    public double Magnitude { get; init; }

    /// <summary>Where the star is now.</summary>
    [JsonRequired]
    public Horizontal Position { get; init; }

    /// <summary>Shown with the suggestion; null for none.</summary>
    public string? Note { get; init; }

    /// <summary>Identity: the name.</summary>
    [JsonIgnore]
    public string Id => Name;
}

/// <summary>Chooses stars to collimate on.</summary>
public static class StarFinder
{
    /// <summary>Default lowest altitude, degrees (below it the air is unsteady).</summary>
    public const double DefaultMinAltitude = 20.0;

    /// <summary>Default highest altitude, degrees (near the zenith an alt-az mount cannot track).</summary>
    public const double DefaultMaxAltitude = 70.0;

    /// <summary>Bright stars between the altitudes, best first: higher (steadier air) and not too faint.</summary>
    /// <param name="date">The instant.</param>
    /// <param name="location">The observer. A latitude or longitude that is NaN or infinite gives an empty list (Swift would list stars at an altitude of 90 degrees with NaN azimuths).</param>
    /// <param name="minAltitude">Lowest altitude to list, degrees; NaN gives an empty list.</param>
    /// <param name="maxAltitude">Highest altitude to list, degrees; NaN, or a value below <paramref name="minAltitude"/>, gives an empty list.</param>
    /// <param name="limit">The most to return. Swift traps on a negative limit; here a limit of 0 or less gives an empty list.</param>
    /// <param name="catalog">The stars to choose from; null means <see cref="BrightStars.All"/>.</param>
    /// <returns>Up to <paramref name="limit"/> suggestions, best first; empty when nothing qualifies.</returns>
    public static IReadOnlyList<StarSuggestion> Suggestions(
        DateTimeOffset date, GeoLocation location,
        double minAltitude = DefaultMinAltitude, double maxAltitude = DefaultMaxAltitude,
        int limit = 12, IEnumerable<CatalogStar>? catalog = null)
    {
        // Swift would compute NaN positions here and, through its clamp, list stars at 90 degrees; nothing is better than that.
        if (limit <= 0 || !double.IsFinite(location.Latitude) || !double.IsFinite(location.Longitude)) return Array.Empty<StarSuggestion>();
        var candidates = new List<(StarSuggestion Suggestion, double Score)>();
        foreach (var star in catalog ?? BrightStars.All)
        {
            var p = SkyMath.ApparentPosition(star.Ra, star.Dec, date, location);
            if (!(p.Altitude >= minAltitude && p.Altitude <= maxAltitude)) continue;
            double score = p.Altitude - 6 * SwiftMath.Max(0, star.Magnitude - 2.5);
            candidates.Add((new StarSuggestion(star.Name, star.Constellation, star.Magnitude, p, star.Note), score));
        }
        // OrderByDescending is stable, so equal scores keep catalogue order.
        return candidates.OrderByDescending(c => c.Score).Take(limit).Select(c => c.Suggestion).ToList();
    }

    /// <summary>Where a catalogue star is now.</summary>
    /// <param name="name">The star's name, for example "Vega".</param>
    /// <param name="date">The instant.</param>
    /// <param name="location">The observer.</param>
    /// <returns>
    /// The apparent position, or null when the catalogue has no such star, the name is null, or the location's latitude or
    /// longitude is NaN or infinite (Swift would return a position with a NaN azimuth).
    /// </returns>
    public static Horizontal? PositionOf(string name, DateTimeOffset date, GeoLocation location)
    {
        var star = BrightStars.Named(name);
        return star is null || !double.IsFinite(location.Latitude) || !double.IsFinite(location.Longitude) ? null : SkyMath.ApparentPosition(star.Ra, star.Dec, date, location);
    }
}

/// <summary>A star centred in the camera, with the mount's axis positions at that moment. Immutable; JSON has the Swift shape.</summary>
public sealed record SyncPoint
{
    /// <summary>Backing store of <see cref="Name"/>; never null.</summary>
    private string name = "";

    /// <summary>Creates a sync point.</summary>
    /// <param name="name">The star's name.</param>
    /// <param name="sky">Where the star was in the sky.</param>
    /// <param name="azimuthAxis">Azimuth axis position, degrees (a motor reports a fraction of a turn).</param>
    /// <param name="altitudeAxis">Altitude axis position, degrees.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="name"/> is null.</exception>
    public SyncPoint(string name, Horizontal sky, double azimuthAxis, double altitudeAxis)
    {
        Name = name;
        Sky = sky;
        AzimuthAxis = azimuthAxis;
        AltitudeAxis = altitudeAxis;
    }

    /// <summary>Used by the JSON reader, which then sets every property (so a missing key can be rejected, as Swift does).</summary>
    [JsonConstructor]
    private SyncPoint() { }

    /// <summary>The star's name.</summary>
    /// <exception cref="ArgumentNullException">When set to null (also when JSON has null).</exception>
    [JsonRequired]
    public string Name
    {
        get => name;
        init => name = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Where the star was in the sky.</summary>
    [JsonRequired]
    public Horizontal Sky { get; init; }

    /// <summary>Azimuth axis position, degrees (a motor reports a fraction of a turn).</summary>
    [JsonRequired]
    public double AzimuthAxis { get; init; }

    /// <summary>Altitude axis position, degrees.</summary>
    [JsonRequired]
    public double AltitudeAxis { get; init; }
}

/// <summary>
/// Maps the sky to motor positions for an alt-az mount, learned from synced stars.
/// The motors know only how far they have turned since power-on, not where they point; the
/// alignment done on the hand control lives in the hand control. So the app learns the link
/// itself: each axis is taken to turn one degree per degree of sky (a level mount), offset by
/// the most recent sync. Which way each motor turns is assumed until two syncs far enough
/// apart show it. A class here (a mutable struct in Swift); not thread-safe. Where Swift would copy the
/// value, call <see cref="Clone"/>. JSON has the Swift shape.
/// </summary>
public sealed class PointingModel : IEquatable<PointingModel>
{
    /// <summary>Syncs must differ by at least this much (degrees) in an axis to tell which way it turns.</summary>
    internal const double MinSeparation = 5.0;

    /// <summary>The most syncs kept; older ones are dropped.</summary>
    internal const int MaxSyncs = 8;

    /// <summary>The syncs, oldest first; at most <see cref="MaxSyncs"/> after <see cref="Add"/>.</summary>
    private List<SyncPoint> syncs = new();

    /// <summary>Creates an empty model: no syncs, directions assumed positive.</summary>
    public PointingModel() { }

    /// <summary>The syncs, oldest first. A snapshot: later changes to the model do not alter it.</summary>
    /// <exception cref="ArgumentNullException">When JSON gives null, or a null element.</exception>
    [JsonRequired]
    [JsonInclude]
    public IReadOnlyList<SyncPoint> Syncs
    {
        get => syncs.ToArray();
        private set
        {
            ArgumentNullException.ThrowIfNull(value);
            var copy = new List<SyncPoint>(value);
            if (copy.Contains(null!)) throw new ArgumentNullException(nameof(value), "A sync point is null.");
            syncs = copy;
        }
    }

    /// <summary>+1 when the azimuth axis position grows with azimuth, -1 when it shrinks.</summary>
    [JsonRequired]
    [JsonInclude]
    public double AzimuthSign { get; private set; } = 1.0;

    /// <summary>+1 when the altitude axis position grows with altitude, -1 when it shrinks.</summary>
    [JsonRequired]
    [JsonInclude]
    public double AltitudeSign { get; private set; } = 1.0;

    /// <summary>Whether two syncs far enough apart showed which way the azimuth motor turns.</summary>
    [JsonRequired]
    [JsonInclude]
    public bool AzimuthConfirmed { get; private set; }

    /// <summary>Whether two syncs far enough apart showed which way the altitude motor turns.</summary>
    [JsonRequired]
    [JsonInclude]
    public bool AltitudeConfirmed { get; private set; }

    /// <summary>Set when the syncs disagree with a level mount turning one degree per degree; null otherwise.</summary>
    [JsonInclude]
    public string? Problem { get; private set; }

    /// <summary>Whether there is at least one sync.</summary>
    [JsonIgnore]
    public bool IsUsable => syncs.Count > 0;

    /// <summary>Whether both motor directions have been confirmed by syncs.</summary>
    [JsonIgnore]
    public bool DirectionsConfirmed => AzimuthConfirmed && AltitudeConfirmed;

    /// <summary>Adds a sync (dropping the oldest beyond eight) and re-learns the directions.</summary>
    /// <param name="sync">The sync to add.</param>
    /// <exception cref="ArgumentNullException">When <paramref name="sync"/> is null.</exception>
    public void Add(SyncPoint sync)
    {
        ArgumentNullException.ThrowIfNull(sync);
        syncs.Add(sync);
        if (syncs.Count > MaxSyncs) syncs.RemoveAt(0);
        Solve();
    }

    /// <summary>Forgets everything: syncs, learned directions and any problem.</summary>
    public void Clear()
    {
        syncs = new List<SyncPoint>();
        AzimuthSign = 1.0;
        AltitudeSign = 1.0;
        AzimuthConfirmed = false;
        AltitudeConfirmed = false;
        Problem = null;
    }

    /// <summary>A copy that shares nothing with this model (Swift copies on assignment).</summary>
    /// <returns>The copy.</returns>
    public PointingModel Clone() => new()
    {
        syncs = new List<SyncPoint>(syncs),
        AzimuthSign = AzimuthSign,
        AltitudeSign = AltitudeSign,
        AzimuthConfirmed = AzimuthConfirmed,
        AltitudeConfirmed = AltitudeConfirmed,
        Problem = Problem,
    };

    /// <summary>Motor positions, as fractions of a turn, that point at a target.</summary>
    /// <param name="target">Where to point.</param>
    /// <returns>Azimuth and altitude motor positions, each 0 to 1 (NaN for NaN input); null when there are no syncs.</returns>
    public (double Azimuth, double Altitude)? AxisPositions(Horizontal target)
    {
        if (syncs.Count == 0) return null;
        var s = syncs[^1];
        double az = s.AzimuthAxis + AzimuthSign * SkyMath.SignedDifference(target.Azimuth - s.Sky.Azimuth);
        double alt = s.AltitudeAxis + AltitudeSign * (target.Altitude - s.Sky.Altitude);
        return (SkyMath.Normalized(az) / 360, SkyMath.Normalized(alt) / 360);
    }

    /// <summary>Learns the direction of each axis from the syncs farthest apart.</summary>
    private void Solve()
    {
        Problem = null;
        double? r = Ratio((a, b) => SkyMath.SignedDifference(a.Sky.Azimuth - b.Sky.Azimuth),
            (a, b) => SkyMath.SignedDifference(a.AzimuthAxis - b.AzimuthAxis));
        if (r is double ra && Check(ra, "azimuth") is double azSign)
        {
            AzimuthSign = azSign;
            AzimuthConfirmed = true;
        }
        r = Ratio((a, b) => a.Sky.Altitude - b.Sky.Altitude,
            (a, b) => SkyMath.SignedDifference(a.AltitudeAxis - b.AltitudeAxis));
        if (r is double rb && Check(rb, "altitude") is double altSign)
        {
            AltitudeSign = altSign;
            AltitudeConfirmed = true;
        }
    }

    /// <summary>Axis change per degree of sky between the two syncs farthest apart in that axis.</summary>
    /// <param name="sky">Sky difference between two syncs (first minus second).</param>
    /// <param name="axis">Axis difference between the same two syncs.</param>
    /// <returns>The ratio, or null when no two syncs are at least 5 degrees apart.</returns>
    private double? Ratio(Func<SyncPoint, SyncPoint, double> sky, Func<SyncPoint, SyncPoint, double> axis)
    {
        (double Sky, double Axis)? best = null;
        for (int i = 0; i < syncs.Count; i++)
        {
            for (int j = i + 1; j < syncs.Count; j++)
            {
                double d = sky(syncs[j], syncs[i]);
                if (Math.Abs(d) >= MinSeparation && Math.Abs(d) > Math.Abs(best?.Sky ?? 0)) best = (d, axis(syncs[j], syncs[i]));
            }
        }
        return best is null ? null : best.Value.Axis / best.Value.Sky;
    }

    /// <summary>The direction an axis turns, or null (and a problem) when it does not turn about 1 degree per degree.</summary>
    /// <param name="r">Axis change per degree of sky.</param>
    /// <param name="axis">"azimuth" or "altitude", for the message.</param>
    /// <returns>+1 or -1; null when the ratio is not between 0.8 and 1.25 in size (or is NaN).</returns>
    private double? Check(double r, string axis)
    {
        double a = Math.Abs(r);
        if (a >= 0.8 && a <= 1.25) return r > 0 ? 1 : -1;
        Problem = $"The {axis} motor turned {SkyMath.FormatFixed(a, 2)}° per degree of sky between the synced stars (1° expected). " +
            "Check the mount is level and that the right stars were centred, then sync again.";
        return null;
    }

    /// <summary>Value equality, like Swift's synthesized <c>==</c>.</summary>
    /// <param name="other">The other model.</param>
    /// <returns>True when every stored value matches.</returns>
    public bool Equals(PointingModel? other) =>
        other is not null && syncs.SequenceEqual(other.syncs) && AzimuthSign == other.AzimuthSign
        && AltitudeSign == other.AltitudeSign && AzimuthConfirmed == other.AzimuthConfirmed
        && AltitudeConfirmed == other.AltitudeConfirmed && Problem == other.Problem;

    /// <summary>Value equality with any object.</summary>
    /// <param name="obj">The other object.</param>
    /// <returns>True when it is an equal model.</returns>
    public override bool Equals(object? obj) => Equals(obj as PointingModel);

    /// <summary>A hash consistent with <see cref="Equals(PointingModel)"/>.</summary>
    /// <returns>The hash.</returns>
    public override int GetHashCode() => HashCode.Combine(syncs.Count, AzimuthSign, AltitudeSign, AzimuthConfirmed, AltitudeConfirmed, Problem);
}

/// <summary>
/// Everything the star guide shows, mirrored to remotes. A class here (a mutable struct in Swift); use
/// <see cref="Clone"/> where Swift would copy. JSON has the Swift shape (the optional fields are omitted when null).
/// </summary>
public sealed class StarGuideState : IEquatable<StarGuideState>
{
    /// <summary>Real mounts do not slew while the Sun is up (until civil twilight ends): the Sun altitude limit, degrees.</summary>
    public const double SunLimit = -6.0;

    /// <summary>Backing store of <see cref="Suggestions"/>.</summary>
    private List<StarSuggestion> suggestions = new();

    /// <summary>Backing store of <see cref="SyncedStars"/>.</summary>
    private List<string> syncedStars = new();

    /// <summary>Lowest altitude to suggest, degrees.</summary>
    [JsonRequired]
    public double MinAltitude { get; set; } = StarFinder.DefaultMinAltitude;

    /// <summary>Highest altitude to suggest, degrees.</summary>
    [JsonRequired]
    public double MaxAltitude { get; set; } = StarFinder.DefaultMaxAltitude;

    /// <summary>Where the observer is; null when not known.</summary>
    public GeoLocation? Location { get; set; }

    /// <summary>Why there is no location (permission denied, not found yet...); null for none.</summary>
    public string? LocationProblem { get; set; }

    /// <summary>The Sun's altitude, degrees; null when not known.</summary>
    public double? SunAltitude { get; set; }

    /// <summary>The suggestions, best first. Assigning copies the list.</summary>
    /// <exception cref="ArgumentNullException">When set to null or a list holding null (also when JSON has them).</exception>
    [JsonRequired]
    public List<StarSuggestion> Suggestions
    {
        get => suggestions;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var copy = new List<StarSuggestion>(value);
            if (copy.Contains(null!)) throw new ArgumentNullException(nameof(value), "A suggestion is null.");
            suggestions = copy;
        }
    }

    /// <summary>Stars synced on, oldest first. Assigning copies the list.</summary>
    /// <exception cref="ArgumentNullException">When set to null or a list holding null (also when JSON has them).</exception>
    [JsonRequired]
    public List<string> SyncedStars
    {
        get => syncedStars;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var copy = new List<string>(value);
            if (copy.Contains(null!)) throw new ArgumentNullException(nameof(value), "A star name is null.");
            syncedStars = copy;
        }
    }

    /// <summary>Whether both motor directions are confirmed.</summary>
    [JsonRequired]
    public bool DirectionsConfirmed { get; set; }

    /// <summary>What is wrong with the pointing model; null for nothing.</summary>
    public string? ModelProblem { get; set; }

    /// <summary>The result of the last sync or slew request ("Synced on Vega.", or why not); null for none.</summary>
    public string? Message { get; set; }

    /// <summary>Whether the Sun is above <see cref="SunLimit"/>; false when its altitude is not known (or NaN).</summary>
    [JsonIgnore]
    public bool SunIsUp => (SunAltitude ?? -90) > SunLimit;

    /// <summary>A copy that shares nothing with this state (Swift copies on assignment).</summary>
    /// <returns>The copy.</returns>
    public StarGuideState Clone() => new()
    {
        MinAltitude = MinAltitude,
        MaxAltitude = MaxAltitude,
        Location = Location,
        LocationProblem = LocationProblem,
        SunAltitude = SunAltitude,
        suggestions = new List<StarSuggestion>(suggestions),
        syncedStars = new List<string>(syncedStars),
        DirectionsConfirmed = DirectionsConfirmed,
        ModelProblem = ModelProblem,
        Message = Message,
    };

    /// <summary>Value equality, like Swift's synthesized <c>==</c>.</summary>
    /// <param name="other">The other state.</param>
    /// <returns>True when every field matches.</returns>
    public bool Equals(StarGuideState? other) =>
        other is not null && MinAltitude == other.MinAltitude && MaxAltitude == other.MaxAltitude
        && Location == other.Location && LocationProblem == other.LocationProblem && SunAltitude == other.SunAltitude
        && suggestions.SequenceEqual(other.suggestions) && syncedStars.SequenceEqual(other.syncedStars)
        && DirectionsConfirmed == other.DirectionsConfirmed && ModelProblem == other.ModelProblem && Message == other.Message;

    /// <summary>Value equality with any object.</summary>
    /// <param name="obj">The other object.</param>
    /// <returns>True when it is an equal state.</returns>
    public override bool Equals(object? obj) => Equals(obj as StarGuideState);

    /// <summary>A hash consistent with <see cref="Equals(StarGuideState)"/>.</summary>
    /// <returns>The hash.</returns>
    public override int GetHashCode() => HashCode.Combine(MinAltitude, MaxAltitude, Location, SunAltitude, suggestions.Count, syncedStars.Count, Message);
}
