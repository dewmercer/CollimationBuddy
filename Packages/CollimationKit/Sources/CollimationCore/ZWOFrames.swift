// Packages/CollimationKit/Sources/CollimationCore/ZWOFrames.swift
//
// Purpose:
//   The part of an astronomy camera's sensor to read for a zoom, and the conversion of its raw
//   frames to grayscale.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A sensor region of interest plus the integer downscale applied to it.
public struct ZWORegion: Equatable, Sendable {
    public var x: Int
    public var y: Int
    public var width: Int
    public var height: Int
    public var downscale: Int

    /// A part of the sensor.
    /// - Parameters:
    ///   - x: Left edge in sensor pixels. Valid range: 0 or more.
    ///   - y: Top edge in sensor pixels. Valid range: 0 or more.
    ///   - width: Width in sensor pixels. Valid range: above 0.
    ///   - height: Height in sensor pixels. Valid range: above 0.
    ///   - downscale: How many times smaller to make the frames. Valid range: 1 or more.
    public init(x: Int, y: Int, width: Int, height: Int, downscale: Int) {
        self.x = x
        self.y = y
        self.width = width
        self.height = height
        self.downscale = downscale
    }

    /// The zooms a ZWO camera offers: 1× (the whole sensor) and 2× (its centre).
    public static let zoomRange: ClosedRange<Double> = 1...2

    /// The nearest offered zoom: 1 or 2.
    /// - Parameter zoom: The zoom asked for.
    /// - Returns: The zoom to use.
    public static func snappedZoom(_ zoom: Double) -> Double {
        zoom >= 1.5 ? 2 : 1
    }

    /// A region centred on the sensor for a zoom factor (snapped to 1 or 2). The downscale is
    /// 4 ÷ zoom, so frames are always about a quarter of the sensor's size (960×540 for a
    /// 3840×2160 sensor) and the image scale is proportional to zoom. Width is a multiple of
    /// 8, height a multiple of 2, and the origin is even so the Bayer pattern stays aligned.
    /// - Parameters:
    ///   - sensorWidth: Width of the sensor in pixels. Valid range: above 0.
    ///   - sensorHeight: Height of the sensor in pixels. Valid range: above 0.
    ///   - zoom: The zoom asked for.
    /// - Returns: The region.
    public static func centered(sensorWidth: Int, sensorHeight: Int, zoom: Double) -> ZWORegion {
        let z = Int(snappedZoom(zoom))
        let w = min(sensorWidth, max(8, sensorWidth / z / 8 * 8))
        let h = min(sensorHeight, max(4, sensorHeight / z / 2 * 2))
        let x = (sensorWidth - w) / 2 / 2 * 2
        let y = (sensorHeight - h) / 2 / 2 * 2
        return ZWORegion(x: x, y: y, width: w, height: h, downscale: 4 / z)
    }
}

public enum ZWOFrameConverter {
    /// Converts a RAW16 Bayer frame to 8-bit luminance by averaging each `downscale`×`downscale`
    /// block (an even block covers whole RGGB cells). Rows/columns left over are dropped.
    /// - Parameters:
    ///   - raw16: The pixels, row by row; at least width × height.
    ///   - width: Width of the raw frame. Valid range: `downscale` or more.
    ///   - height: Height of the raw frame. Valid range: `downscale` or more.
    ///   - downscale: The size of a block. Values below 1 count as 1.
    ///   - significantBits: How many of the 16 bits carry the brightness. Valid range: 8 to 16.
    /// - Returns: The grayscale image.
    public static func luma(raw16: UnsafeBufferPointer<UInt16>, width: Int, height: Int,
                            downscale: Int, significantBits: Int = 16) -> LumaImage {
        let f = max(1, downscale)
        let w = width / f, h = height / f
        precondition(w > 0 && h > 0 && raw16.count >= width * height)
        let n = UInt64(f * f)
        let shift = UInt64(max(0, significantBits - 8))
        var out = [UInt8](repeating: 0, count: w * h)
        out.withUnsafeMutableBufferPointer { dst in
            for oy in 0..<h {
                for ox in 0..<w {
                    var sum: UInt64 = 0
                    for dy in 0..<f {
                        let row = raw16.baseAddress! + (oy * f + dy) * width + ox * f
                        for dx in 0..<f { sum &+= UInt64(row[dx]) }
                    }
                    dst[oy * w + ox] = UInt8(min(255, (sum / n) >> shift))
                }
            }
        }
        return LumaImage(width: w, height: h, pixels: out)
    }
}
