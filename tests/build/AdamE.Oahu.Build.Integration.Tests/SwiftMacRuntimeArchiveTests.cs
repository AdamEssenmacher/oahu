using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The Oahu runtime's XCFrameworks for a macOS app, which AdamE.Oahu.macOS's targets extract from the package's archives
/// into <c>oahu/runtime/&lt;key&gt;</c> in the app's intermediate folder. The archives are real ones, which ditto makes of
/// small stand-in frameworks with a framework's links. The Swift build runs up to its archive, with a stand-in for
/// xcodebuild that counts the archives it is asked for; no Xcode and no macOS workload runs. The app's folder has a name
/// that is shell syntax, as <see cref="ShellPathTests"/>'s has, and so have all the paths in it.
/// </summary>
public sealed class SwiftMacRuntimeArchiveTests : IDisposable
{
    private static readonly string[] Modules = ["OahuRuntime", "OahuSwiftUI"];

    private readonly AppBuild _app = new(
        appItems: """<OahuSwiftPackage Include="Screens" />""", folder: "oahu-archives $name `echo t` %TEMP% 100% & ^!-", macHost: true);

    public SwiftMacRuntimeArchiveTests()
    {
        var package = Directory.CreateDirectory(Path.Combine(_app.Root, "App", "Screens")).FullName;
        File.WriteAllText(Path.Combine(package, "Package.swift"), "// swift-tools-version: 5.9\n");
        Directory.CreateDirectory(StandIns);
        _app.Variables["PATH"] = $"{StandIns}{Path.PathSeparator}{Environment.GetEnvironmentVariable("PATH")}";
    }

    public void Dispose() => _app.Dispose();

    private string StandIns => Path.Combine(_app.Root, "stand-ins");

    // The package's folder of archives.
    private string Archives => Path.Combine(_app.Root, "package", "xcframeworks");

    private string Extracted => Path.Combine(_app.Root, "App", "obj", "oahu", "runtime");

    private string Archived => Path.Combine(_app.Root, "archived");

    private string Archive(string module) => Path.Combine(Archives, $"{module}.xcframework.zip");

    // What the build's settings and archive read: the folders of the runtime, by name, the temporary ones among them.
    private string[] Folders => Directory.Exists(Extracted)
        ? [.. Directory.EnumerateFileSystemEntries(Extracted).Select(Path.GetFileName).Order(StringComparer.Ordinal)!]
        : [];

    private static void ArchivesAreExtracted() =>
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The runtime is extracted on macOS.");

