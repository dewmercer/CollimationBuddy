// Packages/CollimationKit/Sources/CollimationCore/Geometry.swift
//
// Purpose:
//   Points, circles, angles and medians for the image analysis.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

public struct Point2: Sendable, Equatable, Codable, Hashable {
    public var x: Double
    public var y: Double

    /// A point, or a vector.
    /// - Parameters:
    ///   - x: To the right, in pixels.
    ///   - y: Down, in pixels.
    public init(_ x: Double, _ y: Double) {
        self.x = x
        self.y = y
    }

    /// The origin, or no movement.
    public static let zero = Point2(0, 0)

    public var length: Double { (x * x + y * y).squareRoot() }
    /// Angle in radians, `atan2(y, x)` (clockwise on screen because y points down).
    public var angle: Double { atan2(y, x) }

    /// Adds two vectors.
    /// - Parameters:
    ///   - a: The first vector.
    ///   - b: The second vector.
    /// - Returns: Their sum.
    public static func + (a: Point2, b: Point2) -> Point2 { Point2(a.x + b.x, a.y + b.y) }
    /// Subtracts a vector.
    /// - Parameters:
    ///   - a: The vector to subtract from.
    ///   - b: The vector to subtract.
    /// - Returns: The difference.
    public static func - (a: Point2, b: Point2) -> Point2 { Point2(a.x - b.x, a.y - b.y) }
    /// Scales a vector.
    /// - Parameters:
    ///   - a: The vector.
    ///   - s: The factor.
    /// - Returns: The scaled vector.
    public static func * (a: Point2, s: Double) -> Point2 { Point2(a.x * s, a.y * s) }
    /// Divides a vector by a number.
    /// - Parameters:
    ///   - a: The vector.
    ///   - s: The divisor; not 0.
    /// - Returns: The scaled vector.
    public static func / (a: Point2, s: Double) -> Point2 { Point2(a.x / s, a.y / s) }

    /// The distance to another point.
    /// - Parameter p: The other point.
    /// - Returns: The distance in pixels, 0 or more.
    public func distance(to p: Point2) -> Double { (self - p).length }
}

public struct Circle: Sendable, Equatable, Codable, Hashable {
    public var center: Point2
    public var radius: Double

    /// A circle.
    /// - Parameters:
    ///   - center: Its center.
    ///   - radius: Its radius in pixels. Valid range: 0 or more.
    public init(center: Point2, radius: Double) {
        self.center = center
        self.radius = radius
    }
}

/// Smallest signed difference between two angles, in radians, in (-π, π].
/// - Parameters:
///   - a: The angle to subtract from, in radians.
///   - b: The angle to subtract, in radians.
/// - Returns: a − b, the short way round.
public func angleDifference(_ a: Double, _ b: Double) -> Double {
    var d = (a - b).truncatingRemainder(dividingBy: 2 * .pi)
    if d > .pi { d -= 2 * .pi }
    if d <= -.pi { d += 2 * .pi }
    return d
}

/// The middle value, or the mean of the middle two.
/// - Parameter values: The values, in any order. There must be at least one; an empty list stops the app.
/// - Returns: The median.
func median(_ values: [Double]) -> Double {
    precondition(!values.isEmpty)
    let s = values.sorted()
    let m = s.count / 2
    return s.count % 2 == 0 ? (s[m - 1] + s[m]) / 2 : s[m]
}

/// Median absolute deviation (unscaled).
/// - Parameters:
///   - values: The values; at least one.
///   - center: The value to measure from, usually the median.
/// - Returns: The deviation, 0 or more.
func mad(_ values: [Double], around center: Double) -> Double {
    median(values.map { abs($0 - center) })
}
