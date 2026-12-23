// swift-tools-version: 6.0
import Foundation
import PackageDescription

// Keep these settings identical to ../OahuSwiftUI/Package.swift: the tools version, and with it Swift 6 language mode
// and complete concurrency checking, and the platforms. Warnings are errors in CI's release build, through
// `-Xswiftc -warnings-as-errors`, for both packages.
// The tests run from the checkout, which has the wire vectors they read. The AdamE.Oahu.iOS package ships the sources
// without the Tests folder, and the manifest then declares no test target, which SwiftPM would refuse without its folder.
var targets: [Target] = [.target(name: "OahuRuntime")]
if FileManager.default.fileExists(atPath: Context.packageDirectory + "/Tests") {
    targets.append(.testTarget(name: "OahuRuntimeTests", dependencies: ["OahuRuntime"]))
}

let package = Package(
    name: "OahuRuntime",
    platforms: [.iOS(.v17), .macOS(.v14)],
    products: [
        .library(name: "OahuRuntime", type: .dynamic, targets: ["OahuRuntime"])
    ],
    targets: targets
)
