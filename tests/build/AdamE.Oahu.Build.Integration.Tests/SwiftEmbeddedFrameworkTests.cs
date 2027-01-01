using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The removal of the app's copy of the Swift package's framework before the SDK copies the framework in, by
/// AdamE.Oahu.iOS's targets, with a stand-in for the SDK's <c>_CopyDirectoriesToBundle</c> and the target that sets its
/// items: as the SDK's, it copies with no deletion, and writes a stamp for each framework and destination after the copy.
/// Its item has the metadata the Swift build gives the package's native reference, which the SDK keeps. The removal, which
/// a build runs only on macOS, is asked for, so it runs on any system.
/// </summary>
public sealed class SwiftEmbeddedFrameworkTests : IDisposable
{
    private readonly AppBuild _app = new();

    public SwiftEmbeddedFrameworkTests()
    {
        Directory.CreateDirectory(Path.Combine(Framework, "Screens_Screens.bundle"));
        File.WriteAllText(Path.Combine(Framework, "Screens"), "");
        File.WriteAllText(Path.Combine(Framework, "Info.plist"), "");
        File.WriteAllText(Path.Combine(Framework, "Screens_Screens.bundle", "note.txt"), "");
        File.WriteAllText(Path.Combine(XCFramework, "Info.plist"), "");
        File.WriteAllText(StandIn, """
            <Project>
              <Target Name="_StandInFrameworksToPublish">
                <PropertyGroup>
                  <_StandInFramework>$(_OahuSwiftFramework)/ios-arm64-simulator/Screens.framework</_StandInFramework>
                  <_CopyDirectoriesToBundleInputFile>$(IntermediateOutputPath)CopyDirectoriesToBundleInputs.cache</_CopyDirectoriesToBundleInputFile>
                </PropertyGroup>
                <WriteLinesToFile File="$(_CopyDirectoriesToBundleInputFile)" Lines="settings" Overwrite="true" WriteOnlyWhenDifferent="true" />
                <ItemGroup>
                  <_DirectoriesToPublish Include="$(_StandInFramework)/Screens">
                    <SourceDirectory>$(_StandInFramework)/</SourceDirectory>
                    <TargetDirectory>$(AppBundleDir)/Frameworks/Screens.framework</TargetDirectory>
                    <OahuSwiftFramework>module</OahuSwiftFramework>
                    <OahuProject>App</OahuProject>
                    <StampLocation>$(IntermediateOutputPath)copieddirectories/$([MSBuild]::StableStringHash('$(_StandInFramework) $(AppBundleDir)'))</StampLocation>
                  </_DirectoriesToPublish>
                  <_StandInStampToDelete Include="@(_DirectoriesToPublish->'%(StampLocation)')" Condition="!Exists('%(_DirectoriesToPublish.TargetDirectory)')" />
                  <_DirectoriesToPublishInfoPlist Include="$(_StandInFramework)/Info.plist" />
                </ItemGroup>
                <Delete Files="@(_StandInStampToDelete)" />
              </Target>
              <Target Name="_CopyDirectoriesToBundle"
                      DependsOnTargets="_StandInFrameworksToPublish"
                      Inputs="@(_DirectoriesToPublish);@(_DirectoriesToPublishInfoPlist);$(_CopyDirectoriesToBundleInputFile)"
                      Outputs="@(_DirectoriesToPublish -> '%(StampLocation)')">
                <ItemGroup>
                  <_StandInFile Include="$(_StandInFramework)/**/*" />
                  <_StandInFile>
                    <Destination>$(AppBundleDir)/Frameworks/Screens.framework/%(RecursiveDir)%(Filename)%(Extension)</Destination>
                  </_StandInFile>
                </ItemGroup>
                <Copy SourceFiles="@(_StandInFile)" DestinationFiles="@(_StandInFile->'%(Destination)')" />
                <WriteLinesToFile File="%(_DirectoriesToPublish.StampLocation)" Lines="copied" Overwrite="true" />
              </Target>
            </Project>
            """);
    }

    public void Dispose() => _app.Dispose();

    private string XCFramework => Path.Combine(_app.Root, "work", "Screens.xcframework");

    private string Framework => Path.Combine(XCFramework, "ios-arm64-simulator", "Screens.framework");

    private string StandIn => Path.Combine(_app.Root, "copy-stand-in.targets");

    private string Note(string app) => Path.Combine(_app.Root, app, "Frameworks", "Screens.framework", "Screens_Screens.bundle", "note.txt");

    // The copy into the app at the folder given, as a build of it runs it, after the Swift build added its framework.
    private BuildRun Copy(string app) => _app.MSBuild(
        "-t:_CopyDirectoriesToBundle", "-v:n",
        "-p:_OahuRemoveSwiftFrameworksHere=true", $"-p:_OahuSwiftFramework={XCFramework}", $"-p:AppBundleDir={Path.Combine(_app.Root, app)}",
        $"-p:CustomAfterMicrosoftCommonTargets={StandIn}").Succeeded();

    // A build to A, a resource removed by an archive, a build to B with the same intermediate folder, then a build to A
    // again: each app's copy is removed before its own next copy, whichever app was built in between. Times are set, so
    // that the archive is newer than what the build to A wrote and older than what the build to B writes.
    [Fact]
    public void A_removed_resource_goes_from_each_apps_copy_when_another_app_was_built_in_between()
    {
        Copy("A");
        Assert.True(File.Exists(Note("A")));

        var before = DateTime.UtcNow.AddMinutes(-10);
        foreach (var file in Directory.EnumerateFiles(_app.Root, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, before);
        File.Delete(Path.Combine(Framework, "Screens_Screens.bundle", "note.txt"));
        File.SetLastWriteTimeUtc(Path.Combine(Framework, "Info.plist"), before.AddMinutes(1));
        File.SetLastWriteTimeUtc(Path.Combine(XCFramework, "Info.plist"), before.AddMinutes(1));

        Copy("B");
        Assert.True(File.Exists(Path.Combine(_app.Root, "B", "Frameworks", "Screens.framework", "Screens")));
        Assert.False(File.Exists(Note("B")));

        Copy("A");
        Assert.True(File.Exists(Path.Combine(_app.Root, "A", "Frameworks", "Screens.framework", "Screens")));
        Assert.False(File.Exists(Note("A")), "The build to A after the build to B left A's copy of the removed resource.");

        var again = Copy("A");
        Assert.Contains(
            "Skipping target \"_OahuRemoveEmbeddedSwiftFramework\" because all output files are up-to-date", again.Output,
            StringComparison.Ordinal);
    }

    // A file the SDK compares, replaced by one of an older date than the last copy: the SDK's own inputs do not say so.
    [Theory]
    [InlineData("Screens")]
    [InlineData("Info.plist")]
    public void A_file_replaced_by_an_older_one_is_copied(string changed)
    {
        Copy("A");
        var file = Path.Combine(Framework, changed);
        File.WriteAllText(file, "two");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        File.Delete(Path.Combine(Framework, "Screens_Screens.bundle", "note.txt"));

        Copy("A");

        Assert.Equal("two", File.ReadAllText(Path.Combine(_app.Root, "A", "Frameworks", "Screens.framework", changed)));
        Assert.False(File.Exists(Note("A")));
    }
}
