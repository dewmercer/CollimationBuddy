// Packages/CollimationKit/Tests/CollimationKitTests/HistoryStoreTests.swift
//
// Purpose:
//   Tests for keeping the history on disk.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import Testing
@testable import CollimationCore

struct HistoryStoreTests {
    /// Two telescope profiles.
    static let a = UUID(), b = UUID()

    /// A folder that doesn't exist yet.
    /// - Returns: Its address.
    static func directory() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("history-\(UUID())", isDirectory: true)
    }

    /// An entry for the tests.
    /// - Parameters:
    ///   - profile: The telescope profile.
    ///   - seconds: When it started, in seconds since 1970.
    ///   - after: Whether it has a reading after collimating.
    /// - Returns: The entry.
    static func entry(_ profile: UUID = a, at seconds: Double, after: Bool = false) -> SessionLogEntry {
        SessionLogEntry(profileID: profile, started: Date(timeIntervalSince1970: seconds),
                        before: LoggedReading(mode: .coarse, error: 0.05, seeing: .fair),
                        after: after ? LoggedReading(mode: .coarse, error: 0.007, seeing: .good) : nil,
                        collimatedAt: after ? Date(timeIntervalSince1970: seconds + 600) : nil)
    }

    /// Saved entries come back after a restart, newest first.
    @Test func savesAndReloadsNewestFirst() {
        let dir = Self.directory()
        let older = Self.entry(at: 1000, after: true), newer = Self.entry(at: 2000)
        let store = HistoryStore(directory: dir)
        store.save(older)
        store.save(newer)
        #expect(HistoryStore(directory: dir).entries(for: Self.a) == [newer, older])
    }

    /// An entry that wasn't collimated comes back as such.
    @Test func entryWithoutAfterSurvivesReload() {
        let dir = Self.directory()
        let e = Self.entry(at: 1000)
        HistoryStore(directory: dir).save(e)
        #expect(HistoryStore(directory: dir).entries(for: Self.a) == [e])
    }

    /// Saving an entry again replaces it.
    @Test func savingAgainReplaces() {
        let store = HistoryStore(directory: Self.directory())
        var e = Self.entry(at: 1000)
        store.save(e)
        e.after = LoggedReading(mode: .fine, error: 0.01, seeing: nil)
        store.save(e)
        #expect(store.entries(for: Self.a) == [e])
    }

    /// Saving an entry again doesn't lose its pictures.
    @Test func savingAgainKeepsPictureFlags() {
        let store = HistoryStore(directory: Self.directory())
        var e = Self.entry(at: 1000)
        store.save(e)
        store.setPicture(Data([1]), for: e.id, after: false)
        e.after = LoggedReading(mode: .coarse, error: 0.007, seeing: nil) // the logger's copy has no flags
        store.save(e)
        #expect(store.entries(for: Self.a).first?.hasBeforePicture == true)
    }

    /// Saving a picture marks the entry, and the picture can be read.
    @Test func picturesSetFlagsAndReadBack() {
        let dir = Self.directory()
        let store = HistoryStore(directory: dir)
        let e = Self.entry(at: 1000)
        store.save(e)
        store.setPicture(Data([1, 2, 3]), for: e.id, after: false)
        let reloaded = HistoryStore(directory: dir)
        #expect(reloaded.picture(for: e.id, after: false) == Data([1, 2, 3]))
        #expect(reloaded.picture(for: e.id, after: true) == nil)
        #expect(reloaded.entries(for: Self.a).first?.hasBeforePicture == true)
        #expect(reloaded.entries(for: Self.a).first?.hasAfterPicture == false)
    }

    /// Deleting an entry deletes its pictures.
    @Test func deleteRemovesPictures() {
        let dir = Self.directory()
        let store = HistoryStore(directory: dir)
        let e = Self.entry(at: 1000)
        store.save(e)
        store.setPicture(Data([1]), for: e.id, after: false)
        store.setPicture(Data([2]), for: e.id, after: true)
        store.delete(e.id)
        #expect(store.entries(for: Self.a).isEmpty)
        #expect(!FileManager.default.fileExists(atPath: dir.appendingPathComponent("\(e.id.uuidString)-before.jpg").path))
        #expect(!FileManager.default.fileExists(atPath: dir.appendingPathComponent("\(e.id.uuidString)-after.jpg").path))
        #expect(HistoryStore(directory: dir).entries(for: Self.a).isEmpty)
    }

    /// Deleting one telescope's history leaves the others alone.
    @Test func deleteAllForProfileKeepsOthers() {
        let store = HistoryStore(directory: Self.directory())
        let ea = Self.entry(Self.a, at: 1000), eb = Self.entry(Self.b, at: 1500)
        store.save(ea)
        store.save(eb)
        store.setPicture(Data([1]), for: ea.id, after: false)
        store.deleteAll(profileID: Self.a)
        #expect(store.entries(for: Self.a).isEmpty)
        #expect(store.picture(for: ea.id, after: false) == nil)
        #expect(store.entries(for: Self.b) == [eb])
    }

    /// The files in `dir` that hold `data`.
    /// - Parameters:
    ///   - data: The contents to look for.
    ///   - dir: The folder.
    /// - Returns: The names of the files.
    /// - Throws: When the folder can't be read.
    static func copies(of data: Data, in dir: URL) throws -> [String] {
        try FileManager.default.contentsOfDirectory(atPath: dir.path)
            .filter { (try? Data(contentsOf: dir.appendingPathComponent($0))) == data }
    }

    /// One damaged entry doesn't take the others with it.
    @Test func oneDamagedEntryDoesNotCostTheOthers() throws {
        let dir = Self.directory()
        let file = dir.appendingPathComponent("history.json")
        let good = Self.entry(at: 1000)
        HistoryStore(directory: dir).save(good)
        var json = try #require(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [Any])
        json.append(["id": "damaged"])
        let damaged = try JSONSerialization.data(withJSONObject: json)
        try damaged.write(to: file)
        let store = HistoryStore(directory: dir)
        #expect(store.entries(for: Self.a) == [good])
        let newer = Self.entry(at: 2000)
        store.save(newer)
        #expect(HistoryStore(directory: dir).entries(for: Self.a) == [newer, good])
        #expect(try Self.copies(of: damaged, in: dir).count == 1, "The damaged file is kept")
    }

    /// A history that can't be read is kept under another name.
    @Test func anUnreadableHistoryIsKeptAside() throws {
        let dir = Self.directory()
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let junk = Data("[{".utf8)
        try junk.write(to: dir.appendingPathComponent("history.json"))
        let store = HistoryStore(directory: dir)
        #expect(store.entries(for: Self.a).isEmpty)
        store.save(Self.entry(at: 1000))
        #expect(try Self.copies(of: junk, in: dir).count == 1)
        #expect(HistoryStore(directory: dir).entries(for: Self.a).count == 1)
    }
}
