// Tools/RenderAppIcon.swift
//
// Purpose:
//   Renders the Collimation Buddy app icons: an Airy diffraction pattern (bright core and rings,
//   I = (2·J1(x)/x)²) on a deep-sky background, with a faint centering reticle, because centered,
//   concentric rings are what a collimated telescope shows.
//
//   Usage: swift Tools/RenderAppIcon.swift <output-dir>   (or Tools/render-app-icon.sh to update the asset catalogs)
//   Writes icon-ios.png, icon-ios-dark.png, icon-ios-tinted.png (1024², opaque) and
//   icon-mac-1024.png / icon-mac-512.png (macOS rounded-rect artwork with margins and shadow).
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CoreGraphics
import Darwin
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// The icon's width and height in pixels.
let size = 1024

/// The appearances an iOS icon has.
enum Variant { case light, dark, tinted }

/// Airy intensity at radius `r` pixels for a pattern whose first dark ring is at `firstZero`.
/// - Parameters:
///   - r: The distance from the center in pixels. Valid range: 0 or more.
///   - firstZero: Radius of the first dark ring in pixels. Valid range: above 0.
/// - Returns: The brightness, 0 to 1.
func airy(_ r: Double, firstZero: Double) -> Double {
    let x = r * 3.8317 / firstZero
    if x < 1e-6 { return 1 }
    let a = 2 * j1(x) / x
    return a * a
}

/// Icon brightness at radius `r`: the true Airy geometry, styled to read at small sizes.
/// The core falls off like the real pattern; each ring keeps its true shape and position
/// (the Airy intensity divided by its x⁻³ envelope is ≈ cos², 0…1), sharpened, with brightness
/// stepping down gently ring by ring instead of the real (invisible) 1.7%, 0.4%, ….
/// - Parameters:
///   - r: The distance from the center in pixels. Valid range: 0 or more.
///   - firstZero: Radius of the first dark ring in pixels. Valid range: above 0.
/// - Returns: The brightness, 0 to 1.
func iconIntensity(_ r: Double, firstZero: Double) -> Double {
    let x = r * 3.8317 / firstZero
    let i = airy(r, firstZero: firstZero)
    if x < 3.8317 { return pow(i, 0.3) }
    let shape = min(i * x * x * x * .pi / 8, 1)
    let envelope = 0.95 * pow(3.8317 / x, 0.95)
    return pow(shape, 1.8) * envelope
}

/// Brings out the faint rings: asinh stretch, core normalized to 1.
/// - Parameter i: The brightness. Valid range: 0 to 1.
/// - Returns: The new brightness, 0 to 1.
func stretch(_ i: Double) -> Double {
    let soft = 0.0025
    return asinh(i / soft) / asinh(1 / soft)
}

/// A smooth step from 0 to 1.
/// - Parameters:
///   - a: Where the step begins.
///   - b: Where it ends; not equal to `a`.
///   - x: The value.
/// - Returns: 0 before the step, 1 after it.
func smoothstep(_ a: Double, _ b: Double, _ x: Double) -> Double {
    let t = min(max((x - a) / (b - a), 0), 1)
    return t * t * (3 - 2 * t)
}

/// Deterministic star specks.
struct Rand {
    var s: UInt64
    /// The next random number.
    /// - Returns: A number from 0 up to 1.
    mutating func next() -> Double {
        s = s &* 6364136223846793005 &+ 1442695040888963407
        return Double(s >> 11) / Double(1 << 53)
    }
}

