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
                {(framework.Project == "App" ? "" : $"<_FrameworksFromAppExtensions Include=\"{AppBuild.Escaped(Path.Combine(framework.Folder, name))}\">{metadata}</_FrameworksFromAppExtensions>")}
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

    // An extension's frameworks of another version than the app's build, or with no version, as an extension's of a
    // package that marks none: OAHU263 names each, and nothing is copied.
    [Theory]
    [InlineData("0.9")]
    [InlineData(null)]
    public void An_extensions_frameworks_of_another_version_are_OAHU263(string? version)
    {
        var runtime = Framework("runtime", "OahuRuntime");
        var old = Framework("runtime-old", "OahuRuntime");
        WriteStandIn(
            (Framework("App", "Screens"), "module", "App", "1.0"), (runtime, "runtime", "App", "1.0"),
            (Framework("Share", "ShareScreens"), version is null ? null : "module", "Share", version),
            (old, version is null ? null : "runtime", "Share", version));

        var run = Copy();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
        Assert.Contains(
            "error OAHU263: The app's Frameworks folder would hold Oahu's Swift frameworks of another version than the app's AdamE.Oahu.iOS 1.0: "
            + (version is null
                ? "OahuRuntime with no version, of an app extension with an older AdamE.Oahu.Build;"
                : "ShareScreens of Share at AdamE.Oahu.iOS 0.9, OahuRuntime of Share at AdamE.Oahu.iOS 0.9;")
            + " and it holds one framework of each name. Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version in the app and in each app extension it embeds.",
            run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "Frameworks")));
    }

    // An app that adds the runtime's frameworks itself, with NativeReference items, and builds no Swift package, as the
    // iOS host's smoke app does: they have no metadata and are the app's own, so they are no OAHU263, and are copied
    // and kept as they are.
    [Fact]
    public void An_apps_own_runtime_frameworks_with_no_metadata_are_no_error()
    {
        WriteStandIn((Framework("App", "OahuRuntime"), null, "App", null), (Framework("App", "OahuSwiftUI"), null, "App", null));

        var run = Copy().Succeeded();

        Assert.DoesNotContain("OAHU26", run.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Note("OahuRuntime")));
        Assert.True(File.Exists(Note("OahuSwiftUI")));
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
