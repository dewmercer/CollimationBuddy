// Packages/CollimationKit/Sources/CollimationCore/SDKCameraConversions.swift
//
// Purpose:
//   Conversions shared by the Mac's maker-SDK camera drivers (ToupTek, QHYCCD), so they can
//   feed ZWOFrameSource: gain expressed as a linear percentage (ToupTek) to and from ZWO-style
//   gain in 0.1 dB steps, and raw pixels with fewer than 16 significant bits (or 8-bit
//   frames) moved up to the full 16-bit range that ZWOFrameSource expects.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

public enum SDKCameraConversions {
    /// ZWO-style gain (0.1 dB steps above unity) for a linear gain in percent (100 = 1×).
    /// - Parameter percent: Linear gain in percent; values below 100 count as 100.
    /// - Returns: 0 or more.
    public static func decibelTenths(percent: Int) -> Int {
        guard percent > 100 else { return 0 }
        return Int((200 * log10(Double(percent) / 100)).rounded())
    }

    /// Linear gain in percent for a ZWO-style gain, clamped to a camera's percent range.
    /// - Parameters:
    ///   - decibelTenths: Gain in 0.1 dB steps above unity; negative counts as 0.
    ///   - range: The camera's gain range in percent, e.g. 100...5000.
    /// - Returns: The gain in percent, within `range`.
    public static func percent(decibelTenths: Int, range: ClosedRange<Int>) -> Int {
        let p = Int((100 * pow(10, Double(max(0, decibelTenths)) / 200)).rounded())
        return p.clamped(to: range)
    }

    /// Shifts raw pixels that use only the low `bits` bits up to fill 16 bits, so a 12-bit
    /// camera's full scale reads as 65535 like a ZWO camera's.
    /// - Parameters:
    ///   - pixels: The frame, changed in place.
    ///   - bits: Significant bits per pixel, 9 to 16. Other values leave the frame unchanged
    ///     (8-bit frames go through `expand8(_:into:)` instead).
    public static func leftAlign(_ pixels: UnsafeMutableBufferPointer<UInt16>, significantBits bits: Int) {
        guard (9...15).contains(bits) else { return }
        let shift = UInt16(16 - bits)
        for i in pixels.indices { pixels[i] <<= shift }
    }

    /// Copies an 8-bit frame into a 16-bit buffer with the value in the high byte.
    /// - Parameters:
    ///   - source: 8-bit pixels.
    ///   - destination: At least `source.count` pixels; the rest are left unchanged.
    public static func expand8(_ source: UnsafeBufferPointer<UInt8>, into destination: UnsafeMutableBufferPointer<UInt16>) {
        for i in 0..<min(source.count, destination.count) {
            destination[i] = UInt16(source[i]) << 8
        }
    }
}
