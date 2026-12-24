// CollimationBuddyUITests/SettingsUITests.swift
//
// Purpose:
//   Tests the settings, recording and help screens.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Settings sheet (night mode), frame recording, help, and Change Role.
final class SettingsUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// Settings can be changed, frames recorded, help opened and the role changed.
    @MainActor
    func testSettingsRecordingAndHelp() throws {
        let app = XCUIApplication()
        // No -appRole: the test starts at the role choice.
        app.launchArguments = ["-uiTestReset", "-observingMode", "night", "-useSimulatedStar", "YES"]
        app.launch()
        let scopeCamera = app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Scope Camera'")).firstMatch
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 10))
        scopeCamera.tap()

        let settings = app.buttons["Settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 30))
        XCTAssertFalse(app.navigationBars.buttons["Change Role"].exists, "Change Role moved into Settings")
        settings.tap()
        XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))
        snapshot(app, "1-settings-night")

        // Record a few seconds of frames.
        let record = app.switches["Record Frames"]
        // Below the Telescope section: the list creates its rows only once scrolled into view.
        for _ in 0..<4 where !(record.exists && record.isHittable) { app.swipeUp() }
        XCTAssertTrue(record.waitForExistence(timeout: 5))
        record.switches.firstMatch.tap()
        let saved = app.staticTexts.matching(NSPredicate(format: "label BEGINSWITH 'Saved'")).firstMatch
        XCTAssertTrue(saved.waitForExistence(timeout: 5), "Recording should start")
        app.buttons["Done"].tap()
        let rec = app.staticTexts.matching(NSPredicate(format: "label BEGINSWITH 'Recording'")).firstMatch
        XCTAssertTrue(rec.waitForExistence(timeout: 5), "Readout should show it is recording")
        sleep(6)
        snapshot(app, "2-recording")
        settings.tap()
        for _ in 0..<4 where !(record.exists && record.isHittable) { app.swipeUp() }
        record.switches.firstMatch.tap()

        // Help.
        let help = app.buttons["How to Collimate"]
        for _ in 0..<4 where !help.isHittable { app.swipeUp() }
        help.tap()
        app.buttons["Getting Started"].tap()
        XCTAssertTrue(app.staticTexts.matching(NSPredicate(format: "label CONTAINS 'secondary mirror'")).firstMatch.waitForExistence(timeout: 5))
        snapshot(app, "3-help")
        app.navigationBars.buttons.element(boundBy: 0).tap()
        app.navigationBars.buttons.element(boundBy: 0).tap()

        // The About box opens over the settings, names the open source software and closes again.
        let about = app.buttons["About Collimation Buddy"]
        for _ in 0..<4 where !about.isHittable { app.swipeUp() }
        about.tap()
        let aboutBar = app.navigationBars["About"]
        XCTAssertTrue(aboutBar.waitForExistence(timeout: 5), "The About box should open")
        for name in ["User Guide", "Privacy Policy", "Source Code on GitHub"] {
            XCTAssertTrue(app.descendants(matching: .any)[name].firstMatch.exists, "\(name) should be in the About box")
        }
        snapshot(app, "4-about")
        let libusb = app.staticTexts["libusb"]
        for _ in 0..<4 where !libusb.exists { app.swipeUp() }
        XCTAssertTrue(libusb.exists, "libusb should be credited")
        snapshot(app, "5-about-credits")
        aboutBar.buttons["Done"].tap()
        XCTAssertTrue(aboutBar.waitForNonExistence(timeout: 5), "The About box should close")

        // Change Role returns to the role choice.
        let changeRole = app.buttons["Change Role"]
        for _ in 0..<4 where !changeRole.isHittable { app.swipeUp() }
        changeRole.tap()
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 5), "Should be back at the role choice")
    }

    /// With no mode chosen before, the app starts in day mode.
    @MainActor
    func testStartsInDayMode() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-useSimulatedStar", "YES"]
        app.launch()

        let settings = app.buttons["Settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 30))
        settings.tap()
        XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))
        let summary = app.staticTexts.matching(NSPredicate(format: "label BEGINSWITH 'Artificial star'")).firstMatch
        XCTAssertTrue(summary.waitForExistence(timeout: 5), "The app should start in day mode")
        snapshot(app, "1-starts-in-day-mode")
    }

    /// The day/night button switches the mode, fits on the screen with the other buttons, and the choice is still there
    /// after the app starts again.
    @MainActor
    func testDayNightButtonIsRemembered() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-useSimulatedStar", "YES"]
        app.launch()

        let toNight = app.buttons["Switch to Night"], toDay = app.buttons["Switch to Day"]
        XCTAssertTrue(toNight.waitForExistence(timeout: 30), "The app should start in day mode")
        snapshot(app, "1-day")
        // In the sidebar these are tabs, not buttons of the bar.
        for name in ["Coarse", "Fine", "Switch to Night", "Settings", "Mount", "Camera"] where app.buttons[name].exists {
            XCTAssertTrue(app.frame.contains(app.buttons[name].frame), "\(name) should be on the screen")
        }
        toNight.tap()
        XCTAssertTrue(toDay.waitForExistence(timeout: 5), "Should switch to night mode")
        snapshot(app, "2-night")

        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "Without -uiTestReset an iPad is always a remote")
        app.terminate()
        app.launchArguments.removeFirst() // keep the settings this time
        app.launch()
        XCTAssertTrue(toDay.waitForExistence(timeout: 30), "Night mode should be remembered")
        toDay.tap()
        XCTAssertTrue(toNight.waitForExistence(timeout: 5), "Should switch back to day mode")
    }

    /// Every start of the app asks for the role, also when one was chosen the last time.
    /// - Throws: `XCTSkip` on an iPad, which is always a remote and never asks.
    @MainActor
    func testEveryLaunchAsksForTheRole() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "An iPad is always a remote")
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-observingMode", "night", "-useSimulatedStar", "YES"]
        app.launch()
        let scopeCamera = app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Scope Camera'")).firstMatch
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 10))
        scopeCamera.tap()
        XCTAssertTrue(app.buttons["Settings"].waitForExistence(timeout: 30), "The camera screen should open")

        // Without -uiTestReset, so that anything the app saved is still there.
        app.terminate()
        app.launchArguments = ["-observingMode", "night", "-useSimulatedStar", "YES"]
        app.launch()
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 10), "The app should ask for the role again")
        XCTAssertFalse(app.buttons["Settings"].exists, "No role should be open yet")
        snapshot(app, "role-choice-after-relaunch")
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
