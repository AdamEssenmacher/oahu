using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The Swift language an iOS build adds for the app's Swift package, read without building: a build for iOS needs its
/// workload, so the target that adds it runs alone, with the platform given.
/// </summary>
public sealed class SwiftLanguageTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: "", appProperties: """<OahuSwiftPackage Condition="'$(NoPackage)' != 'true'">Screens</OahuSwiftPackage>""");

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

    [Fact]
    public void An_iOS_build_generates_Swift_into_the_package_in_a_module_of_the_package_folders_name()
    {
        var package = Path.Combine(_app.Root, "App", "Screens") + Path.DirectorySeparatorChar;

        Assert.Equal([$"swift {package}Sources/Screens/Generated Screens"], Languages("-p:TargetPlatformIdentifier=ios"));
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
    public void Swift_is_added_only_for_iOS_with_a_package_and_not_turned_off(params string[] properties) =>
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

    [Fact]
    public void A_package_folder_without_a_manifest_is_an_error()
    {
        File.Delete(Path.Combine(_app.Root, "App", "Screens", "Package.swift"));

        var run = _app.MSBuild("-t:_OahuAddSwiftLanguage", "-p:TargetPlatformIdentifier=ios");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU216: The OahuSwiftPackage Screens is not a Swift package", run.Output, StringComparison.Ordinal);
    }
}
