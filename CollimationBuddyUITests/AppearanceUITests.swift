import XCTest

/// Screenshots of the sheets in both observing modes, for checking legibility (night mode
/// tints everything red).
final class AppearanceUITests: XCTestCase {
    override func setUp() {
        continueAfterFailure = false
    }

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

    @MainActor
    private func snapshot(_ app: XCUIApplication, _ name: String) {
        let attachment = XCTAttachment(screenshot: app.screenshot())
        attachment.name = name
        attachment.lifetime = .keepAlways
        add(attachment)
    }
}
