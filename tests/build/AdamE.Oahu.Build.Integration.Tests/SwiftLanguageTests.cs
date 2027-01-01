using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The Swift language an iOS or macOS build adds for the app's Swift package, read without building: a build for either
/// needs its workload, so the target that adds it runs alone, with the platform given.
/// </summary>
public sealed class SwiftLanguageTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """<OahuSwiftPackage Include="Screens" Condition="'$(NoPackage)' != 'true'" />""");

    public SwiftLanguageTests()
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "Screens", "Package.swift"), "// swift-tools-version: 6.0\n");
        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    // The languages after the target that adds Swift, one line each: its name, folder and name.
    private string[] Languages(params string[] properties)
    {
        var run = _app.MSBuild(["-t:_OahuAddSwiftLanguage", "-getItem:OahuNativeLanguage", .. properties]).Succeeded();
        using var json = System.Text.Json.JsonDocument.Parse(run.Output);
        return
        [
            .. json.RootElement.GetProperty("Items").GetProperty("OahuNativeLanguage").EnumerateArray().Select(item =>
                $"{item.GetProperty("Identity").GetString()} {item.GetProperty("Folder").GetString()} {item.GetProperty("Name").GetString()}"),
        ];
    }

    // The .NET SDK's name for the platform is macOS for net11.0-macos; the targets' conditions ignore letter case.
    [Theory]
    [InlineData("ios")]
    [InlineData("macOS")]
    public void An_iOS_or_macOS_build_generates_Swift_into_the_package_in_a_module_of_the_package_folders_name(string platform)
    {
        var package = Path.Combine(_app.Root, "App", "Screens") + Path.DirectorySeparatorChar;

        Assert.Equal([$"swift {package}Sources/Screens/Generated Screens"], Languages($"-p:TargetPlatformIdentifier={platform}"));
    }

    [Fact]
    public void The_module_and_the_folder_are_the_projects_when_it_names_them()
    {
        Assert.Equal(
            ["swift Elsewhere/Generated AppScreens"],
            Languages("-p:TargetPlatformIdentifier=ios", "-p:OahuSwiftModule=AppScreens", "-p:OahuSwiftGeneratedFolder=Elsewhere/Generated"));
    }

    [Theory]
    [InlineData("-p:TargetPlatformIdentifier=android")]
    [InlineData("-p:TargetPlatformIdentifier=ios", "-p:OahuSwift=false")]
    [InlineData("-p:TargetPlatformIdentifier=ios", "-p:NoPackage=true")]
    [InlineData("-p:TargetPlatformIdentifier=macOS", "-p:OahuSwift=false")]
    [InlineData("-p:TargetPlatformIdentifier=macOS", "-p:NoPackage=true")]
    public void Swift_is_added_only_for_iOS_or_macOS_with_a_package_and_not_turned_off(params string[] properties) =>
        Assert.Empty(Languages(properties));

    [Theory]
    [InlineData]
    [InlineData("-p:OahuSwift=false")]
    public void A_build_and_the_check_with_no_language_succeed_and_generate_nothing(params string[] properties)
    {
        _app.Build(properties).Succeeded();
        var check = _app.MSBuild(["-t:OahuCheckNative", .. properties]).Succeeded();

        Assert.Contains("App generates no native language, so there is nothing to check.", check.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "Screens", "Sources")));
    }

    [Theory]
    [InlineData("ios")]
    [InlineData("macOS")]
    public void A_package_folder_without_a_manifest_is_an_error(string platform)
    {
        File.Delete(Path.Combine(_app.Root, "App", "Screens", "Package.swift"));

        var run = _app.MSBuild("-t:_OahuAddSwiftLanguage", $"-p:TargetPlatformIdentifier={platform}");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU216: The OahuSwiftPackage Screens is not a Swift package", run.Output, StringComparison.Ordinal);
    }
}
