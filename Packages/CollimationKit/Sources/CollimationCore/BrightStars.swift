// Packages/CollimationKit/Sources/CollimationCore/BrightStars.swift
//
// Purpose:
//   The built-in catalogue of bright stars that the star guide suggests. Positions and magnitudes
//   are those of the Hipparcos Catalogue (ESA, 1997, SP-1200; VizieR I/239), rounded, with the
//   positions moved from epoch J1991.25 to J2000 by proper motion. The app credits it in Help,
//   under Acknowledgements.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A catalogue star: J2000 position (degrees) and visual magnitude.
public struct CatalogStar: Sendable, Equatable, Identifiable {
    public let name: String
    public let constellation: String
    public let ra: Double
    public let dec: Double
    public let magnitude: Double
    /// Shown with the suggestion.
    public let note: String?

    public var id: String { name }

    /// A star from its catalogue coordinates (J2000).
    /// - Parameters:
    ///   - name: The star's name.
    ///   - constellation: The constellation it is in.
    ///   - h: Right ascension, hours. Valid range: 0 to 23.
    ///   - m: Right ascension, minutes. Valid range: 0 to 59.
    ///   - s: Right ascension, seconds. Valid range: 0 up to 60.
    ///   - sign: 1 for a northern declination, -1 for a southern one.
    ///   - d: Declination, degrees without sign. Valid range: 0 to 90.
    ///   - dm: Declination, arcminutes. Valid range: 0 to 59.
    ///   - ds: Declination, arcseconds. Valid range: 0 up to 60.
    ///   - mag: Visual magnitude; smaller is brighter.
    ///   - note: Something to know when collimating on it, or nil.
    init(_ name: String, _ constellation: String, ra h: Double, _ m: Double, _ s: Double,
         dec sign: Double, _ d: Double, _ dm: Double, _ ds: Double, mag: Double, note: String? = nil) {
        self.name = name
        self.constellation = constellation
        ra = (h + m / 60 + s / 3600) * 15
        dec = sign * (d + dm / 60 + ds / 3600)
        magnitude = mag
        self.note = note
    }
}

