// Packages/CollimationKit/Sources/CollimationCore/RingAnalyzer.swift
//
// Purpose:
//   Finds the star in a frame and measures it: the ring and its shadow when defocused (coarse), or
//   the asymmetry of its light near focus (fine).
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Measures how far a defocused SCT star is from collimation.
///
/// Coarse mode: the defocused star is a bright disk with the dark shadow of the secondary
/// mirror in it. A collimated scope puts the shadow in the exact center; the analyzer fits
/// circles to the outer edge and the shadow edge and reports their center offset.
///
/// Fine mode: near focus, a miscollimated star shows rings that are brighter on one side.
/// The analyzer reports the first azimuthal harmonic of ring brightness around the core.
public enum RingAnalyzer {
    public struct Configuration: Sendable, Equatable {
        /// Minimum peak-over-background difference (8-bit levels) to call it a star.
        public var minContrast: Double = 25
        /// Minimum star area in pixels.
        public var minArea: Int = 80
        /// Number of radial rays used to find edges.
        public var rayCount: Int = 180
        /// Ray sampling step, pixels.
        public var rayStep: Double = 0.5
        /// Pixel value treated as clipped.
        public var saturationLevel: UInt8 = 250
        /// Fraction of star pixels allowed to be clipped before flagging `.saturated`.
        public var maxSaturatedFraction: Double = 0.02
        /// Plausible shadow/ring radius ratio for an SCT.
        public var radiusRatioRange: ClosedRange<Double> = 0.2...0.6
        /// Circle-fit RMS (fraction of outer radius) above which the fit is `.poorFit`.
        public var maxRMSFraction: Double = 0.04
        /// Star must stay this many outer radii away from the frame edge.
        public var edgeMarginRadii: Double = 1.1
        /// Fine-mode annulus in units of the core HWHM (≈ first dark ring … third bright ring).
        public var fineAnnulus: ClosedRange<Double> = 2.4...8.0
        /// Fine-mode azimuthal sectors.
        public var fineSectors: Int = 36

        /// The settings the app uses.
        public init() {}
    }

    /// Analyzes a frame.
    /// - Parameters:
    ///   - image: The frame.
    ///   - mode: Coarse for a defocused star, fine for one near focus.
    ///   - config: The analysis settings.
    /// - Returns: What was found; `quality` tells what is wrong when it isn't usable.
    public static func analyze(
        _ image: LumaImage,
        mode: AnalysisMode = .coarse,
        configuration config: Configuration = Configuration()
    ) -> AnalysisResult {
        switch mode {
        case .coarse: return analyzeCoarse(image, config)
        case .fine: return analyzeFine(image, config)
        }
    }

    // MARK: - Shared steps

    struct Levels {
        var background: Double
        var peak: Double
        var histogram: [Int]
    }

    /// Background = median of the 2-pixel image border; peak = 99.9th percentile.
    /// - Parameter img: The frame.
    /// - Returns: The levels, with the histogram they come from.
    static func levels(_ img: LumaImage) -> Levels {
        var border = [Int](repeating: 0, count: 256)
        var borderCount = 0
        let bw = min(2, img.width / 2, img.height / 2)
        for y in 0..<img.height {
            let isEdgeRow = y < bw || y >= img.height - bw
            for x in 0..<img.width where isEdgeRow || x < bw || x >= img.width - bw {
                border[Int(img[x, y])] += 1
                borderCount += 1
            }
        }
        let hist = img.histogram()
        return Levels(
            background: Double(percentile(border, total: borderCount, 0.5)),
            peak: Double(percentile(hist, total: img.pixels.count, 0.999)),
            histogram: hist
        )
    }

    /// The brightness below which a part of the pixels lies.
    /// - Parameters:
    ///   - hist: How many pixels have each brightness.
    ///   - total: The number of pixels. Valid range: 0 or more.
    ///   - p: The part. Valid range: 0 to 1.
    /// - Returns: The brightness, 0 to 255.
    static func percentile(_ hist: [Int], total: Int, _ p: Double) -> Int {
        let target = Int((Double(total) * p).rounded(.up))
        var acc = 0
        for (v, c) in hist.enumerated() {
            acc += c
            if acc >= max(target, 1) { return v }
        }
        return hist.count - 1
    }

