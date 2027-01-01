using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// An app's reference to an app extension that leaves the extension's own references the app's, <c>OAHU266</c>, read
/// without building: the target that checks it runs alone, or with a stand-in for the iOS SDK's target that takes the
/// extension out of the app's references. The app's ordinary reference, to its contracts, excludes nothing in any test.
/// </summary>
public sealed class AppExtensionReferenceTests : IDisposable
{
    private readonly AppBuild _app = new(appItems: """
        <ProjectReference Include="../Share/Share.csproj" IsAppExtension="true" ExcludeAssets="$(ShareExcludes)" ReferenceOutputAssembly="$(ShareReferenced)" Condition="'$(Extension)' == 'true'" />
        <ProjectReference Include="../Widget/Widget.csproj" IsAppExtension="true" ExcludeAssets="$(WidgetExcludes)" Condition="'$(Widget)' == 'true'" />
        <OahuSwiftPackage Include="Screens" Condition="'$(SwiftPackage)' == 'true'" />
        """);

    public AppExtensionReferenceTests() => _app.Build("-t:Restore").Succeeded();

    public void Dispose() => _app.Dispose();

    // The check alone, in an iOS app with a Swift package and an extension that excludes the assets, and the properties
    // given after them, the last of a name being the one that counts.
    private BuildRun Check(string excludes, params string[] properties) =>
        Run("_OahuCheckAppExtensionReferences", excludes, properties);

    private BuildRun Run(string target, string excludes, params string[] properties) => _app.MSBuild(
    [
        $"-t:{target}", "-p:TargetPlatformIdentifier=ios", "-p:SwiftPackage=true", "-p:Extension=true",
        $"-p:ShareExcludes={Property(excludes)}", "-clp:NoSummary", .. properties,
    ]);

    private static string Property(string value) =>
        value.Replace(";", "%3B", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);

    private static void Refused(BuildRun run, string extension = "Share")
    {
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            $"error OAHU266: App references the app extension ../{extension}/{extension}.csproj without excluding its compile and runtime assets, so the extension's own references would become the app's, and the app would generate Swift for the extension's screens. Write it as <ProjectReference Include=\"../{extension}/{extension}.csproj\" IsAppExtension=\"true\" ExcludeAssets=\"compile;runtime\" />.",
            run.Output, StringComparison.Ordinal);
    }

    // One of the two assets alone, others, or a comma, which NuGet does not separate values with, let references through.
    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("compile")]
    [InlineData("runtime")]
    [InlineData("native;build;contentFiles")]
    [InlineData("compile,runtime")]
    public void A_reference_that_does_not_exclude_both_compile_and_runtime_is_OAHU266(string excludes)
    {
        var run = Check(excludes);

        Refused(run);
        Assert.Single(Regex.Matches(run.Output, "error OAHU266: "));
    }

    [Theory]
    [InlineData("compile;runtime")]
    [InlineData("runtime;compile")]
    [InlineData("Compile;RUNTIME")]
    [InlineData(" runtime ; native; compile ")]
    [InlineData("contentFiles;compile;analyzers;runtime;")]
    [InlineData("all")]
    [InlineData("All")]
    [InlineData("native; all")]
    public void A_reference_that_excludes_both_is_no_error(string excludes) => Check(excludes).Succeeded();

    // The SDK's name for the platform is macOS for net11.0-macos. Oahu supports no app extension on macOS, but the
    // extension's contracts reach the app there as in an iOS app.
    [Theory]
    [InlineData("", true)]
    [InlineData("compile", true)]
    [InlineData("compile;runtime", false)]
    public void A_macOS_app_is_checked_as_an_iOS_app_is(string excludes, bool refused)
    {
        var run = Check(excludes, "-p:TargetPlatformIdentifier=macOS");

        if (refused)
            Refused(run);
        else
            run.Succeeded();
    }

    // NuGet leaves a reference with ReferenceOutputAssembly false out of the app's restore, so nothing leaks from it. It
    // is checked as any other all the same, so that there is one rule and one line to write, as the documentation says.
    [Theory]
    [InlineData("", true)]
    [InlineData("compile;runtime", false)]
    public void A_reference_with_ReferenceOutputAssembly_false_is_checked_too(string excludes, bool refused)
    {
        var run = Check(excludes, "-p:ShareReferenced=false");

        if (refused)
            Refused(run);
        else
            run.Succeeded();
    }

    // Each is the refused reference but for one property.
    [Theory]
    [InlineData("-p:Extension=false")]
    [InlineData("-p:SwiftPackage=false")]
    [InlineData("-p:OahuSwift=false")]
    [InlineData("-p:TargetPlatformIdentifier=android")]
    [InlineData("-p:TargetPlatformIdentifier=")]
    [InlineData("-p:IsAppExtension=true")]
    [InlineData("-p:DesignTimeBuild=true")]
    public void Only_an_iOS_or_macOS_app_that_builds_a_Swift_package_and_embeds_an_extension_is_checked(string property) =>
        Check("", property).Succeeded();

    [Fact]
    public void Of_two_extensions_only_the_one_that_leaks_is_reported()
    {
        var run = Check("compile;runtime", "-p:Widget=true", "-p:WidgetExcludes=compile");

        Refused(run, "Widget");
        Assert.Single(Regex.Matches(run.Output, "error OAHU266: "));
    }

    // The SDK's target runs before AssignProjectConfiguration as the check does, and here is imported first, so it would
    // run first of the two by that alone, and leave the check no reference to see. No workload is loaded, so that the
    // stand-in is the only target of its name.
    [Theory]
    [InlineData("", true)]
    [InlineData("compile;runtime", false)]
    public void The_check_runs_before_the_SDK_takes_the_extension_out_of_the_references(string excludes, bool refused)
    {
        var standIn = Path.Combine(_app.Root, "separate-stand-in.props");
        File.WriteAllText(standIn, """
            <Project>
              <Target Name="_SeparateAppExtensionReferences" BeforeTargets="AssignProjectConfiguration">
                <ItemGroup>
                  <ProjectReference Remove="@(ProjectReference)" Condition="'%(ProjectReference.IsAppExtension)' == 'true'" />
                </ItemGroup>
                <Message Importance="high" Text="Separated, leaving @(ProjectReference)" />
              </Target>
            </Project>
            """);

        var run = Run(
            "AssignProjectConfiguration", excludes, $"-p:CustomBeforeMicrosoftCommonProps={standIn}",
            "-p:MSBuildEnableWorkloadResolver=false");

        if (refused)
        {
            Refused(run);
            return;
        }

        run.Succeeded();
        Assert.Contains("Separated, leaving ../Contracts/Contracts.csproj", run.Output, StringComparison.Ordinal);
    }
}
