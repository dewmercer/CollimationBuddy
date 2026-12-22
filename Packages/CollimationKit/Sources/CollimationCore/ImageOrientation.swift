// Packages/CollimationKit/Sources/CollimationCore/ImageOrientation.swift
//
// Purpose:
//   Turning and mirroring frames, and taking calibrations along when the user changes the
//   orientation.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

/// How camera frames are turned before analysis and display, clockwise as seen on screen.
/// The sensor delivers landscape frames, so an upright iPhone needs 90°.
public enum ImageRotation: Int, Codable, Sendable, CaseIterable, Identifiable {
    case none = 0
    case clockwise90 = 90
    case upsideDown = 180
    case counterclockwise90 = 270

    public var id: Int { rawValue }

    /// Default for an iPhone held upright on the eyepiece.
    public static let `default` = ImageRotation.clockwise90

    public var title: String { "\(rawValue)°" }

    /// A further 90° clockwise.
    public var next: ImageRotation { ImageRotation(rawValue: (rawValue + 90) % 360)! }

    /// The rotation that takes frames turned by `from` to frames turned by `self`.
    /// - Parameter from: The rotation to start from.
    /// - Returns: The rotation between the two.
    public func relative(to from: ImageRotation) -> ImageRotation {
        ImageRotation(rawValue: (rawValue - from.rawValue + 360) % 360)!
    }

    /// A vector in image coordinates (y down) after this rotation.
    /// - Parameter v: The vector before the rotation.
    /// - Returns: The turned vector.
    public func rotate(_ v: Point2) -> Point2 { transform.apply(v) }

    public var transform: VectorTransform {
        switch self {
        case .none: .identity
        case .clockwise90: VectorTransform(0, -1, 1, 0)
        case .upsideDown: VectorTransform(-1, 0, 0, -1)
        case .counterclockwise90: VectorTransform(0, 1, -1, 0)
        }
    }
}

/// A quarter-turn or mirror of image vectors: v' = (a·x + b·y, c·x + d·y), entries 0 or ±1.
public struct VectorTransform: Sendable, Equatable {
    public var a, b, c, d: Int

    /// The transform with the matrix rows (a, b) and (c, d).
    /// - Parameters:
    ///   - a: How much of x goes into the new x. Valid range: -1 to 1, like the others.
    ///   - b: How much of y goes into the new x.
    ///   - c: How much of x goes into the new y.
    ///   - d: How much of y goes into the new y.
    public init(_ a: Int, _ b: Int, _ c: Int, _ d: Int) {
        (self.a, self.b, self.c, self.d) = (a, b, c, d)
    }

    /// Leaves vectors as they are.
    public static let identity = VectorTransform(1, 0, 0, 1)
    /// Mirrors left to right.
    public static let flipHorizontal = VectorTransform(-1, 0, 0, 1)
    /// Mirrors top to bottom.
    public static let flipVertical = VectorTransform(1, 0, 0, -1)

    /// Transforms a vector.
    /// - Parameter v: The vector.
    /// - Returns: The transformed vector.
    public func apply(_ v: Point2) -> Point2 {
        Point2(Double(a) * v.x + Double(b) * v.y, Double(c) * v.x + Double(d) * v.y)
    }

    /// `self` after `first`.
    /// - Parameter first: The transform to do first.
    /// - Returns: Both in one.
    public func after(_ first: VectorTransform) -> VectorTransform {
        VectorTransform(a * first.a + b * first.c, a * first.b + b * first.d,
                        c * first.a + d * first.c, c * first.b + d * first.d)
    }

    /// Rotations and mirrors are orthogonal: the inverse is the transpose.
    public var inverse: VectorTransform { VectorTransform(a, c, b, d) }
}

/// How frames are turned and mirrored before analysis and display: rotated clockwise first,
/// then flipped.
public struct ImageOrientation: Codable, Sendable, Equatable {
    public var rotation: ImageRotation
    /// Mirror left to right.
    public var flipHorizontal: Bool
    /// Mirror top to bottom.
    public var flipVertical: Bool

    /// How the user wants to see the image.
    /// - Parameters:
    ///   - rotation: The clockwise turn, done first.
    ///   - flipHorizontal: Whether to mirror left to right.
    ///   - flipVertical: Whether to mirror top to bottom.
    public init(rotation: ImageRotation = .default, flipHorizontal: Bool = false, flipVertical: Bool = false) {
        self.rotation = rotation
        self.flipHorizontal = flipHorizontal
        self.flipVertical = flipVertical
    }

