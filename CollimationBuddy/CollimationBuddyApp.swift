// CollimationBuddy/CollimationBuddyApp.swift
//
// Purpose:
//   The iPhone and iPad app's entry point.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import SwiftUI

@main
struct CollimationBuddyApp: App {
    /// What this device is used as, for all windows; nil asks. Not saved, so every start asks.
    @State private var chosenRole = AppRole.fromLaunchArguments

    /// Prepares the app; a UI test starts with empty settings.
    init() {
        // UI tests start from a clean slate (no saved settings or calibrations).
        // Values passed as launch arguments (e.g. `-appRole scopeCamera`) still apply.
        if ProcessInfo.processInfo.arguments.contains("-uiTestReset"),
           let bundleID = Bundle.main.bundleIdentifier {
            UserDefaults.standard.removePersistentDomain(forName: bundleID)
        }
    }

    var body: some Scene {
        WindowGroup {
            ContentView(chosenRole: $chosenRole)
        }
    }
}
