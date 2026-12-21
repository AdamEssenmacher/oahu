// swift-tools-version:5.9
import PackageDescription

// A Swift package of the app's own, built only with AppSwiftPackage set, whose module has the extension's package's
// name: the app's build refuses the two, as OAHU264.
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
