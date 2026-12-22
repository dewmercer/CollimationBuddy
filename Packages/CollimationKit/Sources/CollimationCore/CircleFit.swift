// Packages/CollimationKit/Sources/CollimationCore/CircleFit.swift
//
// Purpose:
//   Fits circles to edge points, also when some of the points are wrong.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

public struct CircleFitResult: Sendable, Equatable {
    public var circle: Circle
    /// RMS of geometric residuals of the inlier points, in pixels.
    public var rmsResidual: Double
    public var inlierCount: Int
}

public enum CircleFit {
    /// Algebraic (Kåsa) least-squares circle fit. Needs at least 3 non-collinear points.
    /// - Parameter points: The points to fit.
    /// - Returns: The circle, or nil when there are too few points or they lie on a line.
    public static func kasa(_ points: [Point2]) -> Circle? {
        guard points.count >= 3 else { return nil }
        // Center the data for numerical stability.
        let n = Double(points.count)
        let mx = points.reduce(0) { $0 + $1.x } / n
        let my = points.reduce(0) { $0 + $1.y } / n
        var suu = 0.0, svv = 0.0, suv = 0.0, suuu = 0.0, svvv = 0.0, suvv = 0.0, svuu = 0.0
        for p in points {
            let u = p.x - mx, v = p.y - my
            let uu = u * u, vv = v * v
            suu += uu; svv += vv; suv += u * v
            suuu += uu * u; svvv += vv * v; suvv += u * vv; svuu += v * uu
        }
        // Solve [suu suv; suv svv] [uc; vc] = 0.5 [suuu + suvv; svvv + svuu]
        let det = suu * svv - suv * suv
        guard abs(det) > 1e-12 else { return nil }
        let r1 = 0.5 * (suuu + suvv), r2 = 0.5 * (svvv + svuu)
        let uc = (r1 * svv - r2 * suv) / det
        let vc = (suu * r2 - suv * r1) / det
        let r = (uc * uc + vc * vc + (suu + svv) / n).squareRoot()
        return Circle(center: Point2(uc + mx, vc + my), radius: r)
    }

    /// Geometric least-squares refinement (Gauss-Newton on distance residuals).
    /// - Parameters:
    ///   - initial: The circle to start from.
    ///   - points: The points to fit.
    ///   - iterations: How many steps at most. Valid range: 0 or more.
    /// - Returns: The refined circle.
    public static func refine(_ initial: Circle, points: [Point2], iterations: Int = 5) -> Circle {
        var a = initial.center.x, b = initial.center.y, r = initial.radius
        for _ in 0..<iterations {
            // Normal equations JᵀJ Δ = -Jᵀ res, J rows = [-(x-a)/d, -(y-b)/d, -1]
            var m = [[Double]](repeating: [0, 0, 0], count: 3)
            var g = [0.0, 0.0, 0.0]
            for p in points {
                let dx = p.x - a, dy = p.y - b
                let d = max((dx * dx + dy * dy).squareRoot(), 1e-9)
                let j = [-dx / d, -dy / d, -1.0]
                let res = d - r
                for i in 0..<3 {
                    g[i] += j[i] * res
                    for k in 0..<3 { m[i][k] += j[i] * j[k] }
                }
            }
            guard let delta = solve3(m, g.map { -$0 }) else { break }
            a += delta[0]; b += delta[1]; r += delta[2]
            if abs(delta[0]) + abs(delta[1]) + abs(delta[2]) < 1e-6 { break }
        }
        return Circle(center: Point2(a, b), radius: r)
    }

    /// Kåsa fit + geometric refinement with MAD-based outlier rejection.
    /// - Parameters:
    ///   - points: The points to fit.
    ///   - rejectSigma: Points farther off than this many standard deviations are left out. Valid range:
    ///     above 0.
    ///   - passes: How many times to reject and fit again. Valid range: 0 or more.
    /// - Returns: The circle with its inliers and residual, or nil when no circle can be fitted.
    public static func robust(_ points: [Point2], rejectSigma: Double = 3.0, passes: Int = 2) -> CircleFitResult? {
        guard var circle = kasa(points) else { return nil }
        circle = refine(circle, points: points)
        var inliers = points
        for _ in 0..<passes {
            let res = points.map { $0.distance(to: circle.center) - circle.radius }
            let med = median(res)
            let sigma = max(1.4826 * mad(res, around: med), 0.05)
            let kept = zip(points, res).filter { abs($0.1 - med) <= rejectSigma * sigma }.map(\.0)
            guard kept.count >= max(3, points.count / 3) else { break }
            inliers = kept
            guard let k = kasa(inliers) else { break }
            circle = refine(k, points: inliers)
        }
        let sq = inliers.reduce(0.0) {
            let d = $1.distance(to: circle.center) - circle.radius
            return $0 + d * d
        }
        return CircleFitResult(
            circle: circle,
            rmsResidual: (sq / Double(inliers.count)).squareRoot(),
            inlierCount: inliers.count
        )
    }

    /// Solves a 3×3 linear system by Gaussian elimination with partial pivoting.
    /// - Parameters:
    ///   - a: The matrix, three rows of three.
    ///   - b: The right-hand side, three values.
    /// - Returns: The solution, or nil when the system has no single one.
    static func solve3(_ a: [[Double]], _ b: [Double]) -> [Double]? {
        var m = a
        var v = b
        for col in 0..<3 {
            var pivot = col
            for row in (col + 1)..<3 where abs(m[row][col]) > abs(m[pivot][col]) { pivot = row }
            guard abs(m[pivot][col]) > 1e-12 else { return nil }
            m.swapAt(col, pivot)
            v.swapAt(col, pivot)
            for row in (col + 1)..<3 {
                let f = m[row][col] / m[col][col]
                for k in col..<3 { m[row][k] -= f * m[col][k] }
                v[row] -= f * v[col]
            }
        }
        var x = [0.0, 0.0, 0.0]
        for row in stride(from: 2, through: 0, by: -1) {
            var s = v[row]
            for k in (row + 1)..<3 { s -= m[row][k] * x[k] }
            x[row] = s / m[row][row]
        }
        return x
    }
}