    /// Otsu threshold over the histogram between background and peak, clamped to a sane band.
    /// - Parameter lv: The frame's levels.
    /// - Returns: The brightness that separates star from background.
    static func threshold(_ lv: Levels) -> Double {
        let lo = Int(lv.background.rounded()), hi = Int(lv.peak.rounded())
        let span = lv.peak - lv.background
        let fallback = lv.background + 0.3 * span
        guard hi > lo + 2 else { return fallback }
        var total = 0, sum = 0
        for v in lo...hi { total += lv.histogram[v]; sum += v * lv.histogram[v] }
        guard total > 0 else { return fallback }
        var wB = 0, sumB = 0
        var best = -1.0, bestT = fallback
        for t in lo..<hi {
            wB += lv.histogram[t]
            sumB += t * lv.histogram[t]
            let wF = total - wB
            guard wB > 0, wF > 0 else { continue }
            let mB = Double(sumB) / Double(wB), mF = Double(sum - sumB) / Double(wF)
            let between = Double(wB) * Double(wF) * (mB - mF) * (mB - mF)
            if between > best { best = between; bestT = Double(t) + 0.5 }
        }
        return min(max(bestT, lv.background + 0.15 * span), lv.background + 0.6 * span)
    }

    struct Component {
        var pixels: [Int]   // linear indices
        var minX: Int, minY: Int, maxX: Int, maxY: Int
        var touchesEdge: Bool
    }

    /// Largest 8-connected component of pixels above `threshold`.
    /// - Parameters:
    ///   - img: The frame.
    ///   - threshold: The brightness that pixels must exceed.
    /// - Returns: The component, or nil when no pixel is bright enough.
    static func largestComponent(_ img: LumaImage, above threshold: Double) -> Component? {
        let w = img.width, h = img.height
        var visited = [Bool](repeating: false, count: w * h)
        var best: Component?
        var stack: [Int] = []
        for start in 0..<(w * h) where !visited[start] && Double(img.pixels[start]) > threshold {
            var comp = Component(pixels: [], minX: w, minY: h, maxX: -1, maxY: -1, touchesEdge: false)
            visited[start] = true
            stack.append(start)
            while let i = stack.popLast() {
                comp.pixels.append(i)
                let x = i % w, y = i / w
                comp.minX = min(comp.minX, x); comp.maxX = max(comp.maxX, x)
                comp.minY = min(comp.minY, y); comp.maxY = max(comp.maxY, y)
                if x == 0 || y == 0 || x == w - 1 || y == h - 1 { comp.touchesEdge = true }
                for dy in -1...1 {
                    let ny = y + dy
                    guard ny >= 0, ny < h else { continue }
                    for dx in -1...1 {
                        let nx = x + dx
                        guard nx >= 0, nx < w, dx != 0 || dy != 0 else { continue }
                        let j = ny * w + nx
                        if !visited[j] && Double(img.pixels[j]) > threshold {
                            visited[j] = true
                            stack.append(j)
                        }
                    }
                }
            }
            if comp.pixels.count > (best?.pixels.count ?? 0) { best = comp }
        }
        return best
    }

    /// Component plus its enclosed holes: returns (area, centroid).
    /// - Parameters:
    ///   - comp: The component.
    ///   - w: The image's width in pixels.
    /// - Returns: The area in pixels and the middle of the filled region.
    static func filledRegion(_ comp: Component, imageWidth w: Int) -> (area: Int, centroid: Point2) {
        // Local grid with a 1-pixel pad so the outside flood can go around the component.
        let gw = comp.maxX - comp.minX + 3, gh = comp.maxY - comp.minY + 3
        var grid = [UInt8](repeating: 0, count: gw * gh) // 0 unknown, 1 star, 2 outside
        for i in comp.pixels {
            grid[(i / w - comp.minY + 1) * gw + (i % w - comp.minX + 1)] = 1
        }
        var stack = [0]
        grid[0] = 2
        while let i = stack.popLast() {
            let x = i % gw, y = i / gw
            for (nx, ny) in [(x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)]
            where nx >= 0 && ny >= 0 && nx < gw && ny < gh && grid[ny * gw + nx] == 0 {
                grid[ny * gw + nx] = 2
                stack.append(ny * gw + nx)
            }
        }
        var area = 0, sx = 0.0, sy = 0.0
        for gy in 0..<gh {
            for gx in 0..<gw where grid[gy * gw + gx] != 2 {
                area += 1
                sx += Double(gx + comp.minX - 1)
                sy += Double(gy + comp.minY - 1)
            }
        }
        return (area, Point2(sx / Double(area), sy / Double(area)))
    }

