// swift-tools-version:5.9
import PackageDescription
import Foundation

// The app's Swift package: its screens, and the Swift that AdamE.Oahu.Build generates into Sources/Screens/Generated.
// The build writes .oahu/OahuRuntime, the package of the Oahu runtime's XCFrameworks.
// Preview catalogs are optional and are removed when OahuPreviews is disabled.
let previewCatalog = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
    .appendingPathComponent("Sources/Screens/Generated/ControlsViewModelPreviews.swift")
let previewSettings: [SwiftSetting] = FileManager.default.fileExists(atPath: previewCatalog.path)
    ? [.define("OAHU_PREVIEWS", .when(configuration: .debug))] : []

let package = Package(
    name: "Screens",
    platforms: [.iOS(.v17)],
    products: [.library(name: "Screens", type: .dynamic, targets: ["Screens"])],
    dependencies: [.package(path: ".oahu/OahuRuntime")],
    targets: [
        .target(
            name: "Screens",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuRuntime"),
            ],
            swiftSettings: previewSettings),
    ]
)
