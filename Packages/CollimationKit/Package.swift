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