    /// Samples a smoothed intensity profile along a ray. Stops at the image edge.
    /// - Parameters:
    ///   - img: The frame.
    ///   - c: Where the ray starts.
    ///   - angle: Its direction, in radians.
    ///   - maxRadius: How far to go, in pixels. Valid range: 0 or more.
    ///   - step: The distance between samples, in pixels. Valid range: above 0.
    /// - Returns: The brightness along the ray, and whether it ran into the image's edge.
    static func profile(_ img: LumaImage, from c: Point2, angle: Double, maxRadius: Double, step: Double) -> (values: [Double], clipped: Bool) {
        let dx = cos(angle), dy = sin(angle)
        let n = Int(maxRadius / step) + 1
        var raw: [Double] = []
        raw.reserveCapacity(n)
        var clipped = false
        for i in 0..<n {
            let r = Double(i) * step
            guard let v = img.sample(x: c.x + dx * r, y: c.y + dy * r) else { clipped = true; break }
            raw.append(v)
        }
        guard raw.count >= 3 else { return (raw, clipped) }
        var out = raw
        for i in 1..<(raw.count - 1) { out[i] = 0.25 * raw[i - 1] + 0.5 * raw[i] + 0.25 * raw[i + 1] }
        return (out, clipped)
    }

    // MARK: - Coarse

    /// Analyzes a defocused star: fits circles to the ring and to its shadow.
    /// - Parameters:
    ///   - img: The frame.
    ///   - cfg: The analysis settings.
    /// - Returns: What was found.
    static func analyzeCoarse(_ img: LumaImage, _ cfg: Configuration) -> AnalysisResult {
        let lv = levels(img)
        var result = AnalysisResult(
            mode: .coarse, quality: [], imageWidth: img.width, imageHeight: img.height,
            background: lv.background, peak: lv.peak, starCenter: nil, starRadius: nil,
            saturatedFraction: 0, coarse: nil, fine: nil
        )
        guard lv.peak - lv.background >= cfg.minContrast,
              let comp = largestComponent(img, above: threshold(lv)),
              comp.pixels.count >= cfg.minArea
        else {
            result.quality.insert(.noStar)
            return result
        }

        // Rough star geometry from the filled region.
        let filled = filledRegion(comp, imageWidth: img.width)
        let r0 = (Double(filled.area) / .pi).squareRoot()
        result.starCenter = filled.centroid
        result.starRadius = r0
        if comp.touchesEdge { result.quality.insert(.nearEdge) }

        // Saturation and ring brightness.
        var ringValues = [Int](repeating: 0, count: 256)
        var saturated = 0
        for i in comp.pixels {
            let v = img.pixels[i]
            ringValues[Int(v)] += 1
            if v >= cfg.saturationLevel { saturated += 1 }
        }
        result.saturatedFraction = Double(saturated) / Double(comp.pixels.count)
        if result.saturatedFraction > cfg.maxSaturatedFraction { result.quality.insert(.saturated) }
        let ringLevel = Double(percentile(ringValues, total: comp.pixels.count, 0.6))
        let edgeLevel = lv.background + 0.5 * (ringLevel - lv.background)

        // Edge points, then a second pass of rays from each fitted center.
        var outerCenter = filled.centroid, innerCenter = filled.centroid
        var outerFit: CircleFitResult?, innerFit: CircleFitResult?
        var clippedRays = 0
        for _ in 0..<2 {
            let o = edgePoints(img, center: outerCenter, maxRadius: 1.6 * r0, level: edgeLevel,
                               background: lv.background, cfg: cfg)
            let i = edgePoints(img, center: innerCenter, maxRadius: 1.6 * r0, level: edgeLevel,
                               background: lv.background, cfg: cfg)
            clippedRays = o.clipped
            outerFit = o.outer.count >= cfg.rayCount / 3 ? CircleFit.robust(o.outer) : nil
            innerFit = i.inner.count >= cfg.rayCount / 2 ? CircleFit.robust(i.inner) : nil
            guard let of = outerFit else { break }
            outerCenter = of.circle.center
            if let inf = innerFit { innerCenter = inf.circle.center } else { innerCenter = outerCenter }
        }
        if clippedRays > 0 { result.quality.insert(.nearEdge) }

        guard let outer = outerFit else {
            result.quality.insert(.poorFit)
            return result
        }
        result.starCenter = outer.circle.center
        result.starRadius = outer.circle.radius
        let R = outer.circle.radius
        let c = outer.circle.center
        let margin = cfg.edgeMarginRadii * R
        if c.x < margin || c.y < margin || Double(img.width - 1) - c.x < margin || Double(img.height - 1) - c.y < margin {
            result.quality.insert(.nearEdge)
        }
        guard let inner = innerFit else {
            result.quality.insert(.noShadow)
            return result
        }
        if !cfg.radiusRatioRange.contains(inner.circle.radius / R) { result.quality.insert(.ratioImplausible) }
        if outer.rmsResidual > cfg.maxRMSFraction * R || inner.rmsResidual > cfg.maxRMSFraction * R {
            result.quality.insert(.poorFit)
        }

        let offset = inner.circle.center - outer.circle.center
        result.coarse = CoarseMeasurement(
            outer: outer.circle,
            inner: inner.circle,
            offset: offset,
            normalizedError: offset.length / R,
            thinnestAngle: offset.angle,
            outerRMS: outer.rmsResidual,
            innerRMS: inner.rmsResidual
        )
        return result
    }

