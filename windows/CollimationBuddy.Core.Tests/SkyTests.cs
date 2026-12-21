// windows/CollimationBuddy.Core.Tests/SkyTests.cs
// Purpose:
//   Tests for SkyMath, GeoLocation, Horizontal, BrightStars and StarFinder: the Swift SkyMathTests and
//   StarFinderTests, plus invalid input (NaN, out-of-range places, far dates) that must not throw.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;

namespace CollimationBuddy.Core.Tests;

/// <summary>Tests for <see cref="SkyMath"/>, <see cref="GeoLocation"/> and <see cref="Horizontal"/>.</summary>
public class SkyMathTests
{
    /// <summary>Builds a UTC instant like the Swift tests' <c>utc</c> helper.</summary>
    /// <param name="y">Year.</param>
    /// <param name="mo">Month, 1 to 12.</param>
    /// <param name="d">Day of month.</param>
    /// <param name="h">Hour, 0 to 23.</param>
    /// <param name="mi">Minute, 0 to 59.</param>
    /// <param name="s">Extra seconds.</param>
    /// <returns>The instant.</returns>
    internal static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0, double s = 0) =>
        new DateTimeOffset(y, mo, d, h, mi, 0, TimeSpan.Zero).AddSeconds(s);

    /// <summary>Meeus examples 12.a and 12.b.</summary>
    [Fact]
    public void SiderealTimeMatchesMeeus()
    {
        double gmst = SkyMath.GreenwichSiderealTime(Utc(1987, 4, 10));
        Assert.True(Math.Abs(gmst - (13 + 10.0 / 60 + 46.3668 / 3600) * 15) < 0.0005, gmst.ToString());
        double later = SkyMath.GreenwichSiderealTime(Utc(1987, 4, 10, 19, 21));
        Assert.True(Math.Abs(later - (8 + 34.0 / 60 + 57.0896 / 3600) * 15) < 0.0005, later.ToString());
    }

    /// <summary>Meeus example 21.b, less proper motion.</summary>
    [Fact]
    public void PrecessionMatchesMeeus()
    {
        var p = SkyMath.PrecessFromJ2000(41.054063, 49.227750, Utc(2028, 11, 13, 4, 33, 36));
        Assert.True(Math.Abs(p.Ra - 41.547214) < 0.003, p.Ra.ToString());
        Assert.True(Math.Abs(p.Dec - 49.348483) < 0.003, p.Dec.ToString());
    }

    /// <summary>Meeus example 13.b: Venus from Washington.</summary>
    [Fact]
    public void AltitudeAndAzimuthMatchMeeus()
    {
        var washington = new GeoLocation(38 + 55.0 / 60 + 17.0 / 3600, -(77 + 3.0 / 60 + 56.0 / 3600));
        var h = SkyMath.Horizontal(347.3193375, -6.719892, Utc(1987, 4, 10, 19, 21), washington);
        Assert.True(Math.Abs(h.Altitude - 15.1249) < 0.01, h.Altitude.ToString());
        Assert.True(Math.Abs(h.Azimuth - 248.0337) < 0.01, h.Azimuth.ToString());
    }

    /// <summary>Polaris sits at the latitude, due north.</summary>
    [Fact]
    public void PolarisSitsAtTheLatitudeDueNorth()
    {
        var polaris = BrightStars.Named("Polaris")!;
        foreach (double lat in new[] { 20.0, 40.0, 51.5, 65.0 })
        {
            var p = SkyMath.ApparentPosition(polaris.Ra, polaris.Dec, Utc(2026, 12, 6, 22), new GeoLocation(lat, -1));
            Assert.True(Math.Abs(p.Altitude - lat) < 0.8, $"{lat}: {p.Altitude}");
            Assert.True(Math.Abs(SkyMath.SignedDifference(p.Azimuth)) < 2, p.Azimuth.ToString());
        }
    }

    /// <summary>The Sun's declination follows the seasons.</summary>
    [Fact]
    public void SunDeclinationFollowsTheSeasons()
    {
        Assert.True(Math.Abs(SkyMath.Sun(Utc(2024, 6, 20, 20, 51)).Dec - 23.44) < 0.05);
        Assert.True(Math.Abs(SkyMath.Sun(Utc(2024, 3, 20, 3, 6)).Dec) < 0.05);
        Assert.True(Math.Abs(SkyMath.Sun(Utc(2024, 12, 21, 9, 21)).Dec + 23.44) < 0.05);
        var london = new GeoLocation(51.5, -0.1);
        var noon = SkyMath.SunPosition(Utc(2024, 6, 21, 12, 2), london);
        Assert.True(Math.Abs(noon.Altitude - 61.9) < 0.5 && Math.Abs(noon.Azimuth - 180) < 3, noon.ToString());
        Assert.True(SkyMath.SunPosition(Utc(2024, 6, 21, 0), london).Altitude < -10);
    }

    /// <summary>Refraction is about 2.6 arcminutes at 20 degrees and nothing at the zenith.</summary>
    [Fact]
    public void RefractionIsAboutTwoArcminutesAtTwentyDegrees()
    {
        Assert.True(Math.Abs(SkyMath.Refraction(20) * 60 - 2.6) < 0.2);
        Assert.True(SkyMath.Refraction(90) * 3600 < 1);
    }

    /// <summary>Refraction below -1 degrees, and for NaN, is zero (the Swift guard).</summary>
    [Fact]
    public void RefractionBelowTheLimitIsZero()
    {
        Assert.Equal(0, SkyMath.Refraction(-1));
        Assert.Equal(0, SkyMath.Refraction(-30));
        Assert.Equal(0, SkyMath.Refraction(double.NaN));
        Assert.True(SkyMath.Refraction(-0.999) > 0);
    }

    /// <summary>Normalising and the signed difference wrap as documented.</summary>
    [Fact]
    public void NormalizedAndSignedDifferenceWrap()
    {
        Assert.Equal(0, SkyMath.Normalized(360));
        Assert.Equal(359.5, SkyMath.Normalized(-0.5));
        Assert.Equal(10, SkyMath.Normalized(730));
        Assert.Equal(-180, SkyMath.SignedDifference(180));
        Assert.Equal(-10, SkyMath.SignedDifference(350));
        Assert.Equal(179, SkyMath.SignedDifference(-181));
        Assert.True(double.IsNaN(SkyMath.Normalized(double.NaN)));
        Assert.True(double.IsNaN(SkyMath.Normalized(double.PositiveInfinity)));
    }

    /// <summary>Separation is the angle between two places and never NaN for rounding-error cosines.</summary>
    [Fact]
    public void SeparationIsTheAngleBetweenTwoPlaces()
    {
        Assert.Equal(90, SkyMath.Separation(new Horizontal(0, 0), new Horizontal(90, 0)), 9);
        Assert.Equal(180, SkyMath.Separation(new Horizontal(0, 0), new Horizontal(180, 0)), 9);
        Assert.Equal(0, SkyMath.Separation(new Horizontal(33, 44), new Horizontal(33, 44)), 6);
        Assert.Equal(0, SkyMath.Separation(new Horizontal(0, 90), new Horizontal(123, 90)), 6);
    }

    /// <summary>The compass point names, and the safe value for a direction that does not exist.</summary>
    [Fact]
    public void CompassPointsName8Directions()
    {
        Assert.Equal("N", new Horizontal(0, 0).CompassPoint);
        Assert.Equal("NE", new Horizontal(45, 0).CompassPoint);
        Assert.Equal("E", new Horizontal(90, 0).CompassPoint);
        Assert.Equal("S", new Horizontal(180, 0).CompassPoint);
        Assert.Equal("NW", new Horizontal(337.4, 0).CompassPoint);
        Assert.Equal("N", new Horizontal(337.5, 0).CompassPoint);
        Assert.Equal("N", new Horizontal(359.9, 0).CompassPoint);
        Assert.Equal("W", new Horizontal(-90, 0).CompassPoint);
        // Swift traps converting NaN or infinity to Int; here they have no name.
        Assert.Equal("", new Horizontal(double.NaN, 0).CompassPoint);
        Assert.Equal("", new Horizontal(double.PositiveInfinity, 0).CompassPoint);
    }

    /// <summary>The location text uses one decimal, hemisphere letters and the invariant culture.</summary>
    [Fact]
    public void LocationTextFormatsLikeSwift()
    {
        Assert.Equal("51.5° N, 0.1° W", new GeoLocation(51.5, -0.1).Text);
        Assert.Equal("33.9° S, 151.2° E", new GeoLocation(-33.87, 151.21).Text);
        Assert.Equal("0.0° N, 0.0° E", new GeoLocation(0, 0).Text);
        Assert.Equal("nan° S, nan° W", new GeoLocation(double.NaN, double.NaN).Text);
        Assert.Equal("inf° N, inf° E", new GeoLocation(double.PositiveInfinity, double.PositiveInfinity).Text);
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("51.5° N, 0.1° W", new GeoLocation(51.5, -0.1).Text);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = saved; }
    }

    /// <summary>NaN, out-of-range places and dates at the ends of the calendar give a result, never an exception.</summary>
    [Fact]
    public void InvalidInputsDoNotThrow()
    {
        var places = new[]
        {
            new GeoLocation(double.NaN, 0), new GeoLocation(0, double.NaN), new GeoLocation(95, 0), new GeoLocation(0, 400),
            new GeoLocation(double.PositiveInfinity, double.NegativeInfinity), new GeoLocation(-1e300, 1e300),
        };
        var dates = new[] { DateTimeOffset.MinValue, DateTimeOffset.MaxValue, Utc(2026, 12, 6, 22) };
        foreach (var place in places)
        foreach (var date in dates)
        {
            var h = SkyMath.Horizontal(100, 20, date, place);
            _ = h.CompassPoint;
            _ = SkyMath.SunPosition(date, place);
            _ = SkyMath.ApparentPosition(10, 20, date, place);
            _ = SkyMath.GreenwichSiderealTime(date);
            _ = SkyMath.PrecessFromJ2000(10, 20, date);
            _ = place.Text;
        }
        // Dates at the ends of the calendar stay finite.
        Assert.True(double.IsFinite(SkyMath.JulianDate(DateTimeOffset.MinValue)));
        Assert.True(double.IsFinite(SkyMath.GreenwichSiderealTime(DateTimeOffset.MaxValue)));
        // A NaN place gives a NaN azimuth (and, as in Swift, an altitude of 90 because the clamp turns NaN into 1).
        Assert.True(double.IsNaN(SkyMath.Horizontal(100, 20, Utc(2026, 12, 6, 22), new GeoLocation(double.NaN, 0)).Azimuth));
        // asin and acos arguments are clamped, so a place past the pole is still a number.
        Assert.True(double.IsFinite(SkyMath.Horizontal(100, 95, Utc(2026, 12, 6, 22), new GeoLocation(95, 0)).Altitude));
    }

    /// <summary>The Julian date of the Unix epoch and of J2000.</summary>
    [Fact]
    public void JulianDateIsCorrect()
    {
        Assert.Equal(2_440_587.5, SkyMath.JulianDate(DateTimeOffset.UnixEpoch));
        Assert.Equal(2_451_545.0, SkyMath.JulianDate(Utc(2000, 1, 1, 12)));
    }

    /// <summary>GeoLocation and Horizontal read and write the Swift JSON shape.</summary>
    [Fact]
    public void LocationAndHorizontalJsonShape()
    {
        Assert.Equal("{\"latitude\":51.5,\"longitude\":-0.1}", JsonSerializer.Serialize(new GeoLocation(51.5, -0.1), SwiftJson.Options));
        var h = JsonSerializer.Deserialize<Horizontal>("{\"azimuth\":10,\"altitude\":20}", SwiftJson.Options);
        Assert.Equal(new Horizontal(10, 20), h);
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<Horizontal>("{\"azimuth\":10}", SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<GeoLocation>("{\"latitude\":10,\"longitude\":null}", SwiftJson.Options));
    }
}

