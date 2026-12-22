// CollimationBuddy/Session/FeedbackPlayer.swift
//
// Purpose:
//   Vibrations and sounds for the steps of collimating.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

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

    /// Marks the end of a calibration.
    func calibrationFinished() {
        notification.notificationOccurred(.success)
    }

    /// Marks that the telescope is collimated.
    /// - Parameter withSound: Whether to play a sound too.
    func collimated(withSound: Bool) {
        notification.notificationOccurred(.success)
        if withSound {
            AudioServicesPlaySystemSound(1025) // short "fanfare" chime
        }
    }
    #else
    // A Mac has no haptics to give; only the collimated chime is played.
    /// Marks a step; the Mac has nothing to vibrate.
    func step() {}

    /// Marks the end of a calibration; the Mac has nothing to vibrate.
    func calibrationFinished() {}

    /// Marks that the telescope is collimated.
    /// - Parameter withSound: Whether to play a sound.
    func collimated(withSound: Bool) {
        if withSound { NSSound(named: "Glass")?.play() }
    }
    #endif
}
