using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The outer build of an app built for several runtime identifiers, after the builds for each: the removal of the merged
/// app's copy of the Swift package's framework before the SDK merges their apps, on iOS, where the framework is flat and
/// in <c>Frameworks</c>, and on macOS, where it is a versioned bundle in <c>Contents/Frameworks</c>. A stand-in for the
/// SDK's merge has its inputs, output and order, and copies the apps' files over the merged app's, removing none. The
/// frameworks' folder is written with the backslash the SDK has in it. No Xcode and no workload runs.
/// </summary>
public sealed class SwiftMergedFrameworkTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """<OahuSwiftPackage Include="Screens" />""");

    public void Dispose() => _app.Dispose();

    // The merge of the two identifiers' apps, whose folder of frameworks is the SDK's for the platform.
    private BuildRun Merge(string platform)
    {
        var standIn = Path.Combine(_app.Root, "merge-stand-in.targets");
        File.WriteAllText(standIn, $"""
            <Project>
              <Target Name="_StandInIdentifiersBuilds">
                <PropertyGroup>
                  <_AppBundlePath>{AppBuild.Escaped(Path.Combine(_app.Root, "merged", "App.app"))}/</_AppBundlePath>
                  <_AppBundleName>App</_AppBundleName>
                  <_AppFrameworksRelativePath>{(platform == "macOS" ? @"Contents\Frameworks\" : @"Frameworks\")}</_AppFrameworksRelativePath>
                  <DeviceSpecificIntermediateOutputPath>$(IntermediateOutputPath)</DeviceSpecificIntermediateOutputPath>
                </PropertyGroup>
                <ItemGroup>
                  <_AssemblyPublishDirectories Include="{AppBuild.Escaped(Path.Combine(_app.Root, "one", "App.app"))}/;{AppBuild.Escaped(Path.Combine(_app.Root, "two", "App.app"))}/" />
                  <_AssemblyPublishInputs Include="@(_AssemblyPublishDirectories->'%(Identity)/**')" />
                </ItemGroup>
              </Target>
              <Target Name="_CreateMergedAppBundle"
                      DependsOnTargets="_StandInIdentifiersBuilds"
                      Inputs="@(_AssemblyPublishInputs)"
                      Outputs="$(DeviceSpecificIntermediateOutputPath)$(_AppBundleName).mergestamp">
                <MakeDir Directories="$(_AppBundlePath);$(DeviceSpecificIntermediateOutputPath)" />
                <Exec Command="tar -cf - -C &quot;$FROM&quot; . | tar -xf - -C &quot;$TO&quot;"
                      EnvironmentVariables="FROM=%(_AssemblyPublishDirectories.Identity);TO=$(_AppBundlePath)" />
                <Touch AlwaysCreate="true" Files="$(DeviceSpecificIntermediateOutputPath)$(_AppBundleName).mergestamp" />
                <Message Importance="high" Text="Merged." />
              </Target>
            </Project>
            """);
        // _OahuRemoveMergedSwiftFramework is ordered before the merge, whose dependencies set the items, as in the SDK's
        // outer build _RunRidSpecificBuild sets them earlier. No workload is loaded, so that the stand-in is the only
        // target of its name.
        return _app.MSBuild(
            "-t:_StandInIdentifiersBuilds;_CreateMergedAppBundle", "-v:n", "-clp:NoSummary",
            $"-p:TargetPlatformIdentifier={platform}", "-p:MSBuildEnableWorkloadResolver=false",
            $"-p:CustomAfterMicrosoftCommonTargets={standIn}");
    }

    // Where the framework of the app of the folder given is, and where its Info.plist and resources are.
    private string Framework(string folder, string platform) => Path.Combine(
        _app.Root, folder, "App.app", platform == "macOS" ? "Contents/Frameworks" : "Frameworks", "Screens.framework");

    private string Resources(string folder, string platform) =>
        Path.Combine(Framework(folder, platform), platform == "macOS" ? "Versions/A/Resources" : "");

    private void Write(string folder, string platform)
    {
        var framework = Framework(folder, platform);
        Directory.CreateDirectory(Resources(folder, platform));
        File.WriteAllText(Path.Combine(Resources(folder, platform), "Info.plist"), "plist");
        File.WriteAllText(Path.Combine(Resources(folder, platform), "note.txt"), "");
        if (platform != "macOS")
            return;
        Directory.CreateSymbolicLink(Path.Combine(framework, "Versions", "Current"), "A");
        Directory.CreateSymbolicLink(Path.Combine(framework, "Resources"), "Versions/Current/Resources");
    }

    // Everything written before is older than each stamp of a merge after it.
    private void Age()
    {
        var before = DateTime.UtcNow.AddMinutes(-10);
        foreach (var entry in new DirectoryInfo(_app.Root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
            entry.LastWriteTimeUtc = before;
    }

    // A resource removed from the package, whose framework each identifier's build then wrote again, is not in the merged
    // app; and a build that changed another file of the apps merges, and leaves the merged framework where it is.
    [Theory]
    [InlineData("ios")]
    [InlineData("macOS")]
    public void A_removed_resource_goes_from_the_merged_app(string platform)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS merges the apps.");
        string[] apps = ["one", "two"];
        foreach (var app in apps)
            Write(app, platform);
        Merge(platform).Succeeded();
        var merged = Path.Combine(Resources("merged", platform), "note.txt");
        Assert.True(File.Exists(merged));

        Age();
        var kept = Path.Combine(Resources("merged", platform), "kept.txt");
        File.WriteAllText(kept, "");
        foreach (var app in apps)
            File.WriteAllText(Path.Combine(_app.Root, app, "App.app", "other.txt"), "");
        Assert.Contains("Merged.", Merge(platform).Succeeded().Output, StringComparison.Ordinal);
        Assert.True(File.Exists(kept), "A merge with no newer framework removed the merged app's.");

        Age();
        foreach (var app in apps)
        {
            File.Delete(Path.Combine(Resources(app, platform), "note.txt"));
            File.WriteAllText(Path.Combine(Resources(app, platform), "Info.plist"), "plist again");
        }

        Merge(platform).Succeeded();
        Assert.False(File.Exists(merged), "The merged app kept its copy of the removed resource.");
        Assert.Equal("plist again", File.ReadAllText(Path.Combine(Resources("merged", platform), "Info.plist")));
    }
}
