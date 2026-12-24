// Packages/CollimationKit/Sources/CollimationUI/AboutContent.swift
//
// Purpose:
//   The texts and links of the About box: what the app is for, where its documents and source code
//   are, and credit for the software and data it uses.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import Foundation

/// A web page that the About box points to.
struct AboutLink: Identifiable {
    /// What the page is, as shown.
    let title: String
    /// The SF Symbol beside the title.
    let systemImage: String
    /// The page's address.
    let url: URL

    /// Titles differ, so they identify the links.
    var id: String { title }
}

/// Credit for software or data that somebody else made.
struct AboutCredit: Identifiable {
    /// The name of the software or data.
    let name: String
    /// What the app uses it for, and any notice its license asks for.
    let use: String
    /// The copyright notice, or the source to cite.
    let notice: String
    /// The name of its license, or nil when there is none to show.
    let license: String?
    /// The text of its license, or nil when there is none to show.
    let licenseURL: URL?
    /// The maker's page about it.
    let website: URL

    /// Names differ, so they identify the credits.
    var id: String { name }
}

/// What the About box says.
enum AboutContent {
    /// The root of the project on GitHub.
    static let repository = URL(string: "https://github.com/dewmercer/CollimationBuddy")!

    /// What the app is for.
    static let purpose = "Collimation Buddy helps you collimate a Schmidt-Cassegrain telescope. It watches a defocused star through a camera, measures how far off the telescope is, and tells you which screw to turn, which way and how far."

    /// That the project is open source.
    static let openSource = "Collimation Buddy is open source, under the MIT License. You are welcome to read the code, report problems and contribute."

    /// Whose work the app is.
    static let copyright = "Copyright (c) 2026 David Mercer"

    /// The app's documents and source code.
    static let links = [
        AboutLink(title: "User Guide", systemImage: "book", url: file("USING.md")),
        AboutLink(title: "Privacy Policy", systemImage: "hand.raised", url: file("PRIVACY.md")),
        AboutLink(title: "Source Code on GitHub", systemImage: "chevron.left.forwardslash.chevron.right", url: repository),
        AboutLink(title: "License", systemImage: "doc.text", url: file("LICENSE")),
    ]

    /// Which of the apps contain the software in `software`.
    static let softwareNote: String = {
        #if os(macOS)
        "The Mac app includes this software. The full license texts are also inside the app, in its Resources folder: LICENSE.txt (ZWO), LICENSE-PlayerOne.txt (Player One) and COPYING (libusb)."
        #else
        "The iPhone and iPad app includes no third-party software. The Mac app includes the software above."
        #endif
    }()

    /// Software in the Mac app that others made. A change here may also need the Windows app's list
    /// (`AboutContent.cs`), which has its own libraries.
    static let software = [
        AboutCredit(
            name: "libusb",
            use: "Lets the camera libraries talk to USB cameras. It is dynamically linked and unmodified, and it is a separate library inside the app that you can replace. Its source code is on its website, and we will provide it on request.",
            notice: "Copyright (c) 2001 Johannes Erdfelt, (c) 2007-2009 Daniel Drake and the other libusb authors",
            license: "GNU Lesser General Public License 2.1", licenseURL: file("Vendor/libusb/COPYING"),
            website: URL(string: "https://github.com/libusb/libusb/releases/tag/v1.0.30")!),
        AboutCredit(
            name: "ZWO ASI Camera SDK", use: "Drives ZWO cameras.",
            notice: "Copyright (c) 2015, ZWO Company. All rights reserved.",
            license: "MIT License", licenseURL: file("Vendor/ZWO/LICENSE.txt"),
            website: URL(string: "https://www.zwoastro.com")!),
        AboutCredit(
            name: "Player One Camera SDK", use: "Drives Player One cameras.",
            notice: "Copyright (C) Player One Astronomy Co., Ltd. All rights reserved.",
            license: "Player One's own license", licenseURL: file("Vendor/PlayerOne/LICENSE-PlayerOne.txt"),
            website: URL(string: "https://player-one-astronomy.com")!),
    ]

    /// Data that others made.
    static let data = [
        AboutCredit(
            name: "Hipparcos Catalogue",
            use: "The positions and brightness of the stars in Find a Star to Collimate On, obtained through the VizieR service of the CDS, Strasbourg, France.",
            notice: "ESA, 1997, The Hipparcos and Tycho Catalogues, ESA SP-1200",
            license: nil, licenseURL: nil,
            website: URL(string: "https://www.cosmos.esa.int/web/hipparcos")!),
    ]

    /// The app's version and build, e.g. "Version 0.3.3 (1)".
    static var version: String {
        let info = Bundle.main.infoDictionary
        let version = info?["CFBundleShortVersionString"] as? String ?? "?"
        let build = info?["CFBundleVersion"] as? String ?? "?"
        return "Version \(version) (\(build))"
    }

    /// The page of a file in the project.
    /// - Parameter path: The file's path from the root of the project, with no spaces.
    /// - Returns: The address of its newest version on GitHub.
    private static func file(_ path: String) -> URL {
        repository.appending(path: "blob/main/\(path)")
    }
}
