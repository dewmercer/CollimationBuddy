// CollimationBuddyUITests/ProfilesUITests.swift
//
// Purpose:
//   Tests adding, choosing and deleting telescope profiles.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import XCTest

/// Telescope profiles: create one, switch back, delete it; image orientation is kept per profile.
final class ProfilesUITests: XCTestCase {
    /// Ends a test at its first failure.
    override func setUp() {
        continueAfterFailure = false
    }

    /// Profiles can be added, switched between and deleted.
    @MainActor
    func testCreateSwitchAndDeleteProfiles() throws {
        let app = XCUIApplication()
        app.launchArguments = ["-uiTestReset", "-appRole", "scopeCamera", "-observingMode", "day", "-useSimulatedStar", "YES"]
        app.launch()

        // Calibrate the screws of the first telescope.
        let notCalibrated = app.staticTexts["Screws not calibrated"]
        let calibrate = app.buttons["Calibrate"]
        XCTAssertTrue(calibrate.waitForExistence(timeout: 30))
        calibrate.tap()
        for screw in ["A", "B", "C"] {
            let done = app.buttons["Done"]
            XCTAssertTrue(done.waitForExistence(timeout: 90), "Wizard should ask to turn screw \(screw)")
            done.tap()
        }
        XCTAssertTrue(app.buttons["Apply"].firstMatch.waitForExistence(timeout: 90), "Calibrated: instructions appear")
        XCTAssertFalse(notCalibrated.exists)

        let settings = app.buttons["Settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 30))
        settings.tap()
        XCTAssertTrue(app.navigationBars["Settings"].waitForExistence(timeout: 5))

        let profile = app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Profile'")).firstMatch
        XCTAssertTrue(profile.waitForExistence(timeout: 5))
        XCTAssertTrue(shows(profile, "My Telescope"), "Fresh install starts with My Telescope, got \(profile.label)")
        XCTAssertFalse(deleteButton(app).exists, "The only profile can't be deleted")

        // Mirror the image in the first profile.
        let flip = app.switches["Flip Top to Bottom"]
        scrollTo(flip, in: app)
        flip.switches.firstMatch.tap()
        XCTAssertEqual(flip.value as? String, "1")

        // A new profile starts fresh.
        scrollTo(profile, in: app)
        app.buttons["New Profile…"].tap()
        let name = app.textFields["Name"]
        XCTAssertTrue(name.waitForExistence(timeout: 5))
        name.typeText("Edge HD")
        app.buttons["Create"].tap()
        XCTAssertTrue(shows(profile, "Edge HD"), "New profile becomes active, got \(profile.label)")
        scrollTo(flip, in: app)
        XCTAssertEqual(flip.value as? String, "0", "New profile has the default orientation")
        closeSettings(app)
        XCTAssertTrue(notCalibrated.waitForExistence(timeout: 10), "New profile starts uncalibrated")
        settings.tap()

        // Switching back restores the first profile's setup.
        scrollTo(profile, in: app)
        choose("My Telescope", in: profile, app: app)
        XCTAssertTrue(shows(profile, "My Telescope"), "got \(profile.label)")
        scrollTo(flip, in: app)
        XCTAssertEqual(flip.value as? String, "1", "Orientation is kept per profile")
        closeSettings(app)
        let hasNotMoved = app.buttons["It Hasn\u{2019}t Moved"]
        XCTAssertTrue(hasNotMoved.waitForExistence(timeout: 30), "Another telescope: the app asks before using its calibration")
        hasNotMoved.tap()
        XCTAssertTrue(app.buttons["Apply"].firstMatch.waitForExistence(timeout: 30), "Calibration comes back with its profile")
        XCTAssertFalse(notCalibrated.exists)
        settings.tap()

        // Delete the new profile while it is active.
        scrollTo(profile, in: app)
        choose("Edge HD", in: profile, app: app)
        XCTAssertTrue(shows(profile, "Edge HD"))
        deleteButton(app).tap()
        let confirm = app.buttons.matching(NSPredicate(format: "label == 'Delete'")).firstMatch
        XCTAssertTrue(confirm.waitForExistence(timeout: 5))
        confirm.tap()
        XCTAssertTrue(profile.waitForExistence(timeout: 5))
        XCTAssertTrue(shows(profile, "My Telescope"), "Deleting the active profile switches to the remaining one")
        XCTAssertFalse(deleteButton(app).exists)
    }

    /// Opens the picker's menu and picks `name`, once the menu item is on screen (a tap during the
    /// menu's opening animation can miss).
    /// - Parameters:
    ///   - name: The profile's name.
    ///   - picker: The profile picker.
    ///   - app: The running app.
    @MainActor private func choose(_ name: String, in picker: XCUIElement, app: XCUIApplication) {
        picker.tap()
        let item = app.buttons[name]
        XCTAssertTrue(item.waitForExistence(timeout: 5))
        let hittable = NSPredicate(format: "hittable == true")
        _ = XCTWaiter().wait(for: [XCTNSPredicateExpectation(predicate: hittable, object: item)], timeout: 2)
        item.tap()
    }

    /// Closes the settings.
    /// - Parameter app: The running app.
    @MainActor private func closeSettings(_ app: XCUIApplication) {
        app.navigationBars["Settings"].buttons["Done"].tap()
    }

    /// Waits for the picker to show `name` (it updates after its menu closes).
    /// - Parameters:
    ///   - picker: The profile picker.
    ///   - name: The profile's name.
    /// - Returns: Whether it did within 5 seconds.
    @MainActor private func shows(_ picker: XCUIElement, _ name: String) -> Bool {
        let shown = NSPredicate(format: "label CONTAINS %@", name)
        let ok = XCTWaiter().wait(for: [XCTNSPredicateExpectation(predicate: shown, object: picker)], timeout: 5) == .completed
        if !ok { print("DEBUGTREE", XCUIApplication().debugDescription) }
        return ok
    }

    /// The button that deletes the active profile.
    /// - Parameter app: The running app.
    /// - Returns: The button; it needn't exist.
    @MainActor private func deleteButton(_ app: XCUIApplication) -> XCUIElement {
        app.buttons.matching(NSPredicate(format: "label BEGINSWITH 'Delete \u{201C}'")).firstMatch
    }

    /// Scrolls until an element can be tapped.
    /// - Parameters:
    ///   - element: The element.
    ///   - app: The running app.
    @MainActor private func scrollTo(_ element: XCUIElement, in app: XCUIApplication) {
        for _ in 0..<6 where !element.isHittable { app.swipeUp() }
        for _ in 0..<6 where !element.isHittable { app.swipeDown() }
    }
}
