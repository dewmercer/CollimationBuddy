import SwiftUI

/// The Mac is a remote control for a scope camera, or the scope camera itself with a ZWO camera.
@main
struct CollimationBuddyMacApp: App {
    init() {
        // UI tests start from a clean slate (no saved role, settings or calibrations).
        // Values passed as launch arguments (e.g. `-appRole scopeCamera`) still apply.
        if ProcessInfo.processInfo.arguments.contains("-uiTestReset"),
           let bundleID = Bundle.main.bundleIdentifier {
            UserDefaults.standard.removePersistentDomain(forName: bundleID)
        }
    }

    var body: some Scene {
        WindowGroup {
            ContentView()
                .frame(minWidth: 720, minHeight: 480)
        }
    }
}
