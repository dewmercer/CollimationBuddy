// CollimationBuddyUITests/MountFlowUITests.swift
//
// Purpose:
//   Tests connecting, calibrating, recentering and a cancelled arrow press with the simulated mount.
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

    /// Turns the device back to portrait.
    /// - Throws: Nothing; XCTest allows it.
    override func tearDown() async throws {
        await MainActor.run { XCUIDevice.shared.orientation = .portrait }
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

    /// The scope stops when the system cancels the press on an arrow. The swipe from the bottom edge to
    /// the app switcher does that when it starts on an arrow: the system takes the touch, so the arrow
    /// never gets a release.
    @MainActor
    func testCancelledArrowPressStopsTheMount() throws {
        let onPad = UIDevice.current.userInterfaceIdiom == .pad
        // On an iPad the sheet ends above the screen's bottom edge, but the sidebar in landscape reaches it.
        if onPad { XCUIDevice.shared.orientation = .landscapeLeft }
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES",
                               // Large text makes the form long enough to scroll an arrow to the bottom edge.
                               "-UIPreferredContentSizeCategoryName",
                               onPad ? "UICTContentSizeCategoryXXXL" : "UICTContentSizeCategoryAccessibilityM"]
        app.launch()

        let mountButton = onPad ? app.segmentedControls["Sidebar Panel"].buttons["Mount"] : app.buttons["Mount"]
        XCTAssertTrue(mountButton.waitForExistence(timeout: 30))
        mountButton.tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10), "Should connect")
        if !onPad {
            app.navigationBars["Scope Connection"].swipeUp() // expand the iPhone sheet
            sleep(1)
        }

        // Scroll until the arrow touches the bottom edge of the screen, where the system's swipe starts.
        let form = app.collectionViews.firstMatch
        // The panel's pad. The sidebar is short: with the lowest arrow at the edge, "Moving…" would be out of view.
        let arrow = form.buttons[onPad ? "Move star right" : "Move star down"]
        let bottom = app.frame.maxY
        for _ in 0..<10 {
            // Rows off screen don't exist: then go on in small steps.
            let below = arrow.exists ? arrow.frame.midY - (bottom - 14) : 80
            if abs(below) < 8 { break }
            let margin = form.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: 0.5))
            margin.press(forDuration: 0.05, thenDragTo: margin.withOffset(CGVector(dx: 0, dy: -(below + (below > 0 ? 10 : -10)))),
                         withVelocity: .slow, thenHoldForDuration: 0.3)
        }
        XCTAssertTrue(arrow.exists && abs(arrow.frame.midY - (bottom - 14)) < 12, "The arrow should be at the bottom edge")

        // The system's picture of the app, which gets smaller in the app switcher.
        let screenWidth = app.frame.width
        let card = XCUIApplication(bundleIdentifier: "com.apple.springboard").otherElements
            .matching(NSPredicate(format: "identifier BEGINSWITH 'card:org.davemercer.CollimationBuddy:'")).firstMatch
        XCTAssertEqual(card.frame.width, screenWidth, "The app should fill the screen before the swipe")

        // Hold the arrow, then swipe up to the app switcher with the finger still down.
        let moving = app.staticTexts["Moving…"]
        var movedWhileHeld = false
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) {
            MainActor.assumeIsolated { movedWhileHeld = moving.exists }
        }
        let start = app.coordinate(withNormalizedOffset: .zero)
            .withOffset(CGVector(dx: arrow.frame.midX, dy: min(arrow.frame.maxY - 6, bottom - 3)))
        start.press(forDuration: 3, thenDragTo: start.withOffset(CGVector(dx: 0, dy: -0.4 * bottom)),
                    withVelocity: 600, thenHoldForDuration: 1)
        snapshot(app, "1-app-switcher")
        // Without the app switcher the press was not cancelled but released, which proves nothing.
        XCTAssertLessThan(card.frame.width, 0.9 * screenWidth, "The swipe should open the app switcher")
        XCTAssertTrue(movedWhileHeld, "The press should move the scope")

        // Back in the app, at the same place in the form, so "Moving…" would still be on screen.
        app.activate()
        XCTAssertTrue(app.wait(for: .runningForeground, timeout: 10))
        XCTAssertTrue(arrow.waitForExistence(timeout: 5), "The arrows should still be on screen")
        XCTAssertTrue(moving.waitForNonExistence(timeout: 3), "The scope should stop")
        snapshot(app, "2-stopped")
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
