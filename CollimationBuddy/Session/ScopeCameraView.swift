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
                session.start()
                UIApplication.shared.isIdleTimerDisabled = true
            }
            .onDisappear {
                session.stop()
                UIApplication.shared.isIdleTimerDisabled = false
            }
            .onChange(of: scenePhase) { _, phase in
                if phase == .active { session.start() } else if phase == .background { session.stop() }
            }
    }
}
