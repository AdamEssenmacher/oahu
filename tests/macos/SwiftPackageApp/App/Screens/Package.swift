// swift-tools-version:5.9
import PackageDescription

// The app's Swift package: its screens, their resources, and the Swift that AdamE.Oahu.Build generates into
// Sources/Screens/Generated. The build writes .oahu/OahuRuntime, the package of the Oahu runtime's XCFrameworks.
let package = Package(
    name: "Screens",
    defaultLocalization: "en",
    platforms: [.macOS(.v14)],
    products: [.library(name: "Screens", type: .dynamic, targets: ["Screens"])],
    dependencies: [.package(path: ".oahu/OahuRuntime")],
    targets: [
        .target(
            name: "Screens",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuRuntime"),
            ],
            resources: [.process("Resources")]),
    ]
)
