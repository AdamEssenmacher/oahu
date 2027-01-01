using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// AdamE.Oahu.macOS's targets in the build of a macOS app: the removal of the app's copy of the Swift package's framework
/// under <c>Contents/Frameworks</c> before the SDK copies it in, and the checks that are <c>OAHU263</c>. A macOS framework
/// is a versioned bundle, whose binary and <c>Resources</c> at its root are links into <c>Versions/A</c>. A stand-in for the
/// SDK's <c>_CopyDirectoriesToBundle</c> and the target that sets its items has the SDK's inputs, outputs and order: it
/// deletes the stamp of a framework the app does not hold, then copies each framework that is newer than its stamp, links
/// as links and with no deletion, as ditto does. No Xcode and no macOS workload runs.
/// </summary>
public sealed class SwiftMacFrameworkTests : IDisposable
{
    private readonly AppBuild _app = new(
        appItems: """<OahuSwiftPackage Include="Screens" Condition="'$(SwiftPackage)' == 'true'" />""", macHost: true);

    public void Dispose() => _app.Dispose();

    private string Frameworks => Path.Combine(_app.Root, "App.app", "Contents", "Frameworks");

    // The resource in the app's copy, by its path under Versions/A, and not through a link.
    private string Note(string name) => Path.Combine(Frameworks, $"{name}.framework", "Versions", "A", "Resources", "note.txt");

    private string CopiedBinary(string name) => File.ReadAllText(Path.Combine(Frameworks, $"{name}.framework", name));

    // A versioned bundle built into a folder of its own, with a resource, and a binary of the contents.
    private string Framework(string folder, string name, string contents = "one")
    {
        var framework = Path.Combine(_app.Root, "work", folder, $"{name}.framework");
        Directory.CreateDirectory(Path.Combine(framework, "Versions", "A", "Resources"));
        File.WriteAllText(Path.Combine(framework, "Versions", "A", name), contents);
        File.WriteAllText(Path.Combine(framework, "Versions", "A", "Resources", "Info.plist"), "plist");
        File.WriteAllText(Path.Combine(framework, "Versions", "A", "Resources", "note.txt"), "");
        Directory.CreateSymbolicLink(Path.Combine(framework, "Versions", "Current"), "A");
        File.CreateSymbolicLink(Path.Combine(framework, name), $"Versions/Current/{name}");
        Directory.CreateSymbolicLink(Path.Combine(framework, "Resources"), "Versions/Current/Resources");
        return framework;
    }

    // The copy into the app, of each framework with the metadata of its native reference, none when the kind is null.
    // Each is listed twice, as the SDK does: as it was before it had a stamp, and with it. Without the platform, which would import the macOS workload's own targets where it is installed: the targets that
    // run with the copy do not read it.
    private BuildRun Copy(params (string Folder, string? Kind)[] frameworks)
    {
        var items = string.Concat(frameworks.Select(framework =>
        {
            var name = Path.GetFileNameWithoutExtension(framework.Folder);
            var folder = AppBuild.Escaped(framework.Folder);
            string Item(string stamp) => $"""
                <_DirectoriesToPublish Include="{folder}/{name}">
                  <SourceDirectory>{folder}/</SourceDirectory>
                  <TargetDirectory>{AppBuild.Escaped(Frameworks)}/{name}.framework</TargetDirectory>
                  {stamp}
                  {(framework.Kind is null ? "" : $"<OahuSwiftFramework>{framework.Kind}</OahuSwiftFramework><OahuProject>App</OahuProject>")}
                </_DirectoriesToPublish>
                """;
            return Item("") + Item($"<StampLocation>$(IntermediateOutputPath)copieddirectories/$([MSBuild]::StableStringHash('{folder}'))</StampLocation>");
        }));
        var standIn = Path.Combine(_app.Root, "copy-stand-in.targets");
        File.WriteAllText(standIn, $"""
            <Project>
              <Target Name="_StandInFrameworksToPublish">
                <PropertyGroup>
                  <_CopyDirectoriesToBundleInputFile>$(IntermediateOutputPath)CopyDirectoriesToBundleInputs.cache</_CopyDirectoriesToBundleInputFile>
                </PropertyGroup>
                <WriteLinesToFile File="$(_CopyDirectoriesToBundleInputFile)" Lines="settings" Overwrite="true" WriteOnlyWhenDifferent="true" />
                <ItemGroup>
                  {items}
                  <_StandInStampToDelete Include="@(_DirectoriesToPublish->'%(StampLocation)')" Condition="!Exists('%(_DirectoriesToPublish.TargetDirectory)')" />
                  <_DirectoriesToPublishInfoPlist Include="@(_DirectoriesToPublish->'%(SourceDirectory)/Info.plist')" Condition="Exists('%(_DirectoriesToPublish.SourceDirectory)/Info.plist')" />
                </ItemGroup>
                <Delete Files="@(_StandInStampToDelete)" />
              </Target>
              <Target Name="_CopyDirectoriesToBundle"
                      DependsOnTargets="_StandInFrameworksToPublish"
                      Inputs="@(_DirectoriesToPublish);@(_DirectoriesToPublishInfoPlist);$(_CopyDirectoriesToBundleInputFile)"
                      Outputs="@(_DirectoriesToPublish -> '%(StampLocation)')">
                <MakeDir Directories="%(_DirectoriesToPublish.TargetDirectory)" />
                <Exec Command="tar -cf - -C &quot;$FROM&quot; . | tar -xf - -C &quot;$TO&quot;"
                      EnvironmentVariables="FROM=%(_DirectoriesToPublish.SourceDirectory);TO=%(_DirectoriesToPublish.TargetDirectory)" />
                <WriteLinesToFile File="%(_DirectoriesToPublish.StampLocation)" Lines="copied" Overwrite="true" Condition="'%(_DirectoriesToPublish.StampLocation)' != ''" />
                <Message Importance="high" Text="Copied %(_DirectoriesToPublish.Filename)." />
              </Target>
            </Project>
            """);
        return _app.MSBuild(
            "-t:_CopyDirectoriesToBundle", "-v:n", "-clp:NoSummary", "-p:_OahuRemoveSwiftFrameworksHere=true",
            $"-p:CustomAfterMicrosoftCommonTargets={standIn}");
    }

