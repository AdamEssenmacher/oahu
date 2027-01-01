using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The settings the Swift build checks before it builds anything, read without building, so on any system: the
/// runtime's folder, the iOS or macOS version, the runtime identifier, and a host that is not macOS, which builds no Swift. As in
/// <see cref="SwiftLanguageTests"/>, the target runs alone with the platform given.
/// </summary>
public sealed class SwiftBuildSettingsTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """
        <OahuSwiftPackage Include="Screens" />
        <OahuSwiftInput Include="Extra" Condition="Exists('Extra')" />
        """);

    public SwiftBuildSettingsTests()
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens"));
        File.WriteAllText(Path.Combine(_app.Root, "App", "Screens", "Package.swift"), "// swift-tools-version: 5.9\n");
        WriteRuntime("ios", "ios");

        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    private string Runtime => Path.Combine(_app.Root, "runtime");

    // The runtime's two XCFrameworks, each with a slice for its platform alone.
    private void WriteRuntime(string runtimePlatform, string swiftUIPlatform)
    {
        AppBuild.WriteXCFramework(Runtime, "OahuRuntime", runtimePlatform);
        AppBuild.WriteXCFramework(Runtime, "OahuSwiftUI", swiftUIPlatform);
    }

    // The settings target with an iOS build's properties, and those given after them.
    private BuildRun Settings(params string[] properties) => _app.MSBuild(
    [
        "-t:_OahuSwiftSettings", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
        "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={Runtime}", "-getProperty:_OahuSwiftBuildHere",
        .. properties,
    ]);

    // The settings target with a macOS build's properties and runtime, and those given after them.
    private BuildRun MacSettings(params string[] properties)
    {
        WriteRuntime("macos", "macos");
        return Settings([.. MacApp, .. properties]);
    }

    private static readonly string[] MacApp =
        ["-p:TargetPlatformIdentifier=macOS", "-p:RuntimeIdentifier=osx-arm64", "-p:SupportedOSPlatformVersion=14.0"];

    // The JSON that -getProperty and -getItem print, read alone: a warning of the targets that ran, as OAHU219 off macOS,
    // is printed after it.
    private static System.Text.Json.JsonDocument Json(string output)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(output[output.IndexOf('{', StringComparison.Ordinal)..]);
        var reader = new System.Text.Json.Utf8JsonReader(bytes, new System.Text.Json.JsonReaderOptions { AllowMultipleValues = true });
        return System.Text.Json.JsonDocument.ParseValue(ref reader);
    }

    // As an iOS class library: neither RuntimeIdentifier nor RuntimeIdentifiers. Without the summary, which repeats
    // each error, the error is one line.
    [Fact]
    public void A_project_with_no_runtime_identifier_at_all_is_one_error_that_says_where_to_declare_the_package()
    {
        var run = Settings("-p:RuntimeIdentifier=", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU218: "));
        Assert.Contains(
            "error OAHU218: App is not built for one runtime identifier, so Oahu cannot build its Swift package Screens. Declare the package in the app's project, or build with one, as with dotnet build -r iossimulator-arm64.",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_macOS_project_with_no_runtime_identifier_at_all_is_the_error_with_an_identifier_of_macOS()
    {
        var run = MacSettings("-p:RuntimeIdentifier=", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU218: "));
        Assert.Contains("or build with one, as with dotnet build -r osx-arm64.", run.Output, StringComparison.Ordinal);
    }

    // As the review ran it: the Swift target alone, which checks the identifier before it generates.
    [Fact]
    public void The_Swift_target_run_alone_with_no_runtime_identifier_is_the_error_before_anything_is_generated()
    {
        var run = _app.MSBuild(
            "-t:OahuBuildSwiftPackage", "-p:TargetPlatformIdentifier=ios", "-p:SupportedOSPlatformVersion=17.0",
            $"-p:OahuSwiftRuntimeFolder={Runtime}", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU218: "));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "Screens", "Sources")));
    }

    // A library with RuntimeIdentifiers: the SDK builds it once, for none of them.
    [Fact]
    public void A_library_with_several_runtime_identifiers_is_one_error()
    {
        var run = Settings(
            "-p:RuntimeIdentifier=", "-p:RuntimeIdentifiers=iossimulator-arm64%3Biossimulator-x64", "-p:_CanOutputAppBundle=false",
            "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU218: "));
        Assert.Contains("error OAHU218: App is not built for one runtime identifier, so Oahu cannot build its Swift package Screens.", run.Output, StringComparison.Ordinal);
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

    // Each platform has a pair of XCFrameworks of its own: the other's, or one of each, is the error here, and not a
    // failure inside xcodebuild.
    [Theory]
    [InlineData("iOS", "macos", "macos")]
    [InlineData("iOS", "ios", "macos")]
    [InlineData("iOS", "macos", "ios")]
    [InlineData("macOS", "ios", "ios")]
    [InlineData("macOS", "macos", "ios")]
    [InlineData("macOS", "ios", "macos")]
    public void A_runtime_folder_with_a_framework_of_another_platform_is_an_error(string platform, string runtime, string swiftUI)
    {
        WriteRuntime(runtime, swiftUI);

        var run = Settings([.. platform == "macOS" ? MacApp : [], "-clp:NoSummary"]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU220: "));
        Assert.Contains(
            $"does not hold OahuRuntime.xcframework and OahuSwiftUI.xcframework for {platform}: one of them, or both, is for another platform. Set it to the folder that holds the two for {platform}.",
            run.Output, StringComparison.Ordinal);
    }

    // The stand-in's property list for a platform, in Base64, as plutil -convert binary1 writes it: the platform is a
    // string among its objects, and no text the check can read.
    private static readonly Dictionary<string, string> BinaryPropertyList = new()
    {
        ["ios"] = "YnBsaXN0MDDSAQIDDl8QEkF2YWlsYWJsZUxpYnJhcmllc18QE0NGQnVuZGxlUGFja2FnZVR5cGWhBNQFBgcICQoLDFtMaWJyYXJ5UGF0aF8QEVN1cHBvcnRlZFBsYXRmb3JtXxARTGlicmFyeUlkZW50aWZpZXJfEBZTdXBwb3J0ZWRBcmNoaXRlY3R1cmVzXxAVT2FodVJ1bnRpbWUuZnJhbWV3b3JrU2lvc1VzbGljZaENVWFybTY0VFhGV0sIDSI4OkNPY3eQqKyytLoAAAAAAAABAQAAAAAAAAAPAAAAAAAAAAAAAAAAAAAAvw==",
        ["macos"] = "YnBsaXN0MDDSAQIDDl8QEkF2YWlsYWJsZUxpYnJhcmllc18QE0NGQnVuZGxlUGFja2FnZVR5cGWhBNQFBgcICQoLDFtMaWJyYXJ5UGF0aF8QEVN1cHBvcnRlZFBsYXRmb3JtXxARTGlicmFyeUlkZW50aWZpZXJfEBZTdXBwb3J0ZWRBcmNoaXRlY3R1cmVzXxAVT2FodVJ1bnRpbWUuZnJhbWV3b3JrVW1hY29zVXNsaWNloQ1VYXJtNjRUWEZXSwgNIjg6Q09jd5CorrS2vAAAAAAAAAEBAAAAAAAAAA8AAAAAAAAAAAAAAAAAAADB",
    };

    private string PropertyList(string module) => Path.Combine(Runtime, $"{module}.xcframework", "Info.plist");

    // A pair whose property lists something converted to the binary format after xcodebuild wrote them, which the review
    // of this check saw xcodebuild build with. It is no error here, for either platform's app: the check reads a platform
    // in XML alone, so the other platform's pair in the binary format is left to xcodebuild too.
    [Theory]
    [InlineData("iOS", "ios")]
    [InlineData("macOS", "macos")]
    [InlineData("iOS", "macos")]
    [InlineData("macOS", "ios")]
    public void A_runtime_folder_whose_property_lists_are_binary_is_not_checked_for_its_platform(string platform, string runtime)
    {
        foreach (var module in new[] { "OahuRuntime", "OahuSwiftUI" })
            File.WriteAllBytes(PropertyList(module), Convert.FromBase64String(BinaryPropertyList[runtime]));

        var run = Settings([.. platform == "macOS" ? MacApp : [], "-clp:NoSummary"]);

        run.Succeeded();
        Assert.DoesNotContain("OAHU220", run.Output, StringComparison.Ordinal);
    }

    // One of the pair in the binary format does not hide the other's platform, and neither does a line before the XML.
    [Theory]
    [InlineData("iOS", "macos", "OahuRuntime")]
    [InlineData("iOS", "macos", "OahuSwiftUI")]
    [InlineData("macOS", "ios", "OahuRuntime")]
    [InlineData("macOS", "ios", "OahuSwiftUI")]
    public void A_framework_of_another_platform_beside_a_binary_property_list_is_an_error(string platform, string runtime, string binary)
    {
        WriteRuntime(runtime, runtime);
        var xml = PropertyList(binary == "OahuRuntime" ? "OahuSwiftUI" : "OahuRuntime");
        File.WriteAllText(xml, "\n  " + File.ReadAllText(xml));
        File.WriteAllBytes(PropertyList(binary), Convert.FromBase64String(BinaryPropertyList[runtime]));

        var run = Settings([.. platform == "macOS" ? MacApp : [], "-clp:NoSummary"]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU220: "));
        Assert.Contains($"for {platform}: one of them, or both, is for another platform.", run.Output, StringComparison.Ordinal);
    }

    // Without AdamE.Oahu.iOS's targets, or with those of an older version, which remove no marked framework: the app's
    // copy of the package's framework would never be removed. Each other test here has them, as AppBuild imports them.
    [Fact]
    public void A_build_without_the_iOS_package_s_removal_is_OAHU263()
    {
        var run = Settings("-p:_OahuHostRemovesSwiftFrameworks=", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU263: "));
        Assert.Contains(
            "error OAHU263: App builds a Swift package without the build targets of AdamE.Oahu.iOS, or with those of a version older than its AdamE.Oahu.Build, so the app's copy of the package's framework would not be removed before the SDK copies it in. Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version.",
            run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_iOS_version_below_17_is_an_error()
    {
        var run = Settings("-p:SupportedOSPlatformVersion=16.4");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU221: The app supports iOS 16.4, and the Oahu runtime needs iOS 17 or later.", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("13.5")]
    [InlineData("10.15")]
    public void A_macOS_version_below_14_is_an_error(string version)
    {
        var run = MacSettings($"-p:SupportedOSPlatformVersion={version}");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            $"error OAHU221: The app supports macOS {version}, and the Oahu runtime needs macOS 14 or later. Set SupportedOSPlatformVersion to 14.0 or later.",
            run.Output, StringComparison.Ordinal);
    }

    // Another platform's identifier too: the app's platform says which are its own.
    [Theory]
    [InlineData("iOS", "maccatalyst-arm64", "iossimulator-arm64, iossimulator-x64 and ios-arm64")]
    [InlineData("iOS", "osx-arm64", "iossimulator-arm64, iossimulator-x64 and ios-arm64")]
    [InlineData("macOS", "maccatalyst-arm64", "osx-arm64 and osx-x64")]
    [InlineData("macOS", "osx-x86", "osx-arm64 and osx-x64")]
    [InlineData("macOS", "ios-arm64", "osx-arm64 and osx-x64")]
    public void A_runtime_identifier_with_no_Swift_destination_is_an_error(string platform, string runtimeIdentifier, string identifiers)
    {
        var identifier = $"-p:RuntimeIdentifier={runtimeIdentifier}";
        var run = platform == "macOS" ? MacSettings(identifier) : Settings(identifier);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            $"error OAHU222: The app is built for {runtimeIdentifier}, and Oahu builds its Swift package for {identifiers}.",
            run.Output, StringComparison.Ordinal);
    }

    // Oahu supports no app extension on macOS; on iOS an extension builds its own Swift package.
    [Fact]
    public void A_macOS_app_extension_with_a_Swift_package_is_an_error()
    {
        var run = MacSettings("-p:IsAppExtension=true", "-clp:NoSummary");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU222: "));
        Assert.Contains(
            "error OAHU222: App is a macOS app extension, and Oahu builds no Swift package for one. Declare the Swift package Screens in the app's project.",
            run.Output, StringComparison.Ordinal);
        WriteRuntime("ios", "ios");
        Settings("-p:IsAppExtension=true").Succeeded();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Off_macOS_the_build_warns_and_builds_no_Swift(bool macApp)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "On macOS the build builds the Swift package.");

        var run = (macApp ? MacSettings() : Settings()).Succeeded();

        Assert.Contains("warning OAHU219: This build is not on macOS, so it builds no Swift", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("true", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_macOS_the_build_builds_the_Swift_package_without_a_warning(bool macApp)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");

        var run = (macApp ? MacSettings() : Settings()).Succeeded();

        Assert.Equal("true", run.Output.Trim());
    }

    [Fact]
    public void A_module_name_with_a_character_a_bundle_identifier_cannot_hold_is_a_hyphen_in_the_frameworks_identifier()
    {
        var run = Settings("-p:OahuSwiftModule=App_Screens", "-p:ApplicationId=com.example.app", "-getProperty:_OahuSwiftBundleId").Succeeded();

        using var json = Json(run.Output);
        Assert.Equal("com.example.app.App-Screens", json.RootElement.GetProperty("Properties").GetProperty("_OahuSwiftBundleId").GetString());
    }

    // What the archive is built again for: a file of the package wherever its target's sources are, as a generated folder
    // outside Sources, and its resources, an asset catalog's image among them; the generated folder also where it is
    // outside the package, as one a link in the package leads to; a file inside a runtime framework's slice; and the
    // targets and their script. And not what SwiftPM, Xcode and the targets themselves write into the package.
    [Fact]
    public void The_archives_inputs_are_every_file_it_depends_on_and_none_that_a_build_writes()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var package = Path.Combine(_app.Root, "App", "Screens");
        var interface_ = Path.Combine(Runtime, "OahuRuntime.xcframework", "ios-arm64", "OahuRuntime.framework", "Modules", "OahuRuntime.swiftmodule", "arm64-apple-ios.swiftinterface");
        string[] wanted =
        [
            Path.Combine(package, "UI", "Screen.swift"), Path.Combine(package, "UI", "Generated", "Model.swift"),
            Path.Combine(package, "UI", "Resources", "Media.xcassets", "Dot.imageset", "dot.png"),
            Path.Combine(package, "UI", "Resources", "en.lproj", "Localizable.strings"), Path.Combine(package, "UI", "Resources", "note.txt"),
            Path.Combine(_app.Root, "App", "Shared", "Generated", "Model.swift"), interface_,
        ];
        string[] unwanted =
        [
            Path.Combine(package, ".build", "x.o"), Path.Combine(package, ".swiftpm", "xcode", "x"),
            Path.Combine(package, ".oahu", "OahuRuntime", "Package.swift"), Path.Combine(package, "UI", ".DS_Store"),
            Path.Combine(package, ".git", "index"), Path.Combine(package, ".idea", "workspace.xml"), Path.Combine(package, ".vs", "x"),
            Path.Combine(package, "Screens.xcworkspace", "xcuserdata", "adam.xcuserdatad", "UserInterfaceState.xcuserstate"),
        ];
        foreach (var file in wanted.Concat(unwanted))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
        }

        var run = _app.MSBuild(
        [
            "-t:_OahuSwiftSettings;_OahuSwiftInputs", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
            "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={Runtime}", "-p:OahuSwiftGeneratedFolder=Shared/Generated",
            "-getItem:_OahuSwiftInput",
        ]).Succeeded();

        using var json = Json(run.Output);
        var inputs = json.RootElement.GetProperty("Items").GetProperty("_OahuSwiftInput").EnumerateArray()
            .Select(item => item.GetProperty("FullPath").GetString()!).ToHashSet(StringComparer.Ordinal);
        Assert.All(wanted, file => Assert.Contains(file, inputs));
        Assert.All(unwanted, file => Assert.DoesNotContain(file, inputs));
        Assert.Contains(inputs, input => input.EndsWith("AdamE.Oahu.Build.Swift.targets", StringComparison.Ordinal));
        Assert.Contains(inputs, input => input.EndsWith("oahu-swift-build.sh", StringComparison.Ordinal));
        Assert.Contains(inputs, input => input.EndsWith(Path.Combine("OahuSwiftUI.xcframework", "Info.plist"), StringComparison.Ordinal));
    }

    private BuildRun Links() => _app.MSBuild(
    [
        "-t:_OahuSwiftSettings;_OahuSwiftInputs", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
        "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={Runtime}", "-getItem:_OahuSwiftLink,_OahuSwiftInput",
    ]);

    [Fact]
    public void Linked_inputs_track_the_final_destination_and_content_even_when_dates_go_backwards()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var app = Path.Combine(_app.Root, "App");
        var source = Path.Combine(app, "Shared.swift");
        var other = Path.Combine(app, "Older.swift");
        var middle = Path.Combine(app, "Current.swift");
        var link = Path.Combine(app, "Screens", "Label.swift");
        File.WriteAllText(other, "Bravo");
        File.WriteAllText(source, "Alpha");
        File.CreateSymbolicLink(middle, "Shared.swift");
        File.CreateSymbolicLink(link, "../Current.swift");

        string Entry()
        {
            using var json = Json(Links().Succeeded().Output);
            return Assert.Single(json.RootElement.GetProperty("Items").GetProperty("_OahuSwiftLink").EnumerateArray())
                .GetProperty("Identity").GetString()!;
        }

        var original = Entry();
        Assert.Equal(original, Entry());
        File.WriteAllText(link, "Bravo");
        var edited = Entry();
        Assert.NotEqual(original, edited);
        File.WriteAllText(source + ".tmp", "Alpha");
        File.Move(source + ".tmp", source, overwrite: true);
        Assert.Equal(original, Entry());
        File.Delete(middle);
        File.CreateSymbolicLink(middle, "Older.swift");
        var retargeted = Entry();
        Assert.NotEqual(edited, retargeted);
        Assert.Contains("Older.swift", retargeted, StringComparison.Ordinal);
    }

    [Fact]
    public void An_explicit_directory_link_remains_an_archive_input_without_a_file_hash()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var app = Path.Combine(_app.Root, "App");
        Directory.CreateDirectory(Path.Combine(app, "LocalPackage"));
        Directory.CreateSymbolicLink(Path.Combine(app, "Extra"), "LocalPackage");

        using var json = Json(Links().Succeeded().Output);
        var items = json.RootElement.GetProperty("Items");
        Assert.Contains(items.GetProperty("_OahuSwiftInput").EnumerateArray(),
            input => input.GetProperty("Identity").GetString() == "Extra");
        Assert.Empty(items.GetProperty("_OahuSwiftLink").EnumerateArray());
    }

    [Fact]
    public void A_dangling_editor_lock_does_not_hide_a_link_that_later_resolves()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var package = Path.Combine(_app.Root, "App", "Screens");
        File.CreateSymbolicLink(Path.Combine(package, ".#Label.swift"), "user@host.42");
        File.CreateSymbolicLink(Path.Combine(package, "Other"), "../external");

        string[] Entries()
        {
            using var json = Json(Links().Succeeded().Output);
            return json.RootElement.GetProperty("Items").GetProperty("_OahuSwiftLink").EnumerateArray()
                .Select(item => item.GetProperty("Identity").GetString()!).ToArray();
        }

        var missing = Entries();
        Assert.Equal(2, missing.Length);
        Assert.Equal(missing, Entries());
        File.WriteAllText(Path.Combine(_app.Root, "App", "external"), "available");
        var resolved = Entries();
        Assert.Single(missing.Intersect(resolved), line => line.Contains(".#Label.swift", StringComparison.Ordinal));
        Assert.Contains(resolved, line => line.Contains("external", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_previously_valid_file_link_that_breaks_or_cycles_fails_input_discovery(bool cycle)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var package = Path.Combine(_app.Root, "App", "Screens");
        var target = Path.Combine(package, "Shared.swift");
        File.WriteAllText(target, "Alpha");
        File.CreateSymbolicLink(Path.Combine(package, "Label.swift"), "Shared.swift");
        Links().Succeeded();
        File.Delete(target);
        if (cycle)
        {
            File.CreateSymbolicLink(target, "Label.swift");
        }

        var run = Links();
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Label.swift", run.Output, StringComparison.Ordinal);
        Assert.Contains("broken or circular symbolic link", run.Output, StringComparison.Ordinal);
    }

    // The outer build of an app built for several runtime identifiers has none of its own, and builds no Swift, on any
    // system: no platform, no archive, no native reference. The SDK marks an app or extension with its own
    // _CanOutputAppBundle, which this app without the iOS SDK is given.
    [Fact]
    public void The_outer_build_of_an_app_for_several_runtime_identifiers_builds_no_Swift_and_gives_no_error()
    {
        var run = Settings(
            "-p:RuntimeIdentifier=", "-p:RuntimeIdentifiers=iossimulator-arm64%3Biossimulator-x64", "-p:_CanOutputAppBundle=true",
            "-getProperty:_OahuSwiftPlatform").Succeeded();

        using var json = Json(run.Output);
        Assert.Equal("", json.RootElement.GetProperty("Properties").GetProperty("_OahuSwiftBuildHere").GetString());
        Assert.Equal("", json.RootElement.GetProperty("Properties").GetProperty("_OahuSwiftPlatform").GetString());
    }

    // The SDK's build of a macOS app for both of its runtime identifiers, which a Release build that names none is by
    // default: an outer build, with a stand-in for the SDK's _RunRidSpecificBuild that compiles the app for each with
    // the SDK's properties, which is as far as the Swift build goes. The generator runs once, in the outer build,
    // and each identifier's build archives for its own architecture; off macOS none archives. The app's platform is set
    // in a file of the project's, after the .NET SDK looked for its workload, so that none is needed, and is given as one
    // the .NET SDK supports.
    private BuildRun OuterBuild(params string[] arguments)
    {
        WriteRuntime("macos", "macos");
        StandIns();
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.props"), """
            <Project>
              <PropertyGroup>
                <RuntimeIdentifiers>osx-x64;osx-arm64</RuntimeIdentifiers>
                <UseAppHost>false</UseAppHost>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), """
            <Project>
              <PropertyGroup>
                <TargetPlatformIdentifier>macOS</TargetPlatformIdentifier>
                <TargetPlatformSupported>true</TargetPlatformSupported>
                <TargetPlatformVersion>14.0</TargetPlatformVersion>
                <TargetPlatformVersionSupported>true</TargetPlatformVersionSupported>
                <SupportedOSPlatformVersion>14.0</SupportedOSPlatformVersion>
              </PropertyGroup>
              <Target Name="_RunRidSpecificBuild" Condition="'$(RuntimeIdentifiers)' != '' and '$(RuntimeIdentifier)' == ''">
                <ItemGroup>
                  <_StandInIdentifier Include="$(RuntimeIdentifiers)" />
                </ItemGroup>
                <MSBuild Projects="$(MSBuildProjectFullPath)" Targets="Compile"
                         Properties="_IsMultiRidBuild=true;RuntimeIdentifiers=;RuntimeIdentifier=%(_StandInIdentifier.Identity);AppendRuntimeIdentifierToOutputPath=true;BuildProjectReferences=false" />
              </Target>
            </Project>
            """);
        _app.MSBuild("-t:Restore").Succeeded();
        return _app.MSBuild(
        [
            "-t:_RunRidSpecificBuild", "-v:n", "-clp:NoSummary", "-p:_CanOutputAppBundle=true",
            $"-p:OahuSwiftRuntimeFolder={Runtime}", .. arguments,
        ]);
    }

    [Fact]
    public void A_macOS_app_for_both_architectures_generates_once_and_archives_once_for_each()
    {
        var run = OuterBuild().Succeeded();

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, @"swift: \d+ written, \d+ deleted, \d+ unchanged in "));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "Screens", "Sources", "Screens", "Generated", "CounterViewModel.swift")));
        var log = Path.Combine(Tools, "arguments.log");
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Contains("warning OAHU219: ", run.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(log));
            return;
        }

        var arguments = File.ReadAllLines(log);
        Assert.Equal(
            ["ARCHS=x86_64", "ARCHS=arm64"], arguments.Where(argument => argument.StartsWith("ARCHS=", StringComparison.Ordinal)));
        Assert.Equal(2, arguments.Count(argument => argument == "generic/platform=macOS"));
        foreach (var identifier in new[] { "osx-x64", "osx-arm64" })
        {
            Assert.True(File.Exists(Path.Combine(
                _app.Root, "App", "obj", "Debug", AppBuild.Framework, identifier, "oahu", "swift", "Screens.xcframework", "Info.plist")));
        }
    }

    // In the outer build, before it generates and before it builds for either identifier: one error, and no file.
    [Fact]
    public void A_macOS_app_extension_for_both_architectures_is_one_error_before_anything_is_generated()
    {
        var run = OuterBuild("-p:IsAppExtension=true");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(run.Output, "error OAHU222: "));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "Screens", "Sources")));
    }

    // The targets run their script with stand-ins for xcodebuild and plutil: xcodebuild writes its arguments and makes a
    // framework, and a resource bundle where Xcode builds one for the platform of its destination. So the bundle is in
    // the XCFramework only when the script took it from the folder of the platform the targets gave it. A framework for
    // macOS is a versioned bundle, whose Info.plist and resources are in Versions/A/Resources.
    [Theory]
    [InlineData("iossimulator-arm64", "iphonesimulator", "generic/platform=iOS Simulator", "arm64")]
    [InlineData("iossimulator-x64", "iphonesimulator", "generic/platform=iOS Simulator", "x86_64")]
    [InlineData("ios-arm64", "iphoneos", "generic/platform=iOS", "arm64")]
    [InlineData("osx-arm64", "macosx", "generic/platform=macOS", "arm64")]
    [InlineData("osx-x64", "macosx", "generic/platform=macOS", "x86_64")]
    public void The_script_is_given_the_platform_architecture_and_versions_of_the_build(
        string runtimeIdentifier, string platform, string destination, string architecture)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        StandIns();
        var mac = platform == "macosx";
        if (mac)
            WriteRuntime("macos", "macos");

        var run = Archive(
            runtimeIdentifier, ["-getProperty:_OahuSwiftPlatform", .. mac ? ["-p:TargetPlatformIdentifier=macOS"] : Array.Empty<string>()]).Succeeded();

        Assert.Equal(platform, run.Output.Trim());

        var arguments = File.ReadAllLines(Path.Combine(Tools, "arguments.log"));
        Assert.Equal(destination, arguments[Array.IndexOf(arguments, "-destination") + 1]);
        Assert.Equal("Debug", arguments[Array.IndexOf(arguments, "-configuration") + 1]);
        Assert.Contains("ARCHS=" + architecture, arguments);
        Assert.Contains(mac ? "MACOSX_DEPLOYMENT_TARGET=17.2" : "IPHONEOS_DEPLOYMENT_TARGET=17.2", arguments);
        var archive = arguments[Array.IndexOf(arguments, "-archivePath") + 1];
        var plist = Path.Combine(archive, "Products", "usr", "local", "lib", "Screens.framework", mac ? "Versions/A/Resources/Info.plist" : "Info.plist");
        Assert.Equal(
            [
                "-replace CFBundleIdentifier -string com.example.app.Screens " + plist,
                "-replace CFBundleShortVersionString -string 2.3 " + plist,
                "-replace CFBundleVersion -string 45 " + plist,
                "-convert xml1 " + plist,
            ],
            File.ReadAllLines(Path.Combine(Tools, "plutil.log")));
        var work = Path.GetDirectoryName(archive)!;
        Assert.True(Directory.Exists(Path.Combine(
            work, "Screens.xcframework", "Screens.framework", mac ? "Versions/A/Resources" : "", "Screens_Screens.bundle")));
        Assert.Contains(
            "    platforms: [.iOS(.v17), .macOS(.v14)],",
            File.ReadAllLines(Path.Combine(_app.Root, "App", "Screens", ".oahu", "OahuRuntime", "Package.swift")));
        Assert.Contains("minimum system version: 17.2", File.ReadAllLines(Path.Combine(work, "settings.txt")));
    }

    // In one intermediate folder, so that only the settings differ: the build again archives nothing, and the build for
    // another platform archives.
    [Fact]
    public void A_build_for_another_platform_archives_again()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        StandIns();
        const string intermediate = "-p:IntermediateOutputPath=obj/one/";
        string[] Destinations() =>
            [.. File.ReadAllLines(Path.Combine(Tools, "arguments.log")).Where(argument => argument.StartsWith("generic/", StringComparison.Ordinal))];

        Archive("iossimulator-arm64", intermediate).Succeeded();
        Archive("iossimulator-arm64", intermediate).Succeeded();
        Assert.Equal(["generic/platform=iOS Simulator"], Destinations());

        Archive("ios-arm64", intermediate).Succeeded();
        Assert.Equal(["generic/platform=iOS Simulator", "generic/platform=iOS"], Destinations());
    }

    private string Tools => Path.Combine(_app.Root, "tools");

    // The archive's target, with the settings of an app, an iOS one unless the arguments say otherwise, for the runtime identifier given.
    private BuildRun Archive(string runtimeIdentifier, params string[] arguments) => _app.MSBuild(
    [
        "-t:_OahuSwiftSettings;_OahuArchiveSwiftPackage", "-p:TargetPlatformIdentifier=ios", $"-p:RuntimeIdentifier={runtimeIdentifier}",
        "-p:SupportedOSPlatformVersion=17.2", $"-p:OahuSwiftRuntimeFolder={Runtime}", "-p:ApplicationId=com.example.app",
        "-p:ApplicationDisplayVersion=2.3", "-p:ApplicationVersion=45", .. arguments,
    ]);

    private void StandIns()
    {
        Directory.CreateDirectory(Tools);
        Tool("xcodebuild", """
            if [[ $1 == archive ]]; then
                printf '%s\n' "$@" >> "$(dirname "$0")/arguments.log"
                while (( $# )); do
                    case $1 in
                        -archivePath) archive=$2 ;;
                        -derivedDataPath) derived=$2 ;;
                        -destination)
                            case $2 in
                                *Simulator) products=Debug-iphonesimulator resources= ;;
                                *macOS) products=Debug resources=Versions/A/Resources/ ;;
                                *) products=Debug-iphoneos resources= ;;
                            esac ;;
                    esac
                    shift
                done
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework/$resources"
                touch "$archive/Products/usr/local/lib/Screens.framework/${resources}Info.plist"
                mkdir -p "$derived/Build/Intermediates.noindex/ArchiveIntermediates/Screens/BuildProductsPath/$products/Screens_Screens.bundle"
            else
                mkdir -p "$5" && touch "$5/Info.plist" && cp -R "$3" "$5/"
            fi
            """);
        Tool("plutil", """printf '%s\n' "$*" >> "$(dirname "$0")/plutil.log" """);
        _app.Variables["PATH"] = $"{Tools}:{Environment.GetEnvironmentVariable("PATH")}";

        void Tool(string name, string body)
        {
            var file = Path.Combine(Tools, name);
            File.WriteAllText(file, "#!/bin/bash\n" + body + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
