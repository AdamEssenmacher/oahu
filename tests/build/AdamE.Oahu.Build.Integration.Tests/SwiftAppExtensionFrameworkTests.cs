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
        """, appProperties: """<OahuSwiftPackage Condition="'$(SwiftPackage)' == 'true'">Screens</OahuSwiftPackage>""");

    public void Dispose() => _app.Dispose();

    private string StandIn => Path.Combine(_app.Root, "copy-stand-in.targets");

    private string App => Path.Combine(_app.Root, "Bundle");

    // A framework built into a folder of its own, with a resource bundle that holds note.txt, and a binary of the contents.
    private string Framework(string project, string name, string contents = "")
    {
        var folder = Path.Combine(_app.Root, "work", project, $"{name}.framework");
        Directory.CreateDirectory(Path.Combine(folder, $"{name}_{name}.bundle"));
        File.WriteAllText(Path.Combine(folder, name), contents);
        File.WriteAllText(Path.Combine(folder, "Info.plist"), "");
        File.WriteAllText(Path.Combine(folder, $"{name}_{name}.bundle", "note.txt"), "");
        return folder;
    }

    private string Note(string name) => Path.Combine(App, "Frameworks", $"{name}.framework", $"{name}_{name}.bundle", "note.txt");

    // The stand-in, with an item for each framework: its folder, and the metadata of the native reference, none when null.
    // A framework of any project but App is an extension's, which the SDK also lists in _FrameworksFromAppExtensions.
    private void WriteStandIn(params (string Folder, string? Kind, string? Project)[] frameworks)
    {
        var items = string.Concat(frameworks.Select(framework =>
        {
            var name = Path.GetFileNameWithoutExtension(framework.Folder);
            var metadata = framework.Kind is null ? "" : $"""
                <OahuSwiftFramework>{framework.Kind}</OahuSwiftFramework>
                <OahuProject>{framework.Project}</OahuProject>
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

    // The copy into the app, with the removal, which a build runs only on macOS, asked for.
    private BuildRun Copy() => _app.MSBuild(
        "-t:_CopyDirectoriesToBundle", "-v:n", "-clp:NoSummary", "-p:_OahuRemoveSwiftFrameworksHere=true",
        $"-p:AppBundleDir={App}", $"-p:CustomAfterMicrosoftCommonTargets={StandIn}");

    // The neighbour of each check: the app's package and an extension's, of another module, each with the
    // runtime's framework, from one folder. The extension's framework is removed before each
    // copy, as the app's is, so a resource removed from its package goes from the app.
    [Fact]
    public void An_extensions_framework_is_removed_before_each_copy_as_the_apps_is()
    {
        var runtime = Framework("runtime", "OahuRuntime");
        var screens = Framework("App", "Screens");
        var share = Framework("Share", "ShareScreens");
        WriteStandIn(
            (screens, "module", "App"), (runtime, "runtime", "App"),
            (share, "module", "Share"), (runtime, "runtime", "Share"));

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
        // A runtime framework is not removed: the copy of another one replaces its files.
        Assert.True(File.Exists(Note("OahuRuntime")));
    }

    // OAHU263, for one runtime framework's sources: each a project, the folder of its framework, the contents of its binary,
    // and "hand" for a NativeReference of the project's own, which has no metadata. One source, or several of equal
    // contents, is no error, whoever gives them; so is one folder listed twice, as the SDK lists an extension's. Any that
    // differs is OAHU263, which names the framework and each source, and nothing is copied. The third row that is refused
    // is an app with its own OahuSwiftRuntimeFolder beside an extension with the package's.
    [Theory]
    [InlineData(false, "App package one")]
    [InlineData(false, "App own one hand")]
    [InlineData(false, "App a one", "Share b one")]
    [InlineData(false, "App own one hand", "Share package one")]
    [InlineData(false, "App a one", "Share b one", "Widget c one")]
    [InlineData(false, "Share package one", "Share package one")]
    [InlineData(true, "App a one", "Share b two")]
    [InlineData(true, "App a one", "Share b one", "Widget c two")]
    [InlineData(true, "App custom two", "Share package one")]
    [InlineData(true, "App package one", "Share package one", "Widget custom two")]
    [InlineData(true, "App own two hand", "Share package one")]
    [InlineData(true, "App package one", "Share own two hand")]
    public void A_runtime_framework_of_binaries_that_differ_is_OAHU263(bool refused, params string[] sources)
    {
        var parsed = sources.Select(source => source.Split(' ')).Select(parts => (
            Folder: Framework(parts[1], "OahuRuntime", parts[2]), Project: parts[0], Kind: parts.Length == 4 ? null : "runtime")).ToArray();
        WriteStandIn([
            (Framework("App", "Screens"), "module", "App"),
            .. parsed.Select(source => (source.Folder, source.Kind, source.Project)),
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
        Assert.Contains("error OAHU263: The app's Frameworks folder would hold one OahuRuntime.framework of sources whose binaries differ: ", message, StringComparison.Ordinal);
        foreach (var source in parsed)
        {
            // An extension's own reference does not say whose it is; the app's is the app's project's.
            var name = source.Kind is not null || source.Project == "App" ? source.Project : "an app extension";
            Assert.Contains($"{name}, from {source.Folder}/", message, StringComparison.Ordinal);
        }
        Assert.Contains(
            ". The last one copied would be the runtime of all of them. Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version in the app and in each app extension it embeds, or set OahuSwiftRuntimeFolder to one folder in all of them; and add the frameworks by hand, with NativeReference, in none of them, or in all of them from one folder.",
            message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "Frameworks")));
    }

    // Each runtime framework is compared with those of its name alone: OahuRuntime and OahuSwiftUI differ, as they do in
    // every app, with no error. When the sources of both differ, the build stops at the first, and names the second once
    // the first is mended.
    [Fact]
    public void Each_runtime_framework_is_checked_by_its_name()
    {
        (string, string?, string?)[] Sources(string runtime, string ui) =>
        [
            (Framework("a", "OahuRuntime", "runtime"), "runtime", "App"), (Framework("a", "OahuSwiftUI", "ui"), "runtime", "App"),
            (Framework("b", "OahuRuntime", runtime), "runtime", "Share"), (Framework("b", "OahuSwiftUI", ui), "runtime", "Share"),
        ];
        void Refused(string framework)
        {
            var run = Copy();
            Assert.NotEqual(0, run.ExitCode);
            Assert.Single(Regex.Matches(run.Output, "error OAHU263: "));
            Assert.Contains($"error OAHU263: The app's Frameworks folder would hold one {framework}.framework of sources", run.Output, StringComparison.Ordinal);
        }

        WriteStandIn(Sources("other", "other"));
        Refused("OahuRuntime");
        WriteStandIn(Sources("runtime", "other"));
        Refused("OahuSwiftUI");
        WriteStandIn(Sources("runtime", "ui"));
        Copy().Succeeded();
    }

    // A source whose binary is not there: an error that names the file, before anything is copied, and not a comparison
    // that leaves it out, also when it is the only source.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_runtime_framework_with_no_binary_is_an_error_that_names_it(bool alone)
    {
        var missing = Framework("b", "OahuRuntime");
        File.Delete(Path.Combine(missing, "OahuRuntime"));
        (string, string?, string?)[] app = [(Framework("a", "OahuRuntime", "one"), "runtime", "App")];
        WriteStandIn([.. alone ? [] : app, (missing, "runtime", "Share")]);

        var run = Copy();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Matches($"error MSB[0-9]+: .*{Regex.Escape(Path.Combine(missing, "OahuRuntime"))}", run.Output);
        Assert.DoesNotContain("OAHU263", run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(App, "Frameworks")));
    }

    // An app with neither runtime framework, as on a system without a Mac, where the SDK lists none: nothing is hashed, which with
    // no file is an error of GetFileHash.
    [Fact]
    public void An_app_without_a_runtime_framework_is_no_error()
    {
        WriteStandIn((Framework("App", "Screens"), "module", "App"));

        Copy().Succeeded();
        Assert.True(File.Exists(Note("Screens")));
    }

    // Two packages of one module, in any letter case: OAHU264 names the projects and the module, as the first spells it,
    // and nothing is copied.
    [Theory]
    [InlineData("Screens")]
    [InlineData("screens")]
    public void Two_packages_of_one_module_are_OAHU264(string module)
    {
        WriteStandIn((Framework("App", "Screens"), "module", "App"), (Framework("Share", module), "module", "Share"));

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
        WriteStandIn((Framework("App", "Screens"), "module", "App"), (share, "module", "Share"), (share, "module", "Share"));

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

        string[] arguments = ["-t:_OahuCheckBuildPackage", "-p:TargetPlatformIdentifier=ios", "-p:SwiftPackage=true", "-clp:NoSummary"];
        var run = _app.MSBuild(marks ? arguments : [.. arguments, "-p:_OahuBuildMarksSwiftFrameworks="]);

        if (marks)
        {
            run.Succeeded();
            return;
        }

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            "error OAHU263: App references an AdamE.Oahu.Build older than its AdamE.Oahu.iOS, which removes the app's copies of the Swift frameworks that the newer AdamE.Oahu.Build marks. Reference AdamE.Oahu.iOS and AdamE.Oahu.Build at one version.",
            run.Output, StringComparison.Ordinal);
    }

    // AdamE.Oahu.Build 0.1.0-preview.1 reads the Swift package from an item and knows no property, and AdamE.Oahu.iOS
    // does not depend on it, so a project may reference that version with these targets. This project stands in for
    // one: it has the item, the two properties that version's build files set, these targets alone, and a
    // PrepareForBuild for them to run before. It is an app extension whose reference to AdamE.Oahu.iOS is private.
    private BuildRun BuildWithTheItem(params string[] properties)
    {
        Directory.CreateDirectory(Path.Combine(_app.Root, "Share"));
        File.WriteAllText(Path.Combine(_app.Root, "Share", "Share.csproj"), $"""
            <Project>
              <PropertyGroup>
                <TargetPlatformIdentifier>ios</TargetPlatformIdentifier>
                <IsAppExtension>true</IsAppExtension>
                <OahuNativeToolPath>tool</OahuNativeToolPath>
                <_OahuBuildMarksSwiftFrameworks>true</_OahuBuildMarksSwiftFrameworks>
              </PropertyGroup>
              <ItemGroup>
                <OahuSwiftPackage Include="ShareScreens" Condition="'$(Undeclared)' != 'true'" />
                <PackageReference Include="AdamE.Oahu.iOS" PrivateAssets="$(IosPrivateAssets)" />
              </ItemGroup>
              <Import Project="{AppBuild.Escaped(AppBuild.Beside("IosTargets", "AdamE.Oahu.iOS.targets"))}" />
              <Target Name="PrepareForBuild" />
            </Project>
            """);
        return _app.Run(["msbuild", "Share/Share.csproj", "-t:PrepareForBuild", "-clp:NoSummary", "-p:IosPrivateAssets=all", .. properties]);
    }

    // That build package builds the Swift package the item names, so the extension has frameworks for the app to clean,
    // and its private reference is OAHU265, as it is where the property names the package.
    [Fact]
    public void An_extension_whose_package_is_an_item_as_the_published_build_package_reads_it_is_OAHU265()
    {
        var run = BuildWithTheItem();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU[0-9]+: "));
        Assert.Contains(
            "error OAHU265: The app extension Share references AdamE.Oahu.iOS with PrivateAssets=\"all\", which keeps the package's build targets from the app that embeds it",
            run.Output, StringComparison.Ordinal);
    }

    // A build package that reads the item and marks no framework, as one older than 0.1.0-preview.1 would be, in an app:
    // OAHU263.
    [Fact]
    public void A_build_package_that_reads_the_item_and_marks_no_framework_is_OAHU263()
    {
        var run = BuildWithTheItem("-p:_OahuBuildMarksSwiftFrameworks=", "-p:IsAppExtension=false");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Single(Regex.Matches(run.Output, "error OAHU[0-9]+: "));
        Assert.Contains(
            "error OAHU263: Share references an AdamE.Oahu.Build older than its AdamE.Oahu.iOS",
            run.Output, StringComparison.Ordinal);
    }

    // Each is that project but for one property, and is no error: the item counts as the property does, and for no more.
    // The first four also have a build package that marks nothing, so neither check may run for them. The last two are
    // an app, and an extension whose reference is not private.
    [Theory]
    [InlineData("-p:Undeclared=true", "-p:_OahuBuildMarksSwiftFrameworks=")]
    [InlineData("-p:OahuSwift=false", "-p:_OahuBuildMarksSwiftFrameworks=")]
    [InlineData("-p:TargetPlatformIdentifier=android", "-p:_OahuBuildMarksSwiftFrameworks=")]
    [InlineData("-p:DesignTimeBuild=true", "-p:_OahuBuildMarksSwiftFrameworks=")]
    [InlineData("-p:IsAppExtension=false")]
    [InlineData("-p:IosPrivateAssets=")]
    public void A_package_that_is_an_item_is_checked_only_where_the_property_is(params string[] properties) =>
        BuildWithTheItem(properties).Succeeded();
}
