// windows/CollimationBuddy.Core/Sky.cs
// Purpose:
//   Positional astronomy good to about an arcminute (port of Sky.swift): GeoLocation, Horizontal and
//   SkyMath (Meeus, Astronomical Algorithms, chapters 12, 13, 16, 21 and 25).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>Where the observer is, in degrees (east longitude positive). JSON has the Swift shape.</summary>
public readonly record struct GeoLocation
{
    /// <summary>Creates a location. Nothing is validated, as in Swift: out-of-range and NaN values are carried through.</summary>
    /// <param name="latitude">Degrees north; -90 to 90 for a real place.</param>
    /// <param name="longitude">Degrees east; -180 to 180 for a real place.</param>
    public GeoLocation(double latitude, double longitude)
    {
        Latitude = latitude;
        Longitude = longitude;
    }

    /// <summary>Degrees north; -90 to 90 for a real place.</summary>
    [JsonRequired]
    public double Latitude { get; init; }

    /// <summary>Degrees east; -180 to 180 for a real place.</summary>
    [JsonRequired]
    public double Longitude { get; init; }

    /// <summary>"51.5° N, 0.1° W": one decimal each, invariant culture. NaN and infinity print as "nan" and "inf", as Swift's String(format:) does.</summary>
    [JsonIgnore]
    public string Text =>
        $"{SkyMath.FormatFixed(Math.Abs(Latitude), 1)}° {(Latitude >= 0 ? "N" : "S")}, " +
        $"{SkyMath.FormatFixed(Math.Abs(Longitude), 1)}° {(Longitude >= 0 ? "E" : "W")}";
}

/// <summary>A place in the sky as seen from the ground, in degrees: azimuth from north toward east. JSON has the Swift shape.</summary>
public readonly record struct Horizontal
{
    /// <summary>Creates a position. Nothing is validated, as in Swift.</summary>
    /// <param name="azimuth">Degrees from north toward east; 0 to 360 when normalised.</param>
    /// <param name="altitude">Degrees above the horizon; -90 to 90.</param>
    public Horizontal(double azimuth, double altitude)
    {
        Azimuth = azimuth;
        Altitude = altitude;
    }

    /// <summary>Degrees from north toward east; 0 to 360 when normalised.</summary>
    [JsonRequired]
    public double Azimuth { get; init; }

    /// <summary>Degrees above the horizon; -90 to 90.</summary>
    [JsonRequired]
    public double Altitude { get; init; }

    /// <summary>The eight compass points, in order from north.</summary>
    private static readonly string[] Points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    /// <summary>
    /// "NE" for 45 degrees. Swift traps converting NaN or infinity to an integer; here an azimuth that is not
    /// finite has no compass point and gives an empty string.
    /// </summary>
    [JsonIgnore]
    public string CompassPoint
    {
        get
        {
            double n = SkyMath.Normalized(Azimuth);
            return double.IsFinite(n) ? Points[(int)((n + 22.5) / 45) % 8] : "";
        }
    }
}

/// <summary>
/// Positional astronomy good to about an arcminute: enough to point a telescope at a bright star
/// (Meeus, Astronomical Algorithms, chapters 12, 13, 16, 21 and 25). Dates are instants (UTC); no time zone applies.
/// Inputs are not validated, as in Swift: NaN gives NaN, and out-of-range places give a number. Dates are limited
/// to <see cref="DateTimeOffset"/>'s range (years 1 to 9999).
/// </summary>
public static class SkyMath
{
    /// <summary>Radians per degree.</summary>
    private const double Rad = Math.PI / 180;

    /// <summary>Ticks of 1970-01-01 UTC, the Unix epoch, counted from 0001-01-01.</summary>
    private const long UnixEpochTicks = 621_355_968_000_000_000L;