    // Both of the package's archives, of stand-in frameworks whose binaries hold the contents, and dated as given.
    private void Pack(string contents, DateTime? date = null)
    {
        Directory.CreateDirectory(Archives);
        var folder = Directory.CreateTempSubdirectory("oahu-archives-");
        try
        {
            foreach (var module in Modules)
            {
                AppBuild.WriteXCFramework(folder.FullName, module, "macos");
                var framework = Path.Combine(folder.FullName, $"{module}.xcframework", "slice", $"{module}.framework");
                Directory.CreateDirectory(Path.Combine(framework, "Versions", "A"));
                File.WriteAllText(Path.Combine(framework, "Versions", "A", module), contents);
                Directory.CreateSymbolicLink(Path.Combine(framework, "Versions", "Current"), "A");
                File.CreateSymbolicLink(Path.Combine(framework, module), $"Versions/Current/{module}");
                if (date is { } at)
                {
                    foreach (var entry in folder.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                        entry.LastWriteTimeUtc = at;
                }

                Ditto("-c", "-k", "--norsrc", "--noextattr", "--noacl", "--keepParent",
                    Path.Combine(folder.FullName, $"{module}.xcframework"), Archive(module));
                if (date is { } zipped)
                    File.SetLastWriteTimeUtc(Archive(module), zipped);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // As a folder that was extracted a year ago and that nothing has changed since.
    private void DateLongAgo(string key)
    {
        var folder = Path.Combine(Extracted, key);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "complete"), DateTime.UtcNow.AddYears(-1));
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddYears(-1));
    }

    private static void Ditto(params string[] arguments) => Run("/usr/bin/ditto", arguments);

    private static void Chmod(string mode, string path) => Run("/bin/chmod", mode, path);

    private static void Run(string tool, params string[] arguments)
    {
        using var run = Process.Start(tool, arguments);
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
    }

    private string ArchivesProperty => ArchivesIn(Archives);

    private static string ArchivesIn(string folder) =>
        $"-p:_OahuSwiftRuntimeArchives={folder.Replace("%", "%25", StringComparison.Ordinal)}/";

    private string[] Arguments(string targets, params string[] more) =>
    [
        $"-t:{targets}", "-p:TargetPlatformIdentifier=macOS", "-p:RuntimeIdentifier=osx-arm64", "-p:SupportedOSPlatformVersion=14.0",
        ArchivesProperty, "-clp:NoSummary", .. more,
    ];

    // The settings of the Swift build alone, for the folder they give it.
    private BuildRun Settings(params string[] more) => _app.MSBuild(Arguments("_OahuSwiftSettings", more));

    // The Swift build up to its archive. The archive's condition is read before its dependencies run, so the settings run
    // first, as in a build.
    private void Build()
    {
        ShellPathTests.Tool(StandIns, "plutil", "exit 0");
        ShellPathTests.Tool(StandIns, "xcodebuild", """
            output= archive=
            while (( $# )); do
                case $1 in
                    -archivePath) archive=$2; shift ;;
                    -output) output=$2; shift ;;
                esac
                shift
            done
            if [[ -n $archive ]]; then
                echo archived >> "$(dirname "$0")/../archived"
                mkdir -p "$archive/Products/usr/local/lib/Screens.framework/Versions/A/Resources"
                touch "$archive/Products/usr/local/lib/Screens.framework/Versions/A/Resources/Info.plist"
            else
                mkdir -p "$output" && touch "$output/Info.plist"
            fi
            """);
        if (!File.Exists(Path.Combine(_app.Root, "App", "obj", "project.assets.json")))
            _app.Build("-t:Restore").Succeeded();
        _app.MSBuild(Arguments("_OahuSwiftSettings;_OahuArchiveSwiftPackage")).Succeeded();
    }

    private int SwiftArchives => File.Exists(Archived) ? File.ReadAllLines(Archived).Length : 0;

    // The binary that the links of the runtime's wrapper package lead to, which the app's Swift package is built with.
    private string LinkedBinary(string module) => File.ReadAllText(Path.Combine(
        _app.Root, "App", "Screens", ".oahu", "OahuRuntime", $"{module}.xcframework", "slice", $"{module}.framework", module));

    // The folder holds both frameworks whole, with their links, and nothing else.
    private void AssertWhole(string folder, string contents)
    {
        Assert.Equal(
            ["OahuRuntime.xcframework", "OahuSwiftUI.xcframework", "complete"],
            Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var module in Modules)
        {
            var framework = Path.Combine(folder, $"{module}.xcframework", "slice", $"{module}.framework");
            Assert.Equal("A", new DirectoryInfo(Path.Combine(framework, "Versions", "Current")).LinkTarget);
            Assert.Equal($"Versions/Current/{module}", new FileInfo(Path.Combine(framework, module)).LinkTarget);
            Assert.Equal(contents, File.ReadAllText(Path.Combine(framework, module)));
        }
    }

    // The first build extracts both frameworks and builds the Swift package with them; the next one leaves the folder as
    // it is, and archives nothing. No command in a path runs.
    [Fact]
    public void The_first_build_extracts_the_archives_and_the_next_does_nothing()
    {
        ArchivesAreExtracted();
        Pack("one");

        Build();

        var folder = Assert.Single(Folders);
        Assert.Matches("^[0-9a-f]{64}$", folder);
        AssertWhole(Path.Combine(Extracted, folder), "one");
        Assert.All(Modules, module => Assert.Equal(
            Path.Combine(Extracted, folder, $"{module}.xcframework"),
            new DirectoryInfo(Path.Combine(_app.Root, "App", "Screens", ".oahu", "OahuRuntime", $"{module}.xcframework")).LinkTarget));
        Assert.Equal(1, SwiftArchives);

        var mine = Path.Combine(Extracted, folder, "mine");
        File.WriteAllText(mine, "");
        foreach (var module in Modules)
            File.SetLastWriteTimeUtc(Archive(module), DateTime.UtcNow.AddHours(1));
        Build();

        Assert.Equal([folder], Folders);
        Assert.True(File.Exists(mine), "The same archives, with a newer date, were extracted again.");
        // The file added above is not of the frameworks.
        Assert.Equal(1, SwiftArchives);
        Assert.Empty(Directory.EnumerateFiles(_app.Root, "marker*", SearchOption.AllDirectories));
    }

    // As after a change to a package whose files are older, or to one packed again at its version: the Swift package is
    // built again with the new frameworks. The folder of the earlier ones stays, however old it is.
    [Fact]
    public void Other_archives_of_an_older_date_are_extracted_and_the_Swift_package_archives_again()
    {
        ArchivesAreExtracted();
        Pack("one");
        Build();
        var first = Assert.Single(Folders);
        DateLongAgo(first);

        Pack("two", DateTime.UtcNow.AddYears(-1));
        Build();

        var second = Assert.Single(Folders, folder => folder != first);
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), Folders);
        AssertWhole(Path.Combine(Extracted, first), "one");
        AssertWhole(Path.Combine(Extracted, second), "two");
        Assert.All(Modules, module => Assert.Equal("two", LinkedBinary(module)));
        Assert.Equal(2, SwiftArchives);
    }

    // Two configurations of one project, each with a version of the package of its own, build in turn: the extraction for
    // one leaves the folder of the other, which a build may be reading, whichever is extracted first and however old the
    // other is.
    [Fact]
    public void Configurations_with_other_archives_each_keep_their_folder()
    {
        ArchivesAreExtracted();
        var debugArchives = Path.Combine(_app.Root, "package of Debug");
        Pack("debug");
        Directory.Move(Archives, debugArchives);
        Pack("release");
        void Debug() => Settings("-p:Configuration=Debug", ArchivesIn(debugArchives)).Succeeded();
        void Release() => Settings("-p:Configuration=Release").Succeeded();

        Debug();
        var debug = Assert.Single(Folders);
        DateLongAgo(debug);
        Release();
        var release = Assert.Single(Folders, folder => folder != debug);
        AssertWhole(Path.Combine(Extracted, debug), "debug");

        // The other way around: Debug's is extracted again, beside Release's.
        Directory.Delete(Path.Combine(Extracted, debug), recursive: true);
        DateLongAgo(release);
        Debug();
        Release();

        Assert.Equal(new[] { debug, release }.Order(StringComparer.Ordinal), Folders);
        AssertWhole(Path.Combine(Extracted, debug), "debug");
        AssertWhole(Path.Combine(Extracted, release), "release");
    }

    // Each archive counts for the key, as one alone can change.
    [Fact]
    public void One_changed_archive_is_another_folder()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var swiftUI = File.ReadAllBytes(Archive("OahuSwiftUI"));
        Pack("two");
        File.WriteAllBytes(Archive("OahuSwiftUI"), swiftUI);

        Settings().Succeeded();

        Assert.Equal(2, Folders.Length);
    }

    // An app's own folder is used as it is, and the archives are not even read: there are none.
    [Fact]
    public void A_runtime_folder_the_app_set_extracts_nothing()
    {
        var own = Path.Combine(_app.Root, "own");
        foreach (var module in Modules)
            AppBuild.WriteXCFramework(own, module, "macos");

        var run = Settings($"-p:OahuSwiftRuntimeFolder={own.Replace("%", "%25", StringComparison.Ordinal)}", "-getProperty:_OahuSwiftRuntime").Succeeded();

        Assert.Contains(own + Path.DirectorySeparatorChar, run.Output, StringComparison.Ordinal);
        Assert.Empty(Folders);
    }

    // What a build that was killed left, and a folder with the right name that is not whole, as a cleaning tool can leave
    // one: the build extracts again. The temporary folder stays, however old it is, as nothing tells it from the folder
    // of a build that is extracting now.
    [Fact]
    public void A_folder_that_is_not_complete_is_extracted_again_and_a_temporary_folder_stays()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var key = Assert.Single(Folders);
        var folder = Path.Combine(Extracted, key);
        File.Delete(Path.Combine(folder, "complete"));
        Directory.Delete(Path.Combine(folder, "OahuSwiftUI.xcframework", "slice"), recursive: true);
        File.WriteAllText(Path.Combine(folder, "left over"), "");
        var killed = Path.Combine(Extracted, ".extracting.killed");
        Directory.CreateDirectory(Path.Combine(killed, key));
        Directory.SetLastWriteTimeUtc(killed, DateTime.UtcNow.AddYears(-1));

        Settings().Succeeded();

        AssertWhole(folder, "one");
        Assert.Equal([".extracting.killed", key], Folders);
        Assert.True(Directory.Exists(Path.Combine(killed, key)));
    }

    // A build that stands still in the middle of its extraction for more than an hour, as on a Mac that sleeps: a stand-in
    // for ditto holds it after its first archive, its temporary folder gets a date of two hours ago, and a build with other
    // archives extracts meanwhile, to its end. The first build's folder is then still its own, and it ends with both
    // frameworks: without the folder, ditto would make it again for the second archive alone.
    [Fact]
    public async Task An_extraction_leaves_the_temporary_folder_of_a_build_that_stands_still_for_hours()
    {
        ArchivesAreExtracted();
        var otherArchives = Path.Combine(_app.Root, "other package");
        Pack("other");
        Directory.Move(Archives, otherArchives);
        Pack("one");
        ShellPathTests.Tool(StandIns, "ditto", """
            here=$(dirname "$0")
            if [[ $* == *OahuSwiftUI* ]] && mkdir "$here/held" 2> /dev/null; then
                for (( i = 0; i < 3000; i++ )); do
                    [[ -e $here/released ]] && break
                    sleep 0.1
                done
            fi
            exec /usr/bin/ditto "$@"
            """);

        var held = Task.Run(() => Settings(), TestContext.Current.CancellationToken);
        for (var i = 0; !Directory.Exists(Path.Combine(StandIns, "held")); i++)
        {
            Assert.False(held.IsCompleted || i == 3000, "The first build extracted nothing, or took five minutes to.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var temporary = Assert.Single(Folders);
        Assert.StartsWith(".extracting.", temporary, StringComparison.Ordinal);
        Directory.SetLastWriteTimeUtc(Path.Combine(Extracted, temporary), DateTime.UtcNow.AddHours(-2));
        Settings(ArchivesIn(otherArchives)).Succeeded();
        var other = Assert.Single(Folders, folder => folder != temporary);
        AssertWhole(Path.Combine(Extracted, other), "other");
        File.WriteAllText(Path.Combine(StandIns, "released"), "");
        (await held).Succeeded();

        var key = Assert.Single(Folders, folder => folder != other);
        Assert.Matches("^[0-9a-f]{64}$", key);
        AssertWhole(Path.Combine(Extracted, key), "one");
    }

    // The extracted folders deleted while a build is between its two archives, as by a Clean at the same time: ditto makes
    // the build's folder again for the second archive alone. The build stops, and leaves no folder that a later build
    // takes for a whole one; the next build extracts both.
    [Fact]
    public async Task A_build_whose_folder_is_deleted_between_its_archives_is_an_error_and_leaves_no_folder()
    {
        ArchivesAreExtracted();
        Pack("one");
        ShellPathTests.Tool(StandIns, "ditto", """
            here=$(dirname "$0")
            if [[ $* == *OahuSwiftUI* ]] && mkdir "$here/held" 2> /dev/null; then
                for (( i = 0; i < 3000; i++ )); do
                    [[ -e $here/released ]] && break
                    sleep 0.1
                done
            fi
            exec /usr/bin/ditto "$@"
            """);

        var held = Task.Run(() => Settings(), TestContext.Current.CancellationToken);
        for (var i = 0; !Directory.Exists(Path.Combine(StandIns, "held")); i++)
        {
            Assert.False(held.IsCompleted || i == 3000, "The build extracted nothing, or took five minutes to.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var temporary = Path.Combine(Extracted, Assert.Single(Folders));
        Directory.Delete(Extracted, recursive: true);
        File.WriteAllText(Path.Combine(StandIns, "released"), "");
        var run = await held;

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error [A-Z]+[0-9]+: "));
        Assert.Contains("error OAHU268: ", run.Output, StringComparison.Ordinal);
        Assert.Contains($"The folder {temporary} was deleted while the archives were extracted into it", run.Output, StringComparison.Ordinal);
        Assert.Empty(Folders);

        Settings().Succeeded();
        AssertWhole(Path.Combine(Extracted, Assert.Single(Folders)), "one");
    }

    // Clean removes every extracted folder, also those of other archives and what a killed build left, and the next build
    // extracts again. Clean runs without the platform, which it would need the macOS workload for, and which its target
    // does not read.
    [Fact]
    public void Clean_removes_the_extracted_folders_and_the_next_build_extracts_again()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var first = Assert.Single(Folders);
        Pack("two");
        Settings().Succeeded();
        var second = Assert.Single(Folders, folder => folder != first);
        Directory.CreateDirectory(Path.Combine(Extracted, ".extracting.killed", second));

        // The files named complete go by themselves, before the folders, whose own removal a build that is ended could
        // leave half done.
        var clean = _app.MSBuild("-t:Clean", "-v:n", ArchivesProperty).Succeeded();
        Assert.All([first, second], key =>
            Assert.Contains($"Deleting file \"{Path.Combine(Extracted, key, "complete")}\".", clean.Output, StringComparison.Ordinal));
        Assert.False(Directory.Exists(Extracted));

        Settings().Succeeded();
        Assert.Equal([second], Folders);
        AssertWhole(Path.Combine(Extracted, second), "two");
    }

    // As a Clean that is ended midway leaves it, here by a folder it cannot delete from: a warning, and a folder that the
    // next build does not take for a whole one.
    [Fact]
    public void A_folder_that_Clean_could_not_delete_whole_is_extracted_again()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var key = Assert.Single(Folders);
        var kept = Path.Combine(Extracted, key, "OahuRuntime.xcframework");
        Chmod("u-w", kept);

        var clean = _app.MSBuild("-t:Clean", ArchivesProperty).Succeeded();
        Assert.Contains("warning MSB3231: ", clean.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(kept, "Info.plist")));
        Chmod("u+w", kept);

        Settings().Succeeded();
        AssertWhole(Path.Combine(Extracted, key), "one");
    }

    // Each of two builds has extracted both archives before either gives its folder the name, and the second then finds the
    // first's there: a stand-in for ditto waits for the other build's, and in one of the two until that folder is
    // there. One makes the folder, and the other uses it as it is: the file that the stand-in writes into the folder once
    // it is there is still in it.
    [Fact]
    public async Task Two_builds_at_once_end_with_one_complete_folder()
    {
        ArchivesAreExtracted();
        Pack("one");
        ShellPathTests.Tool(StandIns, "ditto", """
            /usr/bin/ditto "$@" || exit
            [[ $* == *OahuSwiftUI* ]] || exit 0
            here=$(dirname "$0") folder=${!#}
            there=$(dirname "$(dirname "$folder")")/$(basename "$folder")
            both() { files=("$here"/extracted.*); (( ${#files[@]} == 2 )); }
            named() { [[ -e $there/complete ]]; }
            await() {
                for (( i = 0; i < 1200; i++ )); do
                    "$1" && return
                    sleep 0.1
                done
                echo "The other build's $1 took two minutes."
                exit 1
            }
            touch "$here/extracted.$$"
            await both
            if ! mkdir "$here/first" 2> /dev/null; then
                await named
                touch "$there/mine"
            fi
            """);

        var runs = await Task.WhenAll(
            Enumerable.Range(0, 2).Select(_ => Task.Run(() => Settings("-getProperty:OahuSwiftRuntimeFolder"), TestContext.Current.CancellationToken)));

        var key = Assert.Single(Folders);
        var mine = Path.Combine(Extracted, key, "mine");
        Assert.True(File.Exists(mine), "The second build changed the first's whole folder.");
        File.Delete(mine);
        AssertWhole(Path.Combine(Extracted, key), "one");
        Assert.Equal(2, Directory.EnumerateFiles(StandIns, "extracted.*").Count());
        foreach (var run in runs)
            Assert.Contains(Path.Combine(Extracted, key) + "/", run.Succeeded().Output, StringComparison.Ordinal);
    }

    // Two builds find a folder that is not complete. A stand-in for mv holds the first, which has found that and has moved
    // nothing yet, until the other has put a whole folder there and ended: the first leaves that folder, which the other
    // build's app is built from by then, where it is and as it is. The file written into it shows that it is the same
    // folder.
    [Fact]
    public async Task A_whole_folder_that_another_build_put_where_one_was_not_complete_stays()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var key = Assert.Single(Folders);
        var folder = Path.Combine(Extracted, key);
        File.Delete(Path.Combine(folder, "complete"));
        ShellPathTests.Tool(StandIns, "mv", """
            here=$(dirname "$0")
            if mkdir "$here/held" 2> /dev/null; then
                for (( i = 0; i < 3000; i++ )); do
                    [[ -e $here/released ]] && break
                    sleep 0.1
                done
            fi
            exec /bin/mv "$@"
            """);

        var held = Task.Run(() => Settings(), TestContext.Current.CancellationToken);
        for (var i = 0; !Directory.Exists(Path.Combine(StandIns, "held")); i++)
        {
            Assert.False(held.IsCompleted || i == 3000, "The first build moved nothing, or took five minutes to.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Settings().Succeeded();
        AssertWhole(folder, "one");
        var mine = Path.Combine(folder, "mine");
        File.WriteAllText(mine, "");
        File.WriteAllText(Path.Combine(StandIns, "released"), "");
        (await held).Succeeded();

        Assert.True(File.Exists(mine), "The first build moved the other's whole folder away.");
        File.Delete(mine);
        AssertWhole(folder, "one");
        Assert.Equal([key], Folders);
    }

    // A folder that is not complete and cannot be emptied, here for a folder in it that cannot be moved: an error that
    // names it, and nothing else is left there. The script never moves the folder itself out of the way, which would take
    // a whole folder that another build had put there.
    [Fact]
    public void A_folder_that_is_not_complete_and_cannot_be_emptied_is_an_error_that_names_it()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var key = Assert.Single(Folders);
        var folder = Path.Combine(Extracted, key);
        File.Delete(Path.Combine(folder, "complete"));
        var kept = Path.Combine(folder, "OahuRuntime.xcframework");
        Chmod("u-w", kept);

        BuildRun run;
        try
        {
            run = Settings();
        }
        finally
        {
            Chmod("u+w", kept);
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error [A-Z]+[0-9]+: "));
        Assert.Contains("error OAHU268: ", run.Output, StringComparison.Ordinal);
        Assert.Contains($"Could not move the extracted frameworks to {folder}: ", run.Output, StringComparison.Ordinal);
        Assert.Equal([key], Folders);
        Assert.Equal(["OahuRuntime.xcframework"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));

        Settings().Succeeded();
        AssertWhole(folder, "one");
    }

    // A link under the key's name, to a folder elsewhere: the script empties the folder of that name only from inside it,
    // and would be inside the link's folder. It leaves that folder as it is, and the build stops until the link is gone.
    [Fact]
    public void A_link_where_the_folder_would_be_is_an_error_and_what_it_leads_to_stays()
    {
        ArchivesAreExtracted();
        Pack("one");
        Settings().Succeeded();
        var key = Assert.Single(Folders);
        var folder = Path.Combine(Extracted, key);
        Directory.Delete(folder, recursive: true);
        var elsewhere = Path.Combine(_app.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "mine"), "kept");
        Directory.CreateSymbolicLink(folder, elsewhere);

        var run = Settings();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error [A-Z]+[0-9]+: "));
        Assert.Contains("error OAHU268: ", run.Output, StringComparison.Ordinal);
        Assert.Contains($"Could not move the extracted frameworks to {folder}: ", run.Output, StringComparison.Ordinal);
        Assert.Equal(elsewhere, new DirectoryInfo(folder).LinkTarget);
        Assert.Equal(["mine"], Directory.EnumerateFileSystemEntries(elsewhere).Select(Path.GetFileName));
        Assert.Equal([key], Folders);

        Directory.Delete(folder);
        Settings().Succeeded();
        AssertWhole(folder, "one");
    }

    // An archive that is cut short, one of something else, and one that is missing: an error that names the archive, and no
    // folder that a later build could take for the runtime.
    [Theory]
    [InlineData("cut", "error OAHU268: ", "ditto could not extract ")]
    [InlineData("other", "error OAHU268: ", "holds no OahuSwiftUI.xcframework/Info.plist")]
    [InlineData("missing", "error MSB3954: ", "")]
    public void An_archive_that_cannot_be_extracted_is_an_error_that_names_it(string damage, string error, string message)
    {
        ArchivesAreExtracted();
        Pack("one");
        var archive = Archive("OahuSwiftUI");
        if (damage == "cut")
            File.WriteAllBytes(archive, File.ReadAllBytes(archive)[..200]);
        else if (damage == "other")
            File.Copy(Archive("OahuRuntime"), archive, overwrite: true);
        else
            File.Delete(archive);

        var run = Settings();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error [A-Z]+[0-9]+: "));
        Assert.Contains(error, run.Output, StringComparison.Ordinal);
        Assert.Contains(message, run.Output, StringComparison.Ordinal);
        Assert.Contains(archive, run.Output, StringComparison.Ordinal);
        Assert.Empty(Folders);
    }

    // Only macOS has ditto, and a folder extracted elsewhere would be taken for one with its links.
    [Fact]
    public void A_build_that_is_not_on_macOS_extracts_nothing_and_is_OAHU220()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "A build on macOS extracts the archives.");

        var run = Settings();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU220: OahuSwiftRuntimeFolder is not set", run.Output, StringComparison.Ordinal);
        Assert.Empty(Folders);
    }
}
