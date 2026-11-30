import CollimationUI
import SwiftUI

/// The Mac app is always a remote control for an iPhone scope camera.
@main
struct CollimationBuddyMacApp: App {
    var body: some Scene {
        WindowGroup {
            RemoteRootView()
                .frame(minWidth: 720, minHeight: 480)
        }
    }
}
