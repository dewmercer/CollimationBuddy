// CollimationBuddyUITests/SidebarLayoutUITests.swift
//
// Purpose:
//   Tests the sidebar on an iPad in landscape.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// iPad wide layout: the controls sit in a sidebar beside the image in landscape, and go back to
/// the overlay with sheets in portrait. Runs only on an iPad destination.
final class SidebarLayoutUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// Turns the device back to portrait.
    /// - Throws: Nothing; XCTest allows it.
    override func tearDown() async throws {
        await MainActor.run { XCUIDevice.shared.orientation = .portrait }
    }

    /// The sidebar is shown in landscape.
    @MainActor
    func testSidebarInLandscape() throws {
        try XCTSkipUnless(UIDevice.current.userInterfaceIdiom == .pad, "Sidebar layout is for iPad")
        XCUIDevice.shared.orientation = .landscapeLeft
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "night", "-useSimulatedStar", "YES"]
        app.launch()

        let tabs = app.segmentedControls["Sidebar Panel"]
        XCTAssertTrue(tabs.waitForExistence(timeout: 30), "Landscape iPad should show the sidebar")
        XCTAssertEqual(app.buttons.matching(identifier: "Settings").count, 1, "Only the sidebar tab: no sheet buttons")

        // Mount panel in the sidebar: connect, then the arrows appear over the image.
        tabs.buttons["Mount"].tap()
        let connect = app.buttons["Connect"]
        XCTAssertTrue(connect.waitForExistence(timeout: 5))
        connect.tap()
        XCTAssertTrue(app.staticTexts["Simulated mount"].waitForExistence(timeout: 10), "Should connect")
        XCTAssertTrue(app.buttons["Move star up"].firstMatch.waitForExistence(timeout: 5))
        snapshot(app, "1-sidebar-mount")

        tabs.buttons["Camera"].tap()
        XCTAssertTrue(app.staticTexts["Exposure"].firstMatch.waitForExistence(timeout: 5))
        snapshot(app, "2-sidebar-camera")

        tabs.buttons["Settings"].tap()
        let help = app.buttons["How to Collimate"]
        XCTAssertTrue(app.staticTexts["Observing"].waitForExistence(timeout: 5))
        // The form loads rows lazily: drag the sidebar's lower part up until Help is on screen.
        let sidebarPoint = tabs.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 14))
        for _ in 0..<5 where !(help.exists && help.isHittable) {
            sidebarPoint.press(forDuration: 0.1, thenDragTo: sidebarPoint.withOffset(CGVector(dx: 0, dy: -250)))
        }
        help.tap()
        XCTAssertTrue(app.buttons["Getting Started"].waitForExistence(timeout: 5), "Help opens in a sheet")
        snapshot(app, "3-sidebar-help")
        app.buttons["Done"].tap()

        // Portrait is too narrow: back to the overlay with sheet buttons.
        XCUIDevice.shared.orientation = .portrait
        XCTAssertTrue(app.buttons["Settings"].waitForExistence(timeout: 5), "Portrait should use the overlay layout")
        XCTAssertFalse(tabs.exists)
        snapshot(app, "4-portrait")
    }

    /// Attaches a screenshot to the test's report.
    /// - Parameters:
    ///   - app: The running app.
    ///   - name: The screenshot's name.
    @MainActor
    private func snapshot(_ app: XCUIApplication, _ name: String) {
        let attachment = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