    /// What image vectors undergo: raw frame → oriented frame.
    public var transform: VectorTransform {
        var t = rotation.transform
        if flipHorizontal { t = VectorTransform.flipHorizontal.after(t) }
        if flipVertical { t = VectorTransform.flipVertical.after(t) }
        return t
    }

    /// Takes vectors measured in frames oriented as `old` to frames oriented as `self`.
    /// - Parameter old: The orientation the vectors were measured in.
    /// - Returns: The transform.
    public func change(from old: ImageOrientation) -> VectorTransform {
        transform.after(old.transform.inverse)
    }
}

extension LumaImage {
    /// The image turned clockwise by `rotation` (width and height swap for 90° and 270°).
    /// - Parameter rotation: How far to turn it.
    /// - Returns: The turned image.
    public func rotated(_ rotation: ImageRotation) -> LumaImage {
        guard rotation != .none else { return self }
        let w = width, h = height
        let (ow, oh) = rotation == .upsideDown ? (w, h) : (h, w)
        var out = [UInt8](repeating: 0, count: w * h)
        pixels.withUnsafeBufferPointer { src in
            out.withUnsafeMutableBufferPointer { dst in
                switch rotation {
                case .none:
                    break
                case .clockwise90:
                    // (x, y) → (h-1-y, x)
                    for y in 0..<h {
                        let row = y * w, ox = h - 1 - y
                        for x in 0..<w { dst[x * ow + ox] = src[row + x] }
                    }
                case .upsideDown:
                    let n = w * h
                    for i in 0..<n { dst[n - 1 - i] = src[i] }
                case .counterclockwise90:
                    // (x, y) → (y, w-1-x)
                    for y in 0..<h {
                        let row = y * w
                        for x in 0..<w { dst[(w - 1 - x) * ow + y] = src[row + x] }
                    }
                }
            }
        }
        return LumaImage(width: ow, height: oh, pixels: out)
    }
}

extension LumaImage {
    /// The image mirrored left to right and/or top to bottom.
    /// - Parameters:
    ///   - horizontal: Whether to mirror left to right.
    ///   - vertical: Whether to mirror top to bottom.
    /// - Returns: The mirrored image.
    public func flipped(horizontal: Bool, vertical: Bool) -> LumaImage {
        guard horizontal || vertical else { return self }
        let w = width, h = height
        var out = [UInt8](repeating: 0, count: w * h)
        pixels.withUnsafeBufferPointer { src in
            out.withUnsafeMutableBufferPointer { dst in
                for y in 0..<h {
                    let sy = vertical ? h - 1 - y : y
                    let srow = sy * w, drow = y * w
                    if horizontal {
                        for x in 0..<w { dst[drow + x] = src[srow + w - 1 - x] }
                    } else {
                        for x in 0..<w { dst[drow + x] = src[srow + x] }
                    }
                }
            }
        }
        return LumaImage(width: w, height: h, pixels: out)
    }

    /// The frame as the user has oriented it.
    /// - Parameter o: The user's orientation.
    /// - Returns: The turned and mirrored frame.
    public func oriented(_ o: ImageOrientation) -> LumaImage {
        rotated(o.rotation).flipped(horizontal: o.flipHorizontal, vertical: o.flipVertical)
    }
}

extension ScrewCalibration {
    /// The same calibration for frames turned or mirrored by a further `t`.
    /// - Parameter t: The further transform.
    /// - Returns: The transformed calibration.
    public func transformed(by t: VectorTransform) -> ScrewCalibration {
        var c = self
        c.responses = responses.mapValues { t.apply($0) }
        return c
    }

    /// The same calibration for frames turned further.
    /// - Parameter rotation: The further turn.
    /// - Returns: The turned calibration.
    public func rotated(by rotation: ImageRotation) -> ScrewCalibration { transformed(by: rotation.transform) }
}

extension MountCalibration {
    /// The same calibration for frames turned or mirrored by a further `t`.
    /// - Parameter t: The further transform.
    /// - Returns: The transformed calibration.
    public func transformed(by t: VectorTransform) -> MountCalibration {
        var c = self
        c.responses = responses.mapValues { t.apply($0) }
        return c
    }

    /// The same calibration for frames turned further.
    /// - Parameter rotation: The further turn.
    /// - Returns: The turned calibration.
    public func rotated(by rotation: ImageRotation) -> MountCalibration { transformed(by: rotation.transform) }
}
