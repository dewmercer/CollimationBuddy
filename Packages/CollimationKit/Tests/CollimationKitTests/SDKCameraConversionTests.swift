// Packages/CollimationKit/Tests/CollimationKitTests/SDKCameraConversionTests.swift
//
// Purpose:
//   Tests for SDKCameraConversions: percent gain to and from 0.1 dB steps, and moving raw
//   pixels with fewer significant bits (or 8-bit frames) to the full 16-bit range.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SDKCameraConversionTests {
    /// A gain of 100% or less is 0 dB.
    @Test func unityGainIsZero() {
        #expect(SDKCameraConversions.decibelTenths(percent: 100) == 0)
        #expect(SDKCameraConversions.decibelTenths(percent: 50) == 0)
        #expect(SDKCameraConversions.decibelTenths(percent: 1000) == 200) // 10× = 20 dB
    }

    /// A gain in percent survives the way to decibels and back.
    @Test func percentRoundTripsThroughDecibels() {
        for p in [100, 200, 1000, 5000] {
            let back = SDKCameraConversions.percent(decibelTenths: SDKCameraConversions.decibelTenths(percent: p),
                                                    range: 100...5000)
            #expect(abs(back - p) <= p / 100, "\(p)%")
        }
    }

    /// The gain stays within the camera's range.
    @Test func percentIsClampedToTheCameraRange() {
        #expect(SDKCameraConversions.percent(decibelTenths: 1000, range: 100...3000) == 3000)
        #expect(SDKCameraConversions.percent(decibelTenths: -50, range: 100...3000) == 100)
    }

    /// 12-bit pixels are spread over 16 bits.
    @Test func twelveBitPixelsFillSixteenBits() {
        var px: [UInt16] = [0, 1, 4095]
        px.withUnsafeMutableBufferPointer { SDKCameraConversions.leftAlign($0, significantBits: 12) }
        #expect(px == [0, 16, 65520])
    }

    /// 16-bit and 8-bit pixels are not shifted.
    @Test func sixteenAndEightBitsAreLeftAlone() {
        var px: [UInt16] = [1, 65535]
        px.withUnsafeMutableBufferPointer { SDKCameraConversions.leftAlign($0, significantBits: 16) }
        px.withUnsafeMutableBufferPointer { SDKCameraConversions.leftAlign($0, significantBits: 8) }
        #expect(px == [1, 65535])
    }

    /// 8-bit pixels become the high byte of 16 bits.
    @Test func eightBitPixelsGoInTheHighByte() {
        let src: [UInt8] = [0, 1, 255]
        var dst = [UInt16](repeating: 7, count: 4)
        src.withUnsafeBufferPointer { s in
            dst.withUnsafeMutableBufferPointer { SDKCameraConversions.expand8(s, into: $0) }
        }
        #expect(dst == [0, 256, 65280, 7])
    }
}
