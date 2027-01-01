// swift-tools-version: 6.0
import Foundation
import PackageDescription

// Keep these settings identical to ../OahuRuntime/Package.swift: the tools version, and with it Swift 6 language mode
// and complete concurrency checking, and the platforms. Warnings are errors in CI's release build, through
// `-Xswiftc -warnings-as-errors`, for both packages.
//
// A package of its own, so that its dynamic library links the runtime's dynamic library instead of holding a copy of
// the runtime: an app that links both products, as one whose other Swift library links only the runtime does, then
// has one runtime. The runtime is found by the relative path `../OahuRuntime`, which holds wherever the two packages
// are siblings.
//
// The tests run from the checkout. The AdamE.Oahu.iOS package ships the sources without the Tests folder, and the
// manifest then declares no test target, which SwiftPM would refuse without its folder.
var targets: [Target] = [
    .target(name: "OahuSwiftUI", dependencies: [.product(name: "OahuRuntime", package: "OahuRuntime")])
]
if FileManager.default.fileExists(atPath: Context.packageDirectory + "/Tests") {
    targets.append(
        .testTarget(
            name: "OahuSwiftUITests",
            dependencies: ["OahuSwiftUI", .product(name: "OahuRuntime", package: "OahuRuntime")]
        )
    )
}

let package = Package(
    name: "OahuSwiftUI",
    platforms: [.iOS(.v17), .macOS(.v14)],
    products: [
        // The SwiftUI library builds for iOS and macOS, with a container on each. The AdamE.Oahu.iOS package ships it
        // for iOS. On macOS, `swift test` runs the tests that need no UIKit, and the exit tests, on the build machine.
        .library(name: "OahuSwiftUI", type: .dynamic, targets: ["OahuSwiftUI"])
    ],
    dependencies: [
        .package(path: "../OahuRuntime")
    ],
    targets: targets
)