    private static void LinksAreMade() =>
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A macOS framework holds links, which the stand-in's tar and Windows do not both keep.");

    // Sets the date of everything the copies before wrote and read, links themselves and not what they name, to one of the
    // past, so a file written after it is newer than each stamp, and a link that is left alone is not.
    private void Age()
    {
        var before = DateTime.UtcNow.AddMinutes(-10);
        foreach (var entry in new DirectoryInfo(_app.Root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            entry.LastWriteTimeUtc = before;
    }

    // As when the package is archived again without a resource, which makes the binary's link again: the app's copy under
    // Contents/Frameworks is removed whole, and copied whole. A copy that is up to date is left alone.
    [Fact]
    public void A_removed_resource_goes_from_the_apps_copy()
    {
        LinksAreMade();
        var screens = Framework("app", "Screens");
        Copy((screens, "module")).Succeeded();
        Assert.True(File.Exists(Note("Screens")));

        Assert.DoesNotContain("Copied ", Copy((screens, "module")).Succeeded().Output, StringComparison.Ordinal);

        Age();
        File.Delete(Path.Combine(screens, "Versions", "A", "Resources", "note.txt"));
        File.Delete(Path.Combine(screens, "Screens"));
        File.CreateSymbolicLink(Path.Combine(screens, "Screens"), "Versions/Current/Screens");

        Copy((screens, "module")).Succeeded();
        Assert.False(File.Exists(Note("Screens")), "The app kept its copy of the removed resource.");
        Assert.Equal("one", CopiedBinary("Screens"));
        // Nothing is written into the project's folder.
        Assert.Equal(["App.csproj", "Program.cs"], Directory.EnumerateFiles(Path.Combine(_app.Root, "App")).Select(Path.GetFileName).Order());
    }

    // The links in the app's copy lead out of the app, to a folder and to a file: they go, and what they name stays.
    [Fact]
    public void The_removal_follows_no_link_out_of_the_app()
    {
        LinksAreMade();
        var screens = Framework("app", "Screens");
        Copy((screens, "module")).Succeeded();
        var outside = Path.Combine(_app.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "kept.txt"), "");
        var copy = Path.Combine(Frameworks, "Screens.framework");
        Directory.CreateSymbolicLink(Path.Combine(copy, "Folder"), outside);
        File.CreateSymbolicLink(Path.Combine(copy, "File"), Path.Combine(outside, "kept.txt"));
        File.WriteAllText(Path.Combine(screens, "Versions", "A", "Screens"), "two");

        Copy((screens, "module")).Succeeded();

        Assert.False(Directory.Exists(Path.Combine(copy, "Folder")));
        Assert.False(File.Exists(Path.Combine(copy, "File")));
        Assert.Equal("two", CopiedBinary("Screens"));
        Assert.True(File.Exists(Path.Combine(outside, "kept.txt")));
    }

    // The app's copy of the framework is itself a link out of the app: the link goes, what it names stays, and a real copy
    // takes its place.
    [Fact]
    public void A_copy_that_is_a_link_is_removed_and_not_what_it_names()
    {
        LinksAreMade();
        var screens = Framework("app", "Screens");
        Copy((screens, "module")).Succeeded();
        var copy = Path.Combine(Frameworks, "Screens.framework");
        var outside = Path.Combine(_app.Root, "outside");
        Directory.Move(copy, outside);
        Directory.CreateSymbolicLink(copy, outside);
        File.WriteAllText(Path.Combine(screens, "Versions", "A", "Screens"), "two");

        Copy((screens, "module")).Succeeded();

        Assert.Null(new DirectoryInfo(copy).LinkTarget);
        Assert.Equal("two", CopiedBinary("Screens"));
        Assert.Equal("one", File.ReadAllText(Path.Combine(outside, "Screens")));
    }

    // The binary, or the Info.plist, is replaced behind links that keep their old dates, and the new file has an old date
    // too, as when a runtime folder is replaced by a copy that keeps dates. The SDK's own inputs do not change, and the
    // copy runs all the same: whole for the package's framework, and over the last for the runtime's. It copies the other
    // frameworks too, as the SDK's does when one is out of date. The build after it copies nothing.
    [Theory]
    [InlineData("module", "Screens")]
    [InlineData("runtime", "OahuRuntime")]
    [InlineData("module", "Resources/Info.plist")]
    public void A_file_changed_behind_a_link_of_an_old_date_is_copied(string kind, string changed)
    {
        LinksAreMade();
        var name = kind == "module" ? "Screens" : "OahuRuntime";
        var framework = Framework("app", name);
        (string, string?)[] all = [(framework, kind), (Framework("foreign", "Foreign"), null)];
        Copy(all).Succeeded();

        Age();
        Assert.DoesNotContain("Copied ", Copy(all).Succeeded().Output, StringComparison.Ordinal);
        var file = Path.Combine(framework, "Versions", "A", changed);
        File.WriteAllText(file, "two");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        File.Delete(Path.Combine(framework, "Versions", "A", "Resources", "note.txt"));

        Copy(all).Succeeded();
        Assert.Equal("two", File.ReadAllText(Path.Combine(Frameworks, $"{name}.framework", changed)));
        Assert.Equal(kind == "runtime", File.Exists(Note(name)));

        Assert.DoesNotContain("Copied ", Copy(all).Succeeded().Output, StringComparison.Ordinal);
    }

    // OAHU263 for a macOS app: the runtime's binaries are compared through the links, which are alike, and the message
    // names the macOS package.
    [Theory]
    [InlineData("one", false)]
    [InlineData("two", true)]
    public void Runtime_frameworks_whose_binaries_differ_behind_their_links_are_OAHU263(string contents, bool refused)
    {
        LinksAreMade();

        var run = Copy((Framework("package", "OahuRuntime"), "runtime"), (Framework("hand", "OahuRuntime", contents), null));

        if (!refused)
        {
            run.Succeeded();
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
        Assert.Contains("Reference AdamE.Oahu.macOS and AdamE.Oahu.Build at one version", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("AdamE.Oahu.iOS", run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Frameworks));
    }

    // A macOS app that builds a Swift package with an AdamE.Oahu.Build that marks no framework.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_build_package_that_marks_no_framework_is_OAHU263(bool marks) => Refused(
        !marks, "_OahuCheckBuildPackage", "_OahuBuildMarksSwiftFrameworks",
        "error OAHU263: App references an AdamE.Oahu.Build older than its AdamE.Oahu.macOS, which removes the app's copies of the Swift frameworks that the newer AdamE.Oahu.Build marks. Reference AdamE.Oahu.macOS and AdamE.Oahu.Build at one version.");

    // A macOS app that builds a Swift package without the targets of AdamE.Oahu.macOS, or with those of a version that
    // removes no marked framework.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_host_package_that_removes_no_framework_is_OAHU263(bool removes) => Refused(
        !removes, "_OahuCheckHostPackage", "_OahuHostRemovesSwiftFrameworks",
        "error OAHU263: App builds a Swift package without the build targets of AdamE.Oahu.macOS, or with those of a version older than its AdamE.Oahu.Build, so the app's copy of the package's framework would not be removed before the SDK copies it in. Reference AdamE.Oahu.macOS and AdamE.Oahu.Build at one version.");

    private void Refused(bool refused, string target, string property, string message)
    {
        _app.Build("-t:Restore").Succeeded();

        string[] arguments = [$"-t:{target}", "-p:TargetPlatformIdentifier=macOS", "-p:SwiftPackage=true", "-clp:NoSummary"];
        var run = _app.MSBuild(refused ? [.. arguments, $"-p:{property}="] : arguments);

        if (!refused)
        {
            run.Succeeded();
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
        Assert.Contains(message, run.Output, StringComparison.Ordinal);
    }
}
