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

    /// The role choice is red after the app was left in night mode, and not before.
    /// - Throws: `XCTSkip` on an iPad, which is always a remote and never asks.
    @MainActor
    func testRoleChoiceIsRedAfterNightMode() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "An iPad is always a remote")
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-useSimulatedStar", "YES"]
        app.launch()
        let scopeCamera = app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Scope Camera'")).firstMatch
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 10))
        snapshot(app, "role-choice-day")
        XCTAssertGreaterThan(try brightestGreen(app), 100, "The first start should be in day mode")
        scopeCamera.tap()
        let toNight = app.buttons["Switch to Night"]
        XCTAssertTrue(toNight.waitForExistence(timeout: 30))
        toNight.tap()
        XCTAssertTrue(app.buttons["Switch to Day"].waitForExistence(timeout: 5), "Should switch to night mode")

        app.terminate()
        app.launchArguments.removeFirst() // keep the settings this time
        app.launch()
        XCTAssertTrue(scopeCamera.waitForExistence(timeout: 10), "The app should ask for the role again")
        sleep(1) // the launch animation ends
        snapshot(app, "role-choice-night")
        XCTAssertLessThan(try brightestGreen(app), 60, "Everything should be red after night mode")
    }

    /// Finds the most green on the screen. White has 255; the deep red of night mode has at most 31.
    /// - Parameter app: The running app.
    /// - Returns: The highest green value, 0 to 255, leaving out the system's status bar and home indicator.
    /// - Throws: When the screenshot can't be read.
    @MainActor
    private func brightestGreen(_ app: XCUIApplication) throws -> UInt8 {
        let image = try XCTUnwrap(app.screenshot().image.cgImage)
        let width = image.width, height = image.height
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        try pixels.withUnsafeMutableBytes { buffer in
            let context = try XCTUnwrap(CGContext(
                data: buffer.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                space: XCTUnwrap(CGColorSpace(name: CGColorSpace.sRGB)), bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue))
            context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        }
        var brightest: UInt8 = 0
        for y in stride(from: height / 12, to: height - height / 20, by: 2) {
            for x in stride(from: 0, to: width, by: 2) { brightest = max(brightest, pixels[(y * width + x) * 4 + 1]) }
        }
        return brightest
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
