// Packages/CollimationKit/Sources/CollimationUI/KeepAwake.swift
//
// Purpose:
//   Keeps the display on while a view is shown.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import SwiftUI
#if canImport(UIKit)
import UIKit
#endif

extension View {
    /// Keeps the display from sleeping while this view is shown and the app is in the foreground.
    /// - Returns: The view.
    public func keepsDisplayAwake() -> some View {
        modifier(KeepDisplayAwake())
    }
}

private struct KeepDisplayAwake: ViewModifier {
    @Environment(\.scenePhase) private var scenePhase
    @State private var isShown = false
    #if os(macOS)
    @State private var activity: NSObjectProtocol?
    #endif

    /// Follows whether the view is shown and the app is in front.
    /// - Parameter content: The view.
    /// - Returns: The view with the behavior added.
    func body(content: Content) -> some View {
        content
            .onAppear { isShown = true; update() }
            .onDisappear { isShown = false; update() }
            .onChange(of: scenePhase) { _, _ in update() }
    }

    /// Tells the system whether the display may sleep.
    private func update() {
        let awake = isShown && scenePhase == .active
        #if canImport(UIKit)
        UIApplication.shared.isIdleTimerDisabled = awake
        #elseif os(macOS)
        if awake, activity == nil {
            activity = ProcessInfo.processInfo.beginActivity(
                options: [.idleDisplaySleepDisabled, .userInitiated],
                reason: "Showing the live view from the scope camera")
        } else if !awake, let a = activity {
            ProcessInfo.processInfo.endActivity(a)
            activity = nil
        }
        #endif
    }
}