/// <summary>Tests for <see cref="StarFinder"/> and <see cref="BrightStars"/>.</summary>
public class StarFinderTests
{
    /// <summary>Only stars in the altitude window, best first, none missed.</summary>
    [Fact]
    public void SuggestsOnlyStarsInsideTheAltitudeWindowBestFirst()
    {
        var date = SkyMathTests.Utc(2026, 12, 6, 22);
        var here = new GeoLocation(51.5, -0.1);
        var list = StarFinder.Suggestions(date, here, 20, 70, 50);
        Assert.NotEmpty(list);
        Assert.All(list, s => Assert.InRange(s.Position.Altitude, 20, 70));
        var inWindow = BrightStars.All.Where(s =>
        {
            double a = SkyMath.ApparentPosition(s.Ra, s.Dec, date, here).Altitude;
            return a >= 20 && a <= 70;
        });
        Assert.Equal(inWindow.Select(s => s.Name).ToHashSet(), list.Select(s => s.Name).ToHashSet());
        var high = StarFinder.Suggestions(date, here, 50, 70, 50);
        Assert.True(high.Count < list.Count && high.All(s => s.Position.Altitude >= 50));
        Assert.Equal(3, StarFinder.Suggestions(date, here, limit: 3).Count);
        // Best first: the score never increases down the list.
        double Score(StarSuggestion s) => s.Position.Altitude - 6 * Math.Max(0, s.Magnitude - 2.5);
        for (int i = 1; i < list.Count; i++) Assert.True(Score(list[i - 1]) >= Score(list[i]));
    }

