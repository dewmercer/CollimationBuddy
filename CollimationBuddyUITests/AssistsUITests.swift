// CollimationBuddyUITests/AssistsUITests.swift
//
// Purpose:
//   Tests the focus display and automatic recentering with the simulated star and mount.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Zoomed star inset, the Fine-mode focus meter, and recentering at the start of a screw
/// calibration once the mount is calibrated.
final class AssistsUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// The focus display shows in fine mode, and automatic recentering can be used with the simulated
    /// mount.
    @MainActor
    func testInsetFocusMeterAndAutoRecenter() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        let inset = app.descendants(matching: .any)["Zoomed star"]
        XCTAssertTrue(inset.waitForExistence(timeout: 30), "Zoomed star inset should show")

        // Fine mode shows the focus meter.
        app.buttons["Fine"].tap()
        let meter = app.descendants(matching: .any).matching(NSPredicate(format: "label BEGINSWITH 'Focus, star size'")).firstMatch
        XCTAssertTrue(meter.waitForExistence(timeout: 10), "Focus meter should show in Fine mode")
        snapshot(app, "1-fine-focus-meter")
        app.buttons["Coarse"].tap()
        XCTAssertTrue(meter.waitForNonExistence(timeout: 5), "Focus meter is for Fine mode only")

        // Connect and calibrate the simulated mount.
        app.buttons["Mount"].tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10))
        let calibrate = app.buttons["Calibrate Mount"]
        reveal(calibrate, in: app)
        calibrate.tap()
        XCTAssertTrue(app.buttons["Recalibrate Mount"].waitForExistence(timeout: 120))
        let auto = app.switches["Recenter While Collimating"]
        reveal(auto, in: app)
        XCTAssertEqual(auto.value as? String, "1", "On by default")
        app.buttons["Done"].tap()

        // Push the star off center, then start a screw calibration: it recenters first.
        let up = app.buttons["Move star up"]
        XCTAssertTrue(up.waitForExistence(timeout: 5))
        up.press(forDuration: 3)
        sleep(1)
        app.buttons["Calibrate"].tap()
        let recentering = app.staticTexts["Recentering…"]
        XCTAssertTrue(recentering.waitForExistence(timeout: 10), "Should recenter before measuring")
        snapshot(app, "2-recentering-for-calibration")
        XCTAssertTrue(recentering.waitForNonExistence(timeout: 60))
        XCTAssertTrue(app.buttons["Cancel"].waitForExistence(timeout: 5))
        snapshot(app, "3-calibrating-centered")
        app.buttons["Cancel"].tap()
    }

    /// Scrolls the mount sheet until the element is on screen (without touching the jog pad).
    /// - Parameters:
    ///   - element: The element.
    ///   - app: The running app.
    @MainActor
    private func reveal(_ element: XCUIElement, in app: XCUIApplication) {
        let title = app.navigationBars["Scope Connection"]
        if !(element.exists && element.isHittable), UIDevice.current.userInterfaceIdiom == .phone, title.isHittable {
            title.swipeUp() // expand the iPhone sheet
            sleep(1)
        }
        // Drag along the form's left margin: clear of the jog pad and the toggles.
        let form = app.collectionViews.firstMatch
        for _ in 0..<6 where !(element.exists && element.isHittable) {
            form.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: 0.85))
                .press(forDuration: 0.05, thenDragTo: form.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: 0.4)))
        }
        XCTAssertTrue(element.isHittable, "\(element) should be reachable")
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
