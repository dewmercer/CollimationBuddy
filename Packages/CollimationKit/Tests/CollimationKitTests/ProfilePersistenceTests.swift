// Packages/CollimationKit/Tests/CollimationKitTests/ProfilePersistenceTests.swift
//
// Purpose:
//   Tests for saving telescope profiles and taking over what earlier versions saved.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct ProfilePersistenceTests {
    /// A screw calibration.
    static let screw = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)])
    /// A mount calibration.
    static let mount = MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 1, lens: .wide)
    /// Everything that versions without profiles saved.
    static let legacyKeys = ["screwCalibrations", "imageRotation", "imageFlipHorizontal", "imageFlipVertical",
                             "cameraSettings", "mountCalibration"]

    /// Settings of their own for a test.
    /// - Returns: Empty settings.
    static func defaults() -> UserDefaults { UserDefaults(suiteName: "test-\(UUID())")! }

    /// Saves what a version without profiles would have.
    /// - Parameters:
    ///   - d: The settings.
    ///   - rotation: The image's turn, or nil for a version that had none.
    /// - Throws: When the values can't be encoded.
    static func setLegacy(_ d: UserDefaults, rotation: ImageRotation?) throws {
        d.set(try JSONEncoder().encode([screw]), forKey: "screwCalibrations")
        if let rotation {
            d.set(rotation.rawValue, forKey: "imageRotation")
            d.set(true, forKey: "imageFlipHorizontal")
        }
        var camera = CameraSettings()
        camera.zoom = 2
        d.set(try JSONEncoder().encode(camera), forKey: "cameraSettings")
        d.set(try JSONEncoder().encode(mount), forKey: "mountCalibration")
    }

    /// The settings of a version without profiles become the first profile.
    @Test func migratesLegacyKeys() throws {
        let d = Self.defaults()
        try Self.setLegacy(d, rotation: .upsideDown)
        let store = ProfilePersistence.load(from: d)
        #expect(store.profiles.count == 1)
        let p = store.active
        #expect(p.name == "My Telescope")
        #expect(p.calibrations == [Self.screw])
        #expect(p.orientation == ImageOrientation(rotation: .upsideDown, flipHorizontal: true))
        #expect(p.cameraSettings.zoom == 2)
        #expect(p.mountCalibration == Self.mount)
        for key in Self.legacyKeys { #expect(d.object(forKey: key) == nil, "\(key) should be removed") }
        #expect(d.data(forKey: "setupProfiles") != nil)
    }

    /// A version that couldn't turn the image is taken over as well.
    @Test func migratesPreRotationInstall() throws {
        let d = Self.defaults()
        try Self.setLegacy(d, rotation: nil)
        let p = ProfilePersistence.load(from: d).active
        #expect(p.orientation == ImageOrientation(rotation: .default))
        #expect(p.calibrations == [Self.screw.rotated(by: .default)])
        #expect(p.mountCalibration == Self.mount.rotated(by: .default))
    }

    /// A new installation gets a profile with default settings.
    @Test func freshInstallGetsDefaultProfile() {
        let p = ProfilePersistence.load(from: Self.defaults()).active
        #expect(p.name == "My Telescope")
        #expect(p.orientation == ImageOrientation(rotation: .default))
        #expect(p.calibrations.isEmpty)
        #expect(p.mountCalibration == nil)
        #expect(p.cameraSettings == .default)
    }

    /// A new installation uses the orientation given.
    @Test func freshInstallUsesGivenDefaultOrientation() {
        let d = Self.defaults()
        let p = ProfilePersistence.load(from: d, defaultOrientation: ImageOrientation(rotation: .none)).active
        #expect(p.orientation == ImageOrientation(rotation: .none))
        // Saved, so a later load without the argument keeps it.
        #expect(ProfilePersistence.load(from: d).active.orientation == ImageOrientation(rotation: .none))
    }

    /// Saved profiles come back unchanged.
    @Test func loadsSavedStoreUnchanged() throws {
        let d = Self.defaults()
        var store = ProfileStore(first: SetupProfile(name: "A"))
        try store.create(name: "B")
        ProfilePersistence.save(store, to: d)
        #expect(ProfilePersistence.load(from: d) == store)
    }

    /// Saves two profiles, "A" and "B" (active), with A's or B's name damaged.
    /// - Parameters:
    ///   - d: The settings.
    ///   - index: Which profile to damage: 0 or 1.
    /// - Returns: The bytes saved.
    /// - Throws: When the profiles can't be encoded.
    static func saveDamaged(_ d: UserDefaults, profile index: Int) throws -> Data {
        var store = ProfileStore(first: SetupProfile(name: "A"))
        try store.create(name: "B")
        var json = try #require(JSONSerialization.jsonObject(with: JSONEncoder().encode(store)) as? [String: Any])
        var profiles = try #require(json["profiles"] as? [[String: Any]])
        profiles[index]["name"] = nil
        json["profiles"] = profiles
        let data = try JSONSerialization.data(withJSONObject: json)
        d.set(data, forKey: "setupProfiles")
        return data
    }

    /// One damaged profile doesn't take the other with it.
    /// - Parameters:
    ///   - damaged: Which profile is damaged: 0 or 1.
    ///   - left: The name of the one that is left.
    /// - Throws: When the profiles can't be prepared.
    @Test(arguments: [(0, "B"), (1, "A")])
    func oneDamagedProfileDoesNotCostTheOthers(damaged: Int, left: String) throws {
        let d = Self.defaults()
        let data = try Self.saveDamaged(d, profile: damaged)
        var store = ProfilePersistence.load(from: d)
        #expect(store.profiles.map(\.name) == [left])
        #expect(store.activeID == store.profiles[0].id)
        #expect(d.data(forKey: "setupProfiles.unreadable") == data, "The damaged data is kept")
        store.active.name = "Changed"
        #expect(store.profiles[0].name == "Changed")
        #expect(ProfilePersistence.load(from: d).profiles.map(\.name) == [left])
    }

    /// Profiles that can't be read are kept under another name.
    /// - Parameter json: What is saved.
    @Test(arguments: ["{", "{\"profiles\":[],\"activeID\":\"6F9619FF-8B86-D011-B42D-00C04FC964FF\"}"])
    func unreadableProfilesAreKeptAside(json: String) {
        let d = Self.defaults()
        d.set(Data(json.utf8), forKey: "setupProfiles")
        #expect(ProfilePersistence.load(from: d).profiles.map(\.name) == ["My Telescope"])
        #expect(d.data(forKey: "setupProfiles.unreadable") == Data(json.utf8))
    }

    /// Good profiles are not copied.
    @Test func aGoodStoreIsNotKeptAside() {
        let d = Self.defaults()
        ProfilePersistence.save(ProfileStore(first: SetupProfile(name: "A")), to: d)
        _ = ProfilePersistence.load(from: d)
        #expect(d.data(forKey: "setupProfiles.unreadable") == nil)
    }
}
