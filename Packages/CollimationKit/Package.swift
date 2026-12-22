// swift-tools-version: 6.0
// Packages/CollimationKit/Package.swift
//
// Purpose:
//   The Swift package with the app's shared libraries, the replay tool and their tests.
//
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

import PackageDescription

/// The package.
let package = Package(
    name: "CollimationKit",
    platforms: [.iOS(.v18), .macOS(.v15)],
    products: [
        .library(name: "CollimationCore", targets: ["CollimationCore"]),
        .library(name: "CelestronAUX", targets: ["CelestronAUX"]),
        .library(name: "RemoteLink", targets: ["RemoteLink"]),
        .library(name: "CollimationUI", targets: ["CollimationUI"]),
        .executable(name: "collimation-replay", targets: ["CollimationReplay"]),
    ],
    targets: [
        .target(name: "CollimationCore"),
        .target(name: "CelestronAUX", dependencies: ["CollimationCore"]),
        .target(name: "RemoteLink", dependencies: ["CollimationCore"]),
        .target(name: "CollimationUI", dependencies: ["CollimationCore", "RemoteLink", "CelestronAUX"]),
        .executableTarget(name: "CollimationReplay", dependencies: ["CollimationCore"]),
        .testTarget(
            name: "CollimationKitTests",
            dependencies: ["CollimationCore", "CelestronAUX", "RemoteLink"]
        ),
    ]
)