    /// Casts rays from `center`; returns the last falling edge (outer ring edge) and, when the
    /// ray starts in shadow, the first rising edge (shadow edge) at `level`, with sub-pixel interpolation.
    /// - Parameters:
    ///   - img: The frame.
    ///   - center: Where the rays start.
    ///   - maxRadius: How far they go, in pixels. Valid range: above 0.
    ///   - level: The brightness that counts as the edge.
    ///   - background: The background's brightness.
    ///   - cfg: The analysis settings.
    /// - Returns: The points on the ring's and the shadow's edge, and how many rays ran into the image's
    ///   edge.
    static func edgePoints(
        _ img: LumaImage, center: Point2, maxRadius: Double, level: Double, background: Double, cfg: Configuration
    )
        -> (outer: [Point2], inner: [Point2], clipped: Int) {
        var outer: [Point2] = [], inner: [Point2] = []
        var clipped = 0
        let step = cfg.rayStep
        for k in 0..<cfg.rayCount {
            let a = 2 * Double.pi * Double(k) / Double(cfg.rayCount)
            let (v, wasClipped) = profile(img, from: center, angle: a, maxRadius: maxRadius, step: step)
            if wasClipped { clipped += 1 }
            guard v.count >= 3 else { continue }
            let dir = Point2(cos(a), sin(a))

            // Locate the ring along this ray with the global level, then re-measure both edges
            // at half of this ray's own ring brightness. A per-ray level keeps brightness
            // gradients across the ring (common when miscollimated) from biasing the edges.
            let o0 = wasClipped ? nil : outerCrossing(v, level)
            let i0 = innerCrossing(v, level)
            let start = i0 ?? 0, end = o0 ?? (v.count - 1)
            var localLevel = level
            if end > start + 2 {
                let plateau = median(Array(v[start...end]))
                localLevel = background + 0.5 * (plateau - background)
            }
            if !wasClipped, let i = outerCrossing(v, localLevel) {
                let r = (Double(i) + (v[i] - localLevel) / (v[i] - v[i + 1])) * step
                outer.append(center + dir * r)
            }
            if let i = innerCrossing(v, localLevel) {
                let r = (Double(i - 1) + (localLevel - v[i - 1]) / (v[i] - v[i - 1])) * step
                inner.append(center + dir * r)
            }
        }
        return (outer, inner, clipped)
    }

