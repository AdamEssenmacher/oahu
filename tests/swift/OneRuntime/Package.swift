// swift-tools-version: 6.0
import PackageDescription

// An app's view of the two Swift packages: it links both products, as an app whose own Swift library links only the
// runtime does. Running it checks that the app has one runtime.
let package = Package(
    name: "OneRuntime",
    platforms: [.macOS(.v13)],
    dependencies: [
        .package(path: "../../../src/swift/OahuRuntime"),
        .package(path: "../../../src/swift/OahuSwiftUI"),
    ],
    targets: [
        .executableTarget(
            name: "OneRuntime",
            dependencies: [
                .product(name: "OahuRuntime", package: "OahuRuntime"),
                .product(name: "OahuSwiftUI", package: "OahuSwiftUI"),
            ]
        )
    ]
)
