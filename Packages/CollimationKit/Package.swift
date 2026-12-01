// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "CollimationKit",
    platforms: [.iOS(.v18), .macOS(.v15)],
    products: [
        .library(name: "CollimationCore", targets: ["CollimationCore"]),
        .library(name: "CelestronAUX", targets: ["CelestronAUX"]),
        .library(name: "RemoteLink", targets: ["RemoteLink"]),
        .library(name: "CollimationUI", targets: ["CollimationUI"]),
    ],
    targets: [
        .target(name: "CollimationCore"),
        .target(name: "CelestronAUX", dependencies: ["CollimationCore"]),
        .target(name: "RemoteLink", dependencies: ["CollimationCore"]),
        .target(name: "CollimationUI", dependencies: ["CollimationCore", "RemoteLink", "CelestronAUX"]),
        .testTarget(
            name: "CollimationKitTests",
            dependencies: ["CollimationCore", "CelestronAUX", "RemoteLink"]
        ),
    ]
)
