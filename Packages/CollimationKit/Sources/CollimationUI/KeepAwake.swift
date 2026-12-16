import Foundation
import SwiftUI
#if canImport(UIKit)
import UIKit
#endif

extension View {
    /// Keeps the display from sleeping while this view is shown and the app is in the foreground.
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

    func body(content: Content) -> some View {
        content
            .onAppear { isShown = true; update() }
            .onDisappear { isShown = false; update() }
            .onChange(of: scenePhase) { _, _ in update() }
    }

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