/// Draws the icon's picture.
/// - Parameters:
///   - variant: The appearance to draw.
///   - side: The picture's width and height in pixels. Valid range: above 1.
///   - scale: The pattern's size; 1 is the design size. Valid range: above 0.
/// - Returns: The picture.
func render(_ variant: Variant, side: Int, scale: Double) -> CGImage {
    let n = side
    var pixels = [UInt8](repeating: 0, count: n * n * 4)
    let c = Double(n - 1) / 2
    let s = scale * Double(n) / Double(size) // design units are for 1024 px

    // Stars (avoid the pattern).
    var rng = Rand(s: 0xC0111A7E)
    var stars: [(x: Double, y: Double, r: Double, b: Double)] = []
    while stars.count < 26 {
        let x = rng.next() * 1024, y = rng.next() * 1024
        let d = hypot(x - 511.5, y - 511.5)
        guard d > 430, d < 700 else { continue }
        stars.append((x, y, 0.8 + rng.next() * 1.6, 0.25 + rng.next() * 0.55))
    }

    let firstZero = 118.0 * s
    for py in 0..<n {
        for px in 0..<n {
            let dx = Double(px) - c, dy = Double(py) - c
            let r = hypot(dx, dy)
            let rn = r / s // in 1024 design units

            // Background: deep blue, brighter toward the center, darker corners.
            var bg: (Double, Double, Double)
            switch variant {
            case .light:
                let t = smoothstep(0, 760, rn)
                bg = (0.055 * (1 - t) + 0.008 * t, 0.085 * (1 - t) + 0.012 * t, 0.20 * (1 - t) + 0.045 * t)
            case .dark, .tinted:
                let t = smoothstep(0, 760, rn)
                bg = (0.03 * (1 - t), 0.035 * (1 - t), 0.06 * (1 - t))
            }

            // Airy rings, per channel with its own wavelength (red rings are slightly larger).
            let fade = 1 - smoothstep(355, 415, rn)
            let ir = iconIntensity(r, firstZero: firstZero * 1.012) * fade
            let ig = iconIntensity(r, firstZero: firstZero) * fade
            let ib = iconIntensity(r, firstZero: firstZero * 0.988) * fade
            // White core, warm gold rings (deepen the gaps a little for crisp rings).
            let gold = smoothstep(80, 140, rn)
            let tint = (1.0, 0.95 - 0.17 * gold, 0.88 - 0.45 * gold)
            var light = (ir * tint.0, ig * tint.1, ib * tint.2)
            // A soft glow around the core.
            let glow = exp(-pow(rn / 70, 2)) * 0.22
            light.0 += glow; light.1 += glow * 0.95; light.2 += glow * 0.85

            var rgb = (bg.0 + light.0, bg.1 + light.1, bg.2 + light.2)

            for st in stars {
                let d = hypot(Double(px) / s - st.x, Double(py) / s - st.y)
                let v = exp(-pow(d / st.r, 2)) * st.b
                rgb.0 += v * 0.85; rgb.1 += v * 0.9; rgb.2 += v
            }

            if variant == .tinted {
                let y = 0.3 * rgb.0 + 0.59 * rgb.1 + 0.11 * rgb.2
                rgb = (y, y, y)
            }

            let i = (py * n + px) * 4
            pixels[i] = UInt8(min(max(rgb.0, 0), 1) * 255)
            pixels[i + 1] = UInt8(min(max(rgb.1, 0), 1) * 255)
            pixels[i + 2] = UInt8(min(max(rgb.2, 0), 1) * 255)
            pixels[i + 3] = 255
        }
    }

    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(data: &pixels, width: n, height: n, bitsPerComponent: 8, bytesPerRow: n * 4,
                        space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!

    // Reticle: a thin ring with four ticks, like the app's centering overlay.
    let reticle: CGColor = variant == .tinted
        ? CGColor(gray: 1, alpha: 0.45)
        : CGColor(red: 0.45, green: 0.85, blue: 0.95, alpha: 0.42)
    ctx.setStrokeColor(reticle)
    ctx.setLineWidth(4 * s)
    let ringR = 430 * s
    ctx.strokeEllipse(in: CGRect(x: c - ringR, y: c - ringR, width: 2 * ringR, height: 2 * ringR))
    ctx.setLineWidth(7 * s)
    ctx.setLineCap(.round)
    for k in 0..<4 {
        let a = Double(k) * .pi / 2
        let r0 = 395 * s, r1 = 465 * s
        ctx.move(to: CGPoint(x: c + cos(a) * r0, y: c + sin(a) * r0))
        ctx.addLine(to: CGPoint(x: c + cos(a) * r1, y: c + sin(a) * r1))
    }
    ctx.strokePath()
    return ctx.makeImage()!
}

/// macOS icons are not masked by the system: draw the art in Apple's rounded rectangle
/// (824 of 1024 with a soft shadow), on a transparent canvas.
/// - Parameter side: The picture's width and height in pixels. Valid range: above 1.
/// - Returns: The icon.
func macIcon(side: Int) -> CGImage {
    let art = render(.light, side: side, scale: 0.97) // slightly smaller pattern inside the rounded rect
    let space = CGColorSpace(name: CGColorSpace.sRGB)!
    let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: 0,
                        space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let k = Double(side) / 1024
    let rect = CGRect(x: 100 * k, y: 100 * k, width: 824 * k, height: 824 * k)
    let path = CGPath(roundedRect: rect, cornerWidth: 185 * k, cornerHeight: 185 * k, transform: nil)
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -10 * k), blur: 28 * k, color: CGColor(gray: 0, alpha: 0.5))
    ctx.addPath(path)
    ctx.setFillColor(CGColor(gray: 0, alpha: 1))
    ctx.fillPath()
    ctx.restoreGState()
    ctx.addPath(path)
    ctx.clip()
    ctx.draw(art, in: rect)
    return ctx.makeImage()!
}

/// iOS icons must not have an alpha channel.
/// - Parameter image: The picture.
/// - Returns: The picture without transparency.
func opaque(_ image: CGImage) -> CGImage {
    let ctx = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0,
                        space: CGColorSpace(name: CGColorSpace.sRGB)!,
                        bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
    ctx.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
    return ctx.makeImage()!
}

/// Saves a picture as a PNG file.
/// - Parameters:
///   - image: The picture.
///   - path: The file to write.
func write(_ image: CGImage, _ path: String) {
    let url = URL(fileURLWithPath: path)
    let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(dest, image, nil)
    CGImageDestinationFinalize(dest)
    print("wrote", path)
}

/// The folder to write to: the first argument, or the current folder.
let out = CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "."
write(opaque(render(.light, side: 1024, scale: 1)), "\(out)/icon-ios.png")
write(opaque(render(.dark, side: 1024, scale: 1)), "\(out)/icon-ios-dark.png")
write(opaque(render(.tinted, side: 1024, scale: 1)), "\(out)/icon-ios-tinted.png")
write(macIcon(side: 1024), "\(out)/icon-mac-1024.png")
write(macIcon(side: 512), "\(out)/icon-mac-512.png")
