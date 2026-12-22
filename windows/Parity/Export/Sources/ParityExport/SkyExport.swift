// windows/Parity/Export/Sources/ParityExport/SkyExport.swift
// Purpose:
//   Writes windows/Parity/sky/: SkyMath results for a spread of dates and places, the bright-star
//   catalogue, the star finder's selections, and PointingModel / StarGuideState states, so the C#
//   SkyMath, BrightStars, StarFinder, PointingModel and StarGuideState can be held to Swift.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CollimationCore
import Foundation

/// Builds a UTC date from calendar parts with the Gregorian calendar (dates after 1582 only).
/// - Parameters:
///   - y: Year.
///   - mo: Month, 1...12.
///   - d: Day of month.
///   - h: Hour, 0...23.
///   - mi: Minute, 0...59.
///   - s: Extra seconds added to the result.
/// - Returns: The date.
func skyDate(_ y: Int, _ mo: Int, _ d: Int, _ h: Int = 0, _ mi: Int = 0, _ s: Double = 0) -> Date {
    var c = DateComponents()
    (c.year, c.month, c.day, c.hour, c.minute) = (y, mo, d, h, mi)
    c.timeZone = TimeZone(identifier: "UTC")
    return Calendar(identifier: .gregorian).date(from: c)!.addingTimeInterval(s)
}

/// A position as fixtures record it: the azimuth and altitude plus the compass point name.
struct SkyPoint: Encodable {
    /// Azimuth from north toward east, degrees.
    let azimuth: Double
    /// Altitude, degrees.
    let altitude: Double
    /// `Horizontal.compassPoint`.
    let compass: String

    /// Copies a position.
    /// - Parameter h: The position.
    init(_ h: Horizontal) {
        azimuth = h.azimuth; altitude = h.altitude; compass = h.compassPoint
    }
}

/// Sidereal time, sun and precession for one date.
struct TimeRow: Encodable {
    /// The date, seconds since 2001-01-01 UTC.
    let date: Double
    /// `SkyMath.julianDate`.
    let julianDate: Double
    /// `SkyMath.greenwichSiderealTime`.
    let gmst: Double
    /// Sun right ascension, degrees.
    let sunRa: Double
    /// Sun declination, degrees.
    let sunDec: Double
    /// Precession of a few J2000 positions to this date.
    let precessed: [PrecessRow]
}

/// One precession input and its result.
struct PrecessRow: Encodable {
    /// J2000 right ascension, degrees.
    let raIn: Double
    /// J2000 declination, degrees.
    let decIn: Double
    /// Right ascension of date, degrees.
    let ra: Double
    /// Declination of date, degrees.
    let dec: Double
}

/// The `time` fixture file.
struct TimeFixture: Encodable {
    /// Always "time".
    let kind = "time"
    /// Case id.
    let id = "time"
    /// One row per date.
    let rows: [TimeRow]
}

/// A star's apparent position.
struct StarRow: Encodable {
    /// Star name.
    let name: String
    /// Apparent position.
    let apparent: SkyPoint
}

/// A raw right ascension / declination probe.
struct ProbeRow: Encodable {
    /// Right ascension of date, degrees.
    let ra: Double
    /// Declination of date, degrees.
    let dec: Double
    /// `SkyMath.horizontal` without refraction.
    let horizontal: SkyPoint
}

/// Everything computed for one place and date.
struct PositionRow: Encodable {
    /// Latitude, degrees.
    let latitude: Double
    /// Longitude, degrees.
    let longitude: Double
    /// `GeoLocation.text`.
    let text: String
    /// The date, seconds since 2001-01-01 UTC.
    let date: Double
    /// The Sun's position.
    let sun: SkyPoint
    /// Raw probes.
    let probes: [ProbeRow]
    /// Catalogue stars.
    let stars: [StarRow]
}

/// The `positions` fixture file.
struct PositionsFixture: Encodable {
    /// Always "positions".
    let kind = "positions"
    /// Case id.
    let id = "positions"
    /// One row per place and date.
    let rows: [PositionRow]
}

