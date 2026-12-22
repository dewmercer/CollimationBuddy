// swift-tools-version: 6.0
// windows/Parity/Export/Package.swift
// Purpose:
//   Standalone package for the parity exporter that renders frames and writes the
//   C# parity fixtures using the Swift CollimationCore analyser.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT
import PackageDescription

// The exporter package; depends on CollimationCore by local path and never modifies it.
/// The package.
let package = Package(
    name: "ParityExport",
    platforms: [.macOS(.v15)],
    dependencies: [
        .package(path: "../../../Packages/CollimationKit")
    ],
    targets: [
        .executableTarget(
            name: "ParityExport",
            dependencies: [
                .product(name: "CollimationCore", package: "CollimationKit"),
                .product(name: "CelestronAUX", package: "CollimationKit")
            ]
        )
    ]
)
