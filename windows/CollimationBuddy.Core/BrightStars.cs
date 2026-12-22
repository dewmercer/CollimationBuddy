// windows/CollimationBuddy.Core/BrightStars.cs
// Purpose:
//   The bright single stars used for collimating (port of BrightStars.swift): CatalogStar and the
//   catalogue. The table was copied mechanically from the Swift file (same rows, order and values; the
//   commit message records how) and the sky parity test checks every row against Swift. Positions and
//   magnitudes are those of the Hipparcos Catalogue (ESA, 1997, SP-1200; VizieR I/239), as the Swift file
//   explains. The app credits it in Help, under Acknowledgements.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json.Serialization;

namespace CollimationBuddy.Core;

/// <summary>A catalogue star: J2000 position (degrees) and visual magnitude.</summary>
public sealed record CatalogStar
{
    /// <summary>Creates a star from sexagesimal coordinates, as the Swift initialiser does.</summary>
    /// <param name="name">Star name; unique in the catalogue.</param>
    /// <param name="constellation">Constellation name.</param>
    /// <param name="raHours">Right ascension hours, 0 to 24.</param>
    /// <param name="raMinutes">Right ascension minutes, 0 to 60.</param>
    /// <param name="raSeconds">Right ascension seconds, 0 to 60.</param>
    /// <param name="decSign">+1 for north, -1 for south.</param>
    /// <param name="decDegrees">Declination degrees, 0 to 90.</param>
    /// <param name="decMinutes">Declination arcminutes, 0 to 60.</param>
    /// <param name="decSeconds">Declination arcseconds, 0 to 60.</param>
    /// <param name="mag">Visual magnitude.</param>
    /// <param name="note">Shown with the suggestion; null for none.</param>
    internal CatalogStar(string name, string constellation, double raHours, double raMinutes, double raSeconds,
        double decSign, double decDegrees, double decMinutes, double decSeconds, double mag, string? note = null)
    {
        Name = name;
        Constellation = constellation;
        Ra = (raHours + raMinutes / 60 + raSeconds / 3600) * 15;
        Dec = decSign * (decDegrees + decMinutes / 60 + decSeconds / 3600);
        Magnitude = mag;
        Note = note;
    }

    /// <summary>Star name.</summary>
    public string Name { get; }

    /// <summary>Constellation name.</summary>
    public string Constellation { get; }

    /// <summary>J2000 right ascension, degrees, 0 to 360.</summary>
    public double Ra { get; }

    /// <summary>J2000 declination, degrees, -90 to 90.</summary>
    public double Dec { get; }

    /// <summary>Visual magnitude.</summary>
    public double Magnitude { get; }

    /// <summary>Shown with the suggestion; null for none.</summary>
    public string? Note { get; }

    /// <summary>Identity: the name.</summary>
    [JsonIgnore]
    public string Id => Name;
}