    /// Last index at/above `level` followed by one below it (outer ring edge).
    /// - Parameters:
    ///   - v: The brightness along a ray.
    ///   - level: The brightness of the edge.
    /// - Returns: The index, or nil when there is no such edge.
    static func outerCrossing(_ v: [Double], _ level: Double) -> Int? {
        v.indices.dropLast().last(where: { v[$0] >= level && v[$0 + 1] < level })
    }

    /// When the ray starts in shadow, the first index at/above `level` (shadow edge).
    /// - Parameters:
    ///   - v: The brightness along a ray; at least one value.
    ///   - level: The brightness of the edge.
    /// - Returns: The index, or nil when the ray doesn't start in shadow or never leaves it.
    static func innerCrossing(_ v: [Double], _ level: Double) -> Int? {
        guard v[0] < level else { return nil }
        return v.indices.dropFirst().first(where: { v[$0] >= level })
    }

    // MARK: - Fine

    /// Radius (pixels) of the circle around `c` holding half the light above `floor` within
    /// `maxRadius`. A standard focus measure: it shrinks as the star gets sharper.
    /// - Parameters:
    ///   - img: The frame.
    ///   - c: The star's center.
    ///   - bg: The background's brightness, taken off every pixel.
    ///   - R: How far from the center to look, in pixels. Valid range: 2 or more.
    ///   - floor: Light weaker than this is not counted.
    /// - Returns: The radius in pixels, or nil when it can't be measured.
    static func halfFluxRadius(_ img: LumaImage, center c: Point2, background bg: Double,
                               maxRadius R: Double, floor: Double) -> Double? {
        guard R >= 2 else { return nil }
        let binSize = 0.25
        var flux = [Double](repeating: 0, count: Int(R / binSize) + 1)
        let x0 = max(0, Int(c.x - R)), x1 = min(img.width - 1, Int(c.x + R) + 1)
        let y0 = max(0, Int(c.y - R)), y1 = min(img.height - 1, Int(c.y + R) + 1)
        guard x0 <= x1, y0 <= y1 else { return nil }
        for y in y0...y1 {
            for x in x0...x1 {
                let dx = Double(x) - c.x, dy = Double(y) - c.y
                let r = (dx * dx + dy * dy).squareRoot()
                guard r <= R else { continue }
                let v = Double(img[x, y]) - bg
                guard v > floor else { continue }
                flux[Int(r / binSize)] += v
            }
        }
        let total = flux.reduce(0, +)
        guard total > 0 else { return nil }
        var acc = 0.0
        for (k, f) in flux.enumerated() where f > 0 {
            if acc + f >= total / 2 {
                return (Double(k) + (total / 2 - acc) / f) * binSize
            }
            acc += f
        }
        return nil
    }

