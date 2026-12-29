// Packages/CollimationKit/Sources/CollimationUI/ScrewMarksView.swift
//
// Purpose:
//   The secondary screws marked on the camera's image, and the screen where the user shows where
//   they are.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// The three screws around the star, with the ones to turn pointed out.
struct ScrewMarksView: View {
    /// The screws to draw.
    let marks: [ScrewMark]
    /// The star's outline, in pixels of the image.
    let outline: CollimationCore.Circle
    /// The image's size in pixels.
    let imageSize: CGSize
    /// The global bottom edge of the panels above, and top edge of the panels below, which the marks
    /// stay clear of.
    var topPanelsBottom: CGFloat = 0
    var bottomPanelsTop: CGFloat = .infinity

    /// A mark's radius in points.
    private static let radius: CGFloat = 13

    var body: some View {
        GeometryReader { geo in
            let origin = geo.frame(in: .global).minY
            canvas(clear: (topPanelsBottom - origin)...max(topPanelsBottom, bottomPanelsTop) - origin)
        }
    }

    /// The drawing.
    /// - Parameter clear: The heights in the view that no panel covers.
    /// - Returns: The view.
    private func canvas(clear: ClosedRange<CGFloat>) -> some View {
        Canvas { ctx, size in
            let rect = LiveStarView.fitRect(width: Int(imageSize.width), height: Int(imageSize.height), in: size)
            guard rect.width > 0 else { return }
            let center = Self.map(outline.center, imageSize: imageSize, rect: rect)
            let visible = max(rect.minY, clear.lowerBound)...max(rect.minY, clear.lowerBound, min(rect.maxY, clear.upperBound))
            let room = min(center.x - rect.minX, rect.maxX - center.x,
                           center.y - visible.lowerBound, visible.upperBound - center.y)
            let distance = ScrewPlacement.markDistance(star: outline.radius * rect.width / imageSize.width,
                                                       room: room, mark: Self.radius)
            for mark in marks {
                draw(mark, at: CGPoint(x: center.x + distance * cos(mark.angle), y: center.y + distance * sin(mark.angle)),
                     in: ctx, rect: rect, visible: visible)
            }
        }
        .allowsHitTesting(false)
        .accessibilityElement()
        .accessibilityLabel(description)
        .accessibilityIdentifier("screwMarks")
        .accessibilityHidden(marks.isEmpty)
    }

    /// Draws one screw, with its turn when there is one.
    /// - Parameters:
    ///   - mark: The screw.
    ///   - p: Its middle.
    ///   - ctx: Where to draw.
    ///   - rect: Where the image is; the text stays inside it.
    ///   - visible: The heights of the image that no panel covers; the text stays there if it can.
    private func draw(_ mark: ScrewMark, at p: CGPoint, in ctx: GraphicsContext, rect: CGRect,
                      visible: ClosedRange<CGFloat>) {
        let r = Self.radius
        let tighten = (mark.turns ?? 1) > 0
        let disc = Path(ellipseIn: CGRect(x: p.x - r, y: p.y - r, width: 2 * r, height: 2 * r))
        ctx.fill(disc, with: .color(mark.isActive ? ScrewDiagram.color(tighten: tighten) : .black.opacity(0.55)))
        ctx.stroke(disc, with: .color(.white.opacity(0.8)), lineWidth: 1)
        ctx.draw(Text(mark.screw.label).font(.system(size: 14, weight: .bold)).foregroundStyle(mark.isActive ? .black : .white), at: p)
        guard let text = mark.text else { return }
        ScrewDiagram.drawTurn(in: ctx, around: p, radius: r + 6, head: 6, tighten: tighten)
        let label = ctx.resolve(Text(text).font(.system(size: 14, weight: .semibold)).foregroundStyle(.white))
        let size = label.measure(in: rect.size)
        let middle = p.x + ScrewPlacement.textShift(angle: mark.angle, textWidth: size.width + 10, mark: r)
        let x = min(max(middle, rect.minX + size.width / 2 + 6), rect.maxX - size.width / 2 - 6)
        // Away from the star's middle: above a screw in the upper half, below one in the lower half.
        // On the other side where a panel or the image's edge is in the way.
        let distance = r + 10 + size.height, half = size.height / 2 + 2
        let above = sin(mark.angle) < 0 ? p.y - distance - half >= visible.lowerBound : p.y + distance + half > visible.upperBound
        let y = above ? p.y - distance : p.y + distance
        let box = CGRect(x: x - size.width / 2 - 5, y: y - size.height / 2 - 2, width: size.width + 10, height: size.height + 4)
        ctx.fill(Path(roundedRect: box, cornerRadius: 6), with: .color(.black.opacity(0.6)))
        ctx.draw(label, at: CGPoint(x: x, y: y))
    }

    /// A place in the image as a place in the view.
    /// - Parameters:
    ///   - p: The place, in pixels.
    ///   - imageSize: The image's size in pixels. Valid range: above 0.
    ///   - rect: Where the image is.
    /// - Returns: The place in points.
    static func map(_ p: Point2, imageSize: CGSize, rect: CGRect) -> CGPoint {
        let scale = rect.width / imageSize.width
        return CGPoint(x: rect.minX + (p.x + 0.5) * scale, y: rect.minY + (p.y + 0.5) * scale)
    }

    /// What the marks say, for VoiceOver.
    private var description: String {
        let turns = marks.compactMap { mark in mark.text.map { "Screw \(mark.screw.label): \($0)" } }
        return turns.isEmpty ? "Screws on the picture" : turns.joined(separator: ". ")
    }
}

