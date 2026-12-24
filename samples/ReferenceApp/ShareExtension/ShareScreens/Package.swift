// swift-tools-version:5.9
import PackageDescription

// The extension's own Swift package. Its module's name differs from the app's, Screens, because the app embeds both.
// The build writes the generated Swift into Sources/ShareScreens/Generated, and .oahu/OahuRuntime.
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
            ]),
    ]
)
