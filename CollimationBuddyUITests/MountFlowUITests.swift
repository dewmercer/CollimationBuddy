// CollimationBuddyUITests/MountFlowUITests.swift
//
// Purpose:
//   Tests connecting, calibrating and recentering with the simulated mount, and arrow presses that
//   are cancelled or at the edge of the screen.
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
        reveal(right, in: app) // below the edge of a low half-height sheet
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
        // Calibrating ends by recentering, and until that is done the button says "Stop recentering".
        XCTAssertTrue(app.buttons["Recenter star"].waitForExistence(timeout: 60), "The recentering should finish")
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
        // Large text makes the form long enough to scroll an arrow to the bottom edge.
        let app = launchConnected(textSize: onPad ? "XXXL" : "AccessibilityM")
        // The sidebar is short: with the lowest arrow at the edge, "Moving…" would be out of view.
        let arrow = app.collectionViews.firstMatch.buttons[onPad ? "Move star right" : "Move star down"]
        scrollToBottomEdge(arrow, in: app)
        let bottom = app.frame.maxY

        // The system's picture of the app, which gets smaller in the app switcher.
        let screenWidth = app.frame.width
        let card = XCUIApplication(bundleIdentifier: "com.apple.springboard").otherElements
            .matching(NSPredicate(format: "identifier BEGINSWITH 'card:org.davemercer.CollimationBuddy:'")).firstMatch
        XCTAssertEqual(card.frame.width, screenWidth, "The app should fill the screen before the swipe")

        // Hold the arrow, then swipe up to the app switcher with the finger still down.
        let moving = app.staticTexts["Moving…"]
        var movedWhileHeld = false
        // Several checks, because on a slow machine the touch begins more than a second late.
        for delay in [1.5, 2, 2.5, 3, 3.5] {
            DispatchQueue.main.asyncAfter(deadline: .now() + delay) {
                MainActor.assumeIsolated { movedWhileHeld = movedWhileHeld || moving.exists }
            }
        }
        let start = app.coordinate(withNormalizedOffset: .zero)
            .withOffset(CGVector(dx: arrow.frame.midX, dy: min(arrow.frame.maxY - 6, bottom - 3)))
        start.press(forDuration: 4, thenDragTo: start.withOffset(CGVector(dx: 0, dy: -0.4 * bottom)),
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

    /// Holding an arrow at the bottom edge of the screen moves the scope and the app keeps responding.
    /// The app froze when what the panel shows during a move pushed the held arrow off screen.
    @MainActor
    func testArrowAtTheScreenEdgeKeepsTheAppResponding() throws {
        let onPad = UIDevice.current.userInterfaceIdiom == .pad
        // The upper arrow, so that little of the pad is on screen, and text large enough to scroll it to the edge.
        let app = launchConnected(textSize: onPad ? "XXXL" : "AccessibilityXL")
        let arrow = app.collectionViews.firstMatch.buttons["Move star up"]
        scrollToBottomEdge(arrow, in: app)

        // XCTest waits up to a minute for an app that doesn't respond, and longer in each query after that.
        let start = Date()
        arrow.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5)).press(forDuration: 3)
        let elapsed = Date().timeIntervalSince(start)
        if elapsed > 20 { app.terminate() } // or the rest of the test would wait for it too
        XCTAssertLessThan(elapsed, 20, "The app should keep responding while an arrow is held")

        XCTAssertTrue(arrow.waitForExistence(timeout: 5), "The arrow should still be on screen")
        XCTAssertTrue(app.staticTexts["Moving…"].waitForNonExistence(timeout: 5), "The scope should stop")
        snapshot(app, "1-released")

        // The log shows that the arrow did move the scope.
        let log = app.buttons.matching(NSPredicate(format: "label ENDSWITH ' messages'")).firstMatch
        reveal(log, in: app)
        log.tap()
        let move = app.staticTexts.matching(NSPredicate(format: "label CONTAINS ' rate '")).firstMatch
        reveal(move, in: app)
        snapshot(app, "2-log")
    }

    /// Launches the app and connects the simulated mount, with the mount panel as large as it gets: the
    /// expanded sheet on an iPhone; on an iPad the sidebar in landscape, because its sheet ends above the
    /// bottom edge of the screen.
    /// - Parameter textSize: The end of the text size's `UIContentSizeCategory` name, such as "XXXL".
    /// - Returns: The running app.
    @MainActor
    private func launchConnected(textSize: String) -> XCUIApplication {
        let onPad = UIDevice.current.userInterfaceIdiom == .pad
        if onPad { XCUIDevice.shared.orientation = .landscapeLeft }
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES",
                               "-UIPreferredContentSizeCategoryName", "UICTContentSizeCategory" + textSize]
        app.launch()

        let mountButton = onPad ? app.segmentedControls["Sidebar Panel"].buttons["Mount"] : app.buttons["Mount"]
        XCTAssertTrue(mountButton.waitForExistence(timeout: 30))
        mountButton.tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10), "Should connect")
        if !onPad {
            // Expand the iPhone sheet: drag it to the top, because a short swipe can fall back.
            let title = app.navigationBars["Scope Connection"].coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.5))
            title.press(forDuration: 0.05, thenDragTo: app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.1)))
            sleep(1)
        }
        return app
    }

    /// Scrolls the mount panel until an arrow touches the bottom edge of the screen.
    /// - Parameters:
    ///   - arrow: The arrow, on the panel's pad.
    ///   - app: The running app.
    @MainActor
    private func scrollToBottomEdge(_ arrow: XCUIElement, in app: XCUIApplication) {
        let middle = app.frame.maxY - 14 // where the arrow's middle should be: half of it is 28 points
        // Drag along the form's left margin: clear of the jog pad and the toggles.
        let margin = app.collectionViews.firstMatch.coordinate(withNormalizedOffset: CGVector(dx: 0.03, dy: 0.5))
        for _ in 0..<10 {
            // Rows off screen don't exist: then go on in small steps.
            let below = arrow.exists ? arrow.frame.midY - middle : 80
            if abs(below) < 8 { break }
            let drag = -(below + (below > 0 ? 10 : -10)) // a drag scrolls about 10 points less than it moves
            margin.press(forDuration: 0.05, thenDragTo: margin.withOffset(CGVector(dx: 0, dy: drag)),
                         withVelocity: .slow, thenHoldForDuration: 0.3)
        }
        XCTAssertTrue(arrow.exists && abs(arrow.frame.midY - middle) < 12, "The arrow should be at the bottom edge")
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
