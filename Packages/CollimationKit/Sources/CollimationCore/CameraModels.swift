// Packages/CollimationKit/Sources/CollimationCore/CameraModels.swift
//
// Purpose:
//   The camera settings the user can change, what a camera can do, and the conversion between ISO
//   and ZWO gain.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

public enum CameraLens: String, Codable, Sendable, CaseIterable, Identifiable {
    case wide
    case telephoto

    public var id: String { rawValue }
    public var title: String {
        switch self {
        case .wide: "Wide (1×)"
        case .telephoto: "Telephoto"
        }
    }
}

/// Manual camera settings for imaging a star through the eyepiece.
public struct CameraSettings: Codable, Sendable, Equatable {
    public var lens: CameraLens = .wide
    /// Exposure time, seconds.
    public var exposureDuration: Double = 1.0 / 30
    public var iso: Double = 400
    public var zoom: Double = 1
    /// Locked focus position, 0 (near) … 1 (far / about infinity).
    public var lensPosition: Double = 1

    /// The settings of a new profile.
    public init() {}

    /// The settings of a new profile.
    public static let `default` = CameraSettings()
}

/// What the camera's sensitivity control means: ISO, or ZWO gain (0.1 dB units).
/// The app always works in linear ISO-equivalents internally.
public enum Sensitivity: String, Codable, Sendable {
    case iso
    case gain
}

/// Converts between ZWO gain (0.1 dB steps) and a linear ISO-equivalent.
public enum ZWOGain {
    /// The highest gain that is converted; from about 61,000 the ISO-equivalent would be infinite,
    /// which can't be saved or sent. Some USB cameras report a range up to 65,535.
    static let highestGain = 60_000

    /// The ISO-equivalent of a gain: 100 at gain 0, ten times as much per 200.
    /// - Parameter gain: The gain in 0.1 dB steps; above `highestGain` it counts as that.
    /// - Returns: A finite number.
    public static func isoEquivalent(gain: Int) -> Double {
        100 * pow(10, Double(min(gain, highestGain)) / 200)
    }

    /// Gain 0 for an ISO-equivalent that isn't a positive finite number.
    /// - Parameter isoEquivalent: The ISO-equivalent to convert.
    /// - Returns: The gain in 0.1 dB steps; negative below ISO 100.
    public static func gain(isoEquivalent: Double) -> Int {
        guard isoEquivalent > 0, isoEquivalent.isFinite else { return 0 }
        return Int((200 * log10(isoEquivalent / 100)).rounded())
    }
}

/// What the active camera supports.
public struct CameraCapabilities: Codable, Sendable, Equatable {
    public var lenses: [CameraLens]
    public var exposureRange: ClosedRange<Double>
    public var isoRange: ClosedRange<Double>
    public var zoomRange: ClosedRange<Double>
    public var supportsFocusLock: Bool
    public var sensitivity: Sensitivity
    /// False when the camera sets its own exposure (a USB camera without UVC exposure
    /// control): exposure and ISO are then fixed and the controls are hidden.
    public var manualExposure: Bool

    /// What a camera can do.
    /// - Parameters:
    ///   - lenses: The lenses to choose from.
    ///   - exposureRange: Exposure times in seconds.
    ///   - isoRange: ISO values, or ISO-equivalents for a camera with gain.
    ///   - zoomRange: Zoom factors.
    ///   - supportsFocusLock: Whether the focus can be locked at a position.
    ///   - sensitivity: What the sensitivity setting is called and means on this camera.
    ///   - manualExposure: Whether exposure and sensitivity can be set by hand.
    public init(
        lenses: [CameraLens],
        exposureRange: ClosedRange<Double>,
        isoRange: ClosedRange<Double>,
        zoomRange: ClosedRange<Double>,
        supportsFocusLock: Bool,
        sensitivity: Sensitivity = .iso,
        manualExposure: Bool = true
    ) {
        self.lenses = lenses
        self.exposureRange = exposureRange
        self.isoRange = isoRange
        self.zoomRange = zoomRange
        self.supportsFocusLock = supportsFocusLock
        self.sensitivity = sensitivity
        self.manualExposure = manualExposure
    }

    private enum CodingKeys: String, CodingKey {
        case lenses, exposureRange, isoRange, zoomRange, supportsFocusLock, sensitivity, manualExposure
    }

    /// Reads the capabilities; fields that an older version didn't send get their defaults.
    /// - Parameter decoder: Where to read from.
    /// - Throws: `DecodingError` when a required field is missing or damaged.
    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        lenses = try c.decode([CameraLens].self, forKey: .lenses)
        exposureRange = try c.decode(ClosedRange<Double>.self, forKey: .exposureRange)
        isoRange = try c.decode(ClosedRange<Double>.self, forKey: .isoRange)
        zoomRange = try c.decode(ClosedRange<Double>.self, forKey: .zoomRange)
        supportsFocusLock = try c.decode(Bool.self, forKey: .supportsFocusLock)
        sensitivity = try c.decodeIfPresent(Sensitivity.self, forKey: .sensitivity) ?? .iso
        manualExposure = try c.decodeIfPresent(Bool.self, forKey: .manualExposure) ?? true
    }

    /// Brings settings within what the camera can do.
    /// - Parameter s: The settings asked for.
    /// - Returns: The nearest settings the camera supports.
    public func clamped(_ s: CameraSettings) -> CameraSettings {
        var c = s
        if !lenses.contains(c.lens), let first = lenses.first { c.lens = first }
        c.exposureDuration = c.exposureDuration.clamped(to: exposureRange)
        c.iso = c.iso.clamped(to: isoRange)
        c.zoom = c.zoom.clamped(to: zoomRange)
        c.lensPosition = c.lensPosition.clamped(to: 0...1)
        return c
    }
}

extension Comparable {
    /// Limits a value to a range.
    /// - Parameter r: The range.
    /// - Returns: The value, or the nearer end of the range when it is outside.
    public func clamped(to r: ClosedRange<Self>) -> Self { min(max(self, r.lowerBound), r.upperBound) }
}
