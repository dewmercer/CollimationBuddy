// CollimationBuddyMac/Camera/InstalledLibrary.swift
//
// Purpose:
//   Loads a camera maker's SDK that the user installed on this Mac (ToupTek's libtoupcam,
//   QHYCCD's libqhyccd) at run time, instead of shipping it inside the app: those SDKs come
//   without a licence that allows redistributing them. When the library is not installed,
//   lacks a function the app needs, or the user has not turned on Use Installed Camera
//   Software in Settings, that camera family is simply not offered.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation
import os

/// A dynamic library opened with `dlopen` from the first of several places it may be
/// installed. It is never closed: SDKs start threads that must not outlive their code.
final class InstalledLibrary: @unchecked Sendable {
    /// Where the library was found.
    let path: String
    private let handle: UnsafeMutableRawPointer

    /// UserDefaults key: whether the user lets the app load such libraries. Off by default. Any program
    /// can put a file in Homebrew's folders, and what the app loads can use the app's permissions
    /// (camera, microphone, location), so it must be the user's choice.
    static let allowedKey = "usesInstalledCameraSoftware"
    /// Whether the user turned it on.
    static var isAllowed: Bool { UserDefaults.standard.bool(forKey: allowedKey) }

    /// Where problems with libraries are logged.
    private static let log = Logger(subsystem: "org.davemercer.CollimationBuddy", category: "InstalledLibrary")

    /// A library that is loaded.
    /// - Parameters:
    ///   - path: Where it was found.
    ///   - handle: What the system gave for it.
    private init(path: String, handle: UnsafeMutableRawPointer) {
        self.path = path
        self.handle = handle
    }

    /// Opens the first candidate that exists and loads, and checks that it exports every
    /// required symbol.
    /// - Parameters:
    ///   - name: The library's file name, e.g. "libtoupcam.dylib", tried in each directory.
    ///   - overrideKey: A UserDefaults key (also settable as a launch argument, e.g.
    ///     `-toupcamLibraryPath /path/to/libtoupcam.dylib`) naming a full path to try first.
    ///     Debug builds only; the sandbox still limits it to the folders the app may read.
    ///   - directories: Directories to look in, in order.
    ///   - requiredSymbols: Functions that must all be present.
    /// - Returns: The library, or nil when no candidate loads with all required symbols.
    static func load(name: String, overrideKey: String, directories: [String],
                     requiredSymbols: [String]) -> InstalledLibrary? {
        var candidates = directories.map { ($0 as NSString).appendingPathComponent(name) }
        #if DEBUG
        // Debug builds only: in a release build, anything able to write the app's defaults
        // could otherwise make it load a library of its choosing.
        if let custom = UserDefaults.standard.string(forKey: overrideKey), !custom.isEmpty {
            candidates.insert(custom, at: 0)
        }
        #endif
        for path in candidates where FileManager.default.fileExists(atPath: path) {
            guard let handle = dlopen(path, RTLD_NOW | RTLD_LOCAL) else {
                let reason = dlerror().map { String(cString: $0) } ?? "unknown error"
                log.error("Could not load \(path, privacy: .public): \(reason, privacy: .public)")
                continue
            }
            let missing = requiredSymbols.filter { dlsym(handle, $0) == nil }
            guard missing.isEmpty else {
                log.error("\(path, privacy: .public) lacks \(missing.joined(separator: ", "), privacy: .public)")
                // Left open: other code may share this image, and closing it gains nothing.
                continue
            }
            log.info("Loaded \(path, privacy: .public)")
            return InstalledLibrary(path: path, handle: handle)
        }
        return nil
    }

    /// A function from the library, cast to its C signature.
    /// - Parameters:
    ///   - name: The exported symbol name.
    ///   - type: The `@convention(c)` function type matching the SDK's declaration.
    /// - Returns: The function, or nil when the library does not export it.
    func function<T>(_ name: String, as type: T.Type) -> T? {
        guard let symbol = dlsym(handle, name) else { return nil }
        return unsafeBitCast(symbol, to: type)
    }

    /// Like `function(_:as:)` for a symbol that `load` already checked is present.
    /// - Precondition: `name` was in `requiredSymbols`.
    /// - Parameters:
    ///   - name: The function's name.
    ///   - type: The function's type.
    /// - Returns: The function.
    func required<T>(_ name: String, as type: T.Type) -> T {
        guard let f = function(name, as: type) else { preconditionFailure("\(name) was checked at load") }
        return f
    }
}
