import AudioToolbox
import UIKit

/// Haptic and sound cues, so the user can keep their eyes on the screws.
@MainActor
final class FeedbackPlayer {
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
}
