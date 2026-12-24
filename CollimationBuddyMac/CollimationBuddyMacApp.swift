// CollimationBuddyMac/CollimationBuddyMacApp.swift
//
// Purpose:
//   The Mac app's entry point: its main window and About window, and quitting when the main one
//   closes.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import AppKit
import CollimationCore
import CollimationUI
import SwiftUI

/// The Mac is a remote control for a scope camera, or the scope camera itself with a ZWO camera.
@main
struct CollimationBuddyMacApp: App {
    /// The user guide, USING.md.
    private static let guide = URL(string: "https://github.com/dewmercer/CollimationBuddy/blob/main/USING.md")!

    /// Quits the app when its window closes.
    @NSApplicationDelegateAdaptor private var delegate: AppDelegate
    /// What this device is used as; nil asks. Not saved, so every start asks.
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
        // One main window, not a WindowGroup: there is one camera and one mount, so no File > New Window.
        Window("Collimation Buddy", id: "main") {
            ContentView(chosenRole: $chosenRole)
                .frame(minWidth: 720, minHeight: 480)
                .closesAboutWindow()
        }
        .commands {
            AboutCommands()
            // The app offers nothing to other apps' services.
            CommandGroup(replacing: .systemServices) {}
            // The standard item needs a help book, which the app doesn't have.
            CommandGroup(replacing: .help) {
                Link("Collimation Buddy Help", destination: Self.guide)
                    .keyboardShortcut("?")
            }
        }
        AboutWindow()
    }
}

/// Quits the app when its window closes, once the mount has stopped.
private final class AppDelegate: NSObject, NSApplicationDelegate {
    /// The longest that quitting waits for the mount and the camera.
    private static let quitLimit = Duration.seconds(5)

    /// Keeps the tab commands out of the View and Window menus: there is only one window.
    /// - Parameter notification: Unused.
    func applicationWillFinishLaunching(_ notification: Notification) {
        NSWindow.allowsAutomaticWindowTabbing = false
    }

    /// Closing the window quits the app.
    /// - Parameter sender: The app.
    /// - Returns: True.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    /// Ends the session before the app quits, also with ⌘Q: afterwards nothing can stop a moving mount.
    /// - Parameter sender: The app.
    /// - Returns: To quit now, or later when there is something to finish.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard !FinishingWork.shared.isFinished else { return .terminateNow }
        Task {
            await FinishingWork.shared.finish(within: Self.quitLimit)
            sender.reply(toApplicationShouldTerminate: true)
        }
        return .terminateLater
    }
}
