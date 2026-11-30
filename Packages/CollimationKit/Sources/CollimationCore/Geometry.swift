import Foundation

public struct Point2: Sendable, Equatable, Codable, Hashable {
    public var x: Double
    public var y: Double

    public init(_ x: Double, _ y: Double) {
        self.x = x
        self.y = y
    }

    public static let zero = Point2(0, 0)

    public var length: Double { (x * x + y * y).squareRoot() }
    /// Angle in radians, `atan2(y, x)` (clockwise on screen because y points down).
    public var angle: Double { atan2(y, x) }

    public static func + (a: Point2, b: Point2) -> Point2 { Point2(a.x + b.x, a.y + b.y) }
    public static func - (a: Point2, b: Point2) -> Point2 { Point2(a.x - b.x, a.y - b.y) }
    public static func * (a: Point2, s: Double) -> Point2 { Point2(a.x * s, a.y * s) }
    public static func / (a: Point2, s: Double) -> Point2 { Point2(a.x / s, a.y / s) }

    public func distance(to p: Point2) -> Double { (self - p).length }
}

public struct Circle: Sendable, Equatable, Codable, Hashable {
    public var center: Point2
    public var radius: Double

    public init(center: Point2, radius: Double) {
        self.center = center
        self.radius = radius
    }
}

/// Smallest signed difference between two angles, in radians, in (-π, π].
public func angleDifference(_ a: Double, _ b: Double) -> Double {
    var d = (a - b).truncatingRemainder(dividingBy: 2 * .pi)
    if d > .pi { d -= 2 * .pi }
    if d <= -.pi { d += 2 * .pi }
    return d
}

func median(_ values: [Double]) -> Double {
    precondition(!values.isEmpty)
    let s = values.sorted()
    let m = s.count / 2
    return s.count % 2 == 0 ? (s[m - 1] + s[m]) / 2 : s[m]
}

/// Median absolute deviation (unscaled).
func mad(_ values: [Double], around center: Double) -> Double {
    median(values.map { abs($0 - center) })
}