/// <summary>
/// Bright single stars for collimating, all over the sky. Close doubles (Castor, Mizar, Albireo...)
/// and strongly variable stars (Algol, Mira...) are left out: their rings would overlap or fade.
/// J2000 positions; the app precesses them to today.
/// </summary>
public static class BrightStars
{
    /// <summary>Every catalogue star, brightest-first order not implied: north to south by declination, as in Swift. Read-only.</summary>
    public static IReadOnlyList<CatalogStar> All { get; } = new List<CatalogStar>
    {
        new("Polaris", "Ursa Minor", 2, 31, 49.1, 1, 89, 15, 51, mag: 2.0, note: "Barely moves, so it stays put even without tracking."),
        new("Kochab", "Ursa Minor", 14, 50, 42.3, 1, 74, 9, 20, mag: 2.1),
        new("Dubhe", "Ursa Major", 11, 3, 43.7, 1, 61, 45, 4, mag: 1.8),
        new("Merak", "Ursa Major", 11, 1, 50.5, 1, 56, 22, 57, mag: 2.3),
        new("Alioth", "Ursa Major", 12, 54, 1.7, 1, 55, 57, 35, mag: 1.8),
        new("Alkaid", "Ursa Major", 13, 47, 32.4, 1, 49, 18, 48, mag: 1.9),
        new("Schedar", "Cassiopeia", 0, 40, 30.4, 1, 56, 32, 14, mag: 2.2),
        new("Caph", "Cassiopeia", 0, 9, 10.7, 1, 59, 8, 59, mag: 2.3),
        new("Alderamin", "Cepheus", 21, 18, 34.8, 1, 62, 35, 8, mag: 2.5),
        new("Eltanin", "Draco", 17, 56, 36.4, 1, 51, 29, 20, mag: 2.2),
        new("Mirfak", "Perseus", 3, 24, 19.4, 1, 49, 51, 40, mag: 1.8),
        new("Capella", "Auriga", 5, 16, 41.4, 1, 45, 59, 53, mag: 0.1),
        new("Menkalinan", "Auriga", 5, 59, 31.7, 1, 44, 56, 51, mag: 1.9),
        new("Deneb", "Cygnus", 20, 41, 25.9, 1, 45, 16, 49, mag: 1.3),
        new("Sadr", "Cygnus", 20, 22, 13.7, 1, 40, 15, 24, mag: 2.2),
        new("Vega", "Lyra", 18, 36, 56.3, 1, 38, 47, 1, mag: 0.0),
        new("Mirach", "Andromeda", 1, 9, 43.9, 1, 35, 37, 14, mag: 2.1),
        new("Alpheratz", "Andromeda", 0, 8, 23.3, 1, 29, 5, 26, mag: 2.1),
        new("Pollux", "Gemini", 7, 45, 19.0, 1, 28, 1, 34, mag: 1.2),
        new("Elnath", "Taurus", 5, 26, 17.5, 1, 28, 36, 27, mag: 1.7),
        new("Scheat", "Pegasus", 23, 3, 46.5, 1, 28, 4, 58, mag: 2.4),
        new("Alphecca", "Corona Borealis", 15, 34, 41.3, 1, 26, 42, 53, mag: 2.2),
        new("Hamal", "Aries", 2, 7, 10.4, 1, 23, 27, 45, mag: 2.0),
        new("Kornephoros", "Hercules", 16, 30, 13.2, 1, 21, 29, 23, mag: 2.8),
        new("Arcturus", "Boötes", 14, 15, 39.7, 1, 19, 10, 57, mag: -0.1),
        new("Muphrid", "Boötes", 13, 54, 41.1, 1, 18, 23, 52, mag: 2.7),
        new("Aldebaran", "Taurus", 4, 35, 55.2, 1, 16, 30, 33, mag: 0.9),
        new("Markab", "Pegasus", 23, 4, 45.7, 1, 15, 12, 19, mag: 2.5),
        new("Denebola", "Leo", 11, 49, 3.6, 1, 14, 34, 19, mag: 2.1),
        new("Rasalhague", "Ophiuchus", 17, 34, 56.1, 1, 12, 33, 36, mag: 2.1),
        new("Regulus", "Leo", 10, 8, 22.3, 1, 11, 58, 2, mag: 1.4),
        new("Vindemiatrix", "Virgo", 13, 2, 10.6, 1, 10, 57, 33, mag: 2.8),
        new("Enif", "Pegasus", 21, 44, 11.2, 1, 9, 52, 30, mag: 2.4),
        new("Altair", "Aquila", 19, 50, 47.0, 1, 8, 52, 6, mag: 0.8),
        new("Betelgeuse", "Orion", 5, 55, 10.3, 1, 7, 24, 25, mag: 0.5),
        new("Unukalhai", "Serpens", 15, 44, 16.1, 1, 6, 25, 32, mag: 2.6),
        new("Bellatrix", "Orion", 5, 25, 7.9, 1, 6, 20, 59, mag: 1.6),
        new("Procyon", "Canis Minor", 7, 39, 18.1, 1, 5, 13, 30, mag: 0.4),
        new("Menkar", "Cetus", 3, 2, 16.8, 1, 4, 5, 23, mag: 2.5),
        new("Alnilam", "Orion", 5, 36, 12.8, -1, 1, 12, 7, mag: 1.7),
        new("Rigel", "Orion", 5, 14, 32.3, -1, 8, 12, 6, mag: 0.2),
        new("Alphard", "Hydra", 9, 27, 35.2, -1, 8, 39, 31, mag: 2.0),
        new("Zubeneschamali", "Libra", 15, 17, 0.4, -1, 9, 22, 59, mag: 2.6),
        new("Spica", "Virgo", 13, 25, 11.6, -1, 11, 9, 41, mag: 1.0),
        new("Sabik", "Ophiuchus", 17, 10, 22.7, -1, 15, 43, 30, mag: 2.4),
        new("Sirius", "Canis Major", 6, 45, 8.9, -1, 16, 42, 58, mag: -1.4),
        new("Diphda", "Cetus", 0, 43, 35.4, -1, 17, 59, 12, mag: 2.0),
        new("Antares", "Scorpius", 16, 29, 24.5, -1, 26, 25, 55, mag: 1.1),
        new("Nunki", "Sagittarius", 18, 55, 15.9, -1, 26, 17, 48, mag: 2.1),
        new("Fomalhaut", "Piscis Austrinus", 22, 57, 39.0, -1, 29, 37, 20, mag: 1.2),
        new("Shaula", "Scorpius", 17, 33, 36.5, -1, 37, 6, 14, mag: 1.6),
        new("Alnair", "Grus", 22, 8, 14.0, -1, 46, 57, 40, mag: 1.7),
        new("Canopus", "Carina", 6, 23, 57.1, -1, 52, 41, 44, mag: -0.6),
        new("Peacock", "Pavo", 20, 25, 38.9, -1, 56, 44, 6, mag: 1.9),
        new("Achernar", "Eridanus", 1, 37, 42.8, -1, 57, 14, 12, mag: 0.5),
        new("Mimosa", "Crux", 12, 47, 43.3, -1, 59, 41, 20, mag: 1.3),
        new("Hadar", "Centaurus", 14, 3, 49.4, -1, 60, 22, 23, mag: 0.6),
    }.AsReadOnly();

    /// <summary>Finds a star by name.</summary>
    /// <param name="name">The exact name, for example "Vega".</param>
    /// <returns>The first star with that name, or null when there is none (or <paramref name="name"/> is null).</returns>
    public static CatalogStar? Named(string name) => All.FirstOrDefault(s => s.Name == name);
}
