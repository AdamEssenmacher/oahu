using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// AdamE.Oahu.iOS's targets in the build of an app that embeds an app extension, where the SDK copies the extension's
/// frameworks into the app's Frameworks folder with the app's own: the removal of each Swift package's framework before
/// the copy, and the checks of the frameworks, <c>OAHU263</c> and <c>OAHU264</c>. A stand-in for the SDK's
/// <c>_CopyDirectoriesToBundle</c> and the target that sets its items copies each framework with no deletion, as the
/// SDK's ditto does, and writes a stamp for each after the copy; each item has the metadata the Swift build of its project
/// gives its native reference, which the SDK keeps through the extension's list of frameworks. So it runs on any system.
/// <c>OAHU265</c>, an extension's private reference to the package, is checked in the extension's own build.
/// </summary>
public sealed class SwiftAppExtensionFrameworkTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """
        <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="Screens" />
        <PackageReference Include="AdamE.Oahu.iOS" PrivateAssets="$(IosPrivateAssets)" Condition="'$(IosReference)' == 'true'" />
        <OahuSwiftPackage Include="Screens" Condition="'$(SwiftPackage)' == 'true'" />
        """);

    public void Dispose() => _app.Dispose();

    private string StandIn => Path.Combine(_app.Root, "copy-stand-in.targets");

    private string App => Path.Combine(_app.Root, "Bundle");

    // A framework built into a folder of its own, with a resource bundle that holds note.txt.
    private string Framework(string project, string name)
    {
        var folder = Path.Combine(_app.Root, "work", project, $"{name}.framework");
        Directory.CreateDirectory(Path.Combine(folder, $"{name}_{name}.bundle"));
        File.WriteAllText(Path.Combine(folder, name), "");
        File.WriteAllText(Path.Combine(folder, "Info.plist"), "");
        File.WriteAllText(Path.Combine(folder, $"{name}_{name}.bundle", "note.txt"), "");
        return folder;
    }

    private string Note(string name) => Path.Combine(App, "Frameworks", $"{name}.framework", $"{name}_{name}.bundle", "note.txt");

    // The stand-in, with an item for each framework: its folder, and the metadata of the native reference, none when null.
    // A framework of any project but App is an extension's, which the SDK also lists in _FrameworksFromAppExtensions.
    private void WriteStandIn(params (string Folder, string? Kind, string? Project, string? Version)[] frameworks)
    {
        var items = string.Concat(frameworks.Select(framework =>
        {
            var name = Path.GetFileNameWithoutExtension(framework.Folder);
            var metadata = framework.Kind is null ? "" : $"""
                <OahuSwiftFramework>{framework.Kind}</OahuSwiftFramework>
                <OahuProject>{framework.Project}</OahuProject>
                <OahuVersion>{framework.Version}</OahuVersion>
                """;
            return $"""
                <_DirectoriesToPublish Include="{AppBuild.Escaped(Path.Combine(framework.Folder, name))}">
                  <SourceDirectory>{AppBuild.Escaped(framework.Folder)}/</SourceDirectory>
                  <TargetDirectory>$(AppBundleDir)/Frameworks/{name}.framework</TargetDirectory>
                  <StampLocation>$(IntermediateOutputPath)copieddirectories/$([MSBuild]::StableStringHash('{AppBuild.Escaped(framework.Folder)}'))</StampLocation>
                  {metadata}
                </_DirectoriesToPublish>
                <_DirectoriesToPublishInfoPlist Include="{AppBuild.Escaped(Path.Combine(framework.Folder, "Info.plist"))}" />
                {(framework.Project == "App" ? "" : $"<_FrameworksFromAppExtensions Include=\"{AppBuild.Escaped(Path.Combine(framework.Folder, name))}\"><SourceDirectory>{AppBuild.Escaped(framework.Folder)}/</SourceDirectory>{metadata}</_FrameworksFromAppExtensions>")}
                """;
        }));
        File.WriteAllText(StandIn, $"""
            <Project>
              <Target Name="_StandInFrameworksToPublish">
                <PropertyGroup>
                  <_CopyDirectoriesToBundleInputFile>$(IntermediateOutputPath)CopyDirectoriesToBundleInputs.cache</_CopyDirectoriesToBundleInputFile>
                </PropertyGroup>
                <WriteLinesToFile File="$(_CopyDirectoriesToBundleInputFile)" Lines="settings" Overwrite="true" WriteOnlyWhenDifferent="true" />
                <ItemGroup>
                  {items}
                  <_StandInStampToDelete Include="@(_DirectoriesToPublish->'%(StampLocation)')" Condition="!Exists('%(_DirectoriesToPublish.TargetDirectory)')" />
                </ItemGroup>
                <Delete Files="@(_StandInStampToDelete)" />
              </Target>
              <Target Name="_CopyDirectoriesToBundle"
                      DependsOnTargets="_StandInFrameworksToPublish"
                      Inputs="@(_DirectoriesToPublish);@(_DirectoriesToPublishInfoPlist);$(_CopyDirectoriesToBundleInputFile)"
                      Outputs="@(_DirectoriesToPublish -> '%(StampLocation)')">
                <ItemGroup>
                  <_StandInFile Include="%(_DirectoriesToPublish.SourceDirectory)**/*" Destination="%(_DirectoriesToPublish.TargetDirectory)" />
                </ItemGroup>
                <Copy SourceFiles="@(_StandInFile)" DestinationFiles="@(_StandInFile->'%(Destination)/%(RecursiveDir)%(Filename)%(Extension)')" />
                <WriteLinesToFile File="%(_DirectoriesToPublish.StampLocation)" Lines="copied" Overwrite="true" />
              </Target>
            </Project>
            """);
    }

    // The copy into the app, in a build of AdamE.Oahu.iOS 1.0, with the removal, which a build runs only on macOS, asked for.
    private BuildRun Copy() => _app.MSBuild(
        "-t:_CopyDirectoriesToBundle", "-v:n", "-clp:NoSummary", "-p:_OahuIosVersion=1.0", "-p:_OahuRemoveSwiftFrameworksHere=true",
        $"-p:AppBundleDir={App}", $"-p:CustomAfterMicrosoftCommonTargets={StandIn}");

    // The neighbour of each check: the app's package and an extension's, of another module, both of the app's version,
    // each with the runtime's frameworks, which are of one source. The extension's framework is removed before each
    // copy, as the app's is, so a resource removed from its package goes from the app.
    [Fact]
    public void An_extensions_framework_is_removed_before_each_copy_as_the_apps_is()
    {
        var runtime = Framework("runtime", "OahuRuntime");
        var screens = Framework("App", "Screens");
        var share = Framework("Share", "ShareScreens");
        WriteStandIn(
            (screens, "module", "App", "1.0"), (runtime, "runtime", "App", "1.0"),
            (share, "module", "Share", "1.0"), (runtime, "runtime", "Share", "1.0"));

        var first = Copy().Succeeded();
        Assert.True(File.Exists(Note("Screens")));
        Assert.True(File.Exists(Note("ShareScreens")));
        Assert.DoesNotContain("OAHU26", first.Output, StringComparison.Ordinal);

        File.Delete(Path.Combine(share, "ShareScreens_ShareScreens.bundle", "note.txt"));
        File.Delete(Path.Combine(runtime, "OahuRuntime_OahuRuntime.bundle", "note.txt"));
        File.SetLastWriteTimeUtc(Path.Combine(share, "Info.plist"), DateTime.UtcNow.AddMinutes(1));

        Copy().Succeeded();
        Assert.True(File.Exists(Path.Combine(App, "Frameworks", "ShareScreens.framework", "ShareScreens")));
        Assert.False(File.Exists(Note("ShareScreens")), "The app kept its copy of the resource removed from the extension's package.");
        Assert.True(File.Exists(Note("Screens")));
        // A runtime framework is not removed: its files change only with its version, which replaces them.
        Assert.True(File.Exists(Note("OahuRuntime")));
    }

    // OAHU263, each row of its rule for one runtime framework's sources: a project, the folder of its framework, and its
    // version: none when empty, with no runtime marker; "marked" for the marker with an empty OahuVersion, and "blank"
    // for one of spaces, as a build without the package's version props gives. One source is not checked, with a version
    // or without, and one file of one version listed twice, as the SDK lists an extension's, is one source. Two or more
    // must all have one version, a version being an OahuVersion that is not empty once trimmed: otherwise OAHU263 names
    // the framework and each source, and nothing is copied. The app's build is of AdamE.Oahu.iOS 1.0, which is not
    // compared.
    [Theory]
    [InlineData(false, "App a ")]
    [InlineData(false, "Share b 0.9")]
    [InlineData(false, "App a 1.0", "Share b 1.0")]
    [InlineData(false, "App a 1.2.0-preview.1", "Share b 1.2.0-preview.1")]
    [InlineData(true, "App a 1.0", "Share b 0.9")]
    [InlineData(true, "App a 1.2.0", "Share b 1.2.0-preview.1")]
    [InlineData(true, "App a ", "Share b 1.0")]
    [InlineData(true, "App a 1.0", "Share b ")]
    [InlineData(true, "App a ", "Share b ")]
    [InlineData(true, "App a marked", "Share b marked")]
    [InlineData(true, "App a 1.0", "Share b blank")]
    [InlineData(false, "Share b 0.9", "Share b 0.9")]
    [InlineData(false, "Share b ", "Share b ")]
    [InlineData(false, "Share b marked", "Share b marked")]
    public void A_runtime_framework_of_sources_of_more_than_one_version_is_OAHU263(bool refused, params string[] sources)
    {
        var parsed = sources.Select(source => source.Split(' ')).Select(parts => (
            Folder: Framework(parts[1], "OahuRuntime"), Project: parts[0],
            Kind: parts[2].Length == 0 ? null : "runtime",
            Version: parts[2] switch { "" => null, "marked" => "", "blank" => "  ", var version => version })).ToArray();
        WriteStandIn([
            (Framework("App", "Screens"), "module", "App", "1.0"),
            .. parsed.Select(source => (source.Folder, source.Kind, source.Project, source.Version)),
        ]);

        var run = Copy();

        if (!refused)
        {
            run.Succeeded();
            Assert.DoesNotContain("OAHU26", run.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(Note("OahuRuntime")));
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
        var message = run.Output.Split('\n').Single(line => line.Contains("error OAHU263: ", StringComparison.Ordinal));
        Assert.Contains("error OAHU263: The app's Frameworks folder would hold one OahuRuntime.framework of sources that are not of one version: ", message, StringComparison.Ordinal);
        foreach (var source in parsed)
        {
            // A source without the marker has no project's name; the app's is the app's project's.
            var name = source.Kind is not null || source.Project == "App" ? source.Project : "an app extension";
            Assert.Contains(
                string.IsNullOrWhiteSpace(source.Version)
                    ? $"{name}, with no version, from {source.Folder}/"
                    : $"{name} at AdamE.Oahu.iOS {source.Version}",
                message, StringComparison.Ordinal);
        }
        Assert.Contains(
            ". Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version in the app and in each app extension it embeds, and let the packages supply Oahu's runtime frameworks in all of them, or add them by hand with NativeReference in none of them.",
            message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "Frameworks")));
    }

    // Each runtime framework is checked by its name: OahuRuntime of one version and OahuSwiftUI of another, each of one
    // source, are no error; OahuRuntime of two sources of one version beside OahuSwiftUI of two that differ is OAHU263
    // for OahuSwiftUI alone.
    [Fact]
    public void Each_runtime_framework_is_checked_by_its_name()
    {
        WriteStandIn(
            (Framework("a", "OahuRuntime"), "runtime", "App", "1.0"), (Framework("b", "OahuSwiftUI"), "runtime", "Share", "0.9"));
        Copy().Succeeded();

        WriteStandIn(
            (Framework("a", "OahuRuntime"), "runtime", "App", "1.0"), (Framework("b", "OahuRuntime"), "runtime", "Share", "1.0"),
            (Framework("a", "OahuSwiftUI"), "runtime", "App", "1.0"), (Framework("b", "OahuSwiftUI"), null, "Share", null));
        var run = Copy();
        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
        Assert.Contains("error OAHU263: The app's Frameworks folder would hold one OahuSwiftUI.framework of sources", run.Output, StringComparison.Ordinal);
    }

    // Two packages of one module, in any letter case: OAHU264 names the projects and the module, as the first spells it,
    // and nothing is copied.
    [Theory]
    [InlineData("Screens")]
    [InlineData("screens")]
    public void Two_packages_of_one_module_are_OAHU264(string module)
    {
        WriteStandIn((Framework("App", "Screens"), "module", "App", "1.0"), (Framework("Share", module), "module", "Share", "1.0"));

        var run = Copy();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU264: "));
        Assert.Contains(
            "error OAHU264: The Swift packages of App and Share have one module name, Screens, and the app's Frameworks folder holds one framework of that name, ignoring letter case: the last one copied would replace the other's files. Give each package a module of its own, with its folder's name or OahuSwiftModule.",
            run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "Frameworks")));
    }

    // One framework that reaches the app twice from one folder, as a nested extension's can: no OAHU264.
    [Fact]
    public void One_framework_listed_twice_is_no_error()
    {
        var share = Framework("Share", "ShareScreens");
        WriteStandIn((Framework("App", "Screens"), "module", "App", "1.0"), (share, "module", "Share", "1.0"), (share, "module", "Share", "1.0"));

        Copy().Succeeded();
        Assert.True(File.Exists(Note("ShareScreens")));
    }

    // The build of an extension with a Swift package: its reference to AdamE.Oahu.iOS keeps the package's buildTransitive
    // files from the app with all or buildtransitive among its PrivateAssets, in any case and spacing, and is OAHU265.
    // Any other value, or none, lets them through.
    [Theory]
    [InlineData("all", true)]
    [InlineData("All", true)]
    [InlineData("analyzers; BuildTransitive", true)]
    [InlineData("contentfiles;analyzers;build", false)]
    [InlineData("", false)]
    public void An_extensions_private_reference_to_the_package_is_OAHU265(string privateAssets, bool refused)
    {
        _app.Build("-t:Restore").Succeeded();

        var run = _app.MSBuild(
            "-t:_OahuCheckExtensionReference", "-p:TargetPlatformIdentifier=ios", "-p:IsAppExtension=true", "-p:IosReference=true",
            "-p:SwiftPackage=true", $"-p:IosPrivateAssets={privateAssets.Replace(";", "%3B", StringComparison.Ordinal)}", "-clp:NoSummary");

        if (!refused)
        {
            run.Succeeded();
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU265: "));
        Assert.Contains(
            $"error OAHU265: The app extension App references AdamE.Oahu.iOS with PrivateAssets=\"{privateAssets}\", which keeps the package's build targets from the app that embeds it, and that app's build would not remove its copies of the extension's Swift frameworks before it copies them in. Remove PrivateAssets from the reference.",
            run.Output, StringComparison.Ordinal);
    }

    // An extension that builds no Swift package, with none declared or with OahuSwift false, has no Swift framework for
    // the app to clean, so its private reference is no error.
    [Theory]
    [InlineData("-p:SwiftPackage=false")]
    [InlineData("-p:OahuSwift=false")]
    public void An_extension_that_builds_no_Swift_package_may_reference_the_package_privately(string setting)
    {
        _app.Build("-t:Restore").Succeeded();

        _app.MSBuild(
            "-t:_OahuCheckExtensionReference", "-p:TargetPlatformIdentifier=ios", "-p:IsAppExtension=true", "-p:IosReference=true",
            "-p:SwiftPackage=true", setting, "-p:IosPrivateAssets=all").Succeeded();
    }

    // The same reference in an app, which is embedded by none: no error.
    [Fact]
    public void An_apps_private_reference_to_the_package_is_no_error()
    {
        _app.Build("-t:Restore").Succeeded();

        _app.MSBuild(
            "-t:_OahuCheckExtensionReference", "-p:TargetPlatformIdentifier=ios", "-p:IosReference=true", "-p:SwiftPackage=true",
            "-p:IosPrivateAssets=all").Succeeded();
    }

    // A project that builds a Swift package with an AdamE.Oahu.Build that marks no framework, as an older one: OAHU263
    // before the build, from AdamE.Oahu.iOS's targets. With a build package that marks them, none.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_build_package_that_marks_no_framework_is_OAHU263(bool marks)
    {
        _app.Build("-t:Restore").Succeeded();

        string[] arguments = ["-t:_OahuCheckBuildPackage", "-p:TargetPlatformIdentifier=ios", "-p:_OahuIosVersion=1.0", "-p:SwiftPackage=true", "-clp:NoSummary"];
        var run = _app.MSBuild(marks ? arguments : [.. arguments, "-p:_OahuBuildMarksSwiftFrameworks="]);

        if (marks)
        {
            run.Succeeded();
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            "error OAHU263: App references an AdamE.Oahu.Build older than its AdamE.Oahu.iOS 1.0, which removes the app's copies of the Swift frameworks that the newer AdamE.Oahu.Build marks. Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version.",
            run.Output, StringComparison.Ordinal);
    }
}