    /// <summary>The catalogue has unique names, sane values and no close doubles.</summary>
    [Fact]
    public void CatalogIsSaneAndHasNoCloseDoubles()
    {
        Assert.Equal(BrightStars.All.Count, BrightStars.All.Select(s => s.Name).Distinct().Count());
        Assert.All(BrightStars.All, s =>
            Assert.True(s.Ra >= 0 && s.Ra < 360 && s.Dec >= -90 && s.Dec <= 90 && s.Magnitude < 3, s.Name));
        foreach (var name in new[] { "Castor", "Mizar", "Albireo", "Algol", "Mira" }) Assert.Null(BrightStars.Named(name));
        Assert.True(Math.Abs(BrightStars.Named("Vega")!.Ra - 279.2347) < 0.01);
        Assert.True(Math.Abs(BrightStars.Named("Vega")!.Dec - 38.7837) < 0.01);
        Assert.True(Math.Abs(BrightStars.Named("Sirius")!.Dec + 16.7161) < 0.01);
        Assert.Equal("Vega", BrightStars.Named("Vega")!.Id);
    }

    /// <summary>The catalogue has the same size as Swift's and Polaris carries its note.</summary>
    [Fact]
    public void CatalogHasFiftySevenStars()
    {
        Assert.Equal(57, BrightStars.All.Count);
        Assert.Equal("Polaris", BrightStars.All[0].Name);
        Assert.Equal("Hadar", BrightStars.All[^1].Name);
        Assert.NotNull(BrightStars.Named("Polaris")!.Note);
        Assert.Null(BrightStars.Named("Vega")!.Note);
        Assert.Equal("Boötes", BrightStars.Named("Arcturus")!.Constellation);
    }

