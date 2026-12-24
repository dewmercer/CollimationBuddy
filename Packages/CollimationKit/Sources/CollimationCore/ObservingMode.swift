// Packages/CollimationKit/Sources/CollimationCore/ObservingMode.swift
//
// Purpose:
//   Night and day mode: collimating on a real star, or on an artificial star that doesn't move.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

/// How the user is observing. Affects the display, and in later milestones mount behavior
/// (an artificial star is fixed on the ground, so the mount must not track).
public enum ObservingMode: String, Codable, Sendable, CaseIterable, Identifiable {
    /// A real star at night: red display to preserve dark adaptation.
    case night
    /// An artificial star (a point light source some distance away), usually in daylight:
    /// normal, high-contrast display.
    case day

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .night: "Night"
        case .day: "Day"
        }
    }

    public var summary: String {
        switch self {
        case .night: "Real star at night. Red display preserves your night vision."
        case .day: "Artificial star, usually in daylight. Full-color, high-contrast display."
        }
    }

    public var systemImage: String {
        switch self {
        case .night: "moon.stars"
        case .day: "sun.max"
        }
    }

    /// The mode that the day/night button switches to.
    public var other: ObservingMode {
        self == .night ? .day : .night
    }

    /// What the day/night button does in this mode, e.g. "Switch to Night".
    public var switchTitle: String { "Switch to \(other.title)" }
}
