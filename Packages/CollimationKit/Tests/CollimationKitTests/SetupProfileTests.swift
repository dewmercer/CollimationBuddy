// Packages/CollimationKit/Tests/CollimationKitTests/SetupProfileTests.swift
//
// Purpose:
//   Tests for adding, choosing and deleting telescope profiles.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct SetupProfileTests {
    /// A screw calibration.
    static let calibration = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)])

    /// A store with one calibrated profile.
    /// - Returns: The store.
    static func store() -> ProfileStore {
        ProfileStore(first: SetupProfile(name: "My Telescope", calibrations: [calibration],
                                         orientation: ImageOrientation(rotation: .upsideDown)))
    }

    /// A new profile has its name trimmed, starts uncalibrated and becomes active.
    @Test func createTrimsNameStartsFreshAndBecomesActive() throws {
        var store = Self.store()
        let created = try store.create(name: "  Edge HD  ")
        #expect(store.activeID == created.id)
        #expect(store.active.name == "Edge HD")
        #expect(store.active.calibrations.isEmpty)
        #expect(store.active.orientation == ImageOrientation())
        #expect(store.active.cameraSettings == .default)
        #expect(store.active.mountCalibration == nil)
        #expect(store.profiles.count == 2)
    }

    /// The Mac passes its default (unrotated) orientation, the same one `ProfilePersistence`
    /// gives its first profile, so a new profile doesn't start turned 90°.
    @Test func createUsesGivenDefaultOrientation() throws {
        var store = Self.store()
        let unrotated = ImageOrientation(rotation: .none)
        let created = try store.create(name: "ZWO", orientation: unrotated)
        #expect(created.orientation == unrotated)
        #expect(store.active.orientation == unrotated)
        let defaults = UserDefaults(suiteName: "createUsesGivenDefaultOrientation")!
        defaults.removePersistentDomain(forName: "createUsesGivenDefaultOrientation")
        #expect(ProfilePersistence.load(from: defaults, defaultOrientation: unrotated).active.orientation == unrotated)
    }

    /// Names that are empty or taken are refused.
    @Test func rejectsEmptyAndDuplicateNames() {
        var store = Self.store()
        #expect(throws: ProfileError.emptyName) { try store.create(name: "   ") }
        #expect(throws: ProfileError.duplicateName) { try store.create(name: " my telescope") }
        #expect(store.profiles.count == 1)
    }

    /// A profile can be chosen; an unknown one is ignored.
    @Test func selectSwitchesAndIgnoresUnknownIDs() throws {
        var store = Self.store()
        let a = store.activeID
        try store.create(name: "B")
        store.select(a)
        #expect(store.activeID == a)
        store.select(UUID())
        #expect(store.activeID == a)
    }

    /// Deleting the active profile makes the first one left active.
    @Test func deleteActiveFallsBackToFirstRemaining() throws {
        var store = Self.store()
        let a = store.activeID
        let b = try store.create(name: "B")
        let c = try store.create(name: "C")
        try store.delete(c.id)
        #expect(store.activeID == a)
        #expect(store.profiles.count == 2)
        store.select(a)
        try store.delete(b.id)
        #expect(store.activeID == a)
        #expect(store.summaries == [ProfileSummary(id: a, name: "My Telescope")])
    }

    /// The last profile can't be deleted.
    @Test func refusesToDeleteLastProfile() {
        var store = Self.store()
        #expect(throws: ProfileError.lastProfile) { try store.delete(store.activeID) }
        #expect(store.profiles.count == 1)
    }

    /// Changing the active profile changes it in the list.
    @Test func activeSetterWritesBack() throws {
        var store = Self.store()
        let a = store.activeID
        try store.create(name: "B")
        store.active.orientation.flipVertical = true
        #expect(store.profiles.first { $0.id == store.activeID }?.orientation.flipVertical == true)
        #expect(store.profiles.first { $0.id == a }?.orientation.flipVertical == false)
    }

    /// Profiles that share an id in a damaged file get their own, so deleting one leaves the others.
    @Test func givesProfilesWithTheSameIDTheirOwn() throws {
        struct Saved: Encodable { let profiles: [SetupProfile]; let activeID: UUID }
        let a = SetupProfile(name: "A")
        let saved = Saved(profiles: [a, SetupProfile(id: a.id, name: "B"), SetupProfile(name: "C")], activeID: a.id)
        var store = try JSONDecoder().decode(ProfileStore.self, from: JSONEncoder().encode(saved))
        #expect(store.profiles.map(\.name) == ["A", "B", "C"])
        #expect(Set(store.profiles.map(\.id)).count == 3)
        #expect(store.active == a)
        try store.delete(a.id)
        #expect(store.profiles.map(\.name) == ["B", "C"])
        #expect(store.active.name == "B")
    }

    /// The profiles survive being saved and read.
    @Test func roundTripsThroughJSON() throws {
        var store = Self.store()
        try store.create(name: "B")
        let data = try JSONEncoder().encode(store)
        #expect(try JSONDecoder().decode(ProfileStore.self, from: data) == store)
    }
}
