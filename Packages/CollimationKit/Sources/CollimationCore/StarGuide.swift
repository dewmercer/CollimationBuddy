import Foundation

/// A star worth collimating on now, with where it is.
public struct StarSuggestion: Codable, Sendable, Equatable, Identifiable {
    public var name: String
    public var constellation: String
    public var magnitude: Double
    public var position: Horizontal
    public var note: String?

    public var id: String { name }

    public init(name: String, constellation: String, magnitude: Double, position: Horizontal, note: String? = nil) {
        self.name = name
        self.constellation = constellation
        self.magnitude = magnitude
        self.position = position
        self.note = note
    }
}

public enum StarFinder {
    public static let defaultMinAltitude = 20.0
    public static let defaultMaxAltitude = 70.0

    /// Bright stars between the altitudes, best first: higher (steadier air) and not too faint.
    public static func suggestions(
        at date: Date, from location: GeoLocation,
        minAltitude: Double = defaultMinAltitude, maxAltitude: Double = defaultMaxAltitude,
        limit: Int = 12, catalog: [CatalogStar] = BrightStars.all
    ) -> [StarSuggestion] {
        let candidates = catalog.compactMap { star -> (StarSuggestion, Double)? in
            let p = SkyMath.apparentPosition(raJ2000: star.ra, decJ2000: star.dec, at: date, from: location)
            guard p.altitude >= minAltitude, p.altitude <= maxAltitude else { return nil }
            let score = p.altitude - 6 * max(0, star.magnitude - 2.5)
            return (StarSuggestion(name: star.name, constellation: star.constellation, magnitude: star.magnitude,
                                   position: p, note: star.note), score)
        }
        return candidates.sorted { $0.1 > $1.1 }.prefix(limit).map(\.0)
    }

    /// Where a catalogue star is now.
    public static func position(of name: String, at date: Date, from location: GeoLocation) -> Horizontal? {
        BrightStars.named(name).map {
            SkyMath.apparentPosition(raJ2000: $0.ra, decJ2000: $0.dec, at: date, from: location)
        }
    }
}

/// A star centred in the camera, with the mount's axis positions at that moment.
public struct SyncPoint: Codable, Sendable, Equatable {
    public var name: String
    public var sky: Horizontal
    /// Axis positions, degrees (a motor reports a fraction of a turn).
    public var azimuthAxis: Double
    public var altitudeAxis: Double

    public init(name: String, sky: Horizontal, azimuthAxis: Double, altitudeAxis: Double) {
        self.name = name
        self.sky = sky
        self.azimuthAxis = azimuthAxis
        self.altitudeAxis = altitudeAxis
    }
}

/// Maps the sky to motor positions for an alt-az mount, learned from synced stars.
///
/// The motors know only how far they have turned since power-on, not where they point; the
/// alignment done on the hand control lives in the hand control. So the app learns the link
/// itself: each axis is taken to turn one degree per degree of sky (a level mount), offset by
/// the most recent sync. Which way each motor turns is assumed until two syncs far enough
/// apart show it.
public struct PointingModel: Codable, Sendable, Equatable {
    public private(set) var syncs: [SyncPoint] = []
    /// +1 when the axis position grows with azimuth (or altitude), −1 when it shrinks.
    public private(set) var azimuthSign = 1.0
    public private(set) var altitudeSign = 1.0
    public private(set) var azimuthConfirmed = false
    public private(set) var altitudeConfirmed = false
    /// Set when the syncs disagree with a level mount turning one degree per degree.
    public private(set) var problem: String?

    /// Syncs must differ by at least this much in an axis to tell which way it turns.
    static let minSeparation = 5.0
    static let maxSyncs = 8

    public init() {}

    public var isUsable: Bool { !syncs.isEmpty }
    public var directionsConfirmed: Bool { azimuthConfirmed && altitudeConfirmed }

    public mutating func add(_ sync: SyncPoint) {
        syncs.append(sync)
        if syncs.count > Self.maxSyncs { syncs.removeFirst() }
        solve()
    }

    public mutating func clear() { self = PointingModel() }

    /// Motor positions, as fractions of a turn, that point at `target`.
    public func axisPositions(for target: Horizontal) -> (azimuth: Double, altitude: Double)? {
        guard let s = syncs.last else { return nil }
        let az = s.azimuthAxis + azimuthSign * SkyMath.signedDifference(target.azimuth - s.sky.azimuth)
        let alt = s.altitudeAxis + altitudeSign * (target.altitude - s.sky.altitude)
        return (SkyMath.normalized(az) / 360, SkyMath.normalized(alt) / 360)
    }

    private mutating func solve() {
        problem = nil
        if let r = ratio({ SkyMath.signedDifference($0.sky.azimuth - $1.sky.azimuth) },
                         { SkyMath.signedDifference($0.azimuthAxis - $1.azimuthAxis) }) {
            if let sign = check(r, axis: "azimuth") { (azimuthSign, azimuthConfirmed) = (sign, true) }
        }
        if let r = ratio({ $0.sky.altitude - $1.sky.altitude },
                         { SkyMath.signedDifference($0.altitudeAxis - $1.altitudeAxis) }) {
            if let sign = check(r, axis: "altitude") { (altitudeSign, altitudeConfirmed) = (sign, true) }
        }
    }

    /// Axis change per degree of sky between the two syncs farthest apart in that axis.
    private func ratio(_ sky: (SyncPoint, SyncPoint) -> Double, _ axis: (SyncPoint, SyncPoint) -> Double) -> Double? {
        var best: (Double, Double)?
        for i in syncs.indices {
            for j in syncs.indices where j > i {
                let d = sky(syncs[j], syncs[i])
                if abs(d) >= Self.minSeparation, abs(d) > abs(best?.0 ?? 0) { best = (d, axis(syncs[j], syncs[i])) }
            }
        }
        return best.map { $0.1 / $0.0 }
    }

    /// The direction an axis turns, or nil (and a problem) when it does not turn ~1° per degree.
    private mutating func check(_ r: Double, axis: String) -> Double? {
        if (0.8...1.25).contains(abs(r)) { return r > 0 ? 1 : -1 }
        problem = String(format: "The %@ motor turned %.2f° per degree of sky between the synced stars (1° expected). Check the mount is level and that the right stars were centred, then sync again.", axis, abs(r))
        return nil
    }
}

/// Everything the star guide shows, mirrored to remotes.
public struct StarGuideState: Codable, Sendable, Equatable {
    public var minAltitude = StarFinder.defaultMinAltitude
    public var maxAltitude = StarFinder.defaultMaxAltitude
    public var location: GeoLocation?
    /// Why there is no location (permission denied, not found yet…).
    public var locationProblem: String?
    public var sunAltitude: Double?
    public var suggestions: [StarSuggestion] = []
    /// Stars synced on, oldest first.
    public var syncedStars: [String] = []
    public var directionsConfirmed = false
    public var modelProblem: String?
    /// The result of the last sync or slew request ("Synced on Vega.", or why not).
    public var message: String?

    public init() {}

    /// Real mounts do not slew while the Sun is up (until civil twilight ends).
    public static let sunLimit = -6.0
    public var sunIsUp: Bool { (sunAltitude ?? -90) > Self.sunLimit }
}