    /// <summary>Formats like C's <c>%.nf</c>: exact decimal digits, invariant culture, "nan" and "inf" for the non-finite.</summary>
    /// <param name="value">The value, not negative when used for the location text.</param>
    /// <param name="digits">Digits after the point; 0 to 15.</param>
    /// <returns>The text.</returns>
    internal static string FormatFixed(double value, int digits)
    {
        if (double.IsNaN(value)) return "nan";
        if (double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
        return value.ToString("F" + digits, CultureInfo.InvariantCulture);
    }

    /// <summary>The Julian date of an instant.</summary>
    /// <param name="date">The instant.</param>
    /// <returns>Days since the Julian epoch; <c>unixSeconds / 86400 + 2440587.5</c>.</returns>
    public static double JulianDate(DateTimeOffset date) =>
        (date.UtcTicks - UnixEpochTicks) / 1e7 / 86400 + 2_440_587.5;

    /// <summary>Julian centuries since J2000.0.</summary>
    /// <param name="jd">A Julian date.</param>
    /// <returns>Centuries.</returns>
    internal static double Centuries(double jd) => (jd - 2_451_545) / 36525;

    /// <summary>Wraps an angle into 0 up to (not including) 360.</summary>
    /// <param name="degrees">Any angle; NaN and infinity give NaN.</param>
    /// <returns>The angle in degrees, 0 to 360.</returns>
    public static double Normalized(double degrees)
    {
        double d = degrees % 360;
        return d < 0 ? d + 360 : d;
    }

    /// <summary>Wraps an angle into -180 up to (not including) 180: the shortest way round.</summary>
    /// <param name="degrees">Any angle; NaN and infinity give NaN.</param>
    /// <returns>The angle in degrees, -180 to 180.</returns>
    public static double SignedDifference(double degrees)
    {
        double d = Normalized(degrees);
        return d >= 180 ? d - 360 : d;
    }

    /// <summary>Mean sidereal time at Greenwich (Meeus 12.4).</summary>
    /// <param name="date">The instant.</param>
    /// <returns>Degrees, 0 to 360.</returns>
    public static double GreenwichSiderealTime(DateTimeOffset date)
    {
        double jd = JulianDate(date);
        double t = Centuries(jd);
        return Normalized(280.46061837 + 360.98564736629 * (jd - 2_451_545) + 0.000387933 * t * t - t * t * t / 38_710_000);
    }

    /// <summary>J2000 right ascension and declination to the equator and equinox of a date (Meeus 21.2 to 21.4).</summary>
    /// <param name="ra">J2000 right ascension, degrees.</param>
    /// <param name="dec">J2000 declination, degrees.</param>
    /// <param name="date">The instant to precess to.</param>
    /// <returns>Right ascension (0 to 360) and declination (-90 to 90) of date, degrees.</returns>
    public static (double Ra, double Dec) PrecessFromJ2000(double ra, double dec, DateTimeOffset date)
    {
        double t = Centuries(JulianDate(date));
        double arcsec = 1.0 / 3600;
        double zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t * t * t) * arcsec;
        double z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t * t * t) * arcsec;
        double theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t * t * t) * arcsec;
        double a0 = (ra + zeta) * Rad, d0 = dec * Rad, th = theta * Rad;
        double a = Math.Cos(d0) * Math.Sin(a0);
        double b = Math.Cos(th) * Math.Cos(d0) * Math.Cos(a0) - Math.Sin(th) * Math.Sin(d0);
        double c = Math.Sin(th) * Math.Cos(d0) * Math.Cos(a0) + Math.Cos(th) * Math.Sin(d0);
        return (Normalized(Math.Atan2(a, b) / Rad + z), Math.Asin(SwiftMath.Max(-1, SwiftMath.Min(1, c))) / Rad);
    }

    /// <summary>
    /// Altitude and azimuth of a place given by right ascension and declination of date,
    /// without refraction (Meeus 13.5 to 13.6, azimuth from north).
    /// </summary>
    /// <param name="ra">Right ascension of date, degrees.</param>
    /// <param name="dec">Declination of date, degrees.</param>
    /// <param name="date">The instant.</param>
    /// <param name="location">The observer.</param>
    /// <returns>The position; altitude -90 to 90 and azimuth 0 to 360 for finite inputs, NaN for NaN inputs.</returns>
    public static Horizontal Horizontal(double ra, double dec, DateTimeOffset date, GeoLocation location)
    {
        double lst = GreenwichSiderealTime(date) + location.Longitude;
        double h = (lst - ra) * Rad, d = dec * Rad, phi = location.Latitude * Rad;
        double altitude = Math.Asin(SwiftMath.Max(-1, SwiftMath.Min(1, Math.Sin(phi) * Math.Sin(d) + Math.Cos(phi) * Math.Cos(d) * Math.Cos(h)))) / Rad;
        double azimuth = Math.Atan2(-Math.Cos(d) * Math.Sin(h), Math.Sin(d) * Math.Cos(phi) - Math.Cos(d) * Math.Sin(phi) * Math.Cos(h)) / Rad;
        return new Horizontal(Normalized(azimuth), altitude);
    }

    /// <summary>How much the air lifts a star near the horizon (Saemundsson); about 2.6 arcminutes at 20 degrees.</summary>
    /// <param name="trueAltitude">The altitude without refraction, degrees.</param>
    /// <returns>Degrees to add; 0 when the altitude is -1 degree or lower (or NaN).</returns>
    public static double Refraction(double trueAltitude)
    {
        double h = trueAltitude;
        if (!(h > -1)) return 0;
        return 1.02 / Math.Tan((h + 10.3 / (h + 5.11)) * Rad) / 60;
    }

    /// <summary>Where a catalogue star (J2000) appears now: precessed and refracted.</summary>
    /// <param name="raJ2000">J2000 right ascension, degrees.</param>
    /// <param name="decJ2000">J2000 declination, degrees.</param>
    /// <param name="date">The instant.</param>
    /// <param name="location">The observer.</param>
    /// <returns>The apparent position.</returns>
    public static Horizontal ApparentPosition(double raJ2000, double decJ2000, DateTimeOffset date, GeoLocation location)
    {
        var p = PrecessFromJ2000(raJ2000, decJ2000, date);
        var h = Horizontal(p.Ra, p.Dec, date, location);
        return h with { Altitude = h.Altitude + Refraction(h.Altitude) };
    }

    /// <summary>The Sun's right ascension and declination of date, to about 0.01 degrees (Meeus 25, low precision).</summary>
    /// <param name="date">The instant.</param>
    /// <returns>Right ascension (0 to 360) and declination (-90 to 90), degrees.</returns>
    public static (double Ra, double Dec) Sun(DateTimeOffset date)
    {
        double n = JulianDate(date) - 2_451_545;
        double l = 280.460 + 0.9856474 * n;
        double g = (357.528 + 0.9856003 * n) * Rad;
        double lambda = (l + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2 * g)) * Rad;
        double epsilon = (23.439 - 0.0000004 * n) * Rad;
        return (Normalized(Math.Atan2(Math.Cos(epsilon) * Math.Sin(lambda), Math.Cos(lambda)) / Rad), Math.Asin(Math.Sin(epsilon) * Math.Sin(lambda)) / Rad);
    }

    /// <summary>Where the Sun is in the sky.</summary>
    /// <param name="date">The instant.</param>
    /// <param name="location">The observer.</param>
    /// <returns>The Sun's altitude and azimuth, without refraction.</returns>
    public static Horizontal SunPosition(DateTimeOffset date, GeoLocation location)
    {
        var s = Sun(date);
        return Horizontal(s.Ra, s.Dec, date, location);
    }

    /// <summary>Angle between two places in the sky.</summary>
    /// <param name="a">The first place.</param>
    /// <param name="b">The second place.</param>
    /// <returns>Degrees, 0 to 180 (NaN inputs give 0, as the clamp does in Swift).</returns>
    public static double Separation(Horizontal a, Horizontal b)
    {
        double c = Math.Sin(a.Altitude * Rad) * Math.Sin(b.Altitude * Rad)
            + Math.Cos(a.Altitude * Rad) * Math.Cos(b.Altitude * Rad) * Math.Cos((a.Azimuth - b.Azimuth) * Rad);
        return Math.Acos(SwiftMath.Max(-1, SwiftMath.Min(1, c))) / Rad;
    }
}
