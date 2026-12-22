// Packages/CollimationKit/Sources/CollimationUI/ObservingTheme.swift
//
// Purpose:
//   The red colors of night mode.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import CollimationCore
import SwiftUI

extension EnvironmentValues {
    /// True in night mode, where everything is multiplied down to red.
    @Entry var isNightMode = false
}

extension View {
    /// Night mode multiplies every color by deep red, which keeps only brightness. Blue accents
    /// would turn black and filled buttons would put red text on red, so at night accents are
    /// white (bright red after the multiply) and prominent buttons become outlined.
    /// - Parameter mode: Night or day mode.
    /// - Returns: The view in the mode's colors.
    func observingTheme(_ mode: ObservingMode) -> some View {
        tint(mode == .night ? .white : nil)
            .environment(\.isNightMode, mode == .night)
            .environment(\.colorScheme, .dark)
            .colorMultiply(mode.tint)
    }

    /// `.borderedProminent`, except in night mode where it would be unreadable.
    /// - Returns: The view with the button style.
    func prominentButton() -> some View {
        modifier(ProminentButton())
    }
}

private struct ProminentButton: ViewModifier {
    @Environment(\.isNightMode) private var night

    /// Chooses the button style for the mode.
    /// - Parameter content: The button.
    /// - Returns: The styled button.
    func body(content: Content) -> some View {
        if night {
            content.buttonStyle(.bordered).fontWeight(.semibold)
        } else {
            content.buttonStyle(.borderedProminent)
        }
    }
}

extension ShapeStyle where Self == Color {
    /// Explanations and captions: brighter than `.secondary`, which is too dim once tinted red.
    static var secondaryText: Color { Color(white: 0.74) }
}
