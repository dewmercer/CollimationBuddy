// CollimationBuddyUITests/MountFlowUITests.swift
//
// Purpose:
//   Tests connecting, calibrating and recentering with the simulated mount.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Drives the simulated mount: connect, jog, calibrate (which ends by recentering), jog the star
/// off center, and recenter it.
final class MountFlowUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// The simulated mount can be connected, calibrated and used to recenter the star.
    @MainActor
    func testCalibrateMountAndRecenter() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        let mountButton = app.buttons["Mount"]
        XCTAssertTrue(mountButton.waitForExistence(timeout: 30))
        mountButton.tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10), "Should connect")

        // Uncalibrated jog: right drives azimuth.
        let right = app.collectionViews.buttons["Move star right"] // the sheet's pad
        XCTAssertTrue(right.waitForExistence(timeout: 5))
        right.press(forDuration: 1.5)
        snapshot(app, "1-connected")

        let calibrate = app.buttons["Calibrate Mount"]
        reveal(calibrate, in: app)
        calibrate.tap()
        let calibrated = app.buttons["Recalibrate Mount"]
        XCTAssertTrue(calibrated.waitForExistence(timeout: 120), "Calibration should finish")
        snapshot(app, "2-calibrated")

        // Calibrated jog with the arrows over the camera image, then recenter from there too.
        app.buttons["Done"].tap()
        let up = app.buttons["Move star up"]
        XCTAssertTrue(up.waitForExistence(timeout: 5), "Arrows should be overlaid on the image")
        up.press(forDuration: 3)
        sleep(1)
        snapshot(app, "3-off-center")
        app.buttons["Recenter star"].tap()
        XCTAssertTrue(app.staticTexts["Recentering…"].waitForExistence(timeout: 10), "Should start recentering")
        let finished = NSPredicate(format: "exists == false")
        expectation(for: finished, evaluatedWith: app.staticTexts["Recentering…"])
        waitForExpectations(timeout: 60)
        sleep(1)
        snapshot(app, "4-recentered")
    }

    /// Scrolls the mount sheet until the element is on screen.
    /// - Parameters:
    ///   - element: The element.
    ///   - app: The running app.
    @MainActor
    private func reveal(_ element: XCUIElement, in app: XCUIApplication) {
        // Expand the sheet (swiping inside it could land on the jog pad and move the mount).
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
