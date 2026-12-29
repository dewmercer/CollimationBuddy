// Packages/CollimationKit/Sources/CollimationCore/ScrewPlacement.swift
//
// Purpose:
//   Where the three secondary screws belong on the picture, and which of them to mark for turning.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Where the secondary screws are on the picture, seen from the middle of the star.
///
/// The user shows where screw A is; B and C follow at 120° each. They go clockwise from the front of
/// the telescope. An unmirrored picture shows the telescope from behind, so there they go
/// counterclockwise; a star diagonal mirrors the picture, and they go clockwise again.
///
/// How a screw's place relates to the way it moves the pattern depends on the telescope, not on how
/// the camera is turned. Once that is known, a new screw calibration also tells where the screws are.
public struct ScrewPlacement: Codable, Sendable, Equatable {
    /// The angle between neighboring screws, in radians.
    private static let spacing = 2 * Double.pi / 3

    /// The direction of screw A from the star's middle, in radians: 0 is right, and it grows clockwise
    /// on the screen.
    public private(set) var angle: Double
    /// Whether the picture is a mirror image, as with a star diagonal.
    public private(set) var isMirrored: Bool
    /// From a screw's place to the way tightening it moves the pattern in Coarse mode, in radians; nil
    /// until learned.
    public private(set) var coarseOffset: Double?
    /// The same in Fine mode.
    public private(set) var fineOffset: Double?

    /// A placement that has learned nothing from a calibration yet.
    /// - Parameters:
    ///   - angle: The direction of screw A in radians, clockwise from the right. Any finite value.
    ///   - isMirrored: Whether the picture is a mirror image.
    public init(angle: Double, isMirrored: Bool) {
        self.angle = angle
        self.isMirrored = isMirrored
    }

    /// The direction of a screw from the star's middle.
    /// - Parameter screw: The screw.
    /// - Returns: The angle in radians, clockwise from the right.
    public func angle(of screw: ScrewID) -> Double { angle + Self.step(to: screw, isMirrored: isMirrored) }

    /// How far a screw is from screw A.
    /// - Parameters:
    ///   - screw: The screw.
    ///   - isMirrored: Whether the picture is a mirror image.
    /// - Returns: The angle in radians, clockwise on the screen.
    private static func step(to screw: ScrewID, isMirrored: Bool) -> Double {
        let steps: Double = switch screw {
        case .a: 0
        case .b: 1
        case .c: 2
        }
        return (isMirrored ? 1 : -1) * steps * spacing
    }

    // MARK: Learning from a calibration

    /// Whether a calibration shows that the picture is mirrored.
    /// - Parameter calibration: The calibration.
    /// - Returns: The answer, or nil when the screws' directions don't go around in one order.
    public static func isMirrored(in calibration: ScrewCalibration) -> Bool? {
        guard calibration.tighteningCoversAllDirections,
              let a = calibration.responses[.a], let b = calibration.responses[.b] else { return nil }
        return a.cross(b) > 0
    }

    /// Learns how the screws' places relate to a calibration made with the camera as it is now.
    /// - Parameter calibration: The calibration.
    public mutating func learn(from calibration: ScrewCalibration) {
        guard Self.isMirrored(in: calibration) == isMirrored else {
            setOffset(nil, for: calibration.mode)
            return
        }
        let offset = Self.mean(ScrewID.allCases.compactMap { screw in
            calibration.responses[screw].map { $0.angle - angle(of: screw) }
        })
        setOffset(offset, for: calibration.mode)
    }

    /// Moves the screws to where a new calibration shows them, since the camera may have been turned
    /// before it. Without anything learned for its mode the screws stay, and that is learned now.
    /// - Parameter calibration: The new calibration.
    public mutating func follow(_ calibration: ScrewCalibration) {
        guard let mirrored = Self.isMirrored(in: calibration) else { return }
        if mirrored != isMirrored { mirror() }
        guard let offset = calibration.mode == .coarse ? coarseOffset : fineOffset else {
            learn(from: calibration)
            return
        }
        angle = Self.mean(ScrewID.allCases.compactMap { screw in
            calibration.responses[screw].map { $0.angle - offset - Self.step(to: screw, isMirrored: mirrored) }
        })
    }

    /// The same placement for frames turned or mirrored by a further `t`.
    /// - Parameter t: The further transform.
    /// - Returns: The transformed placement.
    public func transformed(by t: VectorTransform) -> ScrewPlacement {
        var p = self
        p.angle = t.apply(Point2(cos(angle), sin(angle))).angle
        if t.a * t.d - t.b * t.c < 0 { p.mirror() }
        return p
    }

