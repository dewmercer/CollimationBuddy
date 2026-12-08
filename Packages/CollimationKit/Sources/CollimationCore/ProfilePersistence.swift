import Foundation

/// Saves the telescope profiles in UserDefaults, and on first use builds the first profile from
/// the single setup that earlier versions saved.
public enum ProfilePersistence {
    static let key = "setupProfiles"
    public static let firstProfileName = "My Telescope"

    /// Keys earlier versions used for what is now in a profile.
    enum Legacy {
        static let calibrations = "screwCalibrations"
        static let rotation = "imageRotation"
        static let flipHorizontal = "imageFlipHorizontal"
        static let flipVertical = "imageFlipVertical"
        static let cameraSettings = "cameraSettings"
        static let mountCalibration = "mountCalibration"
        static let all = [calibrations, rotation, flipHorizontal, flipVertical, cameraSettings, mountCalibration]
    }

    public static func load(from defaults: UserDefaults) -> ProfileStore {
        if let data = defaults.data(forKey: key), let store = try? JSONDecoder().decode(ProfileStore.self, from: data) {
            return store
        }
        let store = ProfileStore(first: migrated(from: defaults))
        save(store, to: defaults)
        for k in Legacy.all { defaults.removeObject(forKey: k) }
        return store
    }

    public static func save(_ store: ProfileStore, to defaults: UserDefaults) {
        if let data = try? JSONEncoder().encode(store) { defaults.set(data, forKey: key) }
    }

    private static func migrated(from defaults: UserDefaults) -> SetupProfile {
        var calibrations = defaults.data(forKey: Legacy.calibrations)
            .flatMap { try? JSONDecoder().decode([ScrewCalibration].self, from: $0) } ?? []
        var mount = defaults.data(forKey: Legacy.mountCalibration)
            .flatMap { try? JSONDecoder().decode(MountCalibration.self, from: $0) }
        let orientation: ImageOrientation
        if let raw = defaults.object(forKey: Legacy.rotation) as? Int, let rotation = ImageRotation(rawValue: raw) {
            orientation = ImageOrientation(rotation: rotation, flipHorizontal: defaults.bool(forKey: Legacy.flipHorizontal),
                                           flipVertical: defaults.bool(forKey: Legacy.flipVertical))
        } else {
            // Saved before image rotation existed: those calibrations were learned on unrotated
            // frames, so turn them to match the default rotation.
            orientation = ImageOrientation(rotation: .default)
            calibrations = calibrations.map { $0.rotated(by: .default) }
            mount = mount?.rotated(by: .default)
        }
        let camera = defaults.data(forKey: Legacy.cameraSettings)
            .flatMap { try? JSONDecoder().decode(CameraSettings.self, from: $0) } ?? .default
        return SetupProfile(name: firstProfileName, calibrations: calibrations, orientation: orientation,
                            cameraSettings: camera, mountCalibration: mount)
    }
}
