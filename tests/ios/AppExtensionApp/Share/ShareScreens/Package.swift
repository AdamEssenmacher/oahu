// swift-tools-version:5.9
import PackageDescription

// The extension's Swift package: its screen, a resource, and the Swift that AdamE.Oahu.Build generates into
// Sources/ShareScreens/Generated. The build writes .oahu/OahuRuntime, the package of the Oahu runtime's XCFrameworks.
let package = Package(
    name: "ShareScreens",
    platforms: [.iOS(.v17)],
    products: [.library(name: "ShareScreens", type: .dynamic, targets: ["ShareScreens"])],
    dependencies: [.package(path: ".oahu/OahuRuntime")],
    targets: [
        .target(
            name: "ShareScreens",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuRuntime"),
            ],
            resources: [.process("Resources")]),
    ]
)
