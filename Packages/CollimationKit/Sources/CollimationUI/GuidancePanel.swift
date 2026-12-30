// Packages/CollimationKit/Sources/CollimationUI/GuidancePanel.swift
//
// Purpose:
//   Shows which screw to turn and how far, and leads the user through the screw calibration.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// Shows the screw calibration wizard, the screw instructions, or the collimated state.
public struct GuidancePanel<S: ControlSurface>: View {
    let surface: S
    /// Lets the user show where the screws are on the picture.
    var placeScrews: () -> Void
    @AppStorage(VoiceCommandSettings.key) private var listenForDone = false

    /// The guidance of a session.
    /// - Parameters:
    ///   - surface: The session.
    ///   - placeScrews: Lets the user show where the screws are on the picture.
    public init(surface: S, placeScrews: @escaping () -> Void) {
        self.surface = surface
        self.placeScrews = placeScrews
    }

    private var g: GuidanceState { surface.guidance }

    public var body: some View {
        Group {
            if let phase = g.calibrationPhase {
                calibrationView(phase)
            } else if g.isCollimated {
                collimatedView
            } else if let doubt = g.calibrationDoubt {
                doubtView(doubt)
            } else if g.isCalibrated {
                instructionsView
            } else {
                uncalibratedView
            }
        }
        .padding(12)
        .frame(maxWidth: 460, alignment: .leading)
        .background(.black.opacity(0.6), in: RoundedRectangle(cornerRadius: 12))
        .foregroundStyle(.white)
    }

    // MARK: Calibration wizard

    /// What to do in the present step of the calibration.
    /// - Parameter phase: The step.
    /// - Returns: The view.
    @ViewBuilder private func calibrationView(_ phase: CalibrationPhase) -> some View {
        HStack(alignment: .top, spacing: 14) {
            ScrewDiagram(highlighted: phase.screw, tighten: true)
                .frame(width: 84, height: 84)
            VStack(alignment: .leading, spacing: 8) {
                Text("Calibrating screws").font(.caption).foregroundStyle(.secondaryText)
                switch phase {
                case .measuringBaseline:
                    Text("Hold steady while the pattern is measured.")
                    ProgressView(value: g.measurementProgress)
                    Text("Pick any secondary screw as **A**. **B** and **C** follow clockwise as you face the front of the scope.")
                        .font(.caption).foregroundStyle(.secondaryText)
                case .awaitingTurn(let s):
                    Text("Tighten screw **\(s.label)** by **\(ScrewInstruction.formatTurns(g.calibrationStep))** (clockwise, facing the front).")
                    Text(surface.usesSimulatedStar
                         ? "Simulated star: Done turns the simulated screw."
                         : "If the star moves away from the center, recenter it, then tap Done.")
                        .font(.caption).foregroundStyle(.secondaryText)
                    HStack(spacing: 12) {
                        Button("Done") { surface.confirmScrewTurned() }
                            .prominentButton()
                        if listenForDone {
                            Label("or say \u{201C}done\u{201D}", systemImage: "mic.fill")
                                .font(.callout)
                                .foregroundStyle(.secondaryText)
                                .accessibilityIdentifier("sayDoneHint")
                        }
                    }
                case .measuringResponse(let s):
                    Text("Measuring the effect of screw **\(s.label)**…")
                    ProgressView(value: g.measurementProgress)
                case .failed(let message):
                    Label(message, systemImage: "exclamationmark.triangle.fill")
                        .foregroundStyle(.orange)
                    Button("Try Again") { surface.startScrewCalibration() }
                        .prominentButton()
                }
                Button("Cancel", role: .cancel) { surface.cancelScrewCalibration() }
                    .font(.callout)
            }
        }
    }

    // MARK: Guidance

    private var instructionsView: some View {
        VStack(alignment: .leading, spacing: 8) {
            if g.instructions.isEmpty {
                Text("Measuring…").foregroundStyle(.secondaryText)
            } else {
                Text("Adjust the secondary").font(.caption).foregroundStyle(.secondaryText)
                ForEach(g.instructions) { step in
                    HStack(spacing: 12) {
                        ScrewDiagram(highlighted: step.screw, tighten: step.tighten)
                            .frame(width: 44, height: 44)
                        VStack(alignment: .leading, spacing: 2) {
                            Text("Screw \(step.screw.label)").font(.headline)
                            Text("\(step.tighten ? "Tighten" : "Loosen") \(step.amountText)")
                                .font(.subheadline)
                        }
                        Spacer()
                        if surface.usesSimulatedStar {
                            Button("Apply") { surface.simulateScrewTurn(step) }
                                .buttonStyle(.bordered)
                        }
                    }
                }
                if let largest = g.instructions.first, abs(largest.turns) > 0.5 {
                    Text("That is a big correction: do about half, then check again.")
                        .font(.caption).foregroundStyle(.secondaryText)
                } else {
                    Text("Make the first adjustment, recenter the star if needed, and let the reading settle.")
                        .font(.caption).foregroundStyle(.secondaryText)
                }
                if surface.screwPlacement == nil {
                    Button("Mark Screws on the Picture", action: placeScrews)
                        .font(.callout)
                }
            }
        }
    }

