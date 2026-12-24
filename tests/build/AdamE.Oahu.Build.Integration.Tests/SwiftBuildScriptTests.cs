using System.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The script that archives the Swift package, run with stand-ins for xcodebuild and plutil, and for mv when a test makes
/// it fail: it puts the XCFramework in place, with the resource bundles the archive built inside its framework, and any
/// step that fails is its exit code, which the targets make OAHU223.
/// </summary>
public sealed class SwiftBuildScriptTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-swift-script-");

    public SwiftBuildScriptTests()
    {
        Directory.CreateDirectory(Package);
        Directory.CreateDirectory(Tools);

        // xcodebuild archive makes the archive's framework, and each resource bundle that the file bundles lists, one a
        // line with its files, as Xcode does: in its intermediate folder, linked from its products for the configuration
        // and platform, and a bundle built for the Mac beside them. -create-xcframework copies the framework it is given
        // into the folder it makes, with its links. Each archive adds its OAHU_SWIFT_ARCHIVE to archives.log, and writes
        // its arguments, one a line, in arguments.log. For macOS the framework is a versioned bundle, whose files are in
        // Versions/A behind links; each resource bundle is a deep one, whose files are in Contents, with a link to the
        // first of them, latest; and the products are in a folder named by the configuration alone.
        // plutil writes what it was asked to do in plutil.log.
        Tool("xcodebuild", """
            arguments=("$@")
            output= archive= derived= destination= configuration= framework=
            while (( $# )); do
                case $1 in
                    -archivePath) archive=$2; shift ;;
                    -derivedDataPath) derived=$2; shift ;;
                    -destination) destination=$2; shift ;;
                    -configuration) configuration=$2; shift ;;
                    -framework) framework=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            if [[ -n $archive ]]; then
                printf '%s\n' "$OAHU_SWIFT_ARCHIVE" >> "$(dirname "$0")/archives.log"
                printf '%s\n' "${arguments[@]}" > "$(dirname "$0")/arguments.log"
                built=$archive/Products/usr/local/lib/Screens.framework
                build=$derived/Build/Intermediates.noindex/ArchiveIntermediates/Screens
                case $destination in
                    'generic/platform=macOS') platform=macosx products=$configuration ;;
                    'generic/platform=iOS') platform=iphoneos products=$configuration-iphoneos ;;
                    'generic/platform=iOS Simulator') platform=iphonesimulator products=$configuration-iphonesimulator ;;
                    *) exit 70 ;;
                esac
                if [[ $platform == macosx ]]; then
                    mkdir -p "$built/Versions/A/Resources"
                    touch "$built/Versions/A/Screens" "$built/Versions/A/Resources/Info.plist"
                    ln -s A "$built/Versions/Current"
                    ln -s Versions/Current/Screens "$built/Screens"
                    ln -s Versions/Current/Resources "$built/Resources"
                else
                    mkdir -p "$built" "$build/BuildProductsPath/$configuration/Host_Host.bundle"
                    touch "$built/Info.plist"
                fi
                if [[ -f $(dirname "$0")/bundles ]]; then
                    while read -r name files; do
                        bundle=$build/IntermediateBuildFilesPath/UninstalledProducts/$platform/$name.bundle
                        plist=$bundle/Info.plist resources=$bundle
                        [[ $platform == macosx ]] && plist=$bundle/Contents/Info.plist resources=$bundle/Contents/Resources
                        mkdir -p "$resources" "$build/BuildProductsPath/$products"
                        touch "$plist"
                        for file in $files; do touch "$resources/$file"; done
                        [[ $platform == macosx ]] && ln -sfn "${files%% *}" "$resources/latest"
                        ln -sfn "$bundle" "$build/BuildProductsPath/$products/$name.bundle"
                    done < "$(dirname "$0")/bundles"
                fi
            else
                mkdir -p "$output" && touch "$output/Info.plist" && cp -R "$framework" "$output/"
            fi
            """);
        Tool("plutil", """printf '%s\n' "$*" >> "$(dirname "$0")/plutil.log" """);
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private string Package => Path.Combine(_directory.FullName, "Screens");

    private string Tools => Path.Combine(_directory.FullName, "tools");

    private string Work => Path.Combine(_directory.FullName, "work");

    private void Tool(string name, string body)
    {
        var path = Path.Combine(Tools, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // The framework the XCFramework holds, as the stand-in copies it.
    private string Framework => Path.Combine(Work, "Screens.xcframework", "Screens.framework");

    private string Products(string platform) => Path.Combine(
        Work, "DerivedData", "Build", "Intermediates.noindex", "ArchiveIntermediates", "Screens", "BuildProductsPath",
        platform == "macosx" ? "Release" : "Release-" + platform);

    private string Intermediate(string platform) => Path.Combine(
        Work, "DerivedData", "Build", "Intermediates.noindex", "ArchiveIntermediates", "Screens", "IntermediateBuildFilesPath", "UninstalledProducts", platform);

    // The bundles the next archive builds, each with its files.
    private void Bundles(params string[] lines) => File.WriteAllLines(Path.Combine(Tools, "bundles"), lines);

    private string[] Converted => File.Exists(Path.Combine(Tools, "plutil.log"))
        ? [.. File.ReadAllLines(Path.Combine(Tools, "plutil.log")).Where(line => line.StartsWith("-convert xml1 ", StringComparison.Ordinal))]
        : [];

    private (int ExitCode, string Output) Run(
        string platform = "iphonesimulator", string destination = "generic/platform=iOS Simulator", string minimum = "17.0")
    {
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "BuildTargets", "oahu-swift-build.sh"), Package, "Screens",
            platform, destination, "arm64", "Release", minimum, Work, "com.example.app.Screens", "1.0", "1",
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["PATH"] = $"{Tools}:{Environment.GetEnvironmentVariable("PATH")}";
        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEnd() + run.StandardError.ReadToEnd();
        run.WaitForExit();
        return (run.ExitCode, output);
    }

    private (int ExitCode, string Output) RunForMac() => Run("macosx", "generic/platform=macOS", "14.0");

    [Fact]
    public void A_run_puts_the_XCFramework_in_place_and_leaves_no_staging_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(Path.Combine(Work, "Screens.xcframework", "Info.plist")));
        Assert.False(Directory.Exists(Path.Combine(Work, "staged")));
    }

    // SwiftPM caches an evaluated Package.swift by its text and the environment, so one that looks for a file is evaluated
    // again only in another environment.
    [Fact]
    public void Each_archive_runs_with_a_value_of_its_own_in_the_environment()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        Assert.Equal(0, Run().ExitCode);
        Assert.Equal(0, Run().ExitCode);

        var archives = File.ReadAllLines(Path.Combine(Tools, "archives.log"));
        Assert.Equal(2, archives.Length);
        Assert.DoesNotContain("", archives);
        Assert.NotEqual(archives[0], archives[1]);
    }

    [Fact]
    public void A_move_that_fails_is_the_scripts_failure_and_says_so()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Tool("mv", "exit 1");

        var (exitCode, output) = Run();

        Assert.Equal(6, exitCode);
        Assert.Contains("Could not move ", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Work, "Screens.xcframework")));
    }

    // The framework in the archive, where the script converts the bundles' Info.plist files before the XCFramework.
    private string Archived(string bundle) => Path.Combine(Work, "archive.xcarchive", "Products", "usr", "local", "lib", "Screens.framework", bundle, "Info.plist");

    [Fact]
    public void Each_resource_bundle_of_the_archives_products_goes_into_the_frameworks_root_with_its_Info_plist_as_XML()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens Assets.car note.txt", "Local_Local local.txt");

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(Path.Combine(Framework, "Screens_Screens.bundle", "Assets.car")));
        Assert.True(File.Exists(Path.Combine(Framework, "Screens_Screens.bundle", "note.txt")));
        Assert.True(File.Exists(Path.Combine(Framework, "Local_Local.bundle", "local.txt")));
        Assert.Null(new DirectoryInfo(Path.Combine(Framework, "Screens_Screens.bundle")).LinkTarget);
        Assert.False(Directory.Exists(Path.Combine(Framework, "Host_Host.bundle")));
        Assert.Contains("-convert xml1 " + Archived("Screens_Screens.bundle"), Converted);
        Assert.Contains("-convert xml1 " + Archived("Local_Local.bundle"), Converted);
    }

    [Fact]
    public void A_device_archive_takes_the_bundles_of_its_own_platform()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens note.txt");

        var (exitCode, output) = Run("iphoneos", "generic/platform=iOS");

        Assert.True(exitCode == 0, output);
        Assert.True(Directory.Exists(Products("iphoneos")));
        Assert.True(File.Exists(Path.Combine(Framework, "Screens_Screens.bundle", "note.txt")));
    }

    // An earlier archive's bundles are removed before the next, link and bundle, so a resource or a target's resources
    // removed since then are not in the framework, as when the stand-in builds them no more.
    [Fact]
    public void A_bundle_or_a_resource_that_the_next_archive_does_not_build_is_not_in_its_framework()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens old.txt", "Local_Local local.txt");
        Assert.Equal(0, Run().ExitCode);
        Bundles("Screens_Screens new.txt");

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(Path.Combine(Framework, "Screens_Screens.bundle", "new.txt")));
        Assert.False(File.Exists(Path.Combine(Framework, "Screens_Screens.bundle", "old.txt")));
        Assert.False(Directory.Exists(Path.Combine(Framework, "Local_Local.bundle")));
        Assert.False(Directory.Exists(Path.Combine(Products("iphonesimulator"), "Local_Local.bundle")));
        Assert.False(Directory.Exists(Path.Combine(Intermediate("iphonesimulator"), "Local_Local.bundle")));
    }

    [Fact]
    public void A_leftover_link_to_a_folder_elsewhere_is_removed_and_the_folder_is_kept()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        var elsewhere = _directory.CreateSubdirectory("elsewhere");
        var kept = Path.Combine(elsewhere.FullName, "kept.txt");
        File.WriteAllText(kept, "kept");
        Directory.CreateDirectory(Products("iphonesimulator"));
        var link = Path.Combine(Products("iphonesimulator"), "Old_Old.bundle");
        Directory.CreateSymbolicLink(link, elsewhere.FullName);

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.True(File.Exists(kept));
        Assert.Null(new DirectoryInfo(link).LinkTarget);
        Assert.False(Directory.Exists(Path.Combine(Framework, "Old_Old.bundle")));
    }

    [Fact]
    public void A_package_without_resources_gives_a_framework_with_no_bundle_and_converts_only_its_Info_plist()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        var (exitCode, output) = Run();

        Assert.True(exitCode == 0, output);
        Assert.Equal(["Info.plist"], Directory.EnumerateFileSystemEntries(Framework).Select(Path.GetFileName));
        Assert.Equal(["-convert xml1 " + Path.Combine(Work, "archive.xcarchive", "Products", "usr", "local", "lib", "Screens.framework", "Info.plist")], Converted);
    }

    // The link to the bundle that the build's products hold is followed, and a link inside the bundle is not.
    [Fact]
    public void A_Mac_framework_holds_the_bundles_in_its_version_s_resources_and_keeps_its_links()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens note.txt Assets.car", "Local_Local local.txt");

        var (exitCode, output) = RunForMac();

        Assert.True(exitCode == 0, output);
        var resources = Path.Combine(Framework, "Versions", "A", "Resources");
        var screens = Path.Combine(resources, "Screens_Screens.bundle");
        Assert.Null(new DirectoryInfo(screens).LinkTarget);
        Assert.True(File.Exists(Path.Combine(screens, "Contents", "Resources", "note.txt")));
        Assert.True(File.Exists(Path.Combine(screens, "Contents", "Resources", "Assets.car")));
        Assert.Equal("note.txt", new FileInfo(Path.Combine(screens, "Contents", "Resources", "latest")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(resources, "Local_Local.bundle", "Contents", "Resources", "local.txt")));
        // The root holds no bundle, as codesign refuses one there: only the links, and the versions.
        Assert.Equal(["Resources", "Screens", "Versions"], Directory.EnumerateFileSystemEntries(Framework).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("Versions/Current/Resources", new DirectoryInfo(Path.Combine(Framework, "Resources")).LinkTarget);
        Assert.Equal("Versions/Current/Screens", new FileInfo(Path.Combine(Framework, "Screens")).LinkTarget);
        Assert.Equal("A", new DirectoryInfo(Path.Combine(Framework, "Versions", "Current")).LinkTarget);
    }

    [Fact]
    public void A_Mac_framework_s_Info_plist_is_set_and_converted_in_its_resources_and_each_bundle_s_in_its_contents()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens note.txt");

        var (exitCode, output) = RunForMac();

        Assert.True(exitCode == 0, output);
        var resources = Path.Combine(Work, "archive.xcarchive", "Products", "usr", "local", "lib", "Screens.framework", "Versions", "A", "Resources");
        var plist = Path.Combine(resources, "Info.plist");
        Assert.Equal(
            [
                "-replace CFBundleIdentifier -string com.example.app.Screens " + plist,
                "-replace CFBundleShortVersionString -string 1.0 " + plist,
                "-replace CFBundleVersion -string 1 " + plist,
                "-convert xml1 " + plist,
                "-convert xml1 " + Path.Combine(resources, "Screens_Screens.bundle", "Contents", "Info.plist"),
            ],
            File.ReadAllLines(Path.Combine(Tools, "plutil.log")));
    }

    [Theory]
    [InlineData("iphoneos", "generic/platform=iOS", "17.2", "IPHONEOS_DEPLOYMENT_TARGET=17.2")]
    [InlineData("iphonesimulator", "generic/platform=iOS Simulator", "17.2", "IPHONEOS_DEPLOYMENT_TARGET=17.2")]
    [InlineData("macosx", "generic/platform=macOS", "14.2", "MACOSX_DEPLOYMENT_TARGET=14.2")]
    public void The_minimum_system_version_is_the_deployment_target_of_the_platform_alone(
        string platform, string destination, string minimum, string setting)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        var (exitCode, output) = Run(platform, destination, minimum);

        Assert.True(exitCode == 0, output);
        var arguments = File.ReadAllLines(Path.Combine(Tools, "arguments.log"));
        Assert.Equal([setting], arguments.Where(argument => argument.Contains("DEPLOYMENT_TARGET", StringComparison.Ordinal)));
        Assert.Equal(destination, arguments[Array.IndexOf(arguments, "-destination") + 1]);
        Assert.Contains("ARCHS=arm64", arguments);
    }

    [Fact]
    public void A_bundle_that_the_next_Mac_archive_does_not_build_is_not_in_its_framework()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");
        Bundles("Screens_Screens old.txt", "Local_Local local.txt");
        Assert.Equal(0, RunForMac().ExitCode);
        Bundles("Screens_Screens new.txt");

        var (exitCode, output) = RunForMac();

        Assert.True(exitCode == 0, output);
        var resources = Path.Combine(Framework, "Versions", "A", "Resources");
        Assert.Equal(
            ["latest", "new.txt"],
            Directory.EnumerateFiles(Path.Combine(resources, "Screens_Screens.bundle", "Contents", "Resources")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(resources, "Local_Local.bundle")));
        Assert.False(Directory.Exists(Path.Combine(Products("macosx"), "Local_Local.bundle")));
        Assert.False(Directory.Exists(Path.Combine(Intermediate("macosx"), "Local_Local.bundle")));
    }

    [Theory]
    [InlineData("maccatalyst")]
    [InlineData("")]
    public void A_platform_the_script_does_not_know_is_a_failure_that_names_it_before_anything_is_written(string platform)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script runs on macOS.");

        var (exitCode, output) = Run(platform);

        Assert.Equal(2, exitCode);
        Assert.Contains($"The platform '{platform}' is not one this script builds for: iphoneos, iphonesimulator or macosx.", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Work));
        Assert.False(File.Exists(Path.Combine(Tools, "archives.log")));
    }
}
