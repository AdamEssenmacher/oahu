// swift-tools-version:5.9
import PackageDescription

// The extension's Swift package. Its module, MemoryScreens, must differ from any Swift module of the containing app.
let package = Package(
    name: "MemoryScreens",
    platforms: [.iOS(.v17)],
    products: [.library(name: "MemoryScreens", type: .dynamic, targets: ["MemoryScreens"])],
    dependencies: [.package(path: ".oahu/OahuRuntime")],
    targets: [
        .target(
            name: "MemoryScreens",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuRuntime"),
            ]),
    ]
)