/// Small scalar functions: normalisation, refraction, separation, text.
struct MiscFixture: Encodable {
    /// Always "misc".
    let kind = "misc"
    /// Case id.
    let id = "misc"
    /// Inputs to `normalized` and `signedDifference`.
    let angles: [Double]
    /// `SkyMath.normalized` of each angle.
    let normalized: [Double]
    /// `SkyMath.signedDifference` of each angle.
    let signedDifference: [Double]
    /// Inputs to `refraction`.
    let altitudes: [Double]
    /// `SkyMath.refraction` of each altitude.
    let refraction: [Double]
    /// Pairs of positions (azimuth, altitude, azimuth, altitude).
    let separationInputs: [[Double]]
    /// `SkyMath.separation` of each pair.
    let separation: [Double]
    /// Azimuths for the compass point test.
    let azimuths: [Double]
    /// `compassPoint` of each azimuth.
    let compass: [String]
    /// Locations (latitude, longitude).
    let locations: [[Double]]
    /// `GeoLocation.text` of each location.
    let texts: [String]
    /// Sun altitudes for `StarGuideState.sunIsUp`; -1000 stands for nil.
    let sunAltitudes: [Double]
    /// `sunIsUp` for each.
    let sunIsUp: [Bool]
}

/// One catalogue row.
struct CatalogRow: Encodable {
    /// Star name.
    let name: String
    /// Constellation.
    let constellation: String
    /// J2000 right ascension, degrees.
    let ra: Double
    /// J2000 declination, degrees.
    let dec: Double
    /// Visual magnitude.
    let magnitude: Double
    /// The suggestion note, if any.
    let note: String?
}

/// The `catalog` fixture file.
struct CatalogFixture: Encodable {
    /// Always "catalog".
    let kind = "catalog"
    /// Case id.
    let id = "catalog"
    /// Every star in `BrightStars.all`, in order.
    let stars: [CatalogRow]
}

/// One `StarFinder.suggestions` call and its result.
struct FinderCase: Encodable {
    /// Case id.
    let id: String
    /// The date, seconds since 2001-01-01 UTC.
    let date: Double
    /// Latitude, degrees.
    let latitude: Double
    /// Longitude, degrees.
    let longitude: Double
    /// Lower altitude limit.
    let minAltitude: Double
    /// Upper altitude limit.
    let maxAltitude: Double
    /// Maximum number of suggestions.
    let limit: Int
    /// The suggestions, best first.
    let suggestions: [StarSuggestion]
}

/// A `StarFinder.position(of:)` call.
struct FinderPosition: Encodable {
    /// Star name asked for.
    let name: String
    /// The position, or nil (omitted) for an unknown name.
    let position: Horizontal?
}

/// The `finder` fixture file.
struct FinderFixture: Encodable {
    /// Always "finder".
    let kind = "finder"
    /// Case id.
    let id = "finder"
    /// Selections.
    let cases: [FinderCase]
    /// Date for the `positions` list, seconds since 2001-01-01 UTC.
    let positionDate: Double
    /// Latitude for the `positions` list.
    let positionLatitude: Double
    /// Longitude for the `positions` list.
    let positionLongitude: Double
    /// `StarFinder.position(of:)` results.
    let positions: [FinderPosition]
}

/// Axis positions for one target.
struct AxisRow: Encodable {
    /// Target azimuth, degrees.
    let azimuth: Double
    /// Target altitude, degrees.
    let altitude: Double
    /// Motor azimuth, fraction of a turn; omitted when the model has no syncs.
    let azimuthTurns: Double?
    /// Motor altitude, fraction of a turn; omitted when the model has no syncs.
    let altitudeTurns: Double?
}

/// A sequence of syncs and the model after each.
struct PointingCase: Encodable {
    /// Always "pointing".
    let kind = "pointing"
    /// Case id.
    let id: String
    /// The syncs added in order.
    let syncs: [SyncPoint]
    /// The model (Codable) after each add.
    let states: [PointingModel]
    /// `isUsable` after each add.
    let usable: [Bool]
    /// `directionsConfirmed` after each add.
    let confirmed: [Bool]
    /// Axis positions for targets after the last add.
    let axes: [AxisRow]
    /// The model after `clear()`.
    let cleared: PointingModel
}

/// The `state` fixture: encoded StarGuideState values.
struct StateFixture: Encodable {
    /// Always "state".
    let kind = "state"
    /// Case id.
    let id = "state"
    /// A default state.
    let defaults: StarGuideState
    /// A populated state.
    let full: StarGuideState
}

