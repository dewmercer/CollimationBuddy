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

    public init(id: UUID = UUID(), name: String, calibrations: [ScrewCalibration] = [],
                orientation: ImageOrientation = ImageOrientation(), cameraSettings: CameraSettings = .default,
                mountCalibration: MountCalibration? = nil) {
        self.id = id
        self.name = name
        self.calibrations = calibrations
        self.orientation = orientation
        self.cameraSettings = cameraSettings
        self.mountCalibration = mountCalibration
    }
}

/// What a remote needs to list profiles.
public struct ProfileSummary: Codable, Sendable, Equatable, Identifiable {
    public var id: UUID
    public var name: String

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

    public init(first: SetupProfile) {
        profiles = [first]
        activeID = first.id
    }

    private enum CodingKeys: String, CodingKey { case profiles, activeID }

    /// Profiles that repeat an earlier one's id (a damaged file) get their own: selecting and deleting go by id.
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        profiles = try c.decode([SetupProfile].self, forKey: .profiles)
        activeID = try c.decode(UUID.self, forKey: .activeID)
        var seen: Set<UUID> = []
        for i in profiles.indices where !seen.insert(profiles[i].id).inserted { profiles[i].id = UUID() }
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

    public mutating func select(_ id: UUID) {
        if profiles.contains(where: { $0.id == id }) { activeID = id }
    }

    /// Deleting the active profile makes the first remaining one active.
    public mutating func delete(_ id: UUID) throws {
        guard profiles.count > 1 else { throw ProfileError.lastProfile }
        profiles.removeAll { $0.id == id }
        if id == activeID { activeID = profiles[0].id }
    }
}
