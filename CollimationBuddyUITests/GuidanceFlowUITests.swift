// CollimationBuddyUITests/GuidanceFlowUITests.swift
//
// Purpose:
//   Tests the guidance from the screw calibration to a collimated telescope, with the simulated
//   star.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Drives the scope-camera screen with the simulated star: calibrate the three screws,
/// follow the instructions, and reach "Collimated".
final class GuidanceFlowUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// With Say "Done" on, the calibration step offers saying it. (The Simulator has no microphone
    /// permission, so it only shows the hint.)
    @MainActor
    func testCalibrationStepOffersSayingDone() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES",
                               "-listenForDone", "YES"]
        app.launch()

        let calibrate = app.buttons["Calibrate"]
        XCTAssertTrue(calibrate.waitForExistence(timeout: 30))
        calibrate.tap()
        XCTAssertTrue(app.buttons["Done"].waitForExistence(timeout: 90), "Wizard should ask to turn screw A")
        XCTAssertTrue(app.descendants(matching: .any)["sayDoneHint"].exists, "The step should offer saying done")
        snapshot(app, "say-done-hint")
    }

    /// The simulated star's air is steady, so the seeing badge settles on Good.
    @MainActor
    func testSeeingRatesTheSimulatedStar() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        let badge = app.descendants(matching: .any)["seeingBadge"].firstMatch
        XCTAssertTrue(badge.waitForExistence(timeout: 30), "Seeing should be rated after a few seconds of frames")
        XCTAssertEqual(badge.label, "Seeing Good")
        XCTAssertFalse(app.descendants(matching: .any)["seeingAdvice"].exists, "Good seeing needs no advice")
        snapshot(app, "seeing-good")
    }

    /// The screws can be calibrated, and following the instructions collimates the simulated telescope.
    @MainActor
    func testCalibrateAndCollimateSimulatedStar() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        let calibrate = app.buttons["Calibrate"]
        XCTAssertTrue(calibrate.waitForExistence(timeout: 30), "Uncalibrated panel should offer Calibrate")
        snapshot(app, "1-uncalibrated")
        calibrate.tap()

        // Baseline is measured automatically; then each screw is "turned" with Done.
        for screw in ["A", "B", "C"] {
            let done = app.buttons["Done"]
            XCTAssertTrue(done.waitForExistence(timeout: 90), "Wizard should ask to turn screw \(screw)")
            if screw == "A" { snapshot(app, "2-turn-screw-A") }
            done.tap()
        }

        // Calibration done: follow the instructions until the scope is collimated.
        let collimated = app.staticTexts["Collimated"].firstMatch
        let apply = app.buttons["Apply"].firstMatch
        XCTAssertTrue(apply.waitForExistence(timeout: 90), "Instructions should appear after calibration")
        snapshot(app, "3-instructions")
        for _ in 0..<12 where !collimated.exists {
            // Apply disappears while the reading re-measures, so tap where it was rather than
            // the element itself (which fails if it vanished after being found).
            if apply.waitForExistence(timeout: 20) {
                let frame = apply.frame
                app.coordinate(withNormalizedOffset: .zero)
                    .withOffset(CGVector(dx: frame.midX, dy: frame.midY))
                    .tap()
            }
        }
        XCTAssertTrue(collimated.waitForExistence(timeout: 60), "Should reach Collimated")
        snapshot(app, "4-collimated")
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
