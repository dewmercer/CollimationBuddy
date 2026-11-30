import CollimationUI
import SwiftUI
import UIKit

/// The scope-camera role: live analysis of the star seen through the eyepiece.
struct ScopeCameraView: View {
    @State private var session = LocalSession()
    @Environment(\.scenePhase) private var scenePhase

    var body: some View {
        SessionView(surface: session)
            .onAppear {
                session.activate()
                UIApplication.shared.isIdleTimerDisabled = true
            }
            .onDisappear {
                session.deactivate()
                UIApplication.shared.isIdleTimerDisabled = false
            }
            .onChange(of: scenePhase) { _, phase in
                if phase == .active { session.activate() } else if phase == .background { session.deactivate() }
            }
    }
}
