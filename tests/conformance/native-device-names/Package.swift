// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "NativeSourceFixture",
    targets: [.executableTarget(name: "Probe", path: "sources")]
)
