// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "OahuRuntime",
    platforms: [.iOS(.v17), .macOS(.v13)],
    products: [
        .library(name: "OahuRuntime", type: .dynamic, targets: ["OahuRuntime"]),
        // The SwiftUI library ships for iOS only. Its sources also build for macOS, so that what needs no UIKit, and
        // the exit tests, run in `swift test` on the build machine.
        .library(name: "OahuSwiftUI", type: .dynamic, targets: ["OahuSwiftUI"]),
    ],
    targets: [
        .target(name: "OahuRuntime"),
        .target(name: "OahuSwiftUI", dependencies: ["OahuRuntime"]),
        .testTarget(name: "OahuRuntimeTests", dependencies: ["OahuRuntime"]),
        .testTarget(name: "OahuSwiftUITests", dependencies: ["OahuSwiftUI", "OahuRuntime"]),
    ]
)
