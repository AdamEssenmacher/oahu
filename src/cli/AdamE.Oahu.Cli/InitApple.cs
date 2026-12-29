using System.Xml.Linq;

namespace AdamE.Oahu.Cli;

internal sealed partial class Initialization
{
    partial void ConfigureApple(ref SetupState state, XElement items, Dictionary<string, string> packages)
    {
        if (host.Modules.Length == 1)
        {
            var existing = host.Modules[0];
            if (!File.Exists(Path.Combine(existing.Path, "Package.swift")))
                throw new InvalidDataException($"Missing Package.swift for the declared Swift package {existing.Path}.");
            nextSteps.Add($"Implement SwiftUI screens in the existing {existing.Name} target at {existing.Path}.");
        }
        else
        {
            bool rerun = state.Scaffold == "Screens";
            Seed("Screens/Package.swift", Utf8.GetBytes(SwiftManifest + "\n"), rerun);
            Seed("Screens/Sources/Screens/Screens.swift", Utf8.GetBytes(
                "import SwiftUI\n\n// Add a SwiftUI view named <Model>Screen with a model property for each screen.\n"), rerun);
            Seed("Screens/.gitignore", Utf8.GetBytes(".build/\n.swiftpm/\n.oahu/\nSources/Screens/Generated/\n"), rerun);
            items.Add(new XElement("OahuSwiftPackage", new XAttribute("Include", "Screens")));
            state = state with { Scaffold = "Screens" };
            nextSteps.Add("Implement SwiftUI screens in Screens/Sources/Screens alongside Generated.");
        }
        nextSteps.Add("Mount OahuScreens.CreateContainer<IYourContract>(model).ViewController and retain the container until disposal.");
    }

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
}