/// Over the image while the user shows where screw A is: a tap or drag puts it there.
struct ScrewPlacementView<S: ControlSurface>: View {
    let surface: S
    /// The image's size in pixels.
    let imageSize: CGSize
    /// The global bottom edge of the panels above, and top edge of the panels below.
    let topPanelsBottom: CGFloat
    let bottomPanelsTop: CGFloat
    /// Where screw A is while the finger is down; nil otherwise.
    @State private var dragged: Double?
    @AppStorage(ScrewPlacementSettings.mirroredKey) private var mirrored = ScrewPlacementSettings.mirroredAtFirst

    /// The star's outline, or the middle of the image when there is no star.
    private var outline: CollimationCore.Circle {
        surface.latestResult?.outline ?? CollimationCore.Circle(
            center: Point2(imageSize.width / 2, imageSize.height / 2), radius: min(imageSize.width, imageSize.height) / 6)
    }

    /// The placement to draw: under the finger, or as it is.
    private var placement: ScrewPlacement? {
        dragged.map { ScrewPlacement(angle: $0, isMirrored: isMirrored) } ?? surface.screwPlacement
    }

    private var isMirrored: Bool {
        surface.guidance.pictureIsMirrored ?? surface.screwPlacement?.isMirrored ?? mirrored
    }

    var body: some View {
        GeometryReader { geo in
            let rect = LiveStarView.fitRect(width: Int(imageSize.width), height: Int(imageSize.height), in: geo.size)
            ScrewMarksView(marks: placement?.marks(for: GuidanceState()) ?? [], outline: outline, imageSize: imageSize,
                           topPanelsBottom: topPanelsBottom, bottomPanelsTop: bottomPanelsTop)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .contentShape(Rectangle())
                .gesture(
                    DragGesture(minimumDistance: 0)
                        .onChanged { dragged = angle(at: $0.location, rect: rect) ?? dragged }
                        .onEnded { _ in
                            if let dragged {
                                surface.setScrewPlacement(ScrewPlacement(angle: dragged, isMirrored: isMirrored))
                            }
                            dragged = nil
                        }
                )
        }
        .accessibilityElement(children: .contain)
        .accessibilityIdentifier("screwPlacement")
    }

    /// The direction of a touch from the star's middle.
    /// - Parameters:
    ///   - location: The touch.
    ///   - rect: Where the image is.
    /// - Returns: The angle in radians, clockwise from the right, or nil too close to the middle to tell.
    private func angle(at location: CGPoint, rect: CGRect) -> Double? {
        guard rect.width > 0 else { return nil }
        let center = ScrewMarksView.map(outline.center, imageSize: imageSize, rect: rect)
        let v = Point2(location.x - center.x, location.y - center.y)
        return v.length > 8 ? v.angle : nil
    }
}

/// Where the choice for a new placement is kept.
enum ScrewPlacementSettings {
    /// The key of whether the picture is mirrored, used until the screws are placed.
    static let mirroredKey = "screwPictureIsMirrored"
    /// The choice at first: an iPhone or iPad looks through a diagonal, a camera on a Mac replaces it.
    static var mirroredAtFirst: Bool {
        #if os(macOS)
        false
        #else
        true
        #endif
    }
}

/// Below the image while the user shows where the screws are: what to do, and how the picture is
/// flipped.
struct ScrewPlacementPanel<S: ControlSurface>: View {
    let surface: S
    /// Ends placing the screws.
    let done: () -> Void
    @AppStorage(ScrewPlacementSettings.mirroredKey) private var mirrored = ScrewPlacementSettings.mirroredAtFirst

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Where is screw A?").font(.headline)
            Text("Hold a finger in front of the telescope, reaching in from the tube\u{2019}s edge toward screw **A**. Tap the side of the ring that goes dark.")
                .fixedSize(horizontal: false, vertical: true)
            if let known = surface.guidance.pictureIsMirrored {
                Text(known ? "The calibration shows that the picture is mirrored."
                     : "The calibration shows that the picture is not mirrored.")
                    .font(.caption).foregroundStyle(.secondaryText)
            } else {
                // A closure, because Swift 6.3 (Xcode 26.6) crashes on "set: setMirrored".
                Toggle("Picture Is Mirrored", isOn: Binding(get: { surface.screwPlacement?.isMirrored ?? mirrored },
                                                            set: { setMirrored($0) }))
                Text("On with a star diagonal, off without one. If you flipped the image in Settings, the other way around. Calibrating the screws checks this.")
                    .font(.caption).foregroundStyle(.secondaryText)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 12) {
                Button("Done", action: done)
                    .prominentButton()
                if surface.screwPlacement != nil {
                    Button("Remove Marks") {
                        surface.setScrewPlacement(nil)
                        done()
                    }
                    .buttonStyle(.bordered)
                }
            }
        }
        .padding(12)
        .frame(maxWidth: 460, alignment: .leading)
        .background(.black.opacity(0.7), in: RoundedRectangle(cornerRadius: 12))
        .foregroundStyle(.white)
    }

    /// Changes how the picture is flipped, leaving screw A where it is.
    /// - Parameter on: Whether the picture is mirrored.
    private func setMirrored(_ on: Bool) {
        mirrored = on
        if let p = surface.screwPlacement {
            surface.setScrewPlacement(ScrewPlacement(angle: p.angle, isMirrored: on))
        }
    }
}
