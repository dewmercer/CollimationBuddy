#if os(iOS)
import AudioToolbox
import UIKit
#elseif os(macOS)
import AppKit
#endif

/// Haptic and sound cues, so the user can keep their eyes on the screws.
@MainActor
final class FeedbackPlayer {
    #if os(iOS)
    private let notification = UINotificationFeedbackGenerator()
    private let impact = UIImpactFeedbackGenerator(style: .light)

    /// A calibration measurement finished; the next instruction is ready.
    func step() {
        impact.impactOccurred()
    }

    func calibrationFinished() {
        notification.notificationOccurred(.success)
    }

    func collimated(withSound: Bool) {
        notification.notificationOccurred(.success)
        if withSound {
            AudioServicesPlaySystemSound(1025) // short "fanfare" chime
        }
    }
    #else
    // A Mac has no haptics to give; only the collimated chime is played.
    func step() {}

    func calibrationFinished() {}

    func collimated(withSound: Bool) {
        if withSound { NSSound(named: "Glass")?.play() }
    }
    #endif
}
