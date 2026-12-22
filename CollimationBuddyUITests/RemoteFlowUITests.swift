// CollimationBuddyUITests/RemoteFlowUITests.swift
//
// Purpose:
//   Tests controlling a scope camera from a remote. It needs a scope camera running elsewhere and
//   skips itself without one.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Remote control end to end. Needs a scope camera running elsewhere (e.g. another Simulator
/// launched with `-appRole scopeCamera -useSimulatedStar YES -uiTestReset`), so it only runs when
/// `TEST_RUNNER_REMOTE_HOST_RUNNING=1` is set in xcodebuild's environment. Set
/// `TEST_RUNNER_REMOTE_HOST_NAME` too when other scope cameras are on the network.
final class RemoteFlowUITests: XCTestCase {
    /// Skips the test when there is no scope camera to connect to.
    /// - Throws: `XCTSkip` when `REMOTE_HOST_RUNNING` isn't 1.
    override func setUpWithError() throws {
        continueAfterFailure = false
        try XCTSkipUnless(ProcessInfo.processInfo.environment["REMOTE_HOST_RUNNING"] == "1",
                          "No scope camera host running")
    }

    /// A remote connects to the scope camera and controls it.
    @MainActor
    func testControlScopeCameraRemotely() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "remote"]
        app.launch()

        // Pick the scope camera named by REMOTE_HOST_NAME, else the first one found.
        let name = ProcessInfo.processInfo.environment["REMOTE_HOST_NAME"]
        let host = name.map { app.collectionViews.buttons[$0] } ?? app.collectionViews.buttons.firstMatch
        XCTAssertTrue(host.waitForExistence(timeout: 30), "Should discover a scope camera")
        host.tap()

        XCTAssertTrue(app.staticTexts["Shadow offset"].waitForExistence(timeout: 30), "Live readout should arrive")
        snapshot(app, "1-remote-connected")

        // Drive the whole guidance flow from the remote.
        let calibrate = app.buttons["Calibrate"]
        XCTAssertTrue(calibrate.waitForExistence(timeout: 20))
        calibrate.tap()
        for _ in 0..<3 {
            let done = app.buttons["Done"]
            XCTAssertTrue(done.waitForExistence(timeout: 90))
            done.tap()
        }
        let collimated = app.staticTexts["Collimated"].firstMatch
        let apply = app.buttons["Apply"].firstMatch
        XCTAssertTrue(apply.waitForExistence(timeout: 90))
        snapshot(app, "2-remote-instructions")
        for _ in 0..<12 where !collimated.exists {
            if apply.waitForExistence(timeout: 20) { apply.tap() }
        }
        XCTAssertTrue(collimated.waitForExistence(timeout: 60))
        snapshot(app, "3-remote-collimated")

        // Mount control through the scope camera: connect, hold a jog arrow, calibrate.
        app.buttons["Mount"].tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 15), "Mount should connect via the host")
        app.collectionViews.buttons["Move star left"].press(forDuration: 1.5)
        let calibrateMount = app.buttons["Calibrate Mount"]
        for _ in 0..<4 where !calibrateMount.isHittable {
            app.staticTexts["Connection"].firstMatch.swipeUp() // scroll (the iPad sheet doesn't expand)
        }
        calibrateMount.tap()
        XCTAssertTrue(app.buttons["Recalibrate Mount"].waitForExistence(timeout: 120), "Calibration should finish")
        snapshot(app, "4-remote-mount")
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
