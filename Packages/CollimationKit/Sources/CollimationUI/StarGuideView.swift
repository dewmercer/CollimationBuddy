// Packages/CollimationKit/Sources/CollimationUI/StarGuideView.swift
//
// Purpose:
//   Lists stars to collimate on, and turns the telescope to one.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

/// Suggests bright stars to collimate on and, once the mount is synced on one, slews to them.
struct StarGuideView<S: ControlSurface>: View {
    let surface: S

    private var guide: StarGuideState { surface.starGuide }
    private var mount: MountState { surface.mount }
    private var synced: Bool { !guide.syncedStars.isEmpty }

    private var slewBlocker: String? {
        if !mount.connection.isConnected { return "Connect to the mount to sync and slew." }
        if !mount.isSimulated, guide.sunIsUp { return "Slewing is off until the Sun is well below the horizon." }
        if !synced { return "Sync on a star before slewing." }
        return nil
    }

    var body: some View {
        Form {
            Section {
                Label {
                    Text("Slewing assumes your telescope is aligned with the hand control, standing level, and free to move. Check nothing (cables, the tripod, people) is in its way, and stay with it while it moves: tap Stop to halt it.")
                } icon: {
                    Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                }
            }

            if case .slewing(let name) = mount.activity {
                Section {
                    HStack {
                        ProgressView()
                        Text("Going to \(name)…")
                        Spacer()
                        Button("Stop", role: .destructive) { surface.stopMount() }
                    }
                }
            } else if let message = guide.message ?? mount.message {
                Section { Text(message) }
            }

            Section {
                Stepper(value: Binding(get: { guide.minAltitude },
                                       set: { surface.setStarAltitudes(min: $0, max: guide.maxAltitude) }),
                        in: 0...(guide.maxAltitude - 5), step: 5) {
                    LabeledContent("Lowest", value: "\(Int(guide.minAltitude))°")
                }
                Stepper(value: Binding(get: { guide.maxAltitude },
                                       set: { surface.setStarAltitudes(min: guide.minAltitude, max: $0) }),
                        in: (guide.minAltitude + 5)...90, step: 5) {
                    LabeledContent("Highest", value: "\(Int(guide.maxAltitude))°")
                }
            } header: {
                Text("Altitude")
            } footer: {
                Text("Only stars between these heights above the horizon are suggested or slewed to. Low stars shimmer in thicker air; overhead, an alt-az mount turns awkwardly.")
                    .foregroundStyle(.secondaryText)
            }

            Section {
                syncStatus
                if synced {
                    Button("Forget Syncs", role: .destructive) { surface.clearStarSyncs() }
                }
            } header: {
                Text("Sync")
            } footer: {
                Text("The mount's motors don't know where they point, and the hand control's alignment can't be read over WiFi. To sync, put one of these stars in the camera's view (the hand control's GOTO is quickest) and tap Sync on it. A second sync in another part of the sky confirms which way each motor turns.")
                    .foregroundStyle(.secondaryText)
            }

            Section {
                if guide.location == nil {
                    Text(guide.locationProblem ?? "Finding the scope camera's location…")
                        .foregroundStyle(.secondaryText)
                } else if guide.suggestions.isEmpty {
                    Text("No bright stars between \(Int(guide.minAltitude))° and \(Int(guide.maxAltitude))° right now. Widen the altitude range.")
                        .foregroundStyle(.secondaryText)
                } else {
                    ForEach(guide.suggestions) { star in
                        row(star)
                    }
                }
            } header: {
                Text("Stars Up Now")
            } footer: {
                if let blocker = slewBlocker, guide.location != nil {
                    Text(blocker).foregroundStyle(.secondaryText)
                }
            }

            Section {
                LabeledContent("Location", value: guide.location?.text ?? "Unknown")
                Button("Update Location") { surface.updateLocation() }
                if let problem = guide.locationProblem, guide.location != nil {
                    Text(problem).font(.caption).foregroundStyle(.secondaryText)
                }
            } footer: {
                Text("Star positions come from the scope camera's location and the time.")
                    .foregroundStyle(.secondaryText)
            }
        }
        .formStyle(.grouped)
        .onAppear {
            surface.updateLocation() // each time: the scope may have been moved since the last one
        }
    }

    @ViewBuilder private var syncStatus: some View {
        if guide.syncedStars.isEmpty {
            Text("Not synced yet.").foregroundStyle(.secondaryText)
        } else {
            VStack(alignment: .leading, spacing: 4) {
                Text("Synced on \(guide.syncedStars.joined(separator: ", ")).")
                Text(guide.directionsConfirmed
                     ? "Motor directions confirmed."
                     : "Motor directions assumed: sync on a second star in another part of the sky to confirm them.")
                    .font(.caption)
                    .foregroundStyle(.secondaryText)
                if let problem = guide.modelProblem {
                    Text(problem).font(.caption).foregroundStyle(.orange)
                }
            }
        }
    }

    /// A star in the list.
    /// - Parameter star: The star.
    /// - Returns: The view.
    private func row(_ star: StarSuggestion) -> some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                Text(star.name).font(.headline)
                Text(String(format: "%.0f° high · %@ · %@ · mag %.1f", star.position.altitude,
                            star.position.compassPoint, star.constellation, star.magnitude))
                    .font(.caption)
                    .foregroundStyle(.secondaryText)
                if let note = star.note {
                    Text(note).font(.caption).foregroundStyle(.secondaryText)
                }
            }
            Spacer()
            Button("Sync") { surface.syncOnStar(star.name) }
                .buttonStyle(.bordered)
                .disabled(!mount.connection.isConnected || mount.activity != .idle)
                .accessibilityLabel("Sync on \(star.name)")
            Button("Go") { surface.slewToStar(star.name) }
                .buttonStyle(.borderedProminent)
                .disabled(slewBlocker != nil || mount.activity != .idle)
                .accessibilityLabel("Slew to \(star.name)")
        }
    }
}
