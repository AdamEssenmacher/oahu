using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The settings the Swift build checks before it builds anything, read without building, so on any system: a build for
/// several runtime identifiers, the runtime's folder, the iOS version, the runtime identifier, and a host that is not
/// macOS, which builds no Swift. As in <see cref="SwiftLanguageTests"/>, the target runs alone with the platform given.
/// </summary>
public sealed class SwiftBuildSettingsTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """<OahuSwiftPackage Include="Screens" />""");

    public SwiftBuildSettingsTests()
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "Screens", "Package.swift"), "// swift-tools-version: 5.9\n");
        foreach (var module in new[] { "OahuRuntime", "OahuSwiftUI" })
        {
            Directory.CreateDirectory(Path.Combine(Runtime, $"{module}.xcframework"));
            File.WriteAllText(Path.Combine(Runtime, $"{module}.xcframework", "Info.plist"), "");
        }

        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    private string Runtime => Path.Combine(_app.Root, "runtime");

    // The settings target with an iOS build's properties, and those given after them.
    private BuildRun Settings(params string[] properties) => _app.MSBuild(
    [
        "-t:_OahuSwiftSettings", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
        "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={Runtime}", "-getProperty:_OahuSwiftBuildHere",
        .. properties,
    ]);

    [Fact]
    public void A_build_for_several_runtime_identifiers_is_an_error_that_names_the_way_around_it()
    {
        var run = Settings("-p:RuntimeIdentifier=", "-p:RuntimeIdentifiers=iossimulator-arm64%3Biossimulator-x64");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            "error OAHU218: The app is built for several runtime identifiers at once, iossimulator-arm64;iossimulator-x64, and Oahu builds its Swift package for one. Build for one, as with dotnet build -r iossimulator-arm64",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_folder_that_is_not_set_is_an_error()
    {
        var run = Settings("-p:OahuSwiftRuntimeFolder=");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU220: OahuSwiftRuntimeFolder is not set", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_folder_without_both_frameworks_is_an_error()
    {
        Directory.Delete(Path.Combine(Runtime, "OahuSwiftUI.xcframework"), recursive: true);

        var run = Settings();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("does not hold both OahuRuntime.xcframework and OahuSwiftUI.xcframework.", run.Output, StringComparison.Ordinal);
        Assert.Contains("error OAHU220: The OahuSwiftRuntimeFolder ", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_iOS_version_below_17_is_an_error()
    {
        var run = Settings("-p:SupportedOSPlatformVersion=16.4");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU221: The app supports iOS 16.4, and the Oahu runtime needs iOS 17 or later.", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_identifier_with_no_Swift_destination_is_an_error()
    {
        var run = Settings("-p:RuntimeIdentifier=maccatalyst-arm64");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU222: The app is built for maccatalyst-arm64", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Off_macOS_the_build_warns_and_builds_no_Swift()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "On macOS the build builds the Swift package.");

        var run = Settings().Succeeded();

        Assert.Contains("warning OAHU219: This build is not on macOS, so it builds no Swift", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("true", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void On_macOS_the_build_builds_the_Swift_package_without_a_warning()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");

        var run = Settings().Succeeded();

        Assert.Equal("true", run.Output.Trim());
    }
}
