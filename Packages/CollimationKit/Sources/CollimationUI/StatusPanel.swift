// Packages/CollimationKit/Sources/CollimationUI/StatusPanel.swift
//
// Purpose:
//   Shows the measured error, the seeing and what else the user should know about the session.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// The measurement readout and any warnings about the image.
public struct StatusPanel: View {
    var mode: AnalysisMode
    var result: AnalysisResult?
    var estimate: RollingEstimator.Estimate?
    var framesPerSecond: Double
    var message: String?
    var isCollimated: Bool
    var remoteViewers: Int
    var tolerance: CollimationTolerance
    /// Frames saved so far while recording, nil when not recording.
    var recordedFrames: Int?
    var seeing: SeeingReading?

    /// The status of a session.
    /// - Parameters:
    ///   - mode: The analysis mode.
    ///   - result: The latest frame's analysis, or nil.
    ///   - estimate: The smoothed error, or nil.
    ///   - framesPerSecond: How many frames are analyzed per second.
    ///   - message: A message for the user, or nil.
    ///   - isCollimated: Whether the telescope is collimated.
    ///   - remoteViewers: How many remotes are connected.
    ///   - tolerance: How strict "collimated" is.
    ///   - recordedFrames: Frames recorded so far, or nil when not recording.
    ///   - seeing: The seeing, or nil when unknown.
    public init(mode: AnalysisMode, result: AnalysisResult?, estimate: RollingEstimator.Estimate?,
                framesPerSecond: Double, message: String?, isCollimated: Bool = false, remoteViewers: Int = 0,
                tolerance: CollimationTolerance = .standard, recordedFrames: Int? = nil,
                seeing: SeeingReading? = nil) {
        self.seeing = seeing
        self.tolerance = tolerance
        self.recordedFrames = recordedFrames
        self.mode = mode
        self.result = result
        self.estimate = estimate
        self.framesPerSecond = framesPerSecond
        self.message = message
        self.isCollimated = isCollimated
        self.remoteViewers = remoteViewers
    }

    public var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                readout
                Spacer()
                VStack(alignment: .trailing, spacing: 4) {
                    if framesPerSecond > 0 {
                        Text("\(framesPerSecond, specifier: "%.0f") fps")
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.secondaryText)
                    }
                    if let recordedFrames {
                        Label("REC \(recordedFrames)", systemImage: "record.circle")
                            .font(.caption.monospacedDigit().weight(.semibold))
                            .foregroundStyle(.red)
                            .accessibilityLabel("Recording, \(recordedFrames) frames")
                    }
                    if remoteViewers > 0 {
                        Label("\(remoteViewers)", systemImage: "ipad.and.iphone")
                            .font(.caption.monospacedDigit())
                            .foregroundStyle(.secondaryText)
                            .accessibilityLabel("\(remoteViewers) remote\(remoteViewers == 1 ? "" : "s") connected")
                    }
                }
            }
            if let message {
                Label(message, systemImage: "exclamationmark.triangle.fill")
                    .font(.callout)
                    .foregroundStyle(.orange)
            }
            if let advice = currentSeeing?.advice {
                Label(advice, systemImage: "wind")
                    .font(.callout)
                    .foregroundStyle(currentSeeing?.rating == .poor ? .orange : .secondaryText)
                    .accessibilityIdentifier("seeingAdvice")
            }
            ForEach(warnings, id: \.self) { w in
                Label(w, systemImage: "exclamationmark.circle")
                    .font(.callout)
                    .foregroundStyle(.yellow)
            }
        }
        .padding(12)
        .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 12))
        .foregroundStyle(.white)
    }

    @ViewBuilder private var readout: some View {
        if let e = estimate, e.mode == mode {
            let ok = e.error < CollimationThresholds.threshold(for: mode, tolerance: tolerance)
            let label = isCollimated ? "Collimated" : "Almost there…"
            VStack(alignment: .leading, spacing: 2) {
                Text(mode == .coarse ? "Shadow offset" : "Ring asymmetry")
                    .font(.caption)
                    .foregroundStyle(.secondaryText)
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text(mode == .coarse ? "\(e.error * 100, specifier: "%.1f")%" : "\(e.error, specifier: "%.3f")")
                        .font(.system(size: 34, weight: .semibold, design: .rounded).monospacedDigit())
                        .foregroundStyle(ok ? .green : .white)
                    if ok {
                        Text(label).font(.headline).foregroundStyle(.green)
                    }
                }
                HStack(alignment: .bottom, spacing: 12) {
                    ProgressView(value: e.confidence) {
                        Text("Steadiness").font(.caption2).foregroundStyle(.secondaryText)
                    }
                    .tint(e.confidence > 0.5 ? .green : .orange)
                    .frame(maxWidth: 180)
                    if let s = currentSeeing {
                        SeeingBadge(rating: s.rating)
                    }
                }
            }
        } else {
            Text(result == nil ? "Waiting for frames…" : "Looking for a star…")
                .font(.headline)
        }
    }

    /// The seeing for the mode on screen (nil while switching modes).
    private var currentSeeing: SeeingReading? {
        seeing.flatMap { $0.mode == mode ? $0 : nil }
    }

    private var warnings: [String] {
        guard let q = result?.quality else { return [] }
        var w: [String] = []
        if q.contains(.noStar) { w.append("No star found. Center a bright star and defocus it.") }
        if q.contains(.saturated) { w.append("Overexposed. Lower the exposure or ISO.") }
        if q.contains(.nearEdge) { w.append("Star is near the edge. Recenter it.") }
        if q.contains(.noShadow) { w.append("No central shadow. Defocus further, or use Fine mode near focus.") }
        if q.contains(.ratioImplausible) { w.append("This doesn't look like a defocused SCT star.") }
        if q.contains(.poorFit) { w.append("Unsteady image (seeing or clouds).") }
        return w
    }
}

/// "Seeing: Good" in a colored capsule.
struct SeeingBadge: View {
    var rating: SeeingRating

    var body: some View {
        Text("Seeing: \(rating.title)")
            .font(.caption.weight(.semibold))
            .lineLimit(1)
            .fixedSize()
            .padding(.horizontal, 8)
            .padding(.vertical, 3)
            .background(color.opacity(0.25), in: Capsule())
            .overlay(Capsule().strokeBorder(color.opacity(0.7), lineWidth: 1))
            .foregroundStyle(color)
            .accessibilityElement(children: .combine)
            .accessibilityLabel("Seeing \(rating.title)")
            .accessibilityIdentifier("seeingBadge")
    }

    private var color: Color {
        switch rating {
        case .good: .green
        case .fair: .yellow
        case .poor: .orange
        }
    }
}
