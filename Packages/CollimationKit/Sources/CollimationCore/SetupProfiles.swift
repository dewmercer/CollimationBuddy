// Packages/CollimationKit/Sources/CollimationCore/SetupProfiles.swift
//
// Purpose:
//   Telescope profiles: the calibrations, orientation and camera settings of each telescope, and
//   which one is in use.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// Everything that belongs to one telescope: change telescopes and all of it changes.
public struct SetupProfile: Codable, Sendable, Equatable, Identifiable {
    public var id: UUID
    public var name: String
    /// Screw calibrations, one per analysis mode.
    public var calibrations: [ScrewCalibration]
    public var orientation: ImageOrientation
    /// Real-camera settings (the simulated star keeps its own, outside profiles).
    public var cameraSettings: CameraSettings
    public var mountCalibration: MountCalibration?
    /// Where the screws are on the picture, or nil until the user has shown it.
    public var screwPlacement: ScrewPlacement?

    /// A telescope profile.
    /// - Parameters:
    ///   - id: The profile's identifier.
    ///   - name: The name the user gave it.
    ///   - calibrations: What the screws do, for each analysis mode calibrated.
    ///   - orientation: How to turn and mirror the image.
    ///   - cameraSettings: The camera settings to start with.
    ///   - mountCalibration: How the mount moves the star, or nil when not calibrated.
    ///   - screwPlacement: Where the screws are on the picture, or nil when not shown yet.
    public init(id: UUID = UUID(), name: String, calibrations: [ScrewCalibration] = [],
                orientation: ImageOrientation = ImageOrientation(), cameraSettings: CameraSettings = .default,
                mountCalibration: MountCalibration? = nil, screwPlacement: ScrewPlacement? = nil) {
        self.id = id
        self.name = name
        self.calibrations = calibrations
        self.orientation = orientation
        self.cameraSettings = cameraSettings
        self.mountCalibration = mountCalibration
        self.screwPlacement = screwPlacement
    }
}

/// What a remote needs to list profiles.
public struct ProfileSummary: Codable, Sendable, Equatable, Identifiable {
    public var id: UUID
    public var name: String

    /// A profile as it is shown in a list.
    /// - Parameters:
    ///   - id: The profile's identifier.
    ///   - name: Its name.
    public init(id: UUID, name: String) {
        self.id = id
        self.name = name
    }
}

public enum ProfileError: Error, Equatable, LocalizedError {
    case emptyName, duplicateName, lastProfile

    public var errorDescription: String? {
        switch self {
        case .emptyName: "Enter a name for the profile."
        case .duplicateName: "A profile with that name already exists."
        case .lastProfile: "The last profile can't be deleted."
        }
    }
}

/// The telescope profiles and which one is in use. There is always at least one.
public struct ProfileStore: Codable, Sendable, Equatable {
    public private(set) var profiles: [SetupProfile]
    public private(set) var activeID: UUID

    /// A store with one profile, which is active.
    /// - Parameter first: The profile.
    public init(first: SetupProfile) {
        profiles = [first]
        activeID = first.id
    }

    private enum CodingKeys: String, CodingKey { case profiles, activeID }

    /// Profiles that repeat an earlier one's id (a damaged file) get their own: selecting and deleting go by id.
    /// - Parameter decoder: Where to read from.
    /// - Throws: `DecodingError` when the data is damaged or holds no profiles.
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        guard let store = ProfileStore(try c.decode([SetupProfile].self, forKey: .profiles),
                                       activeID: try c.decode(UUID.self, forKey: .activeID)) else {
            throw DecodingError.dataCorruptedError(forKey: .profiles, in: c, debugDescription: "There are no profiles.")
        }
        self = store
    }

    /// - Parameters:
    ///   - profiles: The profiles as saved. Nil is returned when there are none.
    ///   - activeID: The active one's id; when it matches none, the first becomes active.
    private init?(_ profiles: [SetupProfile], activeID: UUID?) {
        guard let first = profiles.first else { return nil }
        self.profiles = profiles
        var seen: Set<UUID> = []
        for i in profiles.indices where !seen.insert(profiles[i].id).inserted { self.profiles[i].id = UUID() }
        self.activeID = activeID.flatMap { seen.contains($0) ? $0 : nil } ?? first.id
    }

    /// The profiles that can still be read from a damaged store.
    /// - Parameter data: The JSON of a store.
    /// - Returns: A store with the undamaged profiles, or nil when there are none.
    static func salvaged(from data: Data) -> ProfileStore? {
        struct Damaged: Decodable {
            /// Never fails to decode, so that the profiles after a damaged one are read too.
            struct Item: Decodable {
                let profile: SetupProfile?
                /// Reads a profile, leaving it nil when it is damaged.
                init(from decoder: any Decoder) { profile = try? SetupProfile(from: decoder) }
            }
            let profiles: [Item]
            let activeID: UUID?
            /// Reads the profiles one by one, so that a damaged one doesn't take the others with it.
            init(from decoder: any Decoder) throws {
                let c = try decoder.container(keyedBy: CodingKeys.self)
                profiles = try c.decode([Item].self, forKey: .profiles)
                activeID = try? c.decode(UUID.self, forKey: .activeID)
            }
        }
        guard let damaged = try? JSONDecoder().decode(Damaged.self, from: data) else { return nil }
        return ProfileStore(damaged.profiles.compactMap(\.profile), activeID: damaged.activeID)
    }

    public var active: SetupProfile {
        get { profiles.first { $0.id == activeID } ?? profiles[0] }
        set {
            guard let i = profiles.firstIndex(where: { $0.id == activeID }) else { return }
            profiles[i] = newValue
            profiles[i].id = activeID
        }
    }

    public var summaries: [ProfileSummary] { profiles.map { ProfileSummary(id: $0.id, name: $0.name) } }

    /// Adds a fresh (uncalibrated) profile and makes it active. `orientation` is the platform's
    /// default (the Mac shows its camera unrotated), as in `ProfilePersistence.load`.
    /// - Parameters:
    ///   - name: The name; spaces around it are dropped.
    ///   - orientation: The orientation to start with.
    /// - Returns: The new profile.
    /// - Throws: `ProfileError.emptyName` without a name, `ProfileError.duplicateName` when another profile
    ///   has it.
    @discardableResult
    public mutating func create(name: String, orientation: ImageOrientation = ImageOrientation()) throws -> SetupProfile {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { throw ProfileError.emptyName }
        guard !profiles.contains(where: { $0.name.caseInsensitiveCompare(name) == .orderedSame }) else {
            throw ProfileError.duplicateName
        }
        let profile = SetupProfile(name: name, orientation: orientation)
        profiles.append(profile)
        activeID = profile.id
        return profile
    }

    /// Makes a profile the active one. Does nothing when there is no such profile.
    /// - Parameter id: The profile.
    public mutating func select(_ id: UUID) {
        if profiles.contains(where: { $0.id == id }) { activeID = id }
    }

    /// Deleting the active profile makes the first remaining one active.
    /// - Parameter id: The profile to delete.
    /// - Throws: `ProfileError.lastProfile` when it is the only one.
    public mutating func delete(_ id: UUID) throws {
        guard profiles.count > 1 else { throw ProfileError.lastProfile }
        profiles.removeAll { $0.id == id }
        if id == activeID { activeID = profiles[0].id }
    }
}
