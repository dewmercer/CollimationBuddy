// Packages/CollimationKit/Sources/CollimationCore/ProfilePersistence.swift
//
// Purpose:
//   Saves the telescope profiles in the app's settings and reads them back, also from what earlier
//   versions saved.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Saves the telescope profiles in UserDefaults, and on first use builds the first profile from
/// the single setup that earlier versions saved.
public enum ProfilePersistence {
    /// Where the profiles are kept.
    static let key = "setupProfiles"
    /// Where saved profiles that could not be read completely are kept, so they are not lost.
    static let unreadableKey = key + ".unreadable"
    /// Name of the profile that is made when there is none.
    public static let firstProfileName = "My Telescope"

    /// Keys earlier versions used for what is now in a profile.
    enum Legacy {
        /// The screw calibrations.
        static let calibrations = "screwCalibrations"
        /// How far the image was turned.
        static let rotation = "imageRotation"
        /// Whether the image was mirrored left to right.
        static let flipHorizontal = "imageFlipHorizontal"
        /// Whether the image was mirrored top to bottom.
        static let flipVertical = "imageFlipVertical"
        /// The camera settings.
        static let cameraSettings = "cameraSettings"
        /// The mount calibration.
        static let mountCalibration = "mountCalibration"
        /// All the old settings.
        static let all = [calibrations, rotation, flipHorizontal, flipVertical, cameraSettings, mountCalibration]
    }

    /// Loads the saved profiles. When some are damaged, the others are kept, and what was saved is
    /// copied to `setupProfiles.unreadable` first.
    ///
    /// `defaultOrientation` is used when nothing was saved: the iPhone turns its landscape sensor
    /// upright, while a camera on the Mac needs no turn.
    /// - Parameters:
    ///   - defaults: The app's settings.
    ///   - defaultOrientation: The orientation of a new profile.
    /// - Returns: The profiles; there is always at least one.
    public static func load(from defaults: UserDefaults,
                            defaultOrientation: ImageOrientation = ImageOrientation()) -> ProfileStore {
        if let data = defaults.data(forKey: key) {
            if let store = try? JSONDecoder().decode(ProfileStore.self, from: data) { return store }
            defaults.set(data, forKey: unreadableKey)
            if let store = ProfileStore.salvaged(from: data) {
                save(store, to: defaults)
                return store
            }
        }
        let store = ProfileStore(first: migrated(from: defaults, defaultOrientation: defaultOrientation))
        save(store, to: defaults)
        for k in Legacy.all { defaults.removeObject(forKey: k) }
        return store
    }

    /// Saves the profiles.
    /// - Parameters:
    ///   - store: The profiles.
    ///   - defaults: The app's settings.
    public static func save(_ store: ProfileStore, to defaults: UserDefaults) {
        if let data = try? JSONEncoder().encode(store) { defaults.set(data, forKey: key) }
    }

    /// Makes the first profile from the settings of versions that had no profiles.
    /// - Parameters:
    ///   - defaults: The app's settings.
    ///   - defaultOrientation: The orientation to use when none was saved.
    /// - Returns: The profile; a new one when nothing was saved.
    private static func migrated(from defaults: UserDefaults, defaultOrientation: ImageOrientation) -> SetupProfile {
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
            // frames, so turn them to match the default orientation.
            orientation = defaultOrientation
            calibrations = calibrations.map { $0.transformed(by: orientation.transform) }
            mount = mount?.transformed(by: orientation.transform)
        }
        let camera = defaults.data(forKey: Legacy.cameraSettings)
            .flatMap { try? JSONDecoder().decode(CameraSettings.self, from: $0) } ?? .default
        return SetupProfile(name: firstProfileName, calibrations: calibrations, orientation: orientation,
                            cameraSettings: camera, mountCalibration: mount)
    }
}
