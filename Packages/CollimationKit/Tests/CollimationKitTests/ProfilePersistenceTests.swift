import Foundation
import Testing
@testable import CollimationCore

struct ProfilePersistenceTests {
    static let screw = ScrewCalibration(mode: .coarse, responses: [.a: Point2(1, 0), .b: Point2(0, 2), .c: Point2(-1, -1)])
    static let mount = MountCalibration(responses: [.azimuth: Point2(5, 0), .altitude: Point2(0, -5)], rate: 3, zoom: 1, lens: .wide)
    static let legacyKeys = ["screwCalibrations", "imageRotation", "imageFlipHorizontal", "imageFlipVertical",
                             "cameraSettings", "mountCalibration"]

    static func defaults() -> UserDefaults { UserDefaults(suiteName: "test-\(UUID())")! }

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

    @Test func migratesPreRotationInstall() throws {
        let d = Self.defaults()
        try Self.setLegacy(d, rotation: nil)
        let p = ProfilePersistence.load(from: d).active
        #expect(p.orientation == ImageOrientation(rotation: .default))
        #expect(p.calibrations == [Self.screw.rotated(by: .default)])
        #expect(p.mountCalibration == Self.mount.rotated(by: .default))
    }

    @Test func freshInstallGetsDefaultProfile() {
        let p = ProfilePersistence.load(from: Self.defaults()).active
        #expect(p.name == "My Telescope")
        #expect(p.orientation == ImageOrientation(rotation: .default))
        #expect(p.calibrations.isEmpty)
        #expect(p.mountCalibration == nil)
        #expect(p.cameraSettings == .default)
    }

    @Test func freshInstallUsesGivenDefaultOrientation() {
        let d = Self.defaults()
        let p = ProfilePersistence.load(from: d, defaultOrientation: ImageOrientation(rotation: .none)).active
        #expect(p.orientation == ImageOrientation(rotation: .none))
        // Saved, so a later load without the argument keeps it.
        #expect(ProfilePersistence.load(from: d).active.orientation == ImageOrientation(rotation: .none))
    }

    @Test func loadsSavedStoreUnchanged() throws {
        let d = Self.defaults()
        var store = ProfileStore(first: SetupProfile(name: "A"))
        try store.create(name: "B")
        ProfilePersistence.save(store, to: d)
        #expect(ProfilePersistence.load(from: d) == store)
    }

    /// Saves two profiles, "A" and "B" (active), with A's or B's name damaged.
    /// - Returns: The bytes saved.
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

    @Test(arguments: ["{", "{\"profiles\":[],\"activeID\":\"6F9619FF-8B86-D011-B42D-00C04FC964FF\"}"])
    func unreadableProfilesAreKeptAside(json: String) {
        let d = Self.defaults()
        d.set(Data(json.utf8), forKey: "setupProfiles")
        #expect(ProfilePersistence.load(from: d).profiles.map(\.name) == ["My Telescope"])
        #expect(d.data(forKey: "setupProfiles.unreadable") == Data(json.utf8))
    }

    @Test func aGoodStoreIsNotKeptAside() {
        let d = Self.defaults()
        ProfilePersistence.save(ProfileStore(first: SetupProfile(name: "A")), to: d)
        _ = ProfilePersistence.load(from: d)
        #expect(d.data(forKey: "setupProfiles.unreadable") == nil)
    }
}
