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
    func observingTheme(_ mode: ObservingMode) -> some View {
        tint(mode == .night ? .white : nil)
            .environment(\.isNightMode, mode == .night)
            .environment(\.colorScheme, .dark)
            .colorMultiply(mode.tint)
    }

    /// `.borderedProminent`, except in night mode where it would be unreadable.
    func prominentButton() -> some View {
        modifier(ProminentButton())
    }
}

private struct ProminentButton: ViewModifier {
    @Environment(\.isNightMode) private var night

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
