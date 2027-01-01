using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The settings the Swift build checks before it builds anything, read without building, so on any system: the
/// runtime's folder, the iOS version, the runtime identifier, and a host that is not macOS, which builds no Swift. As in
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
            "error OAHU218: App is not built for one runtime identifier, so Oahu cannot build its Swift package Screens. Declare the package in the app's project, or build with one",
            run.Output, StringComparison.Ordinal);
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
    public void An_extra_package_archives_only_for_edits_and_membership_changes()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var extra = Path.Combine(_app.Root, "App", "Extra");
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(extra, "Sources", "Local")).FullName, "File.swift");
        File.WriteAllText(source, "Alpha");

        Assert.Equal(1, Archives(log));
        Assert.Equal(1, Archives(log));
        foreach (var folder in new[] { ".build", ".swiftpm", ".oahu" })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(extra, folder)).FullName, "cache"), "");
        Assert.Equal(1, Archives(log));

        File.WriteAllText(source, "Bravo");
        Assert.Equal(2, Archives(log));
        File.Delete(source);
        Assert.Equal(3, Archives(log));
        Assert.Equal(3, Archives(log));
        File.WriteAllText(source, "Charlie");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddDays(-1));
        Assert.Equal(4, Archives(log));
    }

    [Fact]
    public void A_package_in_an_output_folder_is_tracked_only_when_explicitly_included()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var app = Path.Combine(_app.Root, "App");
        File.WriteAllText(Path.Combine(app, "Directory.Build.targets"), """
            <Project>
              <ItemGroup>
                <OahuSwiftInput Include="." />
                <OahuSwiftInput Include="obj/LocalPackage;bin/LocalPackage" />
              </ItemGroup>
            </Project>
            """);
        string Source(string output) => Path.Combine(app, output, "LocalPackage", "Sources", "My.swift");
        foreach (var output in new[] { "obj", "bin" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Source(output))!);
            File.WriteAllText(Source(output), "Alpha");
        }

        Assert.Equal(1, Archives(log));
        File.WriteAllText(Path.Combine(app, "obj", "build.log"), "intermediate");
        File.WriteAllText(Path.Combine(app, "bin", "build.log"), "output");
        Assert.Equal(1, Archives(log));
        File.WriteAllText(Source("obj"), "Bravo");
        Assert.Equal(2, Archives(log));
        File.WriteAllText(Source("bin"), "Charlie");
        Assert.Equal(3, Archives(log));
        Assert.Equal(3, Archives(log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_extra_package_link_retargeted_to_older_files_with_the_same_names_rebuilds_once(bool nested)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var app = Path.Combine(_app.Root, "App");
        foreach (var package in new[] { "Current", "Older" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(app, package, "Local")).FullName;
            File.WriteAllText(Path.Combine(folder, "File.swift"), package);
        }

        var link = Path.Combine(app, "Extra");
        if (nested)
            link = Path.Combine(Directory.CreateDirectory(link).FullName, "Sources");
        Directory.CreateSymbolicLink(link, Path.Combine(app, "Current"));
        Assert.Equal(1, Archives(log));
        Assert.Equal(1, Archives(log));
        Directory.Delete(link);
        Directory.CreateSymbolicLink(link, Path.Combine(app, "Older"));
        Assert.Equal(2, Archives(log));
        Assert.Equal(2, Archives(log));
    }

    // Such a file is older than the XCFramework, which is written last, though the archive may hold its old text.
    [Fact]
    public void A_source_saved_while_the_archive_runs_is_archived_by_the_next_build_that_succeeds()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var source = Path.Combine(_app.Root, "App", "Screens", "Screen.swift");
        var during = Path.Combine(Path.GetDirectoryName(log)!, "during-archive");
        File.WriteAllText(source, "Alpha");
        File.WriteAllText(during, "printf Bravo > Screen.swift\n"); // Runs in the package's folder.

        Assert.Equal(1, Archives(log));
        Assert.Equal("Bravo", File.ReadAllText(source));

        // An archive that fails leaves it to the one after.
        File.WriteAllText(during, "exit 1\n");
        Assert.Contains("error OAHU223: ", Archive().Output, StringComparison.Ordinal);
        File.Delete(during);
        Assert.Equal(3, Archives(log));
        Assert.Equal(3, Archives(log));
    }

    [Fact]
    public void An_archive_that_fails_or_is_deleted_runs_again()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var source = Path.Combine(_app.Root, "App", "Screens", "Screen.swift");
        var during = Path.Combine(Path.GetDirectoryName(log)!, "during-archive");
        File.WriteAllText(source, "Alpha");
        Assert.Equal(1, Archives(log));

        File.WriteAllText(source, "Bravo");
        File.WriteAllText(during, "exit 1\n");
        Assert.Contains("error OAHU223: ", Archive().Output, StringComparison.Ordinal);
        File.Delete(during);
        Assert.Equal(3, Archives(log));
        Assert.Equal(3, Archives(log));

        var framework = Assert.Single(Directory.GetDirectories(
            Path.Combine(_app.Root, "App", "obj"), "Screens.xcframework", SearchOption.AllDirectories));
        Directory.Delete(framework, recursive: true);
        Assert.Equal(4, Archives(log));
        Assert.Equal(4, Archives(log));
    }

    private BuildRun Archive() => _app.MSBuild(
        "-t:_OahuSwiftSettings;_OahuArchiveSwiftPackage", "-p:TargetPlatformIdentifier=ios", "-p:RuntimeIdentifier=iossimulator-arm64",
        "-p:SupportedOSPlatformVersion=17.0", $"-p:OahuSwiftRuntimeFolder={Runtime}");

    private int Archives(string log)
    {
        Archive().Succeeded();
        return File.ReadAllLines(log).Length;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("LocalPackage")]
    [InlineData("LocalPackage/")]
    public void A_linked_directory_that_disappears_and_returns_rebuilds_once_per_change(string? input)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        var log = SwiftBuildStub.Install(_app);
        var app = Path.Combine(_app.Root, "App");
        var docs = Directory.CreateDirectory(Path.Combine(app, "Docs")).FullName;
        File.WriteAllText(Path.Combine(docs, "Readme.md"), "Readme");
        if (input is null)
        {
            Directory.CreateSymbolicLink(Path.Combine(app, "Screens", "Docs"), "../Docs");
        }
        else
        {
            IncludeDirectory(input);
            Directory.CreateSymbolicLink(Path.Combine(app, "LocalPackage"), "Docs");
        }

        Assert.Equal(1, Archives(log));
        Directory.Move(docs, docs + ".away");
        Assert.Equal(2, Archives(log));
        Assert.Equal(2, Archives(log));
        Directory.Move(docs + ".away", docs);
        Assert.Equal(3, Archives(log));
        Assert.Equal(3, Archives(log));
    }

    [Fact]
    public void A_circular_directory_link_with_a_trailing_slash_fails_input_discovery()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        IncludeDirectory("LocalPackage/");
        Directory.CreateSymbolicLink(Path.Combine(_app.Root, "App", "LocalPackage"), "LocalPackage");

        var run = Links();
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("LocalPackage", run.Output, StringComparison.Ordinal);
        Assert.Contains("broken or circular symbolic link", run.Output, StringComparison.Ordinal);
    }

    private void IncludeDirectory(string input) =>
        File.WriteAllText(Path.Combine(_app.Root, "App", "Directory.Build.targets"), $"""
            <Project>
              <ItemGroup>
                <OahuSwiftInput Include="{input}" />
              </ItemGroup>
            </Project>
            """);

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

    // The targets run their script with stand-ins for xcodebuild and plutil: xcodebuild writes its arguments and makes a
    // framework, and a resource bundle where Xcode builds one for the platform of its destination. So the bundle is in
    // the XCFramework only when the script took it from the folder of the platform the targets gave it.
    [Theory]
    [InlineData("iossimulator-arm64", "iphonesimulator", "generic/platform=iOS Simulator", "arm64")]
    [InlineData("iossimulator-x64", "iphonesimulator", "generic/platform=iOS Simulator", "x86_64")]
    [InlineData("ios-arm64", "iphoneos", "generic/platform=iOS", "arm64")]
    public void The_script_is_given_the_platform_architecture_and_versions_of_the_build(
        string runtimeIdentifier, string platform, string destination, string architecture)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS builds the Swift package.");
        StandIns();

        var run = Archive(runtimeIdentifier, "-getProperty:_OahuSwiftPlatform").Succeeded();

        Assert.Equal(platform, run.Output.Trim());

        var arguments = File.ReadAllLines(Path.Combine(Tools, "arguments.log"));
        Assert.Equal(destination, arguments[Array.IndexOf(arguments, "-destination") + 1]);
        Assert.Equal("Debug", arguments[Array.IndexOf(arguments, "-configuration") + 1]);
        Assert.Contains("ARCHS=" + architecture, arguments);
        Assert.Contains("IPHONEOS_DEPLOYMENT_TARGET=17.2", arguments);
        var archive = arguments[Array.IndexOf(arguments, "-archivePath") + 1];
        var plist = Path.Combine(archive, "Products", "usr", "local", "lib", "Screens.framework", "Info.plist");
        Assert.Equal(
            [
                "-replace CFBundleIdentifier -string com.example.app.Screens " + plist,
                "-replace CFBundleShortVersionString -string 2.3 " + plist,
                "-replace CFBundleVersion -string 45 " + plist,
                "-convert xml1 " + plist,
            ],
            File.ReadAllLines(Path.Combine(Tools, "plutil.log")));
        var work = Path.GetDirectoryName(archive)!;
        Assert.True(Directory.Exists(Path.Combine(work, "Screens.xcframework", "Screens.framework", "Screens_Screens.bundle")));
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

    // The archive's target, with the settings of an iOS app for the runtime identifier given.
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
                        -destination) [[ $2 == *Simulator ]] && platform=iphonesimulator || platform=iphoneos ;;
                    esac
                    shift
                done
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework"
                touch "$archive/Products/usr/local/lib/Screens.framework/Info.plist"
                mkdir -p "$derived/Build/Intermediates.noindex/ArchiveIntermediates/Screens/BuildProductsPath/Debug-$platform/Screens_Screens.bundle"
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
