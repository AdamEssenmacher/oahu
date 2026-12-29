using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdamE.Oahu.Cli;

internal static partial class PreviewRun
{
    static partial void RegisterApple(Dictionary<string, Renderer> renderers, List<Action> cleanup)
    {
        var session = new PreviewSimulator(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "AdamE.Oahu", "PreviewSimulators"));
        cleanup.Add(session.Dispose);
        renderers.Add("ios", new("_OahuSwiftSettings;_OahuSwiftRuntimeWrapper", request => RenderApple(request, session)));
    }

    private static object RenderApple(PreviewRequest request, PreviewSimulator session)
    {
        if (!OperatingSystem.IsMacOS())
            throw new InvalidOperationException("SwiftUI rendering requires macOS with Xcode and an iOS simulator.");
        string module = request.Module.Name;
        if (!Regex.IsMatch(module, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            throw new InvalidOperationException("Expected a Swift module identifier.");
        var work = request.Work;
        var package = request.Module.Path;
        var minimum = Version.TryParse(request.Host.MinimumOS, out var version) ? version : new Version(17, 0);
        request.Write("Package.swift", $$"""
            // swift-tools-version:5.9
            import PackageDescription
            let package = Package(
                name: "OahuPreviewRun",
                platforms: [.iOS("{{minimum}}")],
                dependencies: [.package(path: {{PreviewList.Literal(package, true)}})],
                targets: [.testTarget(name: "OahuPreviewRun", dependencies: [
                    .product(name: "{{module}}", package: {{PreviewList.Literal(Path.GetFileName(package), true)}})
                ])]
            )
            """);
        string json = Path.Combine(work, "request.json");
        request.Write("request.json", JsonSerializer.Serialize(new
        {
            id = request.Fixture.Id,
            path = request.Image,
            dark = request.Options.Appearance == "dark"
        }));
        request.Write("Tests/OahuPreviewRun/Render.swift", SwiftTest(module, request.Fixture.Model, json));
        var device = session.Prepare(request.Options.Device, minimum, request.Options.Shutdown,
            args => request.Execute(work, "xcrun", ["simctl", .. args]));
        request.Execute(work, "xcrun", "xcodebuild", "test", "-scheme", "OahuPreviewRun-Package",
            "-destination", $"platform=iOS Simulator,id={device.Udid}", "-derivedDataPath",
            Path.Combine(work, "DerivedData"), "-parallel-testing-enabled", "NO", "-only-testing:OahuPreviewRun");
        return device;
    }

    // @testable is required for the app's internal SwiftUI screen and generated catalog.
    private static string SwiftTest(string module, string model, string json) => $$"""
        import SwiftUI
        import UIKit
        import XCTest
        @testable import {{module}}

        private struct Request: Decodable {
            let id: String
            let path: String
            let dark: Bool
        }

        final class SnapshotTests: XCTestCase {
            @MainActor
            func testRender() async throws {
                let input = try Data(contentsOf: URL(fileURLWithPath: {{PreviewList.Literal(json, true)}}))
                let request = try JSONDecoder().decode(Request.self, from: input)
                let fixture = try XCTUnwrap({{model}}Previews(rawValue: request.id))
                let model = fixture.model()
                defer { model._close() }
                let window = UIWindow(frame: UIScreen.main.bounds)
                window.overrideUserInterfaceStyle = request.dark ? .dark : .light
                let content = NavigationStack { {{model}}Screen(model: model) }
                window.rootViewController = UIHostingController(rootView: content)
                window.makeKeyAndVisible()
                defer { window.isHidden = true }
                for _ in 0..<10 {
                    window.layoutIfNeeded()
                    try await Task.sleep(for: .milliseconds(50))
                }
                let format = UIGraphicsImageRendererFormat()
                format.preferredRange = .standard
                format.scale = UIScreen.main.scale
                format.opaque = true
                let renderer = UIGraphicsImageRenderer(bounds: window.bounds, format: format)
                let image = renderer.image { window.layer.render(in: $0.cgContext) }
                let data = try XCTUnwrap(image.pngData())
                try data.write(to: URL(fileURLWithPath: request.path))
                let pixels = try XCTUnwrap(image.cgImage)
                var blank = false
                if pixels.bitsPerPixel == 32, let buffer = pixels.dataProvider?.data, let bytes = CFDataGetBytePtr(buffer) {
                    blank = true
                    outer: for y in stride(from: 0, to: pixels.height, by: 4) {
                        for x in stride(from: 0, to: pixels.width, by: 4) {
                            if memcmp(bytes, bytes + y * pixels.bytesPerRow + x * 4, 4) != 0 {
                                blank = false
                                break outer
                            }
                        }
                    }
                }
                let metrics: [String: Any] = ["scale": image.scale, "blank": blank]
                try JSONSerialization.data(withJSONObject: metrics).write(to: URL(fileURLWithPath: request.path + ".json"))
            }
        }
        """;
}
