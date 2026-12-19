using System.Text.RegularExpressions;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// An app's preview project in its build: the build captures the fixtures and the generator writes their catalogs, a
/// build that changed nothing captures nothing, a change to a library the fixtures use or to a file beside them alone
/// captures again, a fixture that fails is an error that names it, <c>OahuPreviews</c> false captures nothing and leaves
/// no catalog, and nothing of the preview project is the app's.
/// </summary>
/// <remarks>
/// The preview project, <c>Previews</c>, references the contracts' library and <c>Seeds</c>, a library whose code gives
/// the fixture its count. The folder's name holds a space, an ampersand, an apostrophe and an é, as
/// <see cref="AppBuild"/>'s does.
/// </remarks>
public sealed class PreviewBuildTests : IDisposable
{
    private readonly AppBuild _app;

    /// <summary>A fixture of the counter, seeded by the Seeds library.</summary>
    internal const string Fixture = """
        using AdamE.Oahu;
        using AdamE.Oahu.Testing;
        using App.Screens;

        namespace App.Previews;

        public sealed class Counter(int count) : ICounterViewModel
        {
            public StateSource<int> Count { get; } = new(count);

            IOahuState<int> ICounterViewModel.Count => Count;

            public void Increment() => Count.Set(Count.Current + 1);
        }

        public static class CounterPreviews
        {
            [OahuPreview("counter-seeded", Title = "Seeded")]
            public static ICounterViewModel Seeded() => new Counter(App.Seeds.Seeds.Start());
        }
        """;

    /// <summary>A fixture of the counter, seeded by seed.json beside its assembly, or 0 without one.</summary>
    private const string SeedFile = """
        using System.IO;
        using AdamE.Oahu;
        using AdamE.Oahu.Testing;
        using App.Screens;

        namespace App.Previews;

        public sealed class Counter(int count) : ICounterViewModel
        {
            public StateSource<int> Count { get; } = new(count);

            IOahuState<int> ICounterViewModel.Count => Count;

            public void Increment() => Count.Set(Count.Current + 1);
        }

        public static class CounterPreviews
        {
            [OahuPreview("counter-seeded", Title = "Seeded")]
            public static ICounterViewModel Seeded()
            {
                var seed = Path.Combine(Path.GetDirectoryName(typeof(Counter).Assembly.Location)!, "seed.json");
                return new Counter(File.Exists(seed) ? int.Parse(File.ReadAllText(seed).Trim()) : 0);
            }
        }
        """;

    /// <summary>A fixture that throws.</summary>
    internal const string Broken = """

        public static class BrokenPreviews
        {
            [AdamE.Oahu.Testing.OahuPreview("counter-broken")]
            public static App.Screens.ICounterViewModel Broken() => throw new System.InvalidOperationException("No seed.");
        }
        """;

    /// <summary>A fixture that sleeps for longer than a short timeout, and then ends.</summary>
    private const string Sleeps = """

        public static class SleepingPreviews
        {
            [AdamE.Oahu.Testing.OahuPreview("counter-sleeps")]
            public static App.Screens.ICounterViewModel Sleeps()
            {
                System.Threading.Thread.Sleep(30_000);
                return new App.Previews.Counter(0);
            }
        }
        """;

    /// <summary>A fixture that leaves a foreground thread running that never ends.</summary>
    private const string LeavesThread = """

        public static class ThreadPreviews
        {
            [AdamE.Oahu.Testing.OahuPreview("counter-thread")]
            public static App.Screens.ICounterViewModel LeavesThread()
            {
                new System.Threading.Thread(() => System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite)).Start();
                return new App.Previews.Counter(0);
            }
        }
        """;

    public PreviewBuildTests() => _app = new AppBuild(appItems: """
        <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="$(SwiftModule)" />
        <ProjectReference Include="../Previews/Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" />
        """);

    public void Dispose() => _app.Dispose();