    /// Analyzes a star near focus: measures how unevenly its light lies around its brightest part.
    /// - Parameters:
    ///   - img: The frame.
    ///   - cfg: The analysis settings.
    /// - Returns: What was found.
    static func analyzeFine(_ img: LumaImage, _ cfg: Configuration) -> AnalysisResult {
        let lv = levels(img)
        var result = AnalysisResult(
            mode: .fine, quality: [], imageWidth: img.width, imageHeight: img.height,
            background: lv.background, peak: lv.peak, starCenter: nil, starRadius: nil,
            saturatedFraction: 0, coarse: nil, fine: nil
        )
        let maxPixel = Double(img.pixels.max() ?? 0)
        guard maxPixel - lv.background >= cfg.minContrast,
              let core = largestComponent(img, above: lv.background + 0.5 * (maxPixel - lv.background))
        else {
            result.quality.insert(.noStar)
            return result
        }
        // Brightness-weighted core centroid.
        var sw = 0.0, sx = 0.0, sy = 0.0, saturated = 0
        for i in core.pixels {
            let v = Double(img.pixels[i])
            if img.pixels[i] >= cfg.saturationLevel { saturated += 1 }
            let wgt = v - lv.background
            sw += wgt; sx += wgt * Double(i % img.width); sy += wgt * Double(i / img.width)
        }
        let cc = Point2(sx / sw, sy / sw)
        result.starCenter = cc
        result.saturatedFraction = Double(saturated) / Double(core.pixels.count)
        // The core of a near-focus star is often clipped; only flag heavy clipping.
        if result.saturatedFraction > 0.5 { result.quality.insert(.saturated) }

        // Focus: half-flux radius over the whole star (also while still defocused into a ring).
        let extent = Double(max(core.maxX - core.minX, core.maxY - core.minY)) / 2
        let edgeRoom = min(cc.x, cc.y, Double(img.width - 1) - cc.x, Double(img.height - 1) - cc.y)
        result.halfFluxRadius = halfFluxRadius(
            img, center: cc, background: lv.background,
            maxRadius: min(max(3 * extent, 12), edgeRoom),
            floor: max(3, 0.03 * (maxPixel - lv.background))
        )

        // Azimuthally averaged profile → HWHM of the core.
        let maxR = min(cc.x, cc.y, Double(img.width - 1) - cc.x, Double(img.height - 1) - cc.y)
        guard maxR > 4 else {
            result.quality.insert(.nearEdge)
            return result
        }
        let center0 = img.sample(x: cc.x, y: cc.y) ?? maxPixel
        let half = lv.background + 0.5 * (center0 - lv.background)
        var hwhm: Double?
        var r = 0.5
        while r < maxR {
            var s = 0.0
            for k in 0..<16 {
                let a = 2 * Double.pi * Double(k) / 16
                s += img.sample(x: cc.x + r * cos(a), y: cc.y + r * sin(a)) ?? lv.background
            }
            if s / 16 < half { hwhm = r; break }
            r += 0.25
        }
        guard let coreR = hwhm else {
            result.quality.insert(.poorFit)
            return result
        }
        result.starRadius = coreR
        let r1 = cfg.fineAnnulus.lowerBound * coreR, r2 = cfg.fineAnnulus.upperBound * coreR
        if r2 > maxR { result.quality.insert(.nearEdge) }

        // Sector means within the annulus.
        let n = cfg.fineSectors
        var sums = [Double](repeating: 0, count: n), counts = [Int](repeating: 0, count: n)
        let x0 = max(0, Int(cc.x - r2)), x1 = min(img.width - 1, Int(cc.x + r2) + 1)
        let y0 = max(0, Int(cc.y - r2)), y1 = min(img.height - 1, Int(cc.y + r2) + 1)
        for y in y0...y1 {
            for x in x0...x1 {
                let dx = Double(x) - cc.x, dy = Double(y) - cc.y
                let rr = (dx * dx + dy * dy).squareRoot()
                guard rr >= r1, rr <= r2 else { continue }
                var a = atan2(dy, dx)
                if a < 0 { a += 2 * .pi }
                let k = min(n - 1, Int(a / (2 * .pi) * Double(n)))
                sums[k] += Double(img[x, y]) - lv.background
                counts[k] += 1
            }
        }
        guard counts.allSatisfy({ $0 > 0 }) else {
            result.quality.insert(.poorFit)
            return result
        }
        let means = zip(sums, counts).map { $0 / Double($1) }
        var ca = 0.0, sa = 0.0
        for (k, m) in means.enumerated() {
            let a = 2 * Double.pi * (Double(k) + 0.5) / Double(n)
            ca += m * cos(a); sa += m * sin(a)
        }
        let total = means.reduce(0, +)
        guard total > 0 else {
            result.quality.insert(.poorFit)
            return result
        }
        result.fine = FineMeasurement(
            coreCenter: cc,
            coreRadius: coreR,
            annulusInner: r1,
            annulusOuter: r2,
            asymmetry: 2 * (ca * ca + sa * sa).squareRoot() / total,
            asymmetryAngle: atan2(sa, ca),
            sectorProfile: means
        )
        return result
    }
}