    /// Changes to the other handedness, in which angles run the other way.
    private mutating func mirror() {
        isMirrored.toggle()
        coarseOffset = coarseOffset.map { -$0 }
        fineOffset = fineOffset.map { -$0 }
    }

    /// Keeps what was learned for a mode.
    /// - Parameters:
    ///   - offset: The angle in radians, or nil to forget it.
    ///   - mode: The mode.
    private mutating func setOffset(_ offset: Double?, for mode: AnalysisMode) {
        if mode == .coarse { coarseOffset = offset } else { fineOffset = offset }
    }

    /// The mean of angles, which may lie on both sides of a full turn.
    /// - Parameter angles: The angles in radians.
    /// - Returns: The mean, -π to π.
    private static func mean(_ angles: [Double]) -> Double {
        angles.reduce(Point2.zero) { $0 + Point2(cos($1), sin($1)) }.angle
    }

    // MARK: Marks

    /// What to show on the picture. Nothing when the camera may have moved, because the screws could
    /// then be in the wrong places.
    /// - Parameter guidance: The guidance shown now.
    /// - Returns: The three screws in order, or none.
    public func marks(for guidance: GuidanceState) -> [ScrewMark] {
        if guidance.calibrationDoubt != nil { return [] }
        // A calibration under way will tell where the screws are now.
        if guidance.calibrationPhase != nil, coarseOffset != nil || fineOffset != nil { return [] }
        return ScrewID.allCases.map { screw in
            var mark = ScrewMark(screw: screw, angle: angle(of: screw))
            if let phase = guidance.calibrationPhase {
                mark.isActive = phase.screw == screw
                if case .awaitingTurn(screw) = phase { mark.turns = guidance.calibrationStep }
            } else if !guidance.isCollimated, let step = guidance.instructions.first(where: { $0.screw == screw }) {
                mark.isActive = true
                mark.turns = step.turns
            }
            return mark
        }
    }

    /// How far from the star's middle the marks go: just outside the ring, or closer when the picture
    /// ends before that.
    /// - Parameters:
    ///   - star: The star's radius in points. Valid range: 0 or more.
    ///   - room: The distance from the star's middle to the nearest edge of the picture, or of a panel over it,
    ///     in points.
    ///   - mark: A mark's radius in points. Valid range: above 0.
    /// - Returns: The distance in points.
    public static func markDistance(star: Double, room: Double, mark: Double) -> Double {
        min(star + 2 * mark, max(room - mark, 2.5 * mark))
    }

    /// How far sideways from a mark's middle the middle of its text goes, so that the text runs away
    /// from the star instead of over the ring.
    /// - Parameters:
    ///   - angle: The mark's direction from the star's middle, in radians.
    ///   - textWidth: The text's width in points. Valid range: 0 or more.
    ///   - mark: The mark's radius in points. Valid range: above 0.
    /// - Returns: The distance in points; negative is left.
    public static func textShift(angle: Double, textWidth: Double, mark: Double) -> Double {
        cos(angle) * max(0, textWidth / 2 - mark)
    }

    /// The placement that fits the simulated star, whose screws pull the shadow toward themselves.
    /// - Parameter orientation: How the picture is turned and mirrored.
    /// - Returns: The placement.
    public static func simulated(orientation: ImageOrientation) -> ScrewPlacement {
        let a = SyntheticFrameSource.Scene.defaultScrewResponses[.a] ?? Point2(1, 0)
        return ScrewPlacement(angle: a.angle, isMirrored: true).transformed(by: orientation.transform)
    }
}

/// One screw as it is marked on the picture.
public struct ScrewMark: Sendable, Equatable, Identifiable {
    public var screw: ScrewID
    /// Its direction from the star's middle in radians, clockwise from the right.
    public var angle: Double
    /// Whether this screw is to be turned, or its turn is being measured.
    public var isActive = false
    /// How far to turn it, in full turns; positive tightens. Nil when there is nothing to turn.
    public var turns: Double?

    public var id: ScrewID { screw }

    /// A screw that needs no turn.
    /// - Parameters:
    ///   - screw: The screw.
    ///   - angle: Its direction in radians, clockwise from the right.
    public init(screw: ScrewID, angle: Double) {
        self.screw = screw
        self.angle = angle
    }

    /// "Tighten 1/8 turn", or nil when there is nothing to turn.
    public var text: String? {
        turns.map { "\($0 > 0 ? "Tighten" : "Loosen") \(ScrewInstruction.formatTurns(abs($0)))" }
    }
}

extension AnalysisResult {
    /// The outline of the star that the screws are marked around: the ring, or the measured rings near
    /// focus. Nil when no star was found.
    public var outline: Circle? {
        if let coarse { return coarse.outer }
        return fine.map { Circle(center: $0.coreCenter, radius: $0.annulusOuter) }
    }
}