/// A sync as the Swift test helper builds it: a level mount with arbitrary zero points.
/// - Parameters:
///   - name: Star name.
///   - az: Sky azimuth, degrees.
///   - alt: Sky altitude, degrees.
///   - azSign: Direction the azimuth motor counts.
///   - altSign: Direction the altitude motor counts.
///   - azZero: Azimuth motor zero point.
///   - altZero: Altitude motor zero point.
/// - Returns: The sync point.
func skySync(_ name: String, az: Double, alt: Double, azSign: Double = -1, altSign: Double = 1,
             azZero: Double = 123.4, altZero: Double = 300) -> SyncPoint {
    SyncPoint(name: name, sky: Horizontal(azimuth: az, altitude: alt),
              azimuthAxis: SkyMath.normalized(azZero + azSign * az),
              altitudeAxis: SkyMath.normalized(altZero + altSign * alt))
}

/// Builds the time fixture.
/// - Returns: The fixture.
func skyTimeFixture() -> TimeFixture {
    let dates = [skyDate(1900, 1, 1, 12), skyDate(1987, 4, 10), skyDate(1987, 4, 10, 19, 21),
                 skyDate(2000, 1, 1, 12), skyDate(2024, 6, 21, 12, 2), skyDate(2026, 12, 6, 22),
                 skyDate(2028, 11, 13, 4, 33, 36), skyDate(2100, 7, 1, 3, 15), skyDate(2500, 1, 1),
                 Date(timeIntervalSinceReferenceDate: -5.0e9), Date(timeIntervalSinceReferenceDate: 1.0e10)]
    let inputs: [(Double, Double)] = [(41.054063, 49.22775), (279.2347, 38.7837), (37.95, 89.2641), (180, -60), (0, 0), (359.9, -89.9)]
    let rows = dates.map { d -> TimeRow in
        let sun = SkyMath.sun(at: d)
        let precessed = inputs.map { i -> PrecessRow in
            let p = SkyMath.precessFromJ2000(ra: i.0, dec: i.1, to: d)
            return PrecessRow(raIn: i.0, decIn: i.1, ra: p.ra, dec: p.dec)
        }
        return TimeRow(date: d.timeIntervalSinceReferenceDate, julianDate: SkyMath.julianDate(d),
                       gmst: SkyMath.greenwichSiderealTime(d), sunRa: sun.ra, sunDec: sun.dec, precessed: precessed)
    }
    return TimeFixture(rows: rows)
}

/// Builds the positions fixture.
/// - Returns: The fixture.
func skyPositionsFixture() -> PositionsFixture {
    let places: [(Double, Double)] = [(51.5, -0.1), (0, 0), (-33.87, 151.21), (69.65, 18.96), (90, 0), (-90, 0),
                                      (0, 180), (51, -180), (-45, 179.9)]
    let dates = [skyDate(2026, 12, 6, 22), skyDate(2024, 6, 21), skyDate(2024, 12, 21, 12), skyDate(2024, 3, 20, 3, 6),
                 skyDate(2100, 1, 1), skyDate(1950, 6, 15, 18, 30)]
    let probes: [(Double, Double)] = [(100, 20), (347.3193375, -6.719892)]
    let names = ["Polaris", "Sirius", "Vega", "Hadar"]
    var rows: [PositionRow] = []
    for p in places {
        let here = GeoLocation(latitude: p.0, longitude: p.1)
        for d in dates {
            rows.append(PositionRow(
                latitude: p.0, longitude: p.1, text: here.text, date: d.timeIntervalSinceReferenceDate,
                sun: SkyPoint(SkyMath.sunPosition(at: d, from: here)),
                probes: probes.map { ProbeRow(ra: $0.0, dec: $0.1, horizontal: SkyPoint(SkyMath.horizontal(ra: $0.0, dec: $0.1, at: d, from: here))) },
                stars: names.map { StarRow(name: $0, apparent: SkyPoint(StarFinder.position(of: $0, at: d, from: here)!)) }))
        }
    }
    return PositionsFixture(rows: rows)
}

