// swift-tools-version: 6.0
import PackageDescription

// Keep these settings identical to ../OahuSwiftUI/Package.swift: the tools version, and with it Swift 6 language mode
// and complete concurrency checking, and the platforms. Warnings are errors in CI's release build, through
// `-Xswiftc -warnings-as-errors`, for both packages.
let package = Package(
    name: "OahuRuntime",
    platforms: [.iOS(.v17), .macOS(.v13)],
    products: [
        .library(name: "OahuRuntime", type: .dynamic, targets: ["OahuRuntime"])
    ],
    targets: [
        .target(name: "OahuRuntime"),
        .testTarget(name: "OahuRuntimeTests", dependencies: ["OahuRuntime"]),
    ]
)
