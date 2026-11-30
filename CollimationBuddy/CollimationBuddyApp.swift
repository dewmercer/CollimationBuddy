import SwiftUI

@main
struct CollimationBuddyApp: App {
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
        }
    }
}
