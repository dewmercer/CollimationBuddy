// Packages/CollimationKit/Tests/CollimationKitTests/StarGuideTests.swift
//
// Purpose:
//   Tests for the star positions (against examples from Meeus, "Astronomical Algorithms"), the
//   suggestions and the pointing model.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SkyMathTests {
    /// A time in UTC.
    /// - Parameters:
    ///   - y: The year.
    ///   - mo: The month. Valid range: 1 to 12.
    ///   - d: The day. Valid range: 1 to 31.
    ///   - h: The hour. Valid range: 0 to 23.
    ///   - mi: The minute. Valid range: 0 to 59.
    ///   - s: The second. Valid range: 0 up to 60.
    /// - Returns: The time.
    static func utc(_ y: Int, _ mo: Int, _ d: Int, _ h: Int = 0, _ mi: Int = 0, _ s: Double = 0) -> Date {
        var c = DateComponents()
        (c.year, c.month, c.day, c.hour, c.minute) = (y, mo, d, h, mi)
        c.timeZone = TimeZone(identifier: "UTC")
        return Calendar(identifier: .gregorian).date(from: c)!.addingTimeInterval(s)
    }

    /// The sidereal time agrees with Meeus.
    @Test func siderealTimeMatchesMeeus() {
        // Meeus example 12.a: 1987 April 10, 0h UT → 13h10m46.3668s.
        let gmst = SkyMath.greenwichSiderealTime(Self.utc(1987, 4, 10))
        #expect(abs(gmst - (13 + 10.0 / 60 + 46.3668 / 3600) * 15) < 0.0005, "\(gmst)")
        // Example 12.b: 1987 April 10, 19h21m00s UT → 8h34m57.0896s.
        let later = SkyMath.greenwichSiderealTime(Self.utc(1987, 4, 10, 19, 21))
        #expect(abs(later - (8 + 34.0 / 60 + 57.0896 / 3600) * 15) < 0.0005, "\(later)")
    }

    /// Precession agrees with Meeus.
    @Test func precessionMatchesMeeus() {
        // Example 21.b (θ Persei, J2000 to 2028 Nov 13.19), less its proper motion (~1″).
        let p = SkyMath.precessFromJ2000(ra: 41.054063, dec: 49.227750, to: Self.utc(2028, 11, 13, 4, 33, 36))
        #expect(abs(p.ra - 41.547214) < 0.003, "\(p.ra)")
        #expect(abs(p.dec - 49.348483) < 0.003, "\(p.dec)")
    }

    /// Altitude and azimuth agree with Meeus.
    @Test func altitudeAndAzimuthMatchMeeus() {
        // Example 13.b: Venus from Washington, 1987 April 10, 19h21m UT. Meeus measures azimuth
        // from the south (68.0337°); from the north that is 248.0337°. Altitude 15.1249°.
        let washington = GeoLocation(latitude: 38 + 55.0 / 60 + 17.0 / 3600, longitude: -(77 + 3.0 / 60 + 56.0 / 3600))
        let h = SkyMath.horizontal(ra: 347.3193375, dec: -6.719892, at: Self.utc(1987, 4, 10, 19, 21), from: washington)
        #expect(abs(h.altitude - 15.1249) < 0.01, "\(h.altitude)")
        #expect(abs(h.azimuth - 248.0337) < 0.01, "\(h.azimuth)")
    }

    /// Polaris stands in the north, about as high as the latitude.
    @Test func polarisSitsAtTheLatitudeDueNorth() throws {
        let polaris = try #require(BrightStars.named("Polaris"))
        for lat in [20.0, 40.0, 51.5, 65.0] {
            let p = SkyMath.apparentPosition(raJ2000: polaris.ra, decJ2000: polaris.dec, at: Self.utc(2026, 12, 6, 22),
                                             from: GeoLocation(latitude: lat, longitude: -1))
            #expect(abs(p.altitude - lat) < 0.8, "\(lat): \(p.altitude)")
            #expect(abs(SkyMath.signedDifference(p.azimuth)) < 2, "\(p.azimuth)")
        }
    }

    /// The Sun's declination follows the seasons.
    @Test func sunDeclinationFollowsTheSeasons() {
        #expect(abs(SkyMath.sun(at: Self.utc(2024, 6, 20, 20, 51)).dec - 23.44) < 0.05)
        #expect(abs(SkyMath.sun(at: Self.utc(2024, 3, 20, 3, 6)).dec) < 0.05)
        #expect(abs(SkyMath.sun(at: Self.utc(2024, 12, 21, 9, 21)).dec + 23.44) < 0.05)
        // Noon in London in June: high in the south. Midnight: below the horizon.
        let london = GeoLocation(latitude: 51.5, longitude: -0.1)
        let noon = SkyMath.sunPosition(at: Self.utc(2024, 6, 21, 12, 2), from: london)
        #expect(abs(noon.altitude - 61.9) < 0.5 && abs(noon.azimuth - 180) < 3, "\(noon)")
        #expect(SkyMath.sunPosition(at: Self.utc(2024, 6, 21, 0), from: london).altitude < -10)
    }

    /// Refraction is about 2.6 arcminutes at 20 degrees, and none overhead.
    @Test func refractionIsAboutTwoArcminutesAtTwentyDegrees() {
        #expect(abs(SkyMath.refraction(trueAltitude: 20) * 60 - 2.6) < 0.2)
        #expect(SkyMath.refraction(trueAltitude: 90) * 3600 < 1)
    }
}

