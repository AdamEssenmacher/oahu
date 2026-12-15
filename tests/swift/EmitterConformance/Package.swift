// swift-tools-version: 6.0
import PackageDescription

// The Swift emitter's output, compiled and run. Each target's Generated folder is checked in and owned by the build
// tool: the C# test SwiftConformanceSourcesTests fails when it is not what the emitter writes now, and writes it with
// OAHU_WRITE_SWIFT_VECTORS=1. The tools version gives Swift 6 language mode and complete concurrency checking, as the
// runtime's package has. Warnings are errors in CI's one debug build and run, through `-Xswiftc -warnings-as-errors`.
// macOS 14 is the first with the Observation module the generated models name; the runtime itself needs only 13. Each
// target holds a hand-written empty screen for each contract, in Screens.swift, which its generated screen provider
// names, as an app's module does; the providers need the SwiftUI library, whose sources build for macOS.
let package = Package(
    name: "EmitterConformance",
    platforms: [.macOS(.v14)],
    dependencies: [
        .package(path: "../../../src/swift/OahuRuntime"),
        .package(path: "../../../src/swift/OahuSwiftUI"),
    ],
    targets: [
        // The vector file's types, the hostile names and a model of hostile names, in one module, as one contract set
        // generates them.
        .target(
            name: "EmitterVectors",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ],
            exclude: ["Generated/.gitattributes", "Generated/.oahu-generated"]),
        // The name-lookup set, in a module named as one of its types.
        .target(
            name: "Results",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ],
            exclude: ["Generated/.gitattributes", "Generated/.oahu-generated"]),
        // A model named Preview, as the handle nested in it, in a module of its own.
        .target(
            name: "PreviewModel",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ],
            exclude: ["Generated/.gitattributes", "Generated/.oahu-generated"]),
        // The contract of the recorded sessions of tests/conformance/sessions, generated from the signature they record.
        .target(
            name: "Sessions",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ],
            exclude: ["Generated/.gitattributes", "Generated/.oahu-generated"]),
        .testTarget(
            name: "EmitterVectorsTests",
            dependencies: [
                "EmitterVectors", .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]),
        .testTarget(
            name: "ResultsTests",
            dependencies: [
                "Results", .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]),
        .testTarget(
            name: "PreviewModelTests",
            dependencies: [
                "PreviewModel", .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]),
        // Plays each recorded session through the generated model on a scripted port. It reads the session files from
        // the checkout, and uses the runtime's internal connection initializer that lets a fault return, as the
        // runtime's own tests do; @testable import needs the debug build CI runs.
        .testTarget(
            name: "SessionsTests",
            dependencies: [
                "Sessions", .product(name: "OahuRuntime", package: "OahuRuntime"), .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]),
    ]
)
