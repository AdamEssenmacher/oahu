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
        // into the folder it makes. Each archive adds its OAHU_SWIFT_ARCHIVE to archives.log.
        // plutil writes what it was asked to do in plutil.log.
        Tool("xcodebuild", """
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
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework"
                touch "$archive/Products/usr/local/lib/Screens.framework/Info.plist"
                platform=iphoneos
                [[ $destination == *Simulator* ]] && platform=iphonesimulator
                build=$derived/Build/Intermediates.noindex/ArchiveIntermediates/Screens
                mkdir -p "$build/BuildProductsPath/$configuration/Host_Host.bundle"
                if [[ -f $(dirname "$0")/bundles ]]; then
                    while read -r name files; do
                        bundle=$build/IntermediateBuildFilesPath/UninstalledProducts/$platform/$name.bundle
                        mkdir -p "$bundle" "$build/BuildProductsPath/$configuration-$platform"
                        touch "$bundle/Info.plist"
                        for file in $files; do touch "$bundle/$file"; done
                        ln -sfn "$bundle" "$build/BuildProductsPath/$configuration-$platform/$name.bundle"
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
        Work, "DerivedData", "Build", "Intermediates.noindex", "ArchiveIntermediates", "Screens", "BuildProductsPath", "Release-" + platform);

    private string Intermediate(string platform) => Path.Combine(
        Work, "DerivedData", "Build", "Intermediates.noindex", "ArchiveIntermediates", "Screens", "IntermediateBuildFilesPath", "UninstalledProducts", platform);

    // The bundles the next archive builds, each with its files.
    private void Bundles(params string[] lines) => File.WriteAllLines(Path.Combine(Tools, "bundles"), lines);

    private string[] Converted => File.Exists(Path.Combine(Tools, "plutil.log"))
        ? [.. File.ReadAllLines(Path.Combine(Tools, "plutil.log")).Where(line => line.StartsWith("-convert xml1 ", StringComparison.Ordinal))]
        : [];

    private (int ExitCode, string Output) Run(string destination = "generic/platform=iOS Simulator")
    {
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "BuildTargets", "oahu-swift-build.sh"), Package, "Screens",
            destination, "arm64", "Release", "17.0", Work, "com.example.app.Screens", "1.0", "1",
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

        var (exitCode, output) = Run("generic/platform=iOS");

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
}
