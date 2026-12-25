// Packages/CollimationKit/Tests/CollimationKitTests/SharedCalibrationsTests.swift
//
// Purpose:
//   Tests for the calibrations that other apps can read: the format, and when the file is written.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SharedCalibrationsTests {
    /// When the screws were calibrated.
    static let screwDate = Date(timeIntervalSince1970: 1_798_000_000)
    /// When the mount was calibrated.
    static let mountDate = Date(timeIntervalSince1970: 1_798_000_600)

    /// A calibrated telescope.
    /// - Returns: The profile.
    static func profile() -> SetupProfile {
        SetupProfile(
            id: UUID(uuidString: "6F9619FF-8B86-D011-B42D-00C04FC964FF")!, name: "C8",
            calibrations: [ScrewCalibration(mode: .coarse, responses: [.a: Point2(0.5, 0), .b: Point2(0, 0.25), .c: Point2(-0.5, -0.25)],
                                            date: screwDate)],
            orientation: ImageOrientation(rotation: .clockwise90, flipHorizontal: true),
            mountCalibration: MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 2,
                                               lens: .telephoto, date: mountDate, backlash: [.azimuth: 40]))
    }

    /// A file that doesn't exist yet, in a folder that doesn't either.
    /// - Returns: The file.
    static func file() -> URL {
        FileManager.default.temporaryDirectory.appending(path: "shared-\(UUID())/Library/shared.json")
    }

    /// Sharing with settings of its own.
    /// - Parameters:
    ///   - file: The file to write.
    ///   - defaults: The settings.
    /// - Returns: The sharing.
    static func sharing(_ file: URL?, _ defaults: UserDefaults = ProfilePersistenceTests.defaults()) -> CalibrationSharing {
        CalibrationSharing(defaults: defaults, file: file, device: "iPhone")
    }

    /// The names and values in the file are a promise to other apps: when this fails, change the code back or
    /// raise the version.
    @Test func theFormatStaysTheSame() throws {
        let file = Self.file()
        try SharedCalibrations(ProfileStore(first: Self.profile()), device: "iPhone").write(to: file)
        let expected = """
        {"version": 1, "device": "iPhone", "activeTelescope": "6F9619FF-8B86-D011-B42D-00C04FC964FF",
         "telescopes": [{
           "id": "6F9619FF-8B86-D011-B42D-00C04FC964FF", "name": "C8",
           "image": {"rotation": 90, "flipHorizontal": true, "flipVertical": false},
           "screws": [{"mode": "coarse", "measuredAt": "2026-12-23T04:26:40Z",
                       "a": {"x": 0.5, "y": 0}, "b": {"x": 0, "y": 0.25}, "c": {"x": -0.5, "y": -0.25}}],
           "mount": {"measuredAt": "2026-12-23T04:36:40Z", "rate": 3, "arcsecondsPerSecond": 120, "zoom": 2, "lens": "telephoto",
                     "azimuth": {"pixelsPerSecond": {"x": 5, "y": 0}, "backlashArcseconds": 40},
                     "altitude": {"pixelsPerSecond": {"x": 0, "y": -5}}}}]}
        """
        let written = try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? NSDictionary
        let wanted = try JSONSerialization.jsonObject(with: Data(expected.utf8)) as? NSDictionary
        #expect(written == wanted)
    }

    /// Another app reads what was written.
    @Test func readsBackWhatWasWritten() throws {
        let file = Self.file()
        let shared = SharedCalibrations(ProfileStore(first: Self.profile()), device: "Mac")
        try shared.write(to: file)
        #expect(try SharedCalibrations.read(from: file) == shared)
    }

    /// A version from the future is refused, even when its fields are different.
    @Test func refusesANewerVersion() throws {
        let file = Self.file()
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(#"{"version": 2, "scopes": []}"#.utf8).write(to: file)
        #expect(throws: SharedCalibrations.ReadError.newerVersion(2)) { try SharedCalibrations.read(from: file) }
    }

    /// Fields added later don't stop today's reader.
    @Test func ignoresUnknownFields() throws {
        let file = Self.file()
        let id = UUID()
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(#"{"version": 1, "device": "Mac", "activeTelescope": "\#(id)", "telescopes": [], "new": 1}"#.utf8).write(to: file)
        #expect(try SharedCalibrations.read(from: file).activeTelescope == id)
    }

    /// The file follows the profiles, and isn't written again when nothing in it changes.
    @Test func writesOnlyWhatChanged() throws {
        let file = Self.file()
        var sharing = Self.sharing(file)
        var store = ProfileStore(first: Self.profile())
        sharing.share(store)
        #expect(try SharedCalibrations.read(from: file).telescopes.map(\.name) == ["C8"])

        try FileManager.default.removeItem(at: file)
        store.active.cameraSettings.zoom = 3 // not shared
        sharing.share(store)
        #expect(!FileManager.default.fileExists(atPath: file.path))

        try store.create(name: "C11")
        sharing.share(store)
        let shared = try SharedCalibrations.read(from: file)
        #expect(shared.telescopes.map(\.name) == ["C8", "C11"])
        #expect(shared.activeTelescope == store.activeID)
    }

    /// What was calibrated with the simulated star is left out, also after a restart, and until it is replaced.
    @Test func leavesOutSimulatedCalibrations() throws {
        let file = Self.file()
        let defaults = ProfilePersistenceTests.defaults()
        let real = Self.profile()
        var simulated = real
        simulated.calibrations[0].date = Date()
        simulated.mountCalibration?.date = Date(timeIntervalSinceNow: 1)

        var sharing = Self.sharing(file, defaults)
        sharing.noteSimulated(from: real, to: simulated)
        sharing.share(ProfileStore(first: simulated))
        var shared = try SharedCalibrations.read(from: file)
        #expect(shared.telescopes[0].screws.isEmpty)
        #expect(shared.telescopes[0].mount == nil)

        sharing = Self.sharing(file, defaults)
        simulated.mountCalibration = real.mountCalibration // calibrated again with a real star
        sharing.share(ProfileStore(first: simulated))
        shared = try SharedCalibrations.read(from: file)
        #expect(shared.telescopes[0].screws.isEmpty)
        #expect(shared.telescopes[0].mount != nil)
        #expect(defaults.array(forKey: CalibrationSharing.simulatedKey)?.count == 1, "Replaced dates are forgotten")
    }

    /// Turning the image with the simulated star doesn't make a real calibration simulated.
    @Test func turningTheImageKeepsARealCalibration() throws {
        let file = Self.file()
        let real = Self.profile()
        var turned = real
        turned.calibrations = real.calibrations.map { $0.rotated(by: .upsideDown) }
        var sharing = Self.sharing(file)
        sharing.noteSimulated(from: real, to: turned)
        sharing.share(ProfileStore(first: turned))
        #expect(try SharedCalibrations.read(from: file).telescopes[0].screws.first?.a.x == -0.5)
    }

    /// Without an App Group nothing is shared, and nothing goes wrong.
    @Test func sharesNothingWithoutAFile() {
        var sharing = Self.sharing(nil)
        sharing.share(ProfileStore(first: Self.profile()))
    }
}
