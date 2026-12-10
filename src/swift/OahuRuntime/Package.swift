// swift-tools-version: 6.0
import PackageDescription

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
