// Packages/CollimationKit/Sources/CollimationCore/SharedCalibrations.swift
//
// Purpose:
//   The file through which Collimation Buddy lets other apps of the same developer, on the same
//   device, read the telescope calibrations. The format is described in
//   docs/SHARED_CALIBRATIONS.md. This file needs only Foundation and nothing else from the app, so
//   it can be copied into another app as it is.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// The calibrations of all telescopes, as other apps read them. Collimation Buddy is the only app that
/// writes them.
public struct SharedCalibrations: Codable, Sendable, Equatable {
    /// The App Group that an app must belong to. Also in project.yml, twice.
    public static let appGroup = "group.org.davemercer.telescope"
    /// Where the file is within the group's folder.
    public static let path = "Library/Application Support/TelescopeCalibrations.json"
    /// The version of the format that this code reads and writes. It goes up only when older readers would
    /// misunderstand the file; a new optional field doesn't change it.
    public static let currentVersion = 1

    /// The version of the format. Valid range: 1 or more.
    public var version = SharedCalibrations.currentVersion
    /// The kind of device it was measured with: "iPhone", "iPad" or "Mac".
    public var device: String
    /// The `id` of the telescope in use.
    public var activeTelescope: UUID
    /// All telescopes, also those without a calibration.
    public var telescopes: [Telescope]

    /// One telescope.
    public struct Telescope: Codable, Sendable, Equatable, Identifiable {
        /// Stays the same for as long as the telescope exists.
        public var id: UUID
        /// The name the user gave it.
        public var name: String
        /// How the camera's image was turned and mirrored when the vectors below were measured.
        public var image: Orientation
        /// What the collimation screws do, at most one per mode; empty when not calibrated.
        public var screws: [Screws]
        /// How the mount moves the star, or nil when not calibrated.
        public var mount: Mount?
    }

    /// How the camera's image is turned first and then mirrored.
    public struct Orientation: Codable, Sendable, Equatable {
        /// The clockwise turn in degrees: 0, 90, 180 or 270.
        public var rotation: Int
        /// Whether it is mirrored left to right.
        public var flipHorizontal: Bool
        /// Whether it is mirrored top to bottom.
        public var flipVertical: Bool
    }

    /// A direction in the turned and mirrored image: x to the right, y down.
    public struct Vector: Codable, Sendable, Equatable {
        /// The part to the right.
        public var x: Double
        /// The part down.
        public var y: Double
    }

    /// How far one full turn (tightening) of each screw moves the measured error.
    public struct Screws: Codable, Sendable, Equatable {
        /// "coarse" (the error is the shadow's offset divided by the ring's radius) or "fine" (the
        /// asymmetry of the rings' brightness).
        public var mode: String
        /// When it was measured.
        public var measuredAt: Date
        /// The screw the user chose as A.
        public var a: Vector
        /// The next screw clockwise, seen from the front of the telescope.
        public var b: Vector
        /// The last screw.
        public var c: Vector
    }

    /// How the mount moves the star in the image.
    public struct Mount: Codable, Sendable, Equatable {
        /// When it was measured.
        public var measuredAt: Date
        /// The hand-control rate the axes were moved at. Valid range: 1 to 9.
        public var rate: Int
        /// The nominal speed of that rate, in arcseconds per second.
        public var arcsecondsPerSecond: Double
        /// The camera's zoom while measuring; the speeds in pixels grow in proportion to it. Above 0.
        public var zoom: Double
        /// The camera's lens while measuring: "wide" or "telephoto".
        public var lens: String
        /// The azimuth axis.
        public var azimuth: Axis
        /// The altitude axis.
        public var altitude: Axis
    }

    /// One axis of the mount.
    public struct Axis: Codable, Sendable, Equatable {
        /// The star's speed when the axis moves in the positive direction, in pixels of the app's image.
        public var pixelsPerSecond: Vector
        /// The slack in the gears in arcseconds, 0 when too little to matter, or nil when not measured.
        public var backlashArcseconds: Double?
    }

    /// Why the calibrations can't be read.
    public enum ReadError: Error, Equatable {
        /// A newer app wrote a version that this code doesn't know; the value is that version.
        case newerVersion(Int)
    }

    /// Where the file is on this device. It may not exist yet.
    /// - Returns: The file, or nil when this app doesn't belong to the App Group.
    public static func file() -> URL? {
        FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: appGroup)?.appending(path: path)
    }

    /// Reads the calibrations.
    /// - Parameter file: The file, from `file()`.
    /// - Returns: The calibrations.
    /// - Throws: `ReadError.newerVersion` when the format is too new, `DecodingError` when the file is
    ///   damaged, or a Cocoa error when it doesn't exist or can't be read.
    public static func read(from file: URL) throws -> SharedCalibrations {
        /// The only field that every version has.
        struct Header: Decodable { let version: Int }
        let data = try Data(contentsOf: file)
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let version = try decoder.decode(Header.self, from: data).version
        guard version <= currentVersion else { throw ReadError.newerVersion(version) }
        return try decoder.decode(SharedCalibrations.self, from: data)
    }

    /// Writes the calibrations, replacing the file in one step so that a reader never sees half of it.
    /// - Parameter file: The file, from `file()`; its folder is made when it doesn't exist.
    /// - Throws: `EncodingError` when a number is not finite, or a Cocoa error when the file can't be written.
    func write(to file: URL) throws {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = .iso8601
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        let data = try encoder.encode(self)
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: file, options: .atomic)
    }
}
