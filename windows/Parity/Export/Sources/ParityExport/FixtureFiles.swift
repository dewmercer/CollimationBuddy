// windows/Parity/Export/Sources/ParityExport/FixtureFiles.swift
// Purpose:
//   File handling shared by every exporter: writes that are recorded, PNG writes that keep an existing
//   file when its decoded pixels are unchanged, and the removal of fixture files the current case list no
//   longer produces.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import CollimationCore
import Foundation

/// Standardised paths of every file written (or kept) during this run. Only touched from the exporter's
/// single sequential flow.
nonisolated(unsafe) private var writtenPaths = Set<String>()

/// Gives a URL one canonical spelling so that paths compare equal however they were built.
/// - Parameter url: Any file URL.
/// - Returns: The standardised path with symlinks resolved.
private func canonicalPath(_ url: URL) -> String {
    url.resolvingSymlinksInPath().standardizedFileURL.path
}

extension Data {
    /// Writes the data and records the file as part of the current fixture set.
    /// - Parameter url: Destination file.
    /// - Throws: File system errors.
    func fixtureWrite(to url: URL) throws {
        try write(to: url)
        writtenPaths.insert(canonicalPath(url))
    }
}

/// Records every file below a directory as part of the current fixture set (for files written by library
/// code rather than by `fixtureWrite`).
/// - Parameter dir: The directory to walk.
func registerTree(_ dir: URL) {
    guard let walker = FileManager.default.enumerator(at: dir, includingPropertiesForKeys: [.isRegularFileKey]) else { return }
    for case let url as URL in walker where (try? url.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true {
        writtenPaths.insert(canonicalPath(url))
    }
}

/// Writes a PNG fixture, unless the file already holds a PNG that decodes to the same size and pixels. The
/// PNG bytes come from Apple's ImageIO, which may encode differently on another macOS image; keeping the
/// committed file when the pixels match means the fixtures job cannot fail on encoder differences alone.
/// - Parameters:
///   - data: The freshly encoded PNG.
///   - url: Destination file.
/// - Throws: File system errors.
func writeFixturePNG(_ data: Data, to url: URL) throws {
    if let old = try? Data(contentsOf: url),
       let oldImage = FrameRecording.decodePNG(old), let newImage = FrameRecording.decodePNG(data),
       oldImage.width == newImage.width, oldImage.height == newImage.height, oldImage.pixels == newImage.pixels {
        writtenPaths.insert(canonicalPath(url))
        return
    }
    try data.fixtureWrite(to: url)
}

/// Deletes the fixture files that this run did not write. It looks only inside `inputs/`, `expected/` and
/// each other area directory that received a file in this run, and never touches files directly in `root`
/// (README, .gitattributes, cases.json) or the `Export` package.
/// - Parameter root: The output directory (windows/Parity).
/// - Throws: File system errors.
func removeStaleFixtures(in root: URL) throws {
    let fm = FileManager.default
    var areas: Set<String> = ["inputs", "expected"]
    let rootPath = canonicalPath(root) + "/"
    for path in writtenPaths where path.hasPrefix(rootPath) {
        if let first = path.dropFirst(rootPath.count).split(separator: "/", omittingEmptySubsequences: true).first,
           path.dropFirst(rootPath.count).contains("/") {
            areas.insert(String(first))
        }
    }
    areas.remove("Export")
    for area in areas.sorted() {
        let dir = root.appendingPathComponent(area, isDirectory: true)
        guard let walker = fm.enumerator(at: dir, includingPropertiesForKeys: [.isRegularFileKey, .isDirectoryKey]) else { continue }
        var directories: [URL] = []
        let urls = walker.compactMap { $0 as? URL }
        for url in urls {
            let isDirectory = try url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory == true
            if isDirectory { directories.append(url); continue }
            guard !writtenPaths.contains(canonicalPath(url)) else { continue }
            try fm.removeItem(at: url)
            print("removed stale \(area)/\(url.lastPathComponent)")
        }
        // Remove directories left empty, deepest first.
        let deepestFirst = directories.sorted { $0.path.count > $1.path.count }
        for d in deepestFirst where (try? fm.contentsOfDirectory(atPath: d.path))?.isEmpty == true {
            try fm.removeItem(at: d)
        }
    }
}
