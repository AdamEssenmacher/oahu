// swift-tools-version: 6.0
import PackageDescription

// Keep these settings identical to ../OahuRuntime/Package.swift: the tools version, and with it Swift 6 language mode
// and complete concurrency checking, and the platforms. Warnings are errors in CI's release build, through
// `-Xswiftc -warnings-as-errors`, for both packages.
//
// A package of its own, so that its dynamic library links the runtime's dynamic library instead of holding a copy of
// the runtime: an app that links both products, as one whose other Swift library links only the runtime does, then
// has one runtime. The runtime is found by the relative path `../OahuRuntime`, which holds wherever the two packages
// are siblings.
let package = Package(
    name: "OahuSwiftUI",
    platforms: [.iOS(.v17), .macOS(.v13)],
    products: [
        // The SwiftUI library ships for iOS only. Its sources also build for macOS, so that what needs no UIKit, and
        // the exit tests, run in `swift test` on the build machine.
        .library(name: "OahuSwiftUI", type: .dynamic, targets: ["OahuSwiftUI"])
    ],
    dependencies: [
        .package(path: "../OahuRuntime")
    ],
    targets: [
        .target(name: "OahuSwiftUI", dependencies: [.product(name: "OahuRuntime", package: "OahuRuntime")]),
        .testTarget(
            name: "OahuSwiftUITests",
            dependencies: ["OahuSwiftUI", .product(name: "OahuRuntime", package: "OahuRuntime")]
        ),
    ]
)
