import Foundation
import Testing
@testable import CollimationCore

struct SetupProfileTests {
    static let calibration = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)])

    static func store() -> ProfileStore {
        ProfileStore(first: SetupProfile(name: "My Telescope", calibrations: [calibration],
                                         orientation: ImageOrientation(rotation: .upsideDown)))
    }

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

    @Test func rejectsEmptyAndDuplicateNames() {
        var store = Self.store()
        #expect(throws: ProfileError.emptyName) { try store.create(name: "   ") }
        #expect(throws: ProfileError.duplicateName) { try store.create(name: " my telescope") }
        #expect(store.profiles.count == 1)
    }

    @Test func selectSwitchesAndIgnoresUnknownIDs() throws {
        var store = Self.store()
        let a = store.activeID
        try store.create(name: "B")
        store.select(a)
        #expect(store.activeID == a)
        store.select(UUID())
        #expect(store.activeID == a)
    }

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

    @Test func refusesToDeleteLastProfile() {
        var store = Self.store()
        #expect(throws: ProfileError.lastProfile) { try store.delete(store.activeID) }
        #expect(store.profiles.count == 1)
    }

    @Test func activeSetterWritesBack() throws {
        var store = Self.store()
        let a = store.activeID
        try store.create(name: "B")
        store.active.orientation.flipVertical = true
        #expect(store.profiles.first { $0.id == store.activeID }?.orientation.flipVertical == true)
        #expect(store.profiles.first { $0.id == a }?.orientation.flipVertical == false)
    }

    @Test func roundTripsThroughJSON() throws {
        var store = Self.store()
        try store.create(name: "B")
        let data = try JSONEncoder().encode(store)
        #expect(try JSONDecoder().decode(ProfileStore.self, from: data) == store)
    }
}
