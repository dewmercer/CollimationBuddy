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
        let marks = app.descendants(matching: .any)["screwMarks"].firstMatch
        XCTAssertTrue(marks.waitForExistence(timeout: 10), "The screws should be marked on the picture")
        XCTAssertTrue(marks.label.contains("Tighten") || marks.label.contains("Loosen"), "The marks should say what to turn: \(marks.label)")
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

    /// The user can show where screw A is, say how the picture is flipped, and remove the marks.
    @MainActor
    func testScrewsCanBeMarkedOnThePicture() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        let marks = app.descendants(matching: .any)["screwMarks"].firstMatch
        XCTAssertTrue(marks.waitForExistence(timeout: 30), "The simulated star's screws are known")
        app.buttons["Settings"].firstMatch.tap()
        let place = app.buttons["Mark Screws on the Picture"]
        for _ in 0..<4 where !(place.exists && place.isHittable) { app.swipeUp() }
        place.tap()
        XCTAssertTrue(app.staticTexts["Where is screw A?"].waitForExistence(timeout: 10))
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.3, dy: 0.45)).tap()
        let mirrored = app.switches["Picture Is Mirrored"].firstMatch
        XCTAssertTrue(mirrored.exists, "Without a calibration the user says how the picture is flipped")
        snapshot(app, "screws-placing")
        app.buttons["Remove Marks"].tap()
        XCTAssertTrue(marks.waitForNonExistence(timeout: 10), "The marks should be gone")
    }

    /// The app asks before it uses a saved calibration, and when following one that no longer fits
    /// makes the reading worse, it suggests recalibrating.
    @MainActor
    func testOutdatedCalibrationIsNoticed() throws {
        let app = XCUIApplication()
        // A saved calibration in which every screw does the opposite of what it really does. UserDefaults reads
        // `<hex>` in a launch argument as data.
        let json = #"[{"mode":"coarse","date":0,"responses":["a",{"x":0.04,"y":-0.225},"b",{"x":0.175,"y":0.147},"c",{"x":-0.215,"y":0.078}]}]"#
        let hex = json.utf8.map { String(format: "%02x", $0) }.joined()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES",
                               "-screwCalibrations", "<\(hex)>"]
        app.launch()

        let hasNotMoved = app.buttons["It Hasn\u{2019}t Moved"]
        XCTAssertTrue(hasNotMoved.waitForExistence(timeout: 30), "The app should ask about a saved calibration")
        let apply = app.buttons["Apply"].firstMatch
        XCTAssertFalse(apply.exists, "No instructions before the answer")
        snapshot(app, "has-the-phone-moved")
        hasNotMoved.tap()

        XCTAssertTrue(apply.waitForExistence(timeout: 30), "Instructions should follow the answer")
        sleep(8) // the reading before the turn has to settle
        apply.tap()
        let keepGoing = app.buttons["Keep Going"]
        XCTAssertTrue(keepGoing.waitForExistence(timeout: 60), "The app should notice that the turn made it worse")
        XCTAssertFalse(apply.exists, "No instructions from a calibration in doubt")
        snapshot(app, "reading-got-worse")
        keepGoing.tap()
        XCTAssertTrue(apply.waitForExistence(timeout: 30), "Keep Going should bring the instructions back")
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
