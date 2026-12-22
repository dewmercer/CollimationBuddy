// Packages/CollimationKit/Sources/CollimationCore/AnalysisResult.swift
//
// Purpose:
//   What the analysis of one frame found: the star, its shadow or its peak, and flags about the
//   frame's quality.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

public enum AnalysisMode: String, Sendable, Codable, CaseIterable {
    /// Well defocused star: bright annulus with the secondary mirror's shadow.
    case coarse
    /// Near focus: Airy core plus a few diffraction rings.
    case fine
}

public struct AnalysisQuality: OptionSet, Sendable, Codable, Hashable {
    public let rawValue: Int
    /// A set of quality flags from its bits.
    /// - Parameter rawValue: The bits.
    public init(rawValue: Int) { self.rawValue = rawValue }

    /// No star bright enough to analyze.
    public static let noStar = AnalysisQuality(rawValue: 1 << 0)
    /// Too many clipped pixels; reduce exposure or ISO.
    public static let saturated = AnalysisQuality(rawValue: 1 << 1)
    /// Star is close to or clipped by the frame edge; recenter it.
    public static let nearEdge = AnalysisQuality(rawValue: 1 << 2)
    /// Shadow/ring radius ratio is outside what an SCT produces.
    public static let ratioImplausible = AnalysisQuality(rawValue: 1 << 3)
    /// Edge points do not fit a circle well (seeing, clouds, wrong target).
    public static let poorFit = AnalysisQuality(rawValue: 1 << 4)
    /// Coarse mode found no central shadow (star near focus or not an SCT pattern).
    public static let noShadow = AnalysisQuality(rawValue: 1 << 5)

    /// Flags that make a measurement unusable for guidance.
    public static let blocking: AnalysisQuality = [.noStar, .ratioImplausible, .poorFit, .noShadow]
}

/// Coarse-mode measurement of a defocused SCT star.
public struct CoarseMeasurement: Sendable, Equatable, Codable {
    /// Outer edge of the bright ring.
    public var outer: Circle
    /// Edge of the central shadow of the secondary mirror.
    public var inner: Circle
    /// `inner.center − outer.center`, in pixels. Zero when collimated.
    public var offset: Point2
    /// `|offset| / outer.radius`.
    public var normalizedError: Double
    /// Image angle (radians, `atan2(dy, dx)`) where the ring is thinnest. Equals the offset direction.
    public var thinnestAngle: Double
    public var outerRMS: Double
    public var innerRMS: Double
}

/// Fine-mode measurement of a near-focus star.
public struct FineMeasurement: Sendable, Equatable, Codable {
    /// Brightness-weighted center of the Airy core.
    public var coreCenter: Point2
    /// Half width at half maximum of the core, pixels.
    public var coreRadius: Double
    /// Annulus analyzed for ring asymmetry.
    public var annulusInner: Double
    public var annulusOuter: Double
    /// Relative brightness modulation of the rings (first azimuthal harmonic). 0 = symmetric.
    public var asymmetry: Double
    /// Image angle (radians) of the brightest side of the rings (the "flare").
    public var asymmetryAngle: Double
    /// Mean background-subtracted brightness per sector, starting at angle 0, clockwise.
    public var sectorProfile: [Double]
}

public struct AnalysisResult: Sendable, Equatable, Codable {
    public var mode: AnalysisMode
    public var quality: AnalysisQuality
    public var imageWidth: Int
    public var imageHeight: Int
    public var background: Double
    public var peak: Double
    /// Approximate star center (centroid of the filled star region, or core center in fine mode).
    public var starCenter: Point2?
    /// Approximate star radius from its area, pixels.
    public var starRadius: Double?
    public var saturatedFraction: Double
    public var coarse: CoarseMeasurement?
    public var fine: FineMeasurement?
    /// Fine mode: radius holding half the star's light, pixels. Smaller is sharper focus.
    public var halfFluxRadius: Double?

    /// True when the measurement can drive guidance.
    public var isUsable: Bool {
        quality.isDisjoint(with: .blocking) && (mode == .coarse ? coarse != nil : fine != nil)
    }

    /// Star offset from the frame center, pixels (for recentering).
    public var starOffsetFromFrameCenter: Point2? {
        starCenter.map { $0 - Point2(Double(imageWidth - 1) / 2, Double(imageHeight - 1) / 2) }
    }
}
