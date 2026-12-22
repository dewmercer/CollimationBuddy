// Packages/CollimationKit/Sources/CollimationUI/LiveStarView.swift
//
// Purpose:
//   The camera's image with the measured circles, centers and error drawn over it.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import CoreGraphics
import Foundation
import SwiftUI

extension LumaImage {
    /// An 8-bit grayscale CGImage of this image.
    /// - Returns: The image, or nil when it can't be made.
    public func makeCGImage() -> CGImage? {
        guard let provider = CGDataProvider(data: Data(pixels) as CFData) else { return nil }
        return CGImage(
            width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 8, bytesPerRow: width,
            space: CGColorSpaceCreateDeviceGray(),
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.none.rawValue),
            provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent
        )
    }
}

/// The camera image with the analysis drawn over it.
public struct LiveStarView: View {
    var image: LumaImage?
    var result: AnalysisResult?
    var estimate: RollingEstimator.Estimate?
    var showOverlay: Bool
    var tolerance: CollimationTolerance

    /// Arrow length = offset × this, so small offsets are visible.
    static let arrowMagnification = 8.0

    /// The live image.
    /// - Parameters:
    ///   - image: The latest frame, or nil when there is none.
    ///   - result: Its analysis, or nil.
    ///   - estimate: The smoothed error, or nil.
    ///   - showOverlay: Whether to draw the measurements.
    ///   - tolerance: How strict "collimated" is; decides the colors.
    public init(image: LumaImage?, result: AnalysisResult?, estimate: RollingEstimator.Estimate?, showOverlay: Bool = true,
                tolerance: CollimationTolerance = .standard) {
        self.tolerance = tolerance
        self.image = image
        self.result = result
        self.estimate = estimate
        self.showOverlay = showOverlay
    }