/// Builds the misc fixture.
/// - Returns: The fixture.
func skyMiscFixture() -> MiscFixture {
    let angles: [Double] = [0, 45, 179.999, 180, 359.999, 360, 361, -0.5, -180, -180.001, -360, -720.5, 1e6, -1e6 - 0.25, 12345.6789]
    let alts: [Double] = [-5, -1.0001, -1, -0.999, -0.5, 0, 0.5, 5, 10, 20, 45, 80, 90, 100]
    let pairs: [[Double]] = [[0, 0, 0, 0], [0, 0, 90, 0], [0, 0, 180, 0], [10, 89, 190, 89], [350, 10, 10, 10],
                             [45, 30, 225, -30], [123.4, 56.7, 321.0, -12.3], [0, 90, 123, 90]]
    let azimuths: [Double] = [0, 22.4, 22.5, 45, 67.5, 90, 135, 180, 225, 270, 315, 337.5, 337.4, 359.9, 360, 720, -22.5, -45, -0.001]
    let places: [[Double]] = [[51.5, -0.1], [-33.87, 151.21], [0, 0], [-0.04, -0.06], [90, 180], [-90, -180],
                              [51.45, 0.05], [12.25, -12.35], [1e-9, -1e-9]]
    let sunAlts: [Double] = [-1000, -90, -6.0001, -6, -5.9999, 0, 20]
    return MiscFixture(
        angles: angles, normalized: angles.map(SkyMath.normalized), signedDifference: angles.map(SkyMath.signedDifference),
        altitudes: alts, refraction: alts.map { SkyMath.refraction(trueAltitude: $0) },
        separationInputs: pairs,
        separation: pairs.map { SkyMath.separation(Horizontal(azimuth: $0[0], altitude: $0[1]), Horizontal(azimuth: $0[2], altitude: $0[3])) },
        azimuths: azimuths, compass: azimuths.map { Horizontal(azimuth: $0, altitude: 0).compassPoint },
        locations: places, texts: places.map { GeoLocation(latitude: $0[0], longitude: $0[1]).text },
        sunAltitudes: sunAlts,
        sunIsUp: sunAlts.map { a -> Bool in
            var s = StarGuideState()
            s.sunAltitude = a == -1000 ? nil : a
            return s.sunIsUp
        })
}

/// Builds the catalogue fixture.
/// - Returns: The fixture.
func skyCatalogFixture() -> CatalogFixture {
    CatalogFixture(stars: BrightStars.all.map {
        CatalogRow(name: $0.name, constellation: $0.constellation, ra: $0.ra, dec: $0.dec, magnitude: $0.magnitude, note: $0.note)
    })
}

/// Builds the finder fixture.
/// - Returns: The fixture.
func skyFinderFixture() -> FinderFixture {
    let defs: [(String, Date, Double, Double, Double, Double, Int)] = [
        ("london-dec", skyDate(2026, 12, 6, 22), 51.5, -0.1, 20, 70, 12),
        ("london-all", skyDate(2026, 12, 6, 22), 51.5, -0.1, 20, 70, 100),
        ("london-high", skyDate(2026, 12, 6, 22), 51.5, -0.1, 50, 70, 50),
        ("london-limit3", skyDate(2026, 12, 6, 22), 51.5, -0.1, 20, 70, 3),
        ("london-limit0", skyDate(2026, 12, 6, 22), 51.5, -0.1, 20, 70, 0),
        ("sydney-jun", skyDate(2024, 6, 21, 12), -33.87, 151.21, 20, 70, 12),
        ("equator", skyDate(2024, 3, 20, 3, 6), 0, 0, 20, 70, 12),
        ("tromso-dec", skyDate(2024, 12, 21, 12), 69.65, 18.96, 20, 70, 12),
        ("north-pole", skyDate(2026, 12, 6, 22), 90, 0, 20, 70, 12),
        ("south-pole", skyDate(2026, 12, 6, 22), -90, 0, 20, 70, 12),
        ("dateline", skyDate(2026, 6, 1, 14), 0, 180, 20, 70, 12),
        ("future", skyDate(2100, 1, 1), 40, -100, 20, 70, 12),
        ("past", skyDate(1950, 6, 15, 18, 30), -45, 170, 20, 70, 12),
        ("empty-window", skyDate(2026, 12, 6, 22), 51.5, -0.1, 95, 100, 12),
        ("inverted-window", skyDate(2026, 12, 6, 22), 51.5, -0.1, 70, 20, 12),
    ]
    let cases = defs.map { d -> FinderCase in
        FinderCase(id: d.0, date: d.1.timeIntervalSinceReferenceDate, latitude: d.2, longitude: d.3,
                   minAltitude: d.4, maxAltitude: d.5, limit: d.6,
                   suggestions: StarFinder.suggestions(at: d.1, from: GeoLocation(latitude: d.2, longitude: d.3),
                                                       minAltitude: d.4, maxAltitude: d.5, limit: d.6))
    }
    let date = skyDate(2026, 12, 6, 22), here = GeoLocation(latitude: 51.5, longitude: -0.1)
    let positions = ["Vega", "Sirius", "Hadar", "Castor", ""].map {
        FinderPosition(name: $0, position: StarFinder.position(of: $0, at: date, from: here))
    }
    return FinderFixture(cases: cases, positionDate: date.timeIntervalSinceReferenceDate,
                         positionLatitude: 51.5, positionLongitude: -0.1, positions: positions)
}

