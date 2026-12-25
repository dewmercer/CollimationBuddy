// Packages/CollimationKit/Sources/CollimationCore/CalibrationSharing.swift
//
// Purpose:
//   Keeps the file that other apps read (SharedCalibrations.swift) in step with the telescope
//   profiles, and leaves out what was calibrated with the simulated star.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

extension SharedCalibrations {
    /// What other apps get to see of the profiles.
    /// - Parameters:
    ///   - store: The profiles.
    ///   - device: The kind of device, such as "iPhone".
    ///   - simulated: The dates of the calibrations to leave out, because the star was simulated.
    init(_ store: ProfileStore, device: String, leavingOut simulated: Set<Date> = []) {
        self.init(device: device, activeTelescope: store.activeID, telescopes: store.profiles.map { profile in
            Telescope(id: profile.id, name: profile.name,
                      image: Orientation(rotation: profile.orientation.rotation.rawValue,
                                         flipHorizontal: profile.orientation.flipHorizontal,
                                         flipVertical: profile.orientation.flipVertical),
                      screws: profile.calibrations.filter { !simulated.contains($0.date) }.compactMap { Screws($0) },
                      mount: profile.mountCalibration.flatMap { simulated.contains($0.date) ? nil : Mount($0) })
        })
    }
}

extension SharedCalibrations.Vector {
    /// A vector of the app's own kind.
    /// - Parameter p: The vector.
    init(_ p: Point2) { self.init(x: p.x, y: p.y) }
}

extension SharedCalibrations.Screws {
    /// A screw calibration, or nil when a screw is missing (a damaged file).
    /// - Parameter c: The app's calibration.
    init?(_ c: ScrewCalibration) {
        guard let a = c.responses[.a], let b = c.responses[.b], let third = c.responses[.c] else { return nil }
        self.init(mode: c.mode.rawValue, measuredAt: c.date, a: .init(a), b: .init(b), c: .init(third))
    }
}

extension SharedCalibrations.Mount {
    /// A mount calibration, or nil when an axis is missing (a damaged file).
    /// - Parameter c: The app's calibration.
    init?(_ c: MountCalibration) {
        guard let azimuth = c.responses[.azimuth], let altitude = c.responses[.altitude] else { return nil }
        self.init(measuredAt: c.date, rate: c.rate, arcsecondsPerSecond: SlewRate.speed(c.rate), zoom: c.zoom,
                  lens: c.lens.rawValue,
                  azimuth: .init(pixelsPerSecond: .init(azimuth), backlashArcseconds: c.backlash?[.azimuth]),
                  altitude: .init(pixelsPerSecond: .init(altitude), backlashArcseconds: c.backlash?[.altitude]))
    }
}

/// Shares the calibrations with the developer's other apps on this device, one way: the app never reads
/// the file back, so nothing another app does to it can harm the profiles.
public struct CalibrationSharing {
    /// Where the dates of the calibrations made with the simulated star are kept.
    static let simulatedKey = "simulatedCalibrationDates"

    /// The app's settings.
    private let defaults: UserDefaults
    /// The file to write, or nil when there is no App Group (an unsigned build).
    private let file: URL?
    /// The kind of device.
    private let device: String
    /// When the calibrations made with the simulated star were measured. Profiles don't record it, and a
    /// calibration keeps its date when the image is turned.
    private var simulated: Set<Date>
    /// What the file holds, or nil when this run of the app hasn't written it yet.
    private var written: SharedCalibrations?

    /// Prepares sharing; nothing is written yet.
    /// - Parameters:
    ///   - defaults: The app's settings.
    ///   - file: The file to write, or nil to share nothing.
    ///   - device: The kind of device, such as "iPhone".
    public init(defaults: UserDefaults, file: URL?, device: String) {
        self.defaults = defaults
        self.file = file
        self.device = device
        let saved = defaults.array(forKey: Self.simulatedKey) as? [Double] ?? []
        simulated = Set(saved.map(Date.init(timeIntervalSinceReferenceDate:)))
    }

    /// Remembers which calibrations a change with the simulated star has added.
    /// - Parameters:
    ///   - old: The profile before the change.
    ///   - new: The profile after it.
    public mutating func noteSimulated(from old: SetupProfile, to new: SetupProfile) {
        let added = Self.dates(new).subtracting(Self.dates(old))
        guard !added.isEmpty else { return }
        simulated.formUnion(added)
        saveSimulated()
    }

    /// Writes the file when what it should hold has changed. When that fails, the next change tries again.
    /// - Parameter store: The profiles.
    public mutating func share(_ store: ProfileStore) {
        let left = simulated.intersection(store.profiles.flatMap(Self.dates))
        if left != simulated { // some were replaced or deleted
            simulated = left
            saveSimulated()
        }
        let shared = SharedCalibrations(store, device: device, leavingOut: simulated)
        guard let file, shared != written else { return }
        written = (try? shared.write(to: file)) == nil ? nil : shared
    }

    /// Saves which calibrations are simulated.
    private func saveSimulated() {
        defaults.set(simulated.map(\.timeIntervalSinceReferenceDate).sorted(), forKey: Self.simulatedKey)
    }

    /// When a profile's calibrations were measured.
    /// - Parameter profile: The profile.
    /// - Returns: The dates.
    private static func dates(_ profile: SetupProfile) -> Set<Date> {
        Set(profile.calibrations.map(\.date) + [profile.mountCalibration?.date].compactMap { $0 })
    }
}