    public var body: some View {
        GeometryReader { geo in
            if let image, let cg = image.makeCGImage() {
                let rect = Self.fitRect(width: image.width, height: image.height, in: geo.size)
                ZStack(alignment: .topLeading) {
                    Image(decorative: cg, scale: 1)
                        .resizable()
                        .interpolation(.medium)
                        .frame(width: rect.width, height: rect.height)
                        .position(x: rect.midX, y: rect.midY)
                    if showOverlay {
                        Canvas { ctx, _ in draw(in: &ctx, rect: rect, imageWidth: image.width) }
                            .allowsHitTesting(false)
                    }
                }
            } else {
                ProgressView("Starting camera…")
                    .tint(.white)
                    .foregroundStyle(.white)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .background(.black)
    }

    /// Where an image goes when it is fitted into a space and centered.
    /// - Parameters:
    ///   - width: The image's width in pixels.
    ///   - height: The image's height in pixels.
    ///   - size: The space.
    /// - Returns: The rectangle; empty when either has no size.
    static func fitRect(width: Int, height: Int, in size: CGSize) -> CGRect {
        guard width > 0, height > 0, size.width > 0, size.height > 0 else { return .zero }
        let s = min(size.width / CGFloat(width), size.height / CGFloat(height))
        let w = CGFloat(width) * s, h = CGFloat(height) * s
        return CGRect(x: (size.width - w) / 2, y: (size.height - h) / 2, width: w, height: h)
    }

    /// Draws the measurements.
    /// - Parameters:
    ///   - ctx: Where to draw.
    ///   - rect: Where the image is.
    ///   - imageWidth: The image's width in pixels. Valid range: above 0.
    private func draw(in ctx: inout GraphicsContext, rect: CGRect, imageWidth: Int) {
        let scale = rect.width / CGFloat(imageWidth)
        /// A place in the image as a place in the view.
        func map(_ p: Point2) -> CGPoint {
            CGPoint(x: rect.minX + (p.x + 0.5) * scale, y: rect.minY + (p.y + 0.5) * scale)
        }
        /// A circle in the image as a path in the view.
        func circle(_ c: CollimationCore.Circle) -> Path {
            let center = map(c.center), r = c.radius * scale
            return Path(ellipseIn: CGRect(x: center.x - r, y: center.y - r, width: 2 * r, height: 2 * r))
        }
        /// A cross at a place in the image.
        func cross(at p: Point2, size: CGFloat) -> Path {
            let c = map(p)
            var path = Path()
            path.move(to: CGPoint(x: c.x - size, y: c.y)); path.addLine(to: CGPoint(x: c.x + size, y: c.y))
            path.move(to: CGPoint(x: c.x, y: c.y - size)); path.addLine(to: CGPoint(x: c.x, y: c.y + size))
            return path
        }

        // Frame center reticle.
        var reticle = Path()
        reticle.move(to: CGPoint(x: rect.midX - 12, y: rect.midY)); reticle.addLine(to: CGPoint(x: rect.midX + 12, y: rect.midY))
        reticle.move(to: CGPoint(x: rect.midX, y: rect.midY - 12)); reticle.addLine(to: CGPoint(x: rect.midX, y: rect.midY + 12))
        ctx.stroke(reticle, with: .color(.gray.opacity(0.6)), lineWidth: 1)

        guard let result else { return }
        let collimated = (estimate?.error ?? .infinity) < CollimationThresholds.threshold(for: result.mode, tolerance: tolerance)
        let arrowColor: Color = collimated ? .green : .yellow

        if let c = result.coarse {
            ctx.stroke(circle(c.outer), with: .color(.green.opacity(0.8)), lineWidth: 1.5)
            ctx.stroke(circle(c.inner), with: .color(.cyan.opacity(0.8)), lineWidth: 1.5)
            ctx.stroke(cross(at: c.outer.center, size: 6), with: .color(.green), lineWidth: 1.5)
            ctx.stroke(cross(at: c.inner.center, size: 6), with: .color(.cyan), lineWidth: 1.5)
            // Smoothed offset when available, from the ring center toward the thin side.
            let v = (estimate?.mode == .coarse ? estimate?.vector : nil) ?? c.offset
            drawArrow(in: &ctx, from: map(c.outer.center), vector: v * (Self.arrowMagnification * scale), color: arrowColor)
        } else if let f = result.fine {
            ctx.stroke(circle(CollimationCore.Circle(center: f.coreCenter, radius: f.coreRadius)), with: .color(.green), lineWidth: 1.5)
            let dash = StrokeStyle(lineWidth: 1, dash: [4, 4])
            ctx.stroke(circle(CollimationCore.Circle(center: f.coreCenter, radius: f.annulusInner)), with: .color(.cyan.opacity(0.7)), style: dash)
            ctx.stroke(circle(CollimationCore.Circle(center: f.coreCenter, radius: f.annulusOuter)), with: .color(.cyan.opacity(0.7)), style: dash)
            let v = (estimate?.mode == .fine ? estimate?.vector : nil)
                ?? Point2(cos(f.asymmetryAngle), sin(f.asymmetryAngle)) * f.asymmetry
            drawArrow(in: &ctx, from: map(f.coreCenter), vector: v * (f.annulusOuter * 2 * scale), color: arrowColor)
        }
    }

    /// Draws an arrow; one too short to see is left out.
    /// - Parameters:
    ///   - ctx: Where to draw.
    ///   - start: Where it starts.
    ///   - v: How far and which way it goes.
    ///   - color: Its color.
    private func drawArrow(in ctx: inout GraphicsContext, from start: CGPoint, vector v: Point2, color: Color) {
        let len = v.length
        guard len > 3 else { return }
        let end = CGPoint(x: start.x + v.x, y: start.y + v.y)
        let a = v.angle, head = min(12, len * 0.4)
        var path = Path()
        path.move(to: start)
        path.addLine(to: end)
        for side in [-0.5, 0.5] {
            path.move(to: end)
            path.addLine(to: CGPoint(x: end.x - head * cos(a + side), y: end.y - head * sin(a + side)))
        }
        ctx.stroke(path, with: .color(color), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round))
    }
}
