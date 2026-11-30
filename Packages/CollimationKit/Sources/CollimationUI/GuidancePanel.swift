import CollimationCore
import SwiftUI

/// Shows the screw calibration wizard, the screw instructions, or the collimated state.
public struct GuidancePanel<S: ControlSurface>: View {
    let surface: S

    public init(surface: S) {
        self.surface = surface
    }

    private var g: GuidanceState { surface.guidance }

    public var body: some View {
        Group {
            if let phase = g.calibrationPhase {
                calibrationView(phase)
            } else if g.isCollimated {
                collimatedView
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

    @ViewBuilder private func calibrationView(_ phase: CalibrationPhase) -> some View {
        HStack(alignment: .top, spacing: 14) {
            ScrewDiagram(highlighted: phase.screw, tighten: true)
                .frame(width: 84, height: 84)
            VStack(alignment: .leading, spacing: 8) {
                Text("Calibrating screws").font(.caption).foregroundStyle(.secondary)
                switch phase {
                case .measuringBaseline:
                    Text("Hold steady while the pattern is measured.")
                    ProgressView(value: g.measurementProgress)
                    Text("Pick any secondary screw as **A**. **B** and **C** follow clockwise as you face the front of the scope.")
                        .font(.caption).foregroundStyle(.secondary)
                case .awaitingTurn(let s):
                    Text("Tighten screw **\(s.label)** by **\(ScrewInstruction.formatTurns(g.calibrationStep))** (clockwise, facing the front).")
                    Text(surface.usesSimulatedStar
                         ? "Simulated star: Done turns the simulated screw."
                         : "If the star moves away from the center, recenter it, then tap Done.")
                        .font(.caption).foregroundStyle(.secondary)
                    Button("Done") { surface.confirmScrewTurned() }
                        .buttonStyle(.borderedProminent)
                case .measuringResponse(let s):
                    Text("Measuring the effect of screw **\(s.label)**…")
                    ProgressView(value: g.measurementProgress)
                case .failed(let message):
                    Label(message, systemImage: "exclamationmark.triangle.fill")
                        .foregroundStyle(.orange)
                    Button("Try Again") { surface.startScrewCalibration() }
                        .buttonStyle(.borderedProminent)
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
                Text("Measuring…").foregroundStyle(.secondary)
            } else {
                Text("Adjust the secondary").font(.caption).foregroundStyle(.secondary)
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
                        .font(.caption).foregroundStyle(.secondary)
                } else {
                    Text("Make the first adjustment, recenter the star if needed, and let the reading settle.")
                        .font(.caption).foregroundStyle(.secondary)
                }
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
                    .font(.callout).foregroundStyle(.secondary)
                Button("Switch to Fine") { surface.setAnalysisMode(.fine) }
                    .buttonStyle(.bordered)
            } else {
                Text("The rings are even. You're done.").font(.callout).foregroundStyle(.secondary)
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
                    .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            Button("Calibrate") { surface.startScrewCalibration() }
                .buttonStyle(.borderedProminent)
        }
    }
}

/// The secondary holder seen from the front: three screws, A at the top, B and C clockwise.
public struct ScrewDiagram: View {
    var highlighted: ScrewID?
    var tighten: Bool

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
            for (k, id) in ScrewID.allCases.enumerated() {
                let a = -Double.pi / 2 + Double(k) * 2 * .pi / 3 // clockwise from 12 o'clock
                let p = CGPoint(x: c.x + 0.62 * r * cos(a), y: c.y + 0.62 * r * sin(a))
                let on = id == highlighted
                let dot = 0.2 * r
                ctx.fill(Path(ellipseIn: CGRect(x: p.x - dot, y: p.y - dot, width: 2 * dot, height: 2 * dot)),
                         with: .color(on ? (tighten ? .yellow : .orange) : .white.opacity(0.35)))
                ctx.draw(Text(id.label).font(.system(size: max(8, 0.2 * r), weight: .bold)).foregroundStyle(on ? .black : .white),
                         at: p)
                if on {
                    // Curved arrow showing the turn direction.
                    var arc = Path()
                    let ar = dot * 1.9
                    let (s, e) = tighten ? (Angle.degrees(-150), Angle.degrees(60)) : (Angle.degrees(60), Angle.degrees(-150))
                    arc.addArc(center: p, radius: ar, startAngle: s, endAngle: e, clockwise: !tighten)
                    ctx.stroke(arc, with: .color(tighten ? .yellow : .orange), lineWidth: 1.5)
                    let tip = CGPoint(x: p.x + ar * cos(e.radians), y: p.y + ar * sin(e.radians))
                    let dir = e.radians + (tighten ? .pi / 2 : -.pi / 2)
                    var head = Path()
                    for side in [-0.5, 0.5] {
                        head.move(to: tip)
                        head.addLine(to: CGPoint(x: tip.x - 0.12 * r * cos(dir + side), y: tip.y - 0.12 * r * sin(dir + side)))
                    }
                    ctx.stroke(head, with: .color(tighten ? .yellow : .orange), lineWidth: 1.5)
                }
            }
        }
        .accessibilityLabel(highlighted.map { "Screw \($0.label)" } ?? "Secondary screws")
    }
}
