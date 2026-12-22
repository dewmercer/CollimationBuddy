// CollimationBuddy/Session/BackgroundTime.swift
//
// Purpose:
//   Keeps the app running for a moment after it goes to the background, so that work such as
//   stopping the telescope's motors is finished before iOS suspends the app.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import SwiftUI

/// Background time from the moment it is created until `end()`, or until iOS wants it back (about
/// 30 seconds). Does nothing on the Mac, which doesn't suspend the app.
@MainActor
final class BackgroundTime {
    #if os(iOS)
    /// The system's ID for this request; `.invalid` once it has ended.
    private var id = UIBackgroundTaskIdentifier.invalid
    #endif

    /// Asks for the time.
    /// - Parameter name: What it is for, as shown in the debugger; not empty.
    init(_ name: String) {
        #if os(iOS)
        id = UIApplication.shared.beginBackgroundTask(withName: name) { self.end() }
        #endif
    }

    /// Gives the time back. Calling it again does nothing.
    func end() {
        #if os(iOS)
        guard id != .invalid else { return }
        UIApplication.shared.endBackgroundTask(id)
        id = .invalid
        #endif
    }
}