    /// <summary>NaN and out-of-range places and windows, a negative limit and an empty catalogue give an empty list.</summary>
    [Fact]
    public void InvalidInputsGiveEmptyResultsNotExceptions()
    {
        var date = SkyMathTests.Utc(2026, 12, 6, 22);
        var here = new GeoLocation(51.5, -0.1);
        Assert.Empty(StarFinder.Suggestions(date, new GeoLocation(double.NaN, 0), limit: 12));
        Assert.Empty(StarFinder.Suggestions(date, new GeoLocation(0, double.NaN)));
        // Even a window that would let the clamped NaN altitude of 90 through gives nothing for a place that is not a number.
        Assert.Empty(StarFinder.Suggestions(date, new GeoLocation(double.NaN, 0), -90, 100, 100));
        Assert.Empty(StarFinder.Suggestions(date, new GeoLocation(0, double.PositiveInfinity), -90, 100, 100));
        Assert.Null(StarFinder.PositionOf("Vega", date, new GeoLocation(double.NaN, 0)));
        Assert.Empty(StarFinder.Suggestions(date, here, double.NaN, 70));
        Assert.Empty(StarFinder.Suggestions(date, here, 20, double.NaN));
        Assert.Empty(StarFinder.Suggestions(date, here, 70, 20));
        Assert.Empty(StarFinder.Suggestions(date, here, 95, 100));
        Assert.Empty(StarFinder.Suggestions(date, here, limit: 0));
        // Swift traps on a negative limit; here it gives nothing.
        Assert.Empty(StarFinder.Suggestions(date, here, limit: -3));
        Assert.Empty(StarFinder.Suggestions(date, here, catalog: new List<CatalogStar>()));
        Assert.Empty(StarFinder.Suggestions(DateTimeOffset.MinValue, new GeoLocation(double.PositiveInfinity, 0)));
        // Out-of-range but finite places still give a defined list.
        Assert.All(StarFinder.Suggestions(DateTimeOffset.MaxValue, new GeoLocation(95, 400), -90, 90, 100),
            s => Assert.True(double.IsFinite(s.Position.Altitude)));
        Assert.All(StarFinder.Suggestions(DateTimeOffset.MinValue, here, -90, 90, 100),
            s => Assert.True(double.IsFinite(s.Position.Altitude)));
    }