/// Bright single stars for collimating, all over the sky. Close doubles (Castor, Mizar, Albireo…)
/// and strongly variable stars (Algol, Mira…) are left out: their rings would overlap or fade.
/// J2000 positions; the app precesses them to today.
public enum BrightStars {
    /// Every star in the catalogue.
    public static let all: [CatalogStar] = [
        CatalogStar("Polaris", "Ursa Minor", ra: 2, 31, 49.1, dec: 1, 89, 15, 51, mag: 2.0,
                    note: "Barely moves, so it stays put even without tracking."),
        CatalogStar("Kochab", "Ursa Minor", ra: 14, 50, 42.3, dec: 1, 74, 9, 20, mag: 2.1),
        CatalogStar("Dubhe", "Ursa Major", ra: 11, 3, 43.7, dec: 1, 61, 45, 4, mag: 1.8),
        CatalogStar("Merak", "Ursa Major", ra: 11, 1, 50.5, dec: 1, 56, 22, 57, mag: 2.3),
        CatalogStar("Alioth", "Ursa Major", ra: 12, 54, 1.7, dec: 1, 55, 57, 35, mag: 1.8),
        CatalogStar("Alkaid", "Ursa Major", ra: 13, 47, 32.4, dec: 1, 49, 18, 48, mag: 1.9),
        CatalogStar("Schedar", "Cassiopeia", ra: 0, 40, 30.4, dec: 1, 56, 32, 14, mag: 2.2),
        CatalogStar("Caph", "Cassiopeia", ra: 0, 9, 10.7, dec: 1, 59, 8, 59, mag: 2.3),
        CatalogStar("Alderamin", "Cepheus", ra: 21, 18, 34.8, dec: 1, 62, 35, 8, mag: 2.5),
        CatalogStar("Eltanin", "Draco", ra: 17, 56, 36.4, dec: 1, 51, 29, 20, mag: 2.2),
        CatalogStar("Mirfak", "Perseus", ra: 3, 24, 19.4, dec: 1, 49, 51, 40, mag: 1.8),
        CatalogStar("Capella", "Auriga", ra: 5, 16, 41.4, dec: 1, 45, 59, 53, mag: 0.1),
        CatalogStar("Menkalinan", "Auriga", ra: 5, 59, 31.7, dec: 1, 44, 56, 51, mag: 1.9),
        CatalogStar("Deneb", "Cygnus", ra: 20, 41, 25.9, dec: 1, 45, 16, 49, mag: 1.3),
        CatalogStar("Sadr", "Cygnus", ra: 20, 22, 13.7, dec: 1, 40, 15, 24, mag: 2.2),
        CatalogStar("Vega", "Lyra", ra: 18, 36, 56.3, dec: 1, 38, 47, 1, mag: 0.0),
        CatalogStar("Mirach", "Andromeda", ra: 1, 9, 43.9, dec: 1, 35, 37, 14, mag: 2.1),
        CatalogStar("Alpheratz", "Andromeda", ra: 0, 8, 23.3, dec: 1, 29, 5, 26, mag: 2.1),
        CatalogStar("Pollux", "Gemini", ra: 7, 45, 19.0, dec: 1, 28, 1, 34, mag: 1.2),
        CatalogStar("Elnath", "Taurus", ra: 5, 26, 17.5, dec: 1, 28, 36, 27, mag: 1.7),
        CatalogStar("Scheat", "Pegasus", ra: 23, 3, 46.5, dec: 1, 28, 4, 58, mag: 2.4),
        CatalogStar("Alphecca", "Corona Borealis", ra: 15, 34, 41.3, dec: 1, 26, 42, 53, mag: 2.2),
        CatalogStar("Hamal", "Aries", ra: 2, 7, 10.4, dec: 1, 23, 27, 45, mag: 2.0),
        CatalogStar("Kornephoros", "Hercules", ra: 16, 30, 13.2, dec: 1, 21, 29, 23, mag: 2.8),
        CatalogStar("Arcturus", "Boötes", ra: 14, 15, 39.7, dec: 1, 19, 10, 57, mag: -0.1),
        CatalogStar("Muphrid", "Boötes", ra: 13, 54, 41.1, dec: 1, 18, 23, 52, mag: 2.7),
        CatalogStar("Aldebaran", "Taurus", ra: 4, 35, 55.2, dec: 1, 16, 30, 33, mag: 0.9),
        CatalogStar("Markab", "Pegasus", ra: 23, 4, 45.7, dec: 1, 15, 12, 19, mag: 2.5),
        CatalogStar("Denebola", "Leo", ra: 11, 49, 3.6, dec: 1, 14, 34, 19, mag: 2.1),
        CatalogStar("Rasalhague", "Ophiuchus", ra: 17, 34, 56.1, dec: 1, 12, 33, 36, mag: 2.1),
        CatalogStar("Regulus", "Leo", ra: 10, 8, 22.3, dec: 1, 11, 58, 2, mag: 1.4),
        CatalogStar("Vindemiatrix", "Virgo", ra: 13, 2, 10.6, dec: 1, 10, 57, 33, mag: 2.8),
        CatalogStar("Enif", "Pegasus", ra: 21, 44, 11.2, dec: 1, 9, 52, 30, mag: 2.4),
        CatalogStar("Altair", "Aquila", ra: 19, 50, 47.0, dec: 1, 8, 52, 6, mag: 0.8),
        CatalogStar("Betelgeuse", "Orion", ra: 5, 55, 10.3, dec: 1, 7, 24, 25, mag: 0.5),
        CatalogStar("Unukalhai", "Serpens", ra: 15, 44, 16.1, dec: 1, 6, 25, 32, mag: 2.6),
        CatalogStar("Bellatrix", "Orion", ra: 5, 25, 7.9, dec: 1, 6, 20, 59, mag: 1.6),
        CatalogStar("Procyon", "Canis Minor", ra: 7, 39, 18.1, dec: 1, 5, 13, 30, mag: 0.4),
        CatalogStar("Menkar", "Cetus", ra: 3, 2, 16.8, dec: 1, 4, 5, 23, mag: 2.5),
        CatalogStar("Alnilam", "Orion", ra: 5, 36, 12.8, dec: -1, 1, 12, 7, mag: 1.7),
        CatalogStar("Rigel", "Orion", ra: 5, 14, 32.3, dec: -1, 8, 12, 6, mag: 0.2),
        CatalogStar("Alphard", "Hydra", ra: 9, 27, 35.2, dec: -1, 8, 39, 31, mag: 2.0),
        CatalogStar("Zubeneschamali", "Libra", ra: 15, 17, 0.4, dec: -1, 9, 22, 59, mag: 2.6),
        CatalogStar("Spica", "Virgo", ra: 13, 25, 11.6, dec: -1, 11, 9, 41, mag: 1.0),
        CatalogStar("Sabik", "Ophiuchus", ra: 17, 10, 22.7, dec: -1, 15, 43, 30, mag: 2.4),
        CatalogStar("Sirius", "Canis Major", ra: 6, 45, 8.9, dec: -1, 16, 42, 58, mag: -1.4),
        CatalogStar("Diphda", "Cetus", ra: 0, 43, 35.4, dec: -1, 17, 59, 12, mag: 2.0),
        CatalogStar("Antares", "Scorpius", ra: 16, 29, 24.5, dec: -1, 26, 25, 55, mag: 1.1),
        CatalogStar("Nunki", "Sagittarius", ra: 18, 55, 15.9, dec: -1, 26, 17, 48, mag: 2.1),
        CatalogStar("Fomalhaut", "Piscis Austrinus", ra: 22, 57, 39.0, dec: -1, 29, 37, 20, mag: 1.2),
        CatalogStar("Shaula", "Scorpius", ra: 17, 33, 36.5, dec: -1, 37, 6, 14, mag: 1.6),
        CatalogStar("Alnair", "Grus", ra: 22, 8, 14.0, dec: -1, 46, 57, 40, mag: 1.7),
        CatalogStar("Canopus", "Carina", ra: 6, 23, 57.1, dec: -1, 52, 41, 44, mag: -0.6),
        CatalogStar("Peacock", "Pavo", ra: 20, 25, 38.9, dec: -1, 56, 44, 6, mag: 1.9),
        CatalogStar("Achernar", "Eridanus", ra: 1, 37, 42.8, dec: -1, 57, 14, 12, mag: 0.5),
        CatalogStar("Mimosa", "Crux", ra: 12, 47, 43.3, dec: -1, 59, 41, 20, mag: 1.3),
        CatalogStar("Hadar", "Centaurus", ra: 14, 3, 49.4, dec: -1, 60, 22, 23, mag: 0.6),
    ]

    /// Finds a star by its name.
    /// - Parameter name: The name exactly as in the catalogue.
    /// - Returns: The star, or nil when it isn't in the catalogue.
    public static func named(_ name: String) -> CatalogStar? {
        all.first { $0.name == name }
    }
}