    /// Asks whether to go on with a calibration that may no longer fit.
    /// - Parameter doubt: Why it may not fit.
    /// - Returns: The view.
    private func doubtView(_ doubt: CalibrationDoubt) -> some View {
        let worse = doubt == .gotWorse
        return VStack(alignment: .leading, spacing: 8) {
            Label(worse ? "The reading got worse" : "Has the phone or camera moved?",
                  systemImage: worse ? "exclamationmark.triangle.fill" : "questionmark.circle")
                .font(.headline)
            Text(worse
                 ? "If you turned the screw as shown, the calibration no longer fits. The phone or camera may have turned."
                 : "The screws were calibrated earlier. If it has been taken off or turned since then, the app can name the wrong screw.")
                .font(.caption).foregroundStyle(.secondaryText)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 12) {
                Button("Recalibrate") { surface.startScrewCalibration() }
                    .prominentButton()
                Button(worse ? "Keep Going" : "It Hasn\u{2019}t Moved") { surface.keepScrewCalibration() }
                    .buttonStyle(.bordered)
            }
        }
    }

    private var collimatedView: some View {
        VStack(alignment: .leading, spacing: 8) {
            Label("Collimated", systemImage: "checkmark.seal.fill")
                .font(.title2.weight(.semibold))
                .foregroundStyle(.green)
            if g.mode == .coarse {
                Text("For the final touch, focus close to the star and switch to Fine.")
                    .font(.callout).foregroundStyle(.secondaryText)
                Button("Switch to Fine") { surface.setAnalysisMode(.fine) }
                    .buttonStyle(.bordered)
            } else {
                Text("The rings are even. You're done.").font(.callout).foregroundStyle(.secondaryText)
            }
        }
    }

    private var uncalibratedView: some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 4) {
                Text("Screws not calibrated").font(.headline)
                Text(g.mode == .coarse
                     ? "The arrow points to the thin side of the ring. Calibrate to get screw-by-screw instructions."
                     : "The arrow points to the bright side of the rings. Calibrate in Fine mode for instructions.")
                    .font(.caption).foregroundStyle(.secondaryText)
            }
            Spacer()
            Button("Calibrate") { surface.startScrewCalibration() }
                .prominentButton()
        }
    }
}

/// The secondary holder seen from the front: three screws, A at 10 o'clock, B at 2 and C at 6.
public struct ScrewDiagram: View {
    var highlighted: ScrewID?
    var tighten: Bool

    /// A drawing of the three screws seen from the front of the telescope.
    /// - Parameters:
    ///   - highlighted: The screw to point out, or nil.
    ///   - tighten: The direction of the arrow: true for tightening.
    public init(highlighted: ScrewID?, tighten: Bool) {
        self.highlighted = highlighted
        self.tighten = tighten
    }

    public var body: some View {
        Canvas { ctx, size in
            let r = min(size.width, size.height) / 2
            let c = CGPoint(x: size.width / 2, y: size.height / 2)
            ctx.stroke(Path(ellipseIn: CGRect(x: c.x - r + 1, y: c.y - r + 1, width: 2 * r - 2, height: 2 * r - 2)),
                       with: .color(.white.opacity(0.5)), lineWidth: 1.5)
            let rotation = -Double.pi / 3 // A at 10 o'clock, so C sits at 6
            for (k, id) in ScrewID.allCases.enumerated() {
                let a = -Double.pi / 2 + rotation + Double(k) * 2 * .pi / 3 // clockwise from A
                let p = CGPoint(x: c.x + 0.62 * r * cos(a), y: c.y + 0.62 * r * sin(a))
                let on = id == highlighted
                let dot = 0.2 * r
                ctx.fill(Path(ellipseIn: CGRect(x: p.x - dot, y: p.y - dot, width: 2 * dot, height: 2 * dot)),
                         with: .color(on ? (tighten ? .yellow : .orange) : .white.opacity(0.35)))
                ctx.draw(Text(id.label).font(.system(size: max(8, 0.2 * r), weight: .bold)).foregroundStyle(on ? .black : .white),
                         at: p)
                if on {
                    Self.drawTurn(in: ctx, around: p, radius: dot * 1.9, head: 0.12 * r, tighten: tighten, rotation: rotation)
                }
            }
        }
        .accessibilityLabel(highlighted.map { "Screw \($0.label)" } ?? "Secondary screws")
    }

    /// The color of a screw to turn.
    /// - Parameter tighten: Whether to tighten it.
    /// - Returns: Yellow for tightening, orange for loosening.
    static func color(tighten: Bool) -> Color { tighten ? .yellow : .orange }

    /// Draws the curved arrow that shows which way to turn a screw, as seen from the front.
    /// - Parameters:
    ///   - ctx: Where to draw.
    ///   - center: The middle of the screw.
    ///   - radius: The arrow's distance from the middle, in points.
    ///   - head: The length of the arrow's head, in points.
    ///   - tighten: Whether to turn it clockwise.
    ///   - rotation: How far the arrow's gap is turned, in radians.
    static func drawTurn(in ctx: GraphicsContext, around center: CGPoint, radius: CGFloat, head: CGFloat,
                         tighten: Bool, rotation: Double = 0) {
        let (s0, e0) = tighten ? (Angle.degrees(-150), Angle.degrees(60)) : (Angle.degrees(60), Angle.degrees(-150))
        let (s, e) = (s0 + .radians(rotation), e0 + .radians(rotation))
        var arc = Path()
        arc.addArc(center: center, radius: radius, startAngle: s, endAngle: e, clockwise: !tighten)
        ctx.stroke(arc, with: .color(color(tighten: tighten)), lineWidth: 1.5)
        let tip = CGPoint(x: center.x + radius * cos(e.radians), y: center.y + radius * sin(e.radians))
        let dir = e.radians + (tighten ? .pi / 2 : -.pi / 2)
        var path = Path()
        for side in [-0.5, 0.5] {
            path.move(to: tip)
            path.addLine(to: CGPoint(x: tip.x - head * cos(dir + side), y: tip.y - head * sin(dir + side)))
        }
        ctx.stroke(path, with: .color(color(tighten: tighten)), lineWidth: 1.5)
    }
}
