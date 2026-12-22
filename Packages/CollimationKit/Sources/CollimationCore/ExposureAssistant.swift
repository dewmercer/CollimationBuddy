// Packages/CollimationKit/Sources/CollimationCore/ExposureAssistant.swift
//
// Purpose:
//   Suggests exposure and ISO that show the star bright but not overexposed.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Adjusts exposure and ISO so the ring is bright but not clipped.
public enum ExposureAssistant {
    public struct Configuration: Sendable, Equatable {
        /// Desired brightest-ring level (8-bit).
        public var targetPeak: Double = 200
        /// Do not change anything within this relative band of the target.
        public var deadband: Double = 0.15
        /// Longest exposure the assistant will choose (keeps the view responsive).
        public var maxExposure: Double = 0.25
        /// ISO the assistant falls back to before shortening exposure.
        public var preferredISO: Double = 200

        /// The app's normal targets.
        public init() {}
    }

    /// Returns new settings, or nil when the current exposure is fine.
    /// - Parameters:
    ///   - current: The settings in use.
    ///   - caps: What the camera can do.
    ///   - result: The analysis of the latest frame.
    ///   - cfg: The brightness to aim for.
    /// - Returns: The settings to use instead, or nil.
    public static func suggest(
        current: CameraSettings,
        capabilities caps: CameraCapabilities,
        result: AnalysisResult,
        configuration cfg: Configuration = Configuration()
    ) -> CameraSettings? {
        let factor: Double
        if result.quality.contains(.noStar) {
            factor = 1.5 // Star may be too faint to detect; brighten gradually.
        } else if result.quality.contains(.saturated) || result.peak >= 250 {
            factor = 0.6
        } else {
            let signal = max(result.peak - result.background, 1)
            let raw = (cfg.targetPeak - result.background) / signal
            guard abs(raw - 1) > cfg.deadband else { return nil }
            factor = raw.clamped(to: 0.5...2)
        }

        var s = current
        let maxExp = min(cfg.maxExposure, caps.exposureRange.upperBound)
        let preferredISO = max(cfg.preferredISO, caps.isoRange.lowerBound)
        if factor > 1 {
            // Longer exposure first (less noise), then ISO.
            let exp = min(s.exposureDuration * factor, maxExp)
            let remaining = factor / (exp / s.exposureDuration)
            s.exposureDuration = exp
            s.iso = (s.iso * remaining).clamped(to: caps.isoRange)
        } else {
            // Lower ISO first, down to the preferred value, then shorter exposure.
            let iso = max(s.iso * factor, min(preferredISO, s.iso))
            let remaining = factor / (iso / s.iso)
            s.iso = iso
            s.exposureDuration = (s.exposureDuration * remaining).clamped(to: caps.exposureRange.lowerBound...maxExp)
        }
        s = caps.clamped(s)
        return s == current ? nil : s
    }
}