    /// <summary>The position of a named star, or null.</summary>
    [Fact]
    public void PositionOfFindsCatalogueStarsOnly()
    {
        var date = SkyMathTests.Utc(2026, 12, 6, 22);
        var here = new GeoLocation(51.5, -0.1);
        var vega = BrightStars.Named("Vega")!;
        Assert.Equal(SkyMath.ApparentPosition(vega.Ra, vega.Dec, date, here), StarFinder.PositionOf("Vega", date, here));
        Assert.Null(StarFinder.PositionOf("Castor", date, here));
        Assert.Null(StarFinder.PositionOf("", date, here));
        Assert.Null(StarFinder.PositionOf(null!, date, here));
    }

    /// <summary>A suggestion reads and writes the Swift JSON shape and rejects null required strings.</summary>
    [Fact]
    public void SuggestionJson()
    {
        var s = new StarSuggestion("Vega", "Lyra", 0.0, new Horizontal(10, 20), "n");
        string json = JsonSerializer.Serialize(s, SwiftJson.Options);
        Assert.Equal("{\"name\":\"Vega\",\"constellation\":\"Lyra\",\"magnitude\":0,\"position\":{\"azimuth\":10,\"altitude\":20},\"note\":\"n\"}", json);
        Assert.Equal(s, JsonSerializer.Deserialize<StarSuggestion>(json, SwiftJson.Options));
        Assert.Null(JsonSerializer.Deserialize<StarSuggestion>(json.Replace(",\"note\":\"n\"", ""), SwiftJson.Options)!.Note);
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarSuggestion>(json.Replace("\"Vega\"", "null"), SwiftJson.Options));
        Assert.ThrowsAny<Exception>(() => JsonSerializer.Deserialize<StarSuggestion>(json.Replace("\"constellation\":\"Lyra\",", ""), SwiftJson.Options));
        Assert.Throws<ArgumentNullException>(() => new StarSuggestion(null!, "Lyra", 0, new Horizontal(0, 0)));
        Assert.Throws<ArgumentNullException>(() => new StarSuggestion("Vega", null!, 0, new Horizontal(0, 0)));
    }
}
