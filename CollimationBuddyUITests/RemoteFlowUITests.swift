import XCTest

/// Remote control end to end. Needs a scope camera running elsewhere (e.g. another Simulator
/// launched with `-appRole scopeCamera -useSimulatedStar YES -uiTestReset`), so it only runs when
/// `TEST_RUNNER_REMOTE_HOST_RUNNING=1` is passed to xcodebuild.
final class RemoteFlowUITests: XCTestCase {
    override func setUpWithError() throws {
        continueAfterFailure = false
        try XCTSkipUnless(ProcessInfo.processInfo.environment["REMOTE_HOST_RUNNING"] == "1",
                          "No scope camera host running")
    }

    @MainActor
    func testControlScopeCameraRemotely() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "remote"]
        app.launch()

        // Pick the first scope camera found.
        let host = app.collectionViews.buttons.firstMatch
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
    }

    @MainActor
    private func snapshot(_ app: XCUIApplication, _ name: String) {
        let attachment = XCTAttachment(screenshot: app.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
