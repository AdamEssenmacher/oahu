using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

/// <content>The Swift package of an iOS app's screens.</content>
internal sealed partial class Initialization
{
    private const string SwiftDeclaration = "<OahuSwiftPackage Include=\"<folder>\" />";

    // The package manifest, the tool's own, modelled on the reference app's. The build writes the runtime's package into
    // .oahu/OahuRuntime beside it, and the generated Swift into Sources/Screens/Generated.
    private const string SwiftManifest = """
        // swift-tools-version:5.9
        import PackageDescription
        import Foundation

        // The app's Swift package: its screens, and the Swift that AdamE.Oahu.Build generates into Sources/Screens/Generated.
        // The build writes .oahu/OahuRuntime, the package of the Oahu runtime's XCFrameworks.
        // Preview catalogs are optional and are removed when OahuPreviews is disabled.
        let generated = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
            .appendingPathComponent("Sources/Screens/Generated")
        let files = (try? FileManager.default.contentsOfDirectory(atPath: generated.path)) ?? []
        let previewSettings: [SwiftSetting] = files.contains(where: { $0.hasSuffix("Previews.swift") })
            ? [.define("OAHU_PREVIEWS", .when(configuration: .debug))] : []

        let package = Package(
            name: "Screens",
            platforms: [.iOS(.v17)],
            products: [.library(name: "Screens", type: .dynamic, targets: ["Screens"])],
            dependencies: [.package(path: ".oahu/OahuRuntime")],
            targets: [
                .target(
                    name: "Screens",
                    dependencies: [
                        .product(name: "OahuRuntime", package: "OahuRuntime"),
                        .product(name: "OahuSwiftUI", package: "OahuRuntime"),
                    ],
                    swiftSettings: previewSettings),
            ]
        )
        """;

    // An app that declares a Swift package keeps it. One that declares none gets a package named Screens in the
    // project's folder: the manifest, one source file so that the target has a source before the first build generates
    // any, and the folders git should leave out.
    private void SwiftPackage()
    {
        // A package the app declares is the app's own, and init checks nothing about it: the build does.
        if (_host.Modules.Length > 0)
            return;

        NoModuleSettings(SwiftDeclaration);

        // Swift reads a manifest named for its own version, such as Package@swift-6.swift, in place of Package.swift.
        var folder = Path.GetFullPath("Screens", _host.Folder);
        if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "Package@swift-*.swift").Order(StringComparer.Ordinal).FirstOrDefault() is { } manifest)
            throw Conflict($"{manifest} is already there, and Swift would read it in place of the Package.swift init writes. To use a native module of your own, declare it in the project with {SwiftDeclaration}, then run init again.");
        Seed("Screens/Package.swift", SwiftManifest, SwiftDeclaration);
        Seed("Screens/Sources/Screens/Screens.swift", "import SwiftUI\n\n// For each contract, add a SwiftUI view named after its model, such as CounterViewModelScreen.", SwiftDeclaration);
        Seed("Screens/.gitignore", ".build/\n.swiftpm/\n.oahu/\nSources/Screens/Generated/", SwiftDeclaration);
        _module = new XElement("OahuSwiftPackage", new XAttribute("Include", "Screens"));
    }
}
