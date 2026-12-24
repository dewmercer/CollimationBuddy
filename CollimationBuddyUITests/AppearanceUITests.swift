// CollimationBuddyUITests/AppearanceUITests.swift
//
// Purpose:
//   Opens the app's sheets in night and day mode, keeps screenshots of them, and checks that their
//   title and Done button can be seen.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Screenshots of the sheets in both observing modes, for checking legibility (night mode
/// tints everything red), and checks that the sheets fit on the screen.
final class AppearanceUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// Turns the device back to portrait.
    /// - Throws: Nothing; XCTest allows it.
    override func tearDown() async throws {
        await MainActor.run { XCUIDevice.shared.orientation = .portrait }
    }

    /// The sheets open in both modes.
    @MainActor
    func testSheetsInNightAndDayModes() throws {
        for mode in ["night", "day"] {
            let app = XCUIApplication()
            app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", mode, "-useSimulatedStar", "YES"]
            app.launch()
            let mount = app.buttons["Mount"]
            XCTAssertTrue(mount.waitForExistence(timeout: 30))
            snapshot(app, "\(mode)-main")
            mount.tap()
            let connect = app.buttons["Connect"]
            XCTAssertTrue(connect.waitForExistence(timeout: 10))
            connect.tap()
            XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10))
            if app.navigationBars["Scope Connection"].isHittable, UIDevice.current.userInterfaceIdiom == .phone {
                app.navigationBars["Scope Connection"].swipeUp() // expand the iPhone sheet
            }
            sleep(1)
            snapshot(app, "\(mode)-mount")
            app.buttons["Done"].tap()
            sleep(1)
            snapshot(app, "\(mode)-main-mount-arrows")
            app.buttons["Camera"].tap()
            sleep(1)
            snapshot(app, "\(mode)-camera")
            app.terminate()
        }
    }

    /// At half height, the mount sheet's title and Done button are inside the part that shows.
    @MainActor
    func testHalfHeightMountSheetShowsTitleAndDone() throws {
        XCUIDevice.shared.orientation = .portrait
        let app = launchInDayMode()
        app.buttons["Mount"].tap()
        let done = app.buttons["Done"]
        XCTAssertTrue(done.waitForExistence(timeout: 10))
        sleep(1) // the sheet slides in
        snapshot(app, "half-height-mount")
        // The grabber marks the top of the sheet: content that is too tall sticks out above it.
        let grabber = app.descendants(matching: .any)["Sheet Grabber"].firstMatch
        XCTAssertTrue(grabber.exists, "The sheet should have a grabber")
        let top = grabber.frame.minY
        XCTAssertGreaterThan(top, app.frame.height * 0.3, "The sheet should be at half height")
        let title = app.navigationBars["Scope Connection"].staticTexts["Scope Connection"]
        XCTAssertTrue(title.exists, "The sheet should have a title")
        for (name, frame) in [("Done", done.frame), ("The title", title.frame)] {
            XCTAssertGreaterThanOrEqual(frame.minY, top, "\(name) should be below the top of the sheet")
            XCTAssertLessThanOrEqual(frame.maxY, app.frame.maxY, "\(name) should be on the screen")
        }
        XCTAssertTrue(done.isHittable, "Done should be reachable")
        done.tap()
        XCTAssertTrue(done.waitForNonExistence(timeout: 5), "Done should close the sheet")
    }

    /// On an upright iPhone, the half-height mount sheet shows the up, left and right arrows without scrolling.
    @MainActor
    func testHalfHeightMountSheetShowsArrows() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "An iPad's sheet has another height")
        XCUIDevice.shared.orientation = .portrait
        let app = launchInDayMode()
        app.buttons["Mount"].tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 10))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10), "Should connect")
        sleep(1) // the rows slide in
        snapshot(app, "half-height-mount-arrows")
        let grabber = app.descendants(matching: .any)["Sheet Grabber"].firstMatch
        XCTAssertGreaterThan(grabber.frame.minY, app.frame.height * 0.3, "The sheet should be at half height")
        for direction in ["up", "left", "right"] {
            let arrow = app.collectionViews.buttons["Move star \(direction)"] // the sheet's pad
            XCTAssertTrue(arrow.exists, "The \(direction) arrow should show")
            XCTAssertLessThanOrEqual(arrow.frame.maxY, app.frame.maxY, "The whole \(direction) arrow should be on the screen")
        }
    }

    /// On a sideways iPhone, which is lower than any sheet's size on the Mac, Done stays on the screen.
    @MainActor
    func testSheetsShowDoneOnSidewaysPhone() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .phone, "An iPad on its side has a sidebar")
        XCUIDevice.shared.orientation = .landscapeLeft
        let app = launchInDayMode()
        for name in ["Settings", "Mount", "Camera"] {
            app.buttons[name].tap()
            let done = app.buttons["Done"]
            XCTAssertTrue(done.waitForExistence(timeout: 10))
            sleep(1) // the sheet slides in
            snapshot(app, "sideways-\(name)")
            XCTAssertTrue(app.frame.contains(done.frame), "Done should be on the screen in \(name)")
            done.tap()
            XCTAssertTrue(done.waitForNonExistence(timeout: 5), "Done should close \(name)")
        }
    }

    /// Starts the app in day mode with the simulated star and waits for its main screen.
    /// - Returns: The running app.
    @MainActor
    private func launchInDayMode() -> XCUIApplication {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()
        XCTAssertTrue(app.buttons["Mount"].waitForExistence(timeout: 30))
        return app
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
