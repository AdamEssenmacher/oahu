// swift-tools-version: 6.0
import PackageDescription

// The macOS text-editing harness, which build-app.sh wraps into an app. Sources/TextEditing/Note.swift is a link to
// the file of that name of the iOS harness, in tests/swift/TextEditing: the model, its answers and its exporter.
let package = Package(
    name: "TextEditing",
    platforms: [.macOS(.v14)],
    dependencies: [
        .package(path: "../../../src/swift/OahuRuntime"),
        .package(path: "../../../src/swift/OahuSwiftUI"),
    ],
    targets: [
        .executableTarget(
            name: "TextEditing",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]
        )
    ]
)
