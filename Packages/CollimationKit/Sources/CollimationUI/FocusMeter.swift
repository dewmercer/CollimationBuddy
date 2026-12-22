// Packages/CollimationKit/Sources/CollimationUI/FocusMeter.swift
//
// Purpose:
//   The focus display: the star's size now, its history and an enlarged picture of the star.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// Fine mode focus helper: star size (half-flux radius) now, the best seen, and its trend.
struct FocusMeter: View {
    let focus: FocusReading
    var onReset: () -> Void

    private var atBest: Bool { focus.quality >= 0.95 }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text("Focus: star size").font(.caption).foregroundStyle(.secondaryText)
                Spacer()
                Button("Reset", action: onReset)
                    .font(.caption)
                    .buttonStyle(.borderless)
                    .accessibilityLabel("Reset best focus")
            }
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(focus.current, format: .number.precision(.fractionLength(1)))
                    .font(.title3.weight(.semibold).monospacedDigit())
                    + Text(" px").font(.caption)
                Text("best \(focus.best, format: .number.precision(.fractionLength(1)))")
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondaryText)
                Spacer(minLength: 0)
                if atBest {
                    Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                }
            }
            Sparkline(values: focus.history, best: focus.best)
                .frame(height: 26)
            Text("Turn the focuser until the size is smallest.")
                .font(.caption2)
                .foregroundStyle(.secondaryText)
        }
        .padding(10)
        .frame(width: 230)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
        .foregroundStyle(.white)
        .accessibilityElement(children: .combine)
        .accessibilityLabel(String(format: "Focus, star size %.1f pixels, best %.1f", focus.current, focus.best))
    }
}

/// Recent values as a line, lower is better, with the best value as a dashed guide.
struct Sparkline: View {
    let values: [Double]
    let best: Double

    var body: some View {
        Canvas { ctx, size in
            guard values.count >= 2, let lo = values.min(), let hi = values.max() else { return }
            let span = max(hi - lo, 0.05 * hi, 0.1)
            /// Where a value goes in the graph.
            func y(_ v: Double) -> CGFloat { CGFloat((v - lo) / span) * (size.height - 4) + 2 } // small = top
            let dx = size.width / CGFloat(max(values.count - 1, 1))
            var line = Path()
            for (i, v) in values.enumerated() {
                let p = CGPoint(x: CGFloat(i) * dx, y: y(v))
                if i == 0 { line.move(to: p) } else { line.addLine(to: p) }
            }
            var guide = Path()
            guide.move(to: CGPoint(x: 0, y: y(best)))
            guide.addLine(to: CGPoint(x: size.width, y: y(best)))
            ctx.stroke(guide, with: .color(.green.opacity(0.7)), style: StrokeStyle(lineWidth: 1, dash: [3, 3]))
            ctx.stroke(line, with: .color(.white.opacity(0.9)), lineWidth: 1.5)
        }
    }
}

/// The star cut out of the camera image and enlarged, to judge the rings by eye.
struct StarInset: View {
    let image: LumaImage
    let result: AnalysisResult
    var size: CGFloat

    var body: some View {
        if let crop = Self.cropRect(result), let cg = image.makeCGImage()?.cropping(to: crop) {
            Image(decorative: cg, scale: 1)
                .resizable()
                .interpolation(.high).scaledToFit()
                .frame(width: size, height: size)
                .background(.black)
                .clipShape(RoundedRectangle(cornerRadius: 10))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(.white.opacity(0.35), lineWidth: 1))
                .accessibilityElement()
                .accessibilityLabel("Zoomed star")
                .allowsHitTesting(false)
        }
    }

    /// A square around the star with a little margin, in image pixels (clipped to the image).
    /// - Parameter r: The frame's analysis.
    /// - Returns: The square, or nil when there is no star.
    static func cropRect(_ r: AnalysisResult) -> CGRect? {
        let center: Point2
        let half: Double
        if let c = r.coarse {
            center = c.outer.center
            half = c.outer.radius * 1.25
        } else if let c = r.starCenter, let hfr = r.halfFluxRadius {
            // Fine mode: big enough for the whole star, from a sharp point to a wide ring.
            center = r.fine?.coreCenter ?? c
            half = max(3 * hfr, (r.fine?.annulusOuter ?? 0) * 1.1)
        } else if let c = r.starCenter, let radius = r.starRadius {
            center = c
            half = radius * 1.6
        } else {
            return nil
        }
        let h = max(half, 12)
        let rect = CGRect(x: center.x - h, y: center.y - h, width: 2 * h, height: 2 * h).integral
            .intersection(CGRect(x: 0, y: 0, width: r.imageWidth, height: r.imageHeight))
        return rect.width >= 4 && rect.height >= 4 ? rect : nil
    }
}
