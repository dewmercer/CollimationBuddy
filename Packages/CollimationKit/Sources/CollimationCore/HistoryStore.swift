// Packages/CollimationKit/Sources/CollimationCore/HistoryStore.swift
//
// Purpose:
//   Keeps the log of collimation sessions with their before and after pictures on disk.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// The collimation history on the scope-camera iPhone: `history.json` plus a JPEG before/after
/// picture per entry, in one folder. Used from the main actor only.
public final class HistoryStore: @unchecked Sendable {
    private let directory: URL
    private var all: [SessionLogEntry] = []
    /// False while history.json exists but can't be read: writing would replace what it holds.
    private var canWrite = true

    /// Opens the history in `directory`, creating the folder when it is missing. Damaged entries
    /// are left out, and the file they are in is copied to `history.json.unreadable-…` first.
    /// - Parameter directory: The folder to keep the history in.
    public init(directory: URL) {
        self.directory = directory
        let files = FileManager.default
        try? files.createDirectory(at: directory, withIntermediateDirectories: true)
        let file = directory.appendingPathComponent("history.json")
        guard files.fileExists(atPath: file.path) else { return }
        guard let data = try? Data(contentsOf: file) else {
            canWrite = false
            return
        }
        /// Never fails to decode, so that the entries after a damaged one are read too.
        struct Item: Decodable {
            let entry: SessionLogEntry?
            /// Reads an entry, leaving it nil when it is damaged.
            init(from decoder: any Decoder) { entry = try? SessionLogEntry(from: decoder) }
        }
        let items = try? JSONDecoder().decode([Item].self, from: data)
        all = items?.compactMap(\.entry) ?? []
        guard items == nil || all.count < items!.count else { return }
        let copy = directory.appendingPathComponent("history.json.unreadable-\(UUID().uuidString.prefix(8))")
        canWrite = (try? data.write(to: copy)) != nil
        if canWrite { write() } // so that the next start doesn't copy it again
    }

    /// Application Support/History.
    /// - Returns: The history the app uses.
    public static func standard() -> HistoryStore {
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return HistoryStore(directory: support.appendingPathComponent("History", isDirectory: true))
    }

    /// Newest first.
    /// - Parameter profileID: The telescope profile.
    /// - Returns: Its entries.
    public func entries(for profileID: UUID) -> [SessionLogEntry] {
        all.filter { $0.profileID == profileID }.sorted { $0.started > $1.started }
    }

    /// Inserts or replaces by id. Pictures already saved stay marked (the caller's copy may predate them).
    /// - Parameter entry: The entry to save.
    public func save(_ entry: SessionLogEntry) {
        if let i = all.firstIndex(where: { $0.id == entry.id }) {
            var e = entry
            e.hasBeforePicture = e.hasBeforePicture || all[i].hasBeforePicture
            e.hasAfterPicture = e.hasAfterPicture || all[i].hasAfterPicture
            all[i] = e
        } else {
            all.append(entry)
        }
        write()
    }

    /// Saves a picture for an entry. Does nothing when there is no such entry or the file can't be written.
    /// - Parameters:
    ///   - jpeg: The picture's JPEG data.
    ///   - id: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    public func setPicture(_ jpeg: Data, for id: UUID, after: Bool) {
        guard let i = all.firstIndex(where: { $0.id == id }) else { return }
        guard (try? jpeg.write(to: pictureURL(id, after: after), options: .atomic)) != nil else { return }
        if after { all[i].hasAfterPicture = true } else { all[i].hasBeforePicture = true }
        write()
    }

    /// Reads an entry's picture.
    /// - Parameters:
    ///   - id: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    /// - Returns: The JPEG data, or nil when there is none.
    public func picture(for id: UUID, after: Bool) -> Data? {
        try? Data(contentsOf: pictureURL(id, after: after))
    }

    /// Deletes an entry and its pictures.
    /// - Parameter id: The entry.
    public func delete(_ id: UUID) {
        removePictures(id)
        all.removeAll { $0.id == id }
        write()
    }

    /// Deletes every entry of a telescope profile, with their pictures.
    /// - Parameter profileID: The profile.
    public func deleteAll(profileID: UUID) {
        for e in all where e.profileID == profileID { removePictures(e.id) }
        all.removeAll { $0.profileID == profileID }
        write()
    }

    /// Where an entry's picture is kept.
    /// - Parameters:
    ///   - id: The entry.
    ///   - after: True for the picture after collimating, false for the one before.
    /// - Returns: The file's address; the file needn't exist.
    private func pictureURL(_ id: UUID, after: Bool) -> URL {
        directory.appendingPathComponent("\(id.uuidString)-\(after ? "after" : "before").jpg")
    }

    /// Deletes both pictures of an entry, if they exist.
    /// - Parameter id: The entry.
    private func removePictures(_ id: UUID) {
        try? FileManager.default.removeItem(at: pictureURL(id, after: false))
        try? FileManager.default.removeItem(at: pictureURL(id, after: true))
    }

    /// Writes the list of entries, unless the existing file must not be overwritten.
    private func write() {
        if canWrite, let data = try? JSONEncoder().encode(all) {
            try? data.write(to: directory.appendingPathComponent("history.json"), options: .atomic)
        }
    }
}
