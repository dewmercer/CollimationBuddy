// CollimationBuddyUITests/AppearanceUITests.swift
//
// Purpose:
//   Opens the app's sheets in night and day mode and keeps screenshots of them.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Screenshots of the sheets in both observing modes, for checking legibility (night mode
/// tints everything red).
final class AppearanceUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// The sheets open in both modes.
    @MainActor
    func testSheetsInNightAndDayModes() throws {
        for mode in ["night", "day"] {
            let app = XCUIApplication()
            app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", mode, "-useSimulatedStar", "YES"]
            app.launch()
            let mount = app.buttons["Mount"]
            XCTAssertTrue(mount.waitForExistence(timeout: 30))
            snapshot(app, "\(mode)-main")
            mount.tap()
            let connect = app.buttons["Connect"]
            XCTAssertTrue(connect.waitForExistence(timeout: 10))
            connect.tap()
            XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10))
            if app.navigationBars["Scope Connection"].isHittable, UIDevice.current.userInterfaceIdiom == .phone {
                app.navigationBars["Scope Connection"].swipeUp() // expand the iPhone sheet
            }
            sleep(1)
            snapshot(app, "\(mode)-mount")
            app.buttons["Done"].tap()
            sleep(1)
            snapshot(app, "\(mode)-main-mount-arrows")
            app.buttons["Camera"].tap()
            sleep(1)
            snapshot(app, "\(mode)-camera")
            app.terminate()
        }
    }

    /// Attaches a screenshot to the test's report.
    /// - Parameters:
    ///   - app: The running app.
    ///   - name: The screenshot's name.
    @MainActor
    private func snapshot(_ app: XCUIApplication, _ name: String) {
        let attachment = XCTAttachment(screenshot: app.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
