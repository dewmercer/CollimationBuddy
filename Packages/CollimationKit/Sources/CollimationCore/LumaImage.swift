// Packages/CollimationKit/Sources/CollimationCore/LumaImage.swift
//
// Purpose:
//   An 8-bit grayscale image, with the sampling, histogram and downscaling that the analysis needs.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

/// An 8-bit grayscale image (row-major, no padding).
///
/// Coordinates: x grows to the right, y grows downward, pixel centers at integer
/// coordinates. Angles derived from image vectors use `atan2(dy, dx)`, so they increase
/// clockwise as seen on screen.
public struct LumaImage: Sendable, Equatable {
    public let width: Int
    public let height: Int
    public var pixels: [UInt8]

    /// An image from its pixels. Stops the app when the sizes don't match.
    /// - Parameters:
    ///   - width: Width in pixels. Valid range: above 0.
    ///   - height: Height in pixels. Valid range: above 0.
    ///   - pixels: The brightness of each pixel, row by row; width × height of them.
    public init(width: Int, height: Int, pixels: [UInt8]) {
        precondition(width > 0 && height > 0 && pixels.count == width * height)
        self.width = width
        self.height = height
        self.pixels = pixels
    }

    /// An image of a single brightness.
    /// - Parameters:
    ///   - width: Width in pixels. Valid range: above 0.
    ///   - height: Height in pixels. Valid range: above 0.
    ///   - fill: The brightness of every pixel.
    public init(width: Int, height: Int, fill: UInt8 = 0) {
        self.init(width: width, height: height, pixels: [UInt8](repeating: fill, count: width * height))
    }

    /// Copies a luminance plane that may have row padding (e.g. a CVPixelBuffer Y plane).
    /// - Parameters:
    ///   - width: Width in pixels. Valid range: above 0.
    ///   - height: Height in pixels. Valid range: above 0.
    ///   - bytesPerRow: Bytes from one row to the next. Valid range: `width` or more.
    ///   - base: The plane's memory, long enough for every row.
    public init(width: Int, height: Int, bytesPerRow: Int, base: UnsafeRawBufferPointer) {
        precondition(bytesPerRow >= width && base.count >= bytesPerRow * (height - 1) + width)
        var px = [UInt8](repeating: 0, count: width * height)
        px.withUnsafeMutableBytes { dst in
            for y in 0..<height {
                let src = UnsafeRawBufferPointer(rebasing: base[(y * bytesPerRow)..<(y * bytesPerRow + width)])
                UnsafeMutableRawBufferPointer(rebasing: dst[(y * width)..<(y * width + width)]).copyMemory(from: src)
            }
        }
        self.init(width: width, height: height, pixels: px)
    }

    /// Copies a luminance plane while box-downscaling by an integer factor.
    /// - Parameters:
    ///   - width: Width of the plane in pixels. Valid range: `factor` or more.
    ///   - height: Height of the plane in pixels. Valid range: `factor` or more.
    ///   - bytesPerRow: Bytes from one row to the next. Valid range: `width` or more.
    ///   - base: The plane's memory, long enough for every row.
    ///   - factor: How many times smaller to make it; 1 or less copies it as it is.
    public init(width: Int, height: Int, bytesPerRow: Int, base: UnsafeRawBufferPointer, downscale factor: Int) {
        guard factor > 1 else {
            self.init(width: width, height: height, bytesPerRow: bytesPerRow, base: base)
            return
        }
        precondition(bytesPerRow >= width && base.count >= bytesPerRow * (height - 1) + width)
        let w = width / factor, h = height / factor
        let n = UInt32(factor * factor)
        var px = [UInt8](repeating: 0, count: w * h)
        let src = base.bindMemory(to: UInt8.self)
        px.withUnsafeMutableBufferPointer { dst in
            for oy in 0..<h {
                for ox in 0..<w {
                    var sum: UInt32 = 0
                    for dy in 0..<factor {
                        let row = (oy * factor + dy) * bytesPerRow + ox * factor
                        for dx in 0..<factor { sum += UInt32(src[row + dx]) }
                    }
                    dst[oy * w + ox] = UInt8(sum / n)
                }
            }
        }
        self.init(width: w, height: h, pixels: px)
    }

    /// The brightness of a pixel.
    /// - Parameters:
    ///   - x: The column. Valid range: 0 up to but not including the width.
    ///   - y: The row. Valid range: 0 up to but not including the height.
    /// - Returns: The brightness, 0 to 255.
    @inlinable
    public subscript(x: Int, y: Int) -> UInt8 {
        get { pixels[y * width + x] }
        set { pixels[y * width + x] = newValue }
    }

    /// Bilinear sample; returns nil outside the image.
    /// - Parameters:
    ///   - x: The column; may lie between two pixels.
    ///   - y: The row; may lie between two pixels.
    /// - Returns: The brightness, 0 to 255, or nil.
    @inlinable
    public func sample(x: Double, y: Double) -> Double? {
        guard x >= 0, y >= 0, x <= Double(width - 1), y <= Double(height - 1) else { return nil }
        let x0 = min(Int(x), width - 2 < 0 ? 0 : width - 2)
        let y0 = min(Int(y), height - 2 < 0 ? 0 : height - 2)
        let fx = x - Double(x0), fy = y - Double(y0)
        let x1 = min(x0 + 1, width - 1), y1 = min(y0 + 1, height - 1)
        let a = Double(pixels[y0 * width + x0]), b = Double(pixels[y0 * width + x1])
        let c = Double(pixels[y1 * width + x0]), d = Double(pixels[y1 * width + x1])
        return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy
    }

    /// 256-bin histogram of all pixels.
    /// - Returns: How many pixels have each brightness from 0 to 255.
    public func histogram() -> [Int] {
        var h = [Int](repeating: 0, count: 256)
        for p in pixels { h[Int(p)] += 1 }
        return h
    }

    /// Box-filter downscale by an integer factor (used to make a fast detection image).
    /// - Parameter factor: How many times smaller to make it; 1 or less returns the image as it is.
    /// - Returns: The smaller image.
    public func downscaled(by factor: Int) -> LumaImage {
        guard factor > 1 else { return self }
        let w = max(1, width / factor), h = max(1, height / factor)
        var out = [UInt8](repeating: 0, count: w * h)
        let n = factor * factor
        for oy in 0..<h {
            for ox in 0..<w {
                var sum = 0
                for dy in 0..<factor {
                    let row = (oy * factor + dy) * width + ox * factor
                    for dx in 0..<factor { sum += Int(pixels[row + dx]) }
                }
                out[oy * w + ox] = UInt8(sum / n)
            }
        }
        return LumaImage(width: w, height: h, pixels: out)
    }
}