struct StarFinderTests {
    /// Only stars between the altitudes are suggested, the best first.
    @Test func suggestsOnlyStarsInsideTheAltitudeWindowBestFirst() {
        let date = SkyMathTests.utc(2026, 12, 6, 22), here = GeoLocation(latitude: 51.5, longitude: -0.1)
        let list = StarFinder.suggestions(at: date, from: here, minAltitude: 20, maxAltitude: 70, limit: 50)
        #expect(!list.isEmpty)
        #expect(list.allSatisfy { (20...70).contains($0.position.altitude) })
        // Everything in the window is listed (none missed).
        let inWindow = BrightStars.all.filter {
            let a = SkyMath.apparentPosition(raJ2000: $0.ra, decJ2000: $0.dec, at: date, from: here).altitude
            return (20...70).contains(a)
        }
        #expect(Set(list.map(\.name)) == Set(inWindow.map(\.name)))
        // A narrower window lists fewer.
        let high = StarFinder.suggestions(at: date, from: here, minAltitude: 50, maxAltitude: 70, limit: 50)
        #expect(high.count < list.count && high.allSatisfy { $0.position.altitude >= 50 })
        #expect(StarFinder.suggestions(at: date, from: here, limit: 3).count == 3)
    }

    /// The catalogue has sensible values, no name twice and no stars too close together.
    @Test func catalogIsSaneAndHasNoCloseDoubles() {
        #expect(Set(BrightStars.all.map(\.name)).count == BrightStars.all.count)
        #expect(BrightStars.all.allSatisfy { (0..<360).contains($0.ra) && (-90...90).contains($0.dec) && $0.magnitude < 3 })
        for name in ["Castor", "Mizar", "Albireo", "Algol", "Mira"] { #expect(BrightStars.named(name) == nil) }
        // Spot checks against well-known positions (J2000).
        #expect(abs(BrightStars.named("Vega")!.ra - 279.2347) < 0.01)
        #expect(abs(BrightStars.named("Vega")!.dec - 38.7837) < 0.01)
        #expect(abs(BrightStars.named("Sirius")!.dec + 16.7161) < 0.01)
    }
}

struct PointingModelTests {
    /// A level mount whose azimuth motor counts the other way and whose zero points are arbitrary.
    /// - Parameters:
    ///   - name: The star's name.
    ///   - az: Its azimuth in degrees.
    ///   - alt: Its altitude in degrees.
    ///   - azSign: Which way the azimuth motor counts: 1 or -1.
    ///   - altSign: Which way the altitude motor counts: 1 or -1.
    ///   - azZero: The azimuth motor's position at azimuth 0, in degrees.
    ///   - altZero: The altitude motor's position at altitude 0, in degrees.
    /// - Returns: The synced star.
    static func sync(_ name: String, az: Double, alt: Double, azSign: Double = -1, altSign: Double = 1,
                     azZero: Double = 123.4, altZero: Double = 300) -> SyncPoint {
        SyncPoint(name: name, sky: Horizontal(azimuth: az, altitude: alt),
                  azimuthAxis: SkyMath.normalized(azZero + azSign * az), altitudeAxis: SkyMath.normalized(altZero + altSign * alt))
    }

    /// With one synced star, the motors are assumed to turn the usual way.
    @Test func oneSyncAssumesTheUsualDirections() throws {
        var m = PointingModel()
        #expect(m.axisPositions(for: Horizontal(azimuth: 10, altitude: 10)) == nil)
        m.add(Self.sync("Vega", az: 100, alt: 50, azSign: 1))
        #expect(!m.directionsConfirmed)
        let p = try #require(m.axisPositions(for: Horizontal(azimuth: 120, altitude: 40)))
        #expect(abs(p.azimuth * 360 - SkyMath.normalized(123.4 + 120)) < 1e-9)
        #expect(abs(p.altitude * 360 - SkyMath.normalized(300 + 40)) < 1e-9)
    }

    /// Two synced stars show which way each motor turns.
    @Test func twoSyncsLearnWhichWayEachMotorTurns() throws {
        var m = PointingModel()
        m.add(Self.sync("Vega", az: 290, alt: 60))
        m.add(Self.sync("Capella", az: 40, alt: 30)) // across north: the azimuth difference wraps
        #expect(m.directionsConfirmed)
        #expect(m.azimuthSign == -1 && m.altitudeSign == 1)
        #expect(m.problem == nil)
        // A third star anywhere maps to where the motors would be.
        let target = Horizontal(azimuth: 200, altitude: 45)
        let p = try #require(m.axisPositions(for: target))
        let expected = Self.sync("x", az: 200, alt: 45)
        #expect(abs(SkyMath.signedDifference(p.azimuth * 360 - expected.azimuthAxis)) < 1e-6)
        #expect(abs(SkyMath.signedDifference(p.altitude * 360 - expected.altitudeAxis)) < 1e-6)
    }

    /// Synced stars too close together don't decide that.
    @Test func syncsTooCloseTogetherDoNotDecide() {
        var m = PointingModel()
        m.add(Self.sync("A", az: 100, alt: 50))
        m.add(Self.sync("B", az: 102, alt: 51))
        #expect(!m.directionsConfirmed)
    }

    /// A mount that isn't level is reported.
    @Test func aMountThatIsNotLevelIsReported() {
        var m = PointingModel()
        m.add(SyncPoint(name: "A", sky: Horizontal(azimuth: 100, altitude: 30), azimuthAxis: 10, altitudeAxis: 10))
        m.add(SyncPoint(name: "B", sky: Horizontal(azimuth: 160, altitude: 60), azimuthAxis: 40, altitudeAxis: 40))
        #expect(m.problem?.contains("azimuth motor turned 0.50°") == true, "\(m.problem ?? "")")
    }
}
