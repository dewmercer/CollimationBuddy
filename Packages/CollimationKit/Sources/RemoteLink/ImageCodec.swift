// Packages/CollimationKit/Sources/RemoteLink/ImageCodec.swift
//
// Purpose:
//   Turns camera frames into JPEG pictures for the remote, and back.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Grayscale JPEG encoding of frames for the network.
public enum ImageCodec {
    /// Largest side of frames sent over Bluetooth; the remote scales them back up.
    public static let lowBandwidthMaxDimension = 640
    /// JPEG quality for slow links such as Bluetooth. Valid range: 0 to 1.
    public static let lowBandwidthQuality = 0.5

    /// - Parameter maxDimension: shrink the image first so neither side exceeds this.
    /// - Parameter image: The frame.
    /// - Parameter quality: JPEG quality. Valid range: 0 to 1.
    /// - Returns: The JPEG data, or nil when it can't be made.
    public static func encodeJPEG(_ image: LumaImage, quality: Double = 0.6, maxDimension: Int? = nil) -> Data? {
        guard var cg = cgImage(image) else { return nil }
        if let maxDimension, max(image.width, image.height) > maxDimension {
            let s = Double(maxDimension) / Double(max(image.width, image.height))
            guard let small = resized(cg, width: max(1, Int(Double(image.width) * s)),
                                      height: max(1, Int(Double(image.height) * s))) else { return nil }
            cg = small
        }
        let out = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(out, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(dest, cg, [kCGImageDestinationLossyCompressionQuality: quality] as CFDictionary)
        guard CGImageDestinationFinalize(dest) else { return nil }
        return out as Data
    }

    /// A frame as a system image.
    /// - Parameter image: The frame.
    /// - Returns: The image, or nil when it can't be made.
    private static func cgImage(_ image: LumaImage) -> CGImage? {
        guard let provider = CGDataProvider(data: Data(image.pixels) as CFData) else { return nil }
        return CGImage(
            width: image.width, height: image.height, bitsPerComponent: 8, bitsPerPixel: 8,
            bytesPerRow: image.width, space: CGColorSpaceCreateDeviceGray(),
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.none.rawValue),
            provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent
        )
    }

    /// An image in another size.
    /// - Parameters:
    ///   - cg: The image.
    ///   - width: The new width in pixels. Valid range: above 0.
    ///   - height: The new height in pixels. Valid range: above 0.
    /// - Returns: The new image, or nil when it can't be made.
    private static func resized(_ cg: CGImage, width: Int, height: Int) -> CGImage? {
        guard let ctx = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                  space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue)
        else { return nil }
        ctx.interpolationQuality = .medium
        ctx.draw(cg, in: CGRect(x: 0, y: 0, width: width, height: height))
        return ctx.makeImage()
    }

    /// Largest frame a remote will accept (guards memory against a bad header).
    static let maxDecodedPixels = 8192 * 8192
    /// Largest width or height a remote will accept, in pixels.
    static let maxDecodedSide = 65_535

    /// - Parameters: width, height: scale the decoded image to this size (a frame sent smaller
    ///   over Bluetooth is restored to the camera's size so overlays line up).
    ///   - data: The JPEG data.
    ///   - width: The width to scale to, or nil for the picture's own.
    ///   - height: The height to scale to, or nil for the picture's own.
    /// - Returns: The frame, or nil when the data isn't a picture that can be read.
    public static func decodeJPEG(_ data: Data, width: Int? = nil, height: Int? = nil) -> LumaImage? {
        guard let src = CGImageSourceCreateWithData(data as CFData, nil),
              let cg = CGImageSourceCreateImageAtIndex(src, 0, nil)
        else { return nil }
        let w = width ?? cg.width, h = height ?? cg.height
        // Each side is bounded before multiplying: sizes come from the peer, and an
        // overflowing product would trap.
        guard w > 0, h > 0, w <= maxDecodedSide, h <= maxDecodedSide, w * h <= maxDecodedPixels else { return nil }
        var pixels = [UInt8](repeating: 0, count: w * h)
        let ok = pixels.withUnsafeMutableBytes { buf -> Bool in
            guard let ctx = CGContext(
                data: buf.baseAddress, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w,
                space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue
            ) else { return false }
            ctx.interpolationQuality = .medium
            ctx.draw(cg, in: CGRect(x: 0, y: 0, width: w, height: h))
            return true
        }
        return ok ? LumaImage(width: w, height: h, pixels: pixels) : nil
    }
}
