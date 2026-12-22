// Packages/CollimationKit/Sources/CollimationCore/StarRenderer.swift
//
// Purpose:
//   Draws artificial stars, defocused or near focus, for the simulated camera and the tests. The
//   same seed always gives the same picture.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Renders synthetic star images for tests, the Simulator, and previews.
public enum StarRenderer {
    /// A defocused SCT star: bright disk with the secondary mirror's shadow.
    public struct Defocused: Sendable, Equatable {
        public var width = 640
        public var height = 480
        public var center = Point2(319.5, 239.5)
        public var outerRadius = 120.0
        public var innerRadius = 45.0
        /// Shadow center relative to `center`. Zero = collimated.
        public var shadowOffset = Point2.zero
        public var background = 12.0
        /// Ring brightness above background.
        public var brightness = 170.0
        /// Edge softness (logistic scale), pixels.
        public var edgeWidth = 1.5
        /// Brightness gradient across the ring toward `shadowOffset` (miscollimated rings
        /// are brighter on the thin side); fraction of `brightness`.
        public var thinSideBrightening = 0.0
        /// Gaussian read noise sigma, 8-bit levels.
        public var noise = 3.0
        public var seed: UInt64 = 1

        /// A centered, perfectly collimated star.
        public init() {}
    }

    /// A near-focus star: Airy-like core with rings whose brightness varies around the azimuth.
    public struct NearFocus: Sendable, Equatable {
        public var width = 320
        public var height = 320
        public var center = Point2(159.5, 159.5)
        /// Core Gaussian sigma, pixels.
        public var coreSigma = 2.5
        public var coreBrightness = 220.0
        /// Ring radii (pixels) and brightness.
        public var ringRadii: [Double] = [10, 15, 20]
        public var ringBrightness = 40.0
        public var ringWidth = 1.5
        /// Relative brightness modulation of the rings (0 = symmetric) and its direction.
        public var asymmetry = 0.0
        public var asymmetryAngle = 0.0
        public var background = 12.0
        public var noise = 2.0
        public var seed: UInt64 = 1

        /// A centered star without coma.
        public init() {}
    }

    /// Draws a defocused star: a bright ring around the shadow of the secondary mirror.
    /// - Parameter s: What to draw.
    /// - Returns: The picture.
    public static func render(_ s: Defocused) -> LumaImage {
        var rng = SplitMix64(seed: s.seed)
        var px = [UInt8](repeating: 0, count: s.width * s.height)
        let shadowCenter = s.center + s.shadowOffset
        let gradDir = s.shadowOffset.length > 0 ? s.shadowOffset / s.shadowOffset.length : Point2.zero
        // Only pixels near the star need the full model; elsewhere it is background + noise.
        let reach = s.outerRadius + 12 * s.edgeWidth + 2
        let bx = bounds(s.center.x, reach: reach, size: s.width), by = bounds(s.center.y, reach: reach, size: s.height)
        for y in 0..<s.height {
            for x in 0..<s.width {
                guard let bx, let by, by.contains(y), bx.contains(x), s.brightness > 0 else {
                    px[y * s.width + x] = clamp8(s.background + s.noise * rng.nextGaussian())
                    continue
                }
                let p = Point2(Double(x), Double(y))
                let ro = p.distance(to: s.center)
                let ri = p.distance(to: shadowCenter)
                let inside = logistic((s.outerRadius - ro) / s.edgeWidth)
                let outsideShadow = logistic((ri - s.innerRadius) / s.edgeWidth)
                let d = p - s.center
                let grad = 1 + s.thinSideBrightening * (d.x * gradDir.x + d.y * gradDir.y) / s.outerRadius
                let v = s.background + s.brightness * grad * inside * outsideShadow + s.noise * rng.nextGaussian()
                px[y * s.width + x] = clamp8(v)
            }
        }
        return LumaImage(width: s.width, height: s.height, pixels: px)
    }

    /// The pixels along one axis that the star can reach.
    /// - Parameters:
    ///   - center: The star's position along the axis, pixels; any value.
    ///   - reach: How far it extends, pixels.
    ///   - size: The image size along the axis; positive.
    /// - Returns: The pixels, or nil when the star is wholly past the far edge or nowhere (not finite).
    private static func bounds(_ center: Double, reach: Double, size: Int) -> ClosedRange<Int>? {
        guard center.isFinite, reach.isFinite, center - reach < Double(size) else { return nil }
        let first = Int(max(0, center - reach))
        let last = Int((center + reach).clamped(to: -1...Double(size))) + 1
        return first...max(0, min(size - 1, last))
    }

    /// Draws a star near focus.
    /// - Parameter s: What to draw.
    /// - Returns: The picture.
    public static func render(_ s: NearFocus) -> LumaImage {
        var rng = SplitMix64(seed: s.seed)
        var px = [UInt8](repeating: 0, count: s.width * s.height)
        for y in 0..<s.height {
            for x in 0..<s.width {
                let d = Point2(Double(x), Double(y)) - s.center
                let r = d.length
                var v = s.background + s.coreBrightness * exp(-r * r / (2 * s.coreSigma * s.coreSigma))
                let mod = 1 + s.asymmetry * cos(d.angle - s.asymmetryAngle)
                for rr in s.ringRadii {
                    let t = (r - rr) / s.ringWidth
                    v += s.ringBrightness * mod * exp(-0.5 * t * t)
                }
                v += s.noise * rng.nextGaussian()
                px[y * s.width + x] = clamp8(v)
            }
        }
        return LumaImage(width: s.width, height: s.height, pixels: px)
    }

    /// A smooth step from 0 to 1.
    /// - Parameter t: How far past the middle of the step.
    /// - Returns: The value, 0 to 1.
    /// Rounds a brightness to a pixel value.
    /// - Parameter v: The brightness.
    /// - Returns: The value, limited to 0 to 255.
    @inline(__always) static func logistic(_ t: Double) -> Double { 1 / (1 + exp(-t)) }
    @inline(__always) static func clamp8(_ v: Double) -> UInt8 { UInt8(max(0, min(255, v.rounded()))) }
}

/// Small deterministic PRNG so synthetic images are reproducible.
public struct SplitMix64: RandomNumberGenerator, Sendable {
    private var state: UInt64
    /// A generator with a fixed start.
    /// - Parameter seed: The start; the same seed gives the same numbers.
    public init(seed: UInt64) { state = seed }

    /// The next random number.
    /// - Returns: Any 64-bit number.
    public mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    /// Standard normal sample (Box–Muller).
    /// - Returns: The sample; mean 0, standard deviation 1.
    public mutating func nextGaussian() -> Double {
        let u1 = max(Double.random(in: 0..<1, using: &self), .leastNonzeroMagnitude)
        let u2 = Double.random(in: 0..<1, using: &self)
        return (-2 * log(u1)).squareRoot() * cos(2 * .pi * u2)
    }
}
