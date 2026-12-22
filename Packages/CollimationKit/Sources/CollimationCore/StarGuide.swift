// Packages/CollimationKit/Sources/CollimationCore/StarGuide.swift
//
// Purpose:
//   Suggests stars to collimate on, and learns from synced stars where the mount's axes point so
//   that it can turn to one.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A star worth collimating on now, with where it is.
public struct StarSuggestion: Codable, Sendable, Equatable, Identifiable {
    public var name: String
    public var constellation: String
    public var magnitude: Double
    public var position: Horizontal
    public var note: String?

    public var id: String { name }

    /// A star to collimate on.
    /// - Parameters:
    ///   - name: The star's name.
    ///   - constellation: The constellation it is in.
    ///   - magnitude: Visual magnitude; smaller is brighter.
    ///   - position: Where it is now.
    ///   - note: Something to know about it, or nil.
    public init(name: String, constellation: String, magnitude: Double, position: Horizontal, note: String? = nil) {
        self.name = name
        self.constellation = constellation
        self.magnitude = magnitude
        self.position = position
        self.note = note
    }
}

public enum StarFinder {
    /// The lowest altitude that is suggested, in degrees.
    public static let defaultMinAltitude = 20.0
    /// The highest altitude that is suggested, in degrees.
    public static let defaultMaxAltitude = 70.0

    /// Bright stars between the altitudes, best first: higher (steadier air) and not too faint.
    /// - Parameters:
    ///   - date: The time.
    ///   - location: The observer's place.
    ///   - minAltitude: The lowest altitude, in degrees. Valid range: 0 to 90.
    ///   - maxAltitude: The highest altitude, in degrees. Valid range: `minAltitude` to 90.
    ///   - limit: The most stars to return. Valid range: 0 or more.
    ///   - catalog: The stars to choose from.
    /// - Returns: The stars.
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
    /// - Parameters:
    ///   - name: The star's name, as in the catalogue.
    ///   - date: The time.
    ///   - location: The observer's place.
    /// - Returns: The place in the sky, or nil for a star that isn't in the catalogue.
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

    /// A star the user confirmed to be in the middle of the image.
    /// - Parameters:
    ///   - name: The star's name.
    ///   - sky: Where it was in the sky.
    ///   - azimuthAxis: Position of the azimuth motor then, in degrees.
    ///   - altitudeAxis: Position of the altitude motor then, in degrees.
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
    /// The most synced stars to keep.
    static let maxSyncs = 8

    /// A model without synced stars.
    public init() {}

    public var isUsable: Bool { !syncs.isEmpty }
    public var directionsConfirmed: Bool { azimuthConfirmed && altitudeConfirmed }

    /// Adds a synced star; beyond `maxSyncs` the oldest is dropped.
    /// - Parameter sync: The star.
    public mutating func add(_ sync: SyncPoint) {
        syncs.append(sync)
        if syncs.count > Self.maxSyncs { syncs.removeFirst() }
        solve()
    }

    /// Forgets all synced stars.
    public mutating func clear() { self = PointingModel() }

    /// Motor positions, as fractions of a turn, that point at `target`.
    /// - Parameter target: The place in the sky.
    /// - Returns: The positions, 0 up to 1, or nil before the first sync.
    public func axisPositions(for target: Horizontal) -> (azimuth: Double, altitude: Double)? {
        guard let s = syncs.last else { return nil }
        let az = s.azimuthAxis + azimuthSign * SkyMath.signedDifference(target.azimuth - s.sky.azimuth)
        let alt = s.altitudeAxis + altitudeSign * (target.altitude - s.sky.altitude)
        return (SkyMath.normalized(az) / 360, SkyMath.normalized(alt) / 360)
    }

    /// Works out which way the motors turn from the synced stars, and notes a problem when they don't fit.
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
    /// - Parameters:
    ///   - sky: How far apart two syncs are in the sky, in degrees.
    ///   - axis: How far apart their motor positions are, in degrees.
    /// - Returns: The ratio, or nil when no two syncs are far enough apart.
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
    /// - Parameters:
    ///   - r: Degrees the motor turned per degree of sky.
    ///   - axis: The axis's name, for the message.
    /// - Returns: 1 or -1, or nil.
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

    /// The state before a location is known.
    public init() {}

    /// Real mounts do not slew while the Sun is up (until civil twilight ends).
    public static let sunLimit = -6.0
    public var sunIsUp: Bool { (sunAltitude ?? -90) > Self.sunLimit }
}
