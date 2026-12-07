import Foundation

/// Where the observer is, in degrees (east longitude positive).
public struct GeoLocation: Codable, Sendable, Equatable {
    public var latitude: Double
    public var longitude: Double

    public init(latitude: Double, longitude: Double) {
        self.latitude = latitude
        self.longitude = longitude
    }

    /// "51.5° N, 0.1° W"
    public var text: String {
        String(format: "%.1f° %@, %.1f° %@", abs(latitude), latitude >= 0 ? "N" : "S",
               abs(longitude), longitude >= 0 ? "E" : "W")
    }
}

/// A place in the sky as seen from the ground, in degrees: azimuth from north toward east.
public struct Horizontal: Codable, Sendable, Equatable {
    public var azimuth: Double
    public var altitude: Double

    public init(azimuth: Double, altitude: Double) {
        self.azimuth = azimuth
        self.altitude = altitude
    }

    /// "NE" for 45°.
    public var compassPoint: String {
        let points = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"]
        return points[Int((SkyMath.normalized(azimuth) + 22.5) / 45) % 8]
    }
}

/// Positional astronomy good to about an arcminute: enough to point a telescope at a bright star
/// (Meeus, *Astronomical Algorithms*, chapters 12, 13, 16, 21 and 25).
public enum SkyMath {
    static let rad = Double.pi / 180

    public static func julianDate(_ date: Date) -> Double {
        date.timeIntervalSince1970 / 86400 + 2_440_587.5
    }

    /// Julian centuries since J2000.0.
    static func centuries(_ jd: Double) -> Double { (jd - 2_451_545) / 36525 }

    /// 0 ..< 360.
    public static func normalized(_ degrees: Double) -> Double {
        let d = degrees.truncatingRemainder(dividingBy: 360)
        return d < 0 ? d + 360 : d
    }

    /// -180 ..< 180: the shortest way round.
    public static func signedDifference(_ degrees: Double) -> Double {
        let d = normalized(degrees)
        return d >= 180 ? d - 360 : d
    }

    /// Mean sidereal time at Greenwich, degrees (Meeus 12.4).
    public static func greenwichSiderealTime(_ date: Date) -> Double {
        let jd = julianDate(date)
        let t = centuries(jd)
        return normalized(280.46061837 + 360.98564736629 * (jd - 2_451_545) + 0.000387933 * t * t - t * t * t / 38_710_000)
    }

    /// J2000 right ascension and declination (degrees) to the equator and equinox of `date` (Meeus 21.2–21.4).
    public static func precessFromJ2000(ra: Double, dec: Double, to date: Date) -> (ra: Double, dec: Double) {
        let t = centuries(julianDate(date))
        let arcsec = 1.0 / 3600
        let zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t * t * t) * arcsec
        let z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t * t * t) * arcsec
        let theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t * t * t) * arcsec
        let a0 = (ra + zeta) * rad, d0 = dec * rad, th = theta * rad
        let a = cos(d0) * sin(a0)
        let b = cos(th) * cos(d0) * cos(a0) - sin(th) * sin(d0)
        let c = sin(th) * cos(d0) * cos(a0) + cos(th) * sin(d0)
        return (normalized(atan2(a, b) / rad + z), asin(max(-1, min(1, c))) / rad)
    }

    /// Altitude and azimuth of a place given by right ascension and declination of date (degrees),
    /// without refraction (Meeus 13.5–13.6, azimuth from north).
    public static func horizontal(ra: Double, dec: Double, at date: Date, from location: GeoLocation) -> Horizontal {
        let lst = greenwichSiderealTime(date) + location.longitude
        let h = (lst - ra) * rad, d = dec * rad, phi = location.latitude * rad
        let altitude = asin(max(-1, min(1, sin(phi) * sin(d) + cos(phi) * cos(d) * cos(h)))) / rad
        let azimuth = atan2(-cos(d) * sin(h), sin(d) * cos(phi) - cos(d) * sin(phi) * cos(h)) / rad
        return Horizontal(azimuth: normalized(azimuth), altitude: altitude)
    }

    /// How much the air lifts a star near the horizon, degrees (Saemundsson); ~2.6′ at 20°.
    public static func refraction(trueAltitude h: Double) -> Double {
        guard h > -1 else { return 0 }
        return 1.02 / tan((h + 10.3 / (h + 5.11)) * rad) / 60
    }

    /// Where a catalogue star (J2000) appears now: precessed and refracted.
    public static func apparentPosition(raJ2000: Double, decJ2000: Double, at date: Date, from location: GeoLocation) -> Horizontal {
        let p = precessFromJ2000(ra: raJ2000, dec: decJ2000, to: date)
        var h = horizontal(ra: p.ra, dec: p.dec, at: date, from: location)
        h.altitude += refraction(trueAltitude: h.altitude)
        return h
    }

    /// The Sun's right ascension and declination of date, degrees, to about 0.01° (Meeus 25, low precision).
    public static func sun(at date: Date) -> (ra: Double, dec: Double) {
        let n = julianDate(date) - 2_451_545
        let l = 280.460 + 0.9856474 * n
        let g = (357.528 + 0.9856003 * n) * rad
        let lambda = (l + 1.915 * sin(g) + 0.020 * sin(2 * g)) * rad
        let epsilon = (23.439 - 0.0000004 * n) * rad
        return (normalized(atan2(cos(epsilon) * sin(lambda), cos(lambda)) / rad), asin(sin(epsilon) * sin(lambda)) / rad)
    }

    public static func sunPosition(at date: Date, from location: GeoLocation) -> Horizontal {
        let s = sun(at: date)
        return horizontal(ra: s.ra, dec: s.dec, at: date, from: location)
    }

    /// Angle between two places in the sky, degrees.
    public static func separation(_ a: Horizontal, _ b: Horizontal) -> Double {
        let c = sin(a.altitude * rad) * sin(b.altitude * rad)
            + cos(a.altitude * rad) * cos(b.altitude * rad) * cos((a.azimuth - b.azimuth) * rad)
        return acos(max(-1, min(1, c))) / rad
    }
}