/// Runs a sequence of syncs through a PointingModel.
/// - Parameters:
///   - id: Case id.
///   - syncs: The syncs to add in order.
/// - Returns: The case with every intermediate state.
func pointingCase(_ id: String, _ syncs: [SyncPoint]) -> PointingCase {
    var m = PointingModel()
    var states: [PointingModel] = [], usable: [Bool] = [], confirmed: [Bool] = []
    for s in syncs {
        m.add(s)
        states.append(m); usable.append(m.isUsable); confirmed.append(m.directionsConfirmed)
    }
    let targets: [(Double, Double)] = [(120, 40), (200, 45), (0, 0), (359.5, 89), (10, -5)]
    let axes = targets.map { t -> AxisRow in
        let p = m.axisPositions(for: Horizontal(azimuth: t.0, altitude: t.1))
        return AxisRow(azimuth: t.0, altitude: t.1, azimuthTurns: p?.azimuth, altitudeTurns: p?.altitude)
    }
    var c = m
    c.clear()
    return PointingCase(id: id, syncs: syncs, states: states, usable: usable, confirmed: confirmed, axes: axes, cleared: c)
}

/// Builds every pointing case.
/// - Returns: The cases.
func pointingCases() -> [PointingCase] {
    var many: [SyncPoint] = []
    for i in 0..<10 { many.append(skySync("S\(i)", az: Double(i) * 30, alt: 20 + Double(i) * 5)) }
    return [
        pointingCase("empty", []),
        pointingCase("one-sync", [skySync("Vega", az: 100, alt: 50, azSign: 1)]),
        pointingCase("two-syncs", [skySync("Vega", az: 290, alt: 60), skySync("Capella", az: 40, alt: 30)]),
        pointingCase("too-close", [skySync("A", az: 100, alt: 50), skySync("B", az: 102, alt: 51)]),
        pointingCase("not-level", [
            SyncPoint(name: "A", sky: Horizontal(azimuth: 100, altitude: 30), azimuthAxis: 10, altitudeAxis: 10),
            SyncPoint(name: "B", sky: Horizontal(azimuth: 160, altitude: 60), azimuthAxis: 40, altitudeAxis: 40)]),
        pointingCase("alt-not-level", [
            SyncPoint(name: "A", sky: Horizontal(azimuth: 100, altitude: 30), azimuthAxis: 10, altitudeAxis: 10),
            SyncPoint(name: "B", sky: Horizontal(azimuth: 106, altitude: 60), azimuthAxis: 16, altitudeAxis: 100)]),
        pointingCase("ten-syncs", many),
    ]
}

/// Builds the state fixture.
/// - Returns: The fixture.
func skyStateFixture() -> StateFixture {
    var full = StarGuideState()
    full.minAltitude = 25; full.maxAltitude = 65
    full.location = GeoLocation(latitude: 51.5, longitude: -0.1)
    full.locationProblem = "Not found yet."
    full.sunAltitude = -12.5
    full.suggestions = StarFinder.suggestions(at: skyDate(2026, 12, 6, 22), from: full.location!, limit: 2)
    full.syncedStars = ["Vega", "Capella"]
    full.directionsConfirmed = true
    full.modelProblem = "Check the mount."
    full.message = "Synced on Vega."
    return StateFixture(defaults: StarGuideState(), full: full)
}

/// Writes the sky fixtures under `root/sky`.
/// - Parameter root: Output directory (windows/Parity).
/// - Throws: File system or encoding errors.
func exportSky(to root: URL) throws {
    let dir = root.appendingPathComponent("sky")
    try? FileManager.default.removeItem(at: dir)
    try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let encoder = fixtureEncoder()
    var index: [String] = []
    /// Writes a fixture and adds it to the index.
    func write<T: Encodable>(_ id: String, _ value: T) throws {
        try encoder.encode(value).fixtureWrite(to: dir.appendingPathComponent("\(id).json"))
        index.append(id)
    }
    try write("time", skyTimeFixture())
    try write("positions", skyPositionsFixture())
    try write("misc", skyMiscFixture())
    try write("catalog", skyCatalogFixture())
    try write("finder", skyFinderFixture())
    for c in pointingCases() { try write("pointing-\(c.id)", c) }
    try write("state", skyStateFixture())
    try canonicalJSON(JSONEncoder().encode(index)).fixtureWrite(to: dir.appendingPathComponent("index.json"))
    print("sky: \(index.count) cases")
}