    /// <summary>
    /// Writes the preview project and the Seeds library beside the app's contracts, with the fixture given and the
    /// count the Seeds library gives.
    /// </summary>
    internal static void WritePreviews(string root, string fixture = Fixture, int seed = 3, string? previewsItems = null)
    {
        Directory.CreateDirectory(Path.Combine(root, "Previews"));
        Directory.CreateDirectory(Path.Combine(root, "Seeds"));
        File.WriteAllText(Path.Combine(root, "Seeds", "Seeds.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>{AppBuild.Framework}</TargetFramework></PropertyGroup>
            </Project>
            """);
        WriteSeed(root, seed);
        File.WriteAllText(Path.Combine(root, "Previews", "Previews.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>{AppBuild.Framework}</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{AppBuild.Escaped(AppBuild.Beside("AdamE.Oahu.dll"))}" />
                <Reference Include="{AppBuild.Escaped(AppBuild.Beside("AdamE.Oahu.Testing.dll"))}" />
                <ProjectReference Include="../Contracts/Contracts.csproj" />
                <ProjectReference Include="../Seeds/Seeds.csproj" />
                {previewsItems}
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Previews", "Fixtures.cs"), fixture);
    }

    /// <summary>Changes the count the Seeds library gives, in its code alone, so its public surface stays as it was.</summary>
    internal static void WriteSeed(string root, int seed) => File.WriteAllText(
        Path.Combine(root, "Seeds", "Seeds.cs"), $"namespace App.Seeds;\n\npublic static class Seeds\n{{\n    public static int Start() => {seed};\n}}\n");

    private string Capture => Path.Combine(_app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "previews", "Previews.json");

    private string Catalog => Path.Combine(_app.Swift, "CounterViewModelPreviews.swift");

    private string FixturesAssembly => Path.Combine(_app.Root, "Previews", "bin", "Debug", AppBuild.Framework, "Previews.dll");

    // The line the capture prints when it runs, which normal verbosity shows.
    private static int Captures(BuildRun run) => Regex.Matches(run.Output, "App: captures the previews of ").Count;

    [Fact]
    public void A_first_build_captures_the_fixtures_and_writes_their_catalog()
    {
        WritePreviews(_app.Root);

        var run = _app.Build("-v:n").Succeeded();

        Assert.Equal(1, Captures(run));
        Assert.Contains("\"id\":\"counter-seeded\"", File.ReadAllText(Capture), StringComparison.Ordinal);
        Assert.Contains("\"source\":\"App.Previews.CounterPreviews.Seeded\"", File.ReadAllText(Capture), StringComparison.Ordinal);
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelPreviews.swift", "CounterViewModelScreenProvider.swift"], _app.SwiftFiles);
        Assert.Contains("case seeded = \"counter-seeded\"", File.ReadAllText(Catalog), StringComparison.Ordinal);
        Assert.False(File.Exists(Capture + ".staged"));
    }

    [Fact]
    public void A_build_that_changes_nothing_captures_nothing_and_rewrites_no_catalog()
    {
        WritePreviews(_app.Root);
        _app.Build().Succeeded();
        var captured = File.GetLastWriteTimeUtc(Capture);
        var catalog = File.GetLastWriteTimeUtc(Catalog);

        var run = _app.Build("-v:n").Succeeded();

        Assert.Equal(0, Captures(run));
        Assert.Equal(captured, File.GetLastWriteTimeUtc(Capture));
        Assert.Equal(catalog, File.GetLastWriteTimeUtc(Catalog));
    }

    // The Seeds library's code changes and its public surface does not, so the fixtures' own assembly is not built again,
    // and only the copy of Seeds.dll beside it is new.
    [Fact]
    public void A_change_to_a_library_the_fixtures_use_alone_captures_again()
    {
        WritePreviews(_app.Root);
        _app.Build().Succeeded();
        var fixtures = File.GetLastWriteTimeUtc(FixturesAssembly);
        var before = File.ReadAllText(Capture);

        WriteSeed(_app.Root, 4);
        var run = _app.Build("-v:n").Succeeded();

        Assert.Equal(fixtures, File.GetLastWriteTimeUtc(FixturesAssembly));
        Assert.Equal(1, Captures(run));
        Assert.NotEqual(before, File.ReadAllText(Capture));
    }

    // A data file the preview project copies to its output folder, and nothing else, changes.
    [Fact]
    public void A_change_to_a_data_file_beside_the_fixtures_alone_captures_again()
    {
        WritePreviews(_app.Root, SeedFile, previewsItems: """<None Include="seed.json" CopyToOutputDirectory="PreserveNewest" />""");
        File.WriteAllText(Path.Combine(_app.Root, "Previews", "seed.json"), "1");
        _app.Build().Succeeded();
        var fixtures = File.GetLastWriteTimeUtc(FixturesAssembly);
        var before = File.ReadAllText(Capture);
        Assert.Equal(0, Captures(_app.Build("-v:n").Succeeded()));

        File.WriteAllText(Path.Combine(_app.Root, "Previews", "seed.json"), "2");
        var run = _app.Build("-v:n").Succeeded();

        Assert.Equal(fixtures, File.GetLastWriteTimeUtc(FixturesAssembly));
        Assert.Equal(1, Captures(run));
        Assert.NotEqual(before, File.ReadAllText(Capture));
    }

    // A file of the fixtures' output folder that is removed, or replaced by one older than the capture, is a change too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_beside_the_fixtures_removed_or_replaced_by_an_older_one_captures_again(bool removed)
    {
        WritePreviews(_app.Root, SeedFile);
        _app.Build().Succeeded();
        var seed = Path.Combine(Path.GetDirectoryName(FixturesAssembly)!, "seed.json");
        File.WriteAllText(seed, "1");
        Assert.Equal(1, Captures(_app.Build("-v:n").Succeeded()));
        var before = File.ReadAllText(Capture);

        if (removed)
        {
            File.Delete(seed);
        }
        else
        {
            File.WriteAllText(seed, "2");
            File.SetLastWriteTimeUtc(seed, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        var run = _app.Build("-v:n").Succeeded();

        Assert.Equal(1, Captures(run));
        Assert.NotEqual(before, File.ReadAllText(Capture));
    }

    // Two preview projects of one assembly name, both built: switching back to the first, whose files are older than the
    // capture of the second, captures it again.
    [Fact]
    public void A_switch_to_another_built_preview_project_of_the_same_assembly_name_captures_again()
    {
        _app.Dispose();
        using var app = new AppBuild(appItems: """
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="$(SwiftModule)" />
            <ProjectReference Include="../$(PreviewFolder)/Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" />
            """);
        WritePreviews(app.Root, Fixture.Replace("counter-seeded", "counter-other", StringComparison.Ordinal));
        Directory.Move(Path.Combine(app.Root, "Previews"), Path.Combine(app.Root, "Other"));
        WritePreviews(app.Root);
        var capture = Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "previews", "Previews.json");
        app.Build("-p:PreviewFolder=Previews").Succeeded();
        app.Build("-p:PreviewFolder=Other").Succeeded();
        Assert.Contains("\"id\":\"counter-other\"", File.ReadAllText(capture), StringComparison.Ordinal);

        var run = app.Build("-p:PreviewFolder=Previews", "-v:n").Succeeded();

        Assert.Single(Regex.Matches(run.Output, "App: captures the previews of "));
        Assert.Contains("\"id\":\"counter-seeded\"", File.ReadAllText(capture), StringComparison.Ordinal);
    }

    // Each fixture that fails is an error at the fixtures' assembly that names it; the build stops before the generator,
    // leaves no capture, and captures again once the fixture is fixed.
    [Fact]
    public void A_fixture_that_fails_is_an_error_that_names_it_until_it_is_fixed()
    {
        WritePreviews(_app.Root, Fixture + Broken);

        var failed = _app.Build("-v:n");

        Assert.NotEqual(0, failed.ExitCode);
        Assert.True(
            failed.Output.Contains($"{FixturesAssembly} : error OAHU260: the preview fixture App.Previews.BrokenPreviews.Broken (counter-broken): it threw System.InvalidOperationException as it was called: No seed.", StringComparison.Ordinal),
            failed.Output);
        Assert.Contains("error OAHU260: The previews of ", failed.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Capture));
        Assert.False(File.Exists(Capture + ".staged"));
        Assert.False(Directory.Exists(_app.Swift));

        // The failed run is not taken as current: the next build captures again.
        var again = _app.Build("-v:n");
        Assert.NotEqual(0, again.ExitCode);
        Assert.Equal(1, Captures(again));

        File.WriteAllText(Path.Combine(_app.Root, "Previews", "Fixtures.cs"), Fixture);
        _app.Build().Succeeded();
        Assert.True(File.Exists(Capture));
        Assert.True(File.Exists(Catalog));
    }

    // Turned off, or with the last preview project gone, the build captures nothing, builds no preview project, and the
    // generator deletes the catalogs it wrote.
    [Theory]
    [InlineData("-p:OahuPreviews=false")]
    [InlineData("-p:NoPreviews=true")]
    public void A_build_without_previews_captures_nothing_and_leaves_no_catalog(string without)
    {
        _app.Dispose();
        using var app = new AppBuild(appItems: """
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="$(SwiftModule)" />
            <ProjectReference Include="../Previews/Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" Condition="'$(NoPreviews)' != 'true'" />
            """);
        WritePreviews(app.Root);
        app.Build().Succeeded();
        Assert.Contains("CounterViewModelPreviews.swift", app.SwiftFiles);
        Directory.Delete(Path.Combine(app.Root, "Previews", "bin"), recursive: true);

        var run = app.Build(without, "-v:n").Succeeded();

        Assert.Empty(Regex.Matches(run.Output, "captures the previews of "));
        Assert.Equal(["CounterViewModel.swift", "CounterViewModelScreenProvider.swift"], app.SwiftFiles);
        Assert.False(Directory.Exists(Path.Combine(app.Root, "Previews", "bin")));
    }

    // The preview project is built and restored with the app, and nothing of it, its references, its content or
    // AdamE.Oahu.Testing is in the app's output, its publish folder, its dependencies file or its compiler's references.
    [Fact]
    public void Nothing_of_the_preview_project_is_the_apps()
    {
        WritePreviews(_app.Root, previewsItems: """<None Include="seed.json" CopyToOutputDirectory="PreserveNewest" />""");
        File.WriteAllText(Path.Combine(_app.Root, "Previews", "seed.json"), "{}");

        _app.Build("-p:GenerateDocumentationFile=false").Succeeded();
        // The default publish folder, a relative path: the SDK cannot publish to a full path with an apostrophe.
        _app.Run("publish", "App/App.csproj", "-p:GenerateDocumentationFile=false").Succeeded();
        var published = Path.Combine(_app.Root, "App", "bin", "Release", AppBuild.Framework, "publish");

        var output = Path.Combine(_app.Root, "App", "bin", "Debug", AppBuild.Framework);
        Assert.True(File.Exists(Path.Combine(_app.Root, "Previews", "bin", "Debug", AppBuild.Framework, "seed.json")));
        foreach (var folder in new[] { output, published })
        {
            Assert.True(File.Exists(Path.Combine(folder, "App.dll")), folder);
            Assert.True(File.Exists(Path.Combine(folder, "Contracts.dll")), folder);
            foreach (var name in new[] { "Previews.dll", "Seeds.dll", "AdamE.Oahu.Testing.dll", "seed.json" })
                Assert.False(File.Exists(Path.Combine(folder, name)), Path.Combine(folder, name));
        }

        var dependencies = File.ReadAllText(Path.Combine(output, "App.deps.json"));
        Assert.DoesNotContain("Previews", dependencies, StringComparison.Ordinal);
        Assert.DoesNotContain("Seeds", dependencies, StringComparison.Ordinal);
        Assert.DoesNotContain("AdamE.Oahu.Testing", dependencies, StringComparison.Ordinal);
        var assets = File.ReadAllText(Path.Combine(_app.Root, "App", "obj", "project.assets.json"));
        Assert.DoesNotContain("AdamE.Oahu.Testing", assets, StringComparison.Ordinal);
    }

    // As Visual Studio and Rider build a project on every edit: no capture, and nothing written.
    [Fact]
    public void A_design_time_build_captures_nothing()
    {
        WritePreviews(_app.Root);
        _app.Build("-t:Restore").Succeeded();

        _app.MSBuild(
            "-t:Compile", "-p:DesignTimeBuild=true", "-p:BuildingProject=false",
            "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true").Succeeded();

        Assert.False(File.Exists(Capture));
        Assert.False(Directory.Exists(_app.Swift));
    }

    // A build without restore, and one that builds no reference, capture what the build before built.
    [Fact]
    public void A_build_without_restore_or_without_building_references_captures_what_was_built()
    {
        WritePreviews(_app.Root);
        _app.Build().Succeeded();
        File.Delete(Capture);

        _app.Build("--no-restore").Succeeded();
        Assert.True(File.Exists(Capture));
        File.Delete(Capture);

        _app.Build("--no-restore", "-p:BuildProjectReferences=false").Succeeded();
        Assert.True(File.Exists(Capture));
    }

    // Without its build, BuildProjectReferences false finds no fixtures to run, which is an error that names the project.
    [Fact]
    public void A_preview_project_that_was_not_built_is_an_error()
    {
        WritePreviews(_app.Root);
        _app.Build("-t:Restore").Succeeded();

        var run = _app.Build("--no-restore", "-p:BuildProjectReferences=false");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("error OAHU260: The preview project ", run.Output, StringComparison.Ordinal);
        Assert.Contains($"is not built: there is no {FixturesAssembly}.", run.Output, StringComparison.Ordinal);
    }

    // Two apps that share one preview project, built at once as an iOS and an Android app of one solution would be:
    // one build of the preview project, and a capture in each app's own folder.
    [Fact]
    public void Two_apps_built_at_once_share_one_build_of_the_preview_project()
    {
        WritePreviews(_app.Root);
        Directory.CreateDirectory(Path.Combine(_app.Root, "Other"));
        File.Copy(Path.Combine(_app.Root, "App", "App.csproj"), Path.Combine(_app.Root, "Other", "Other.csproj"));
        File.Copy(Path.Combine(_app.Root, "App", "Program.cs"), Path.Combine(_app.Root, "Other", "Program.cs"));
        File.WriteAllText(Path.Combine(_app.Root, "Both.slnx"), """
            <Solution>
              <Project Path="App/App.csproj" />
              <Project Path="Other/Other.csproj" />
              <Project Path="Previews/Previews.csproj" />
            </Solution>
            """);

        var run = _app.Run("build", "Both.slnx", "-m", "-v:n").Succeeded();

        Assert.Single(Regex.Matches(run.Output, @"Previews -> .*Previews\.dll"));
        Assert.Equal(1, Captures(run));
        Assert.Single(Regex.Matches(run.Output, "Other: captures the previews of "));
        Assert.True(File.Exists(Path.Combine(_app.Root, "Other", "Swift", "Generated", "CounterViewModelPreviews.swift")));
        Assert.True(File.Exists(Catalog));
    }

    // A preview reference whose assembly is referenced would bring the fixtures' packages into the app at its first
    // restore, before the targets are there to say otherwise: an error, before any reference is built, that gives the
    // line to write.
    [Fact]
    public void A_preview_reference_without_ReferenceOutputAssembly_false_is_an_error_that_gives_the_line()
    {
        _app.Dispose();
        using var app = new AppBuild(appItems: """
            <OahuNativeLanguage Include="swift" Folder="Swift/Generated" Name="$(SwiftModule)" />
            <ProjectReference Include="../Previews/Previews.csproj" OahuPreview="true" />
            """);
        WritePreviews(app.Root);

        var run = app.Build("-v:n");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(
            "error OAHU261: The preview project ../Previews/Previews.csproj is a reference of the app's assembly, and the app's restore would bring its packages, AdamE.Oahu.Testing among them, into the app. Write it as <ProjectReference Include=\"../Previews/Previews.csproj\" OahuPreview=\"true\" ReferenceOutputAssembly=\"false\" />.",
            run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(app.Root, "Previews", "bin")));
        Assert.False(Directory.Exists(app.Swift));
    }

    // A capture that takes longer than the timeout, as a fixture that sleeps while the runner has its staged capture
    // open, is ended, is an error, and leaves no capture to take as current, nor a staged one.
    [Fact]
    public void A_capture_past_its_timeout_is_ended_and_leaves_no_capture()
    {
        WritePreviews(_app.Root, Fixture + Sleeps);

        var run = _app.Build("-p:OahuPreviewTimeout=5000");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("or was ended after OahuPreviewTimeout, 5000 milliseconds: ", run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Capture));
        Assert.False(File.Exists(Capture + ".staged"));
        Assert.False(Directory.Exists(_app.Swift));
        WritePreviews(_app.Root);
        _app.Build().Succeeded();
        Assert.True(File.Exists(Capture));
    }

    // A foreground thread a fixture leaves running does not keep the capture running until its timeout ends it.
    [Fact]
    public void A_thread_a_fixture_leaves_running_does_not_keep_the_capture_running()
    {
        WritePreviews(_app.Root, Fixture + LeavesThread);

        _app.Build("-p:OahuPreviewTimeout=30000").Succeeded();

        Assert.Contains("\"id\":\"counter-thread\"", File.ReadAllText(Capture), StringComparison.Ordinal);
    }

    // Nor when the fixture then throws: the build stops on the fixture's error, and no timeout ends the capture.
    [Fact]
    public void A_thread_a_fixture_leaves_running_before_it_throws_does_not_keep_the_capture_running()
    {
        WritePreviews(_app.Root, Fixture + LeavesThread.Replace(
            "return new App.Previews.Counter(0);", "throw new System.InvalidOperationException(\"No seed.\");", StringComparison.Ordinal));

        var run = _app.Build("-p:OahuPreviewTimeout=30000");

        Assert.NotEqual(0, run.ExitCode);
        Assert.True(
            run.Output.Contains($"{FixturesAssembly} : error OAHU260: the preview fixture App.Previews.ThreadPreviews.LeavesThread (counter-thread): it threw System.InvalidOperationException as it was called: No seed.", StringComparison.Ordinal),
            run.Output);
        Assert.DoesNotContain("MSB5002", run.Output, StringComparison.Ordinal);
    }
}

/// <summary>
/// The Kotlin catalogs of an Android build, as in <see cref="GradleModuleBuildTests"/>: the Android platform given and a
/// stand-in Gradle wrapper. They go to the module's <c>src/debug/kotlin/generated</c>, a folder the generator owns, which
/// a build without previews empties and an app that never had previews does not get.
/// </summary>
public sealed class KotlinPreviewBuildTests : IDisposable
{
    private readonly AppBuild _app;

    public KotlinPreviewBuildTests()
    {
        _app = new AppBuild(appItems: """
            <OahuGradleModule Include="Android/Screens" Package="com.example.screens" />
            <ProjectReference Include="../Previews/Previews.csproj" OahuPreview="true" ReferenceOutputAssembly="false" GlobalPropertiesToRemove="TargetPlatformIdentifier" Condition="'$(NoPreviews)' != 'true'" />
            """);
        Directory.CreateDirectory(Module);
        File.WriteAllText(Path.Combine(Module, "build.gradle.kts"), "plugins { }\n");
        Directory.CreateDirectory(Path.Combine(_app.Root, "maven"));
        _ = new GradleStub(Path.Combine(_app.Root, "App", "Android"), Path.Combine(_app.Root, "gradle-stub"));
        PreviewBuildTests.WritePreviews(_app.Root);
        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    private string Module => Path.Combine(_app.Root, "App", "Android", "Screens");

    private string Previews => Path.Combine(Module, "src", "debug", "kotlin", "generated");

    private string Catalog => Path.Combine(Previews, "com", "example", "screens", "CounterViewModelPreviews.kt");

    private BuildRun Build(params string[] properties) => _app.MSBuild(
    [
        "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
        $"-p:OahuAndroidMavenRepository={Path.Combine(_app.Root, "maven")}", "-p:OahuAndroidVersion=1.2.3", "-clp:NoSummary",
        .. properties,
    ]);

    [Fact]
    public void The_catalogs_go_to_the_debug_source_set_and_a_build_without_previews_deletes_them()
    {
        var run = Build("-v:n").Succeeded();

        Assert.Contains("kotlinpreviews: 1 written, 0 deleted, 0 unchanged in ", run.Output, StringComparison.Ordinal);
        Assert.Contains("enum class CounterViewModelPreviews", File.ReadAllText(Catalog), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Module, "src", "main", "kotlin", "generated", "com", "example", "screens", "CounterViewModelPreviews.kt")));

        var without = Build("-p:NoPreviews=true", "-v:n").Succeeded();

        Assert.Contains("kotlinpreviews: 0 written, 1 deleted, 0 unchanged in ", without.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Catalog));
    }

    [Fact]
    public void An_app_that_never_had_previews_gets_no_previews_folder()
    {
        var run = Build("-p:NoPreviews=true", "-v:n").Succeeded();

        Assert.DoesNotContain("kotlinpreviews", run.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Module, "src", "debug")));
    }
}
