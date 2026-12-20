using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// The inputs of the .NET build's Gradle run, as the run's report names them, from .NET builds of an app whose Gradle
/// build runs real Gradle: Gradle 9.9.2 offline with no daemon, from <see cref="RealGradle"/>, through a wrapper that
/// records each run. The module applies a stand-in for <c>com.android.library</c>, the Java library plugin under that id,
/// with the tasks and configuration the init script's hand-back needs, so that no build needs the Android plugin or a
/// download. The Gradle build is at <c>App/Android</c>, and the module is <c>App/Android/Screens</c>.
/// </summary>
/// <remarks>
/// A file the report names for the first time, and that was written since two seconds before the run started, may have
/// changed while Gradle ran, and the run writes no stamp; so each test gives the build's files a write time an hour ago
/// before its first build, as files a clone wrote.
/// </remarks>
public sealed class GradleInputsTests : IClassFixture<RealGradle>, IDisposable
{
    private readonly RealGradle _gradle;
    private readonly AppBuild _app;

    public GradleInputsTests(RealGradle gradle)
    {
        Assert.SkipUnless(gradle.Launcher is not null, gradle.Missing);
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test's wrapper is a shell script.");
        _gradle = gradle;
        _app = new AppBuild(
            folder: "oahu-gradle-inputs-",
            appProperties: """<Module Condition="'$(Module)' == ''">Android/Screens</Module>""",
            appItems: """<OahuGradleModule Include="$(Module)" Package="com.example.screens" />""");
        Directory.CreateDirectory(Repository);
        GradleBuild(Android, Path.Combine(Android, "Screens"));
        _app.Build("-t:Restore").Succeeded();
    }

    public void Dispose() => _app.Dispose();

    private string Android => Path.Combine(_app.Root, "App", "Android");

    private string Repository => Path.Combine(_app.Root, "maven repo");

    private string Record => Path.Combine(_app.Root, "gradle-runs.txt");

    private string Work => Path.Combine(_app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "gradle");

    private string ReportText => File.ReadAllText(Path.Combine(Work, "report", "current.txt"));

    private int Runs => File.Exists(Record) ? File.ReadAllLines(Record).Length : 0;

    private string InAndroid(string path) => Path.GetFullPath(Path.Combine(Android, path.Replace('/', Path.DirectorySeparatorChar)));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // A Gradle build at the root given, with its wrapper and the stand-in for the Android plugin, and the module at the
    // folder given, whose script has the lines given after its own.
    private void GradleBuild(string root, string module, string moduleLines = "")
    {
        Write(Path.Combine(root, "fake-android", "META-INF", "gradle-plugins", "com.android.library.properties"),
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        Write(Path.Combine(root, "gradlew"), _gradle.Wrapper(Record));
        Write(Path.Combine(module, "aar", "AndroidManifest.xml"), """<manifest package="com.example.screens" />""");
        var plugin = Path.GetRelativePath(module, Path.Combine(root, "fake-android")).Replace('\\', '/');
        Write(Path.Combine(module, "build.gradle.kts"), $$"""
            buildscript { dependencies { classpath(files("{{plugin}}")) } }
            apply(plugin = "com.android.library")
            configurations.create("debugRuntimeClasspath")
            val compile = tasks.register("compileDebugKotlin")
            tasks.register<Zip>("bundleDebugAar") {
                dependsOn(compile)
                from("aar")
                archiveFileName.set("Screens-debug.aar")
                destinationDirectory.set(layout.buildDirectory.dir("outputs/aar"))
            }
            {{moduleLines}}

            """);
    }

    // Gives every file of the folders, by default the Gradle build's, a write time an hour ago.
    private void Settle(params string[] folders)
    {
        foreach (var folder in folders.Length == 0 ? [Android] : folders)
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        }
    }

    private BuildRun Build(string? project = null, params string[] properties)
    {
        string[] arguments =
        [
            "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
            $"-p:OahuAndroidMavenRepository={Repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:AndroidSdkDirectory={_app.Root}",
            "-clp:NoSummary", .. properties,
        ];
        var run = project is null ? _app.MSBuild(arguments) : _app.Run(["msbuild", project, .. arguments]);
        var log = Path.Combine(Work, "gradle.log");
        Assert.True(run.ExitCode == 0, run.Output + (File.Exists(log) ? File.ReadAllText(log) : ""));
        return run;
    }

    // Builds, and checks how many times Gradle ran in all.
    private void Built(int runs, string? project = null, params string[] properties)
    {
        var run = Build(project, properties);
        Assert.True(runs == Runs, $"Gradle ran {Runs} times, not {runs}.\n{run.Output}");
    }

    // The app's Gradle build with every kind of build the report names: a sibling the module's task depends on, and one
    // it does not; an included build inside the root and one outside it; an included build whose project has no script;
    // a plugin build that nothing uses; buildSrc; and a nested build that nothing includes.
    private void EveryKindOfBuild()
    {
        Write(InAndroid("settings.gradle.kts"), """
            pluginManagement { includeBuild("plugins") }
            includeBuild("lib")
            includeBuild("build-logic")
            includeBuild("../../outside")
            include(":Screens", ":sibling", ":idle")

            """);
        GradleBuild(Android, InAndroid("Screens"), """tasks.named("compileDebugKotlin") { dependsOn(":sibling:jar") }""");
        foreach (var project in new[] { "sibling", "idle" })
        {
            Write(InAndroid($"{project}/build.gradle.kts"), "plugins { `java-library` }\n");
            Write(InAndroid($"{project}/src/main/java/{project}/A.java"), $"package {project};\nclass A {{ }}\n");
        }

        Write(InAndroid("lib/settings.gradle.kts"), "rootProject.name = \"lib\"\ninclude(\"core\")\n");
        Write(InAndroid("lib/core/build.gradle.kts"), "plugins { `java-library` }\n");
        Write(InAndroid("lib/core/src/main/java/core/A.java"), "package core;\nclass A { }\n");
        Write(InAndroid("build-logic/settings.gradle.kts"), "rootProject.name = \"build-logic\"\ninclude(\"shared\")\n");
        Write(InAndroid("build-logic/shared/notes.txt"), "one\n");
        Write(InAndroid("../../outside/settings.gradle.kts"), "rootProject.name = \"outside\"\n");
        Write(InAndroid("../../outside/build.gradle.kts"), "plugins { `java-library` }\n");
        Write(InAndroid("../../outside/src/main/java/outside/A.java"), "package outside;\nclass A { }\n");
        Write(InAndroid("plugins/settings.gradle.kts"), "rootProject.name = \"plugins\"\n");
        Write(InAndroid("plugins/notes.txt"), "one\n");
        Write(InAndroid("buildSrc/build.gradle.kts"), "\n");
        Write(InAndroid("buildSrc/notes.txt"), "one\n");
        Write(InAndroid("node_modules/package/android/settings.gradle"), "\n");
        Write(InAndroid("node_modules/package/android/build.gradle"), "\n");
        Write(InAndroid("node_modules/package/android/src/A.java"), "class A { }\n");
        Settle(Android, Path.Combine(_app.Root, "outside"));
    }

    // The report of the first run names every build that took part, the included build outside the root too, and the
    // second build runs no Gradle, as its stamp is the capture under that report.
    [Fact]
    public void The_first_run_reports_every_build_and_the_second_build_runs_no_Gradle()
    {
        EveryKindOfBuild();

        Built(1);
        Built(1);

        var report = ReportText;
        foreach (var build in new[] { Android, InAndroid("lib"), InAndroid("build-logic"), InAndroid("../../outside"), InAndroid("plugins"), InAndroid("buildSrc") })
            Assert.Contains($"build\t{build}\n", report, StringComparison.Ordinal);
        Assert.Contains($"project\ttasks\t{InAndroid("sibling")}\t", report, StringComparison.Ordinal);
        Assert.Contains($"project\tno-tasks\t{InAndroid("idle")}\t", report, StringComparison.Ordinal);
        Assert.Contains($"project\tno-tasks\t{InAndroid("build-logic/shared")}\t", report, StringComparison.Ordinal);
        Assert.DoesNotContain("node_modules", report, StringComparison.Ordinal);
    }

    // An edit of each kind, after the second build ran no Gradle: a sibling's source reruns Gradle only when the module's
    // task depends on the sibling's, and its script always does; every other build of the report is an input whole, but
    // for what tools write in each folder the report names, as the build folder of a project with no script of its own
    // (#988); and a nested build that the app's build does not include is no input (#991).
    [Theory]
    [InlineData("sibling/src/main/java/sibling/A.java", true)]
    [InlineData("sibling/build.gradle.kts", true)]
    [InlineData("idle/src/main/java/idle/A.java", false)]
    [InlineData("idle/build.gradle.kts", true)]
    [InlineData("lib/core/src/main/java/core/A.java", true)]
    [InlineData("build-logic/shared/notes.txt", true)]
    [InlineData("build-logic/shared/build/notes.txt", false)]
    [InlineData("../../outside/src/main/java/outside/A.java", true)]
    [InlineData("plugins/notes.txt", true)]
    [InlineData("buildSrc/notes.txt", true)]
    [InlineData("node_modules/package/android/src/A.java", false)]
    [InlineData("node_modules/package/android/build.gradle", false)]
    public void An_edit_reruns_Gradle_only_where_the_report_names_an_input(string file, bool reruns)
    {
        EveryKindOfBuild();
        Built(1);
        Built(1);

        var path = InAndroid(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, "\n// edited\n");
        Built(reruns ? 2 : 1);
    }

    // A settings script that includes each folder of the root with a build script: a folder that appears reruns Gradle,
    // whose report has its project. The guard sees folder names directly in the root only: a folder that was there
    // already and gains a build script later is not seen, and its project is missing until Gradle runs for another reason.
    [Fact]
    public void A_folder_that_a_settings_script_includes_by_listing_reruns_Gradle_when_it_appears()
    {
        Write(InAndroid("settings.gradle.kts"), """
            rootDir.listFiles()!!.filter { File(it, "build.gradle.kts").isFile }.map { it.name }.sorted().forEach { include(":$it") }

            """);
        Settle();
        Built(1);
        Built(1);

        Write(InAndroid("extra/build.gradle.kts"), "plugins { `java-library` }\n");
        Settle();
        Built(2);
        Assert.Contains($"project\tno-tasks\t{InAndroid("extra")}\t", ReportText, StringComparison.Ordinal);
        Built(2);

        Write(InAndroid("later/README"), "one\n");
        Built(3);
        Write(InAndroid("later/build.gradle.kts"), "plugins { `java-library` }\n");
        Built(3);
        Assert.DoesNotContain(InAndroid("later"), ReportText, StringComparison.Ordinal);
    }

    // Gradle's configuration cache with two entries for one key, as the settings include lib and then not: a hit writes
    // the report of the entry it reuses, so the build after each change runs no Gradle, and an edit of lib reruns Gradle
    // only while the settings include it. The edit made while they do not is an hour old by the time they do again.
    [Fact]
    public void With_the_configuration_cache_alternating_settings_neither_rerun_Gradle_for_nothing_nor_miss_a_change()
    {
        Write(InAndroid("gradle.properties"), "org.gradle.configuration-cache=true\norg.gradle.configuration-cache.entries-per-key=2\n");
        Write(InAndroid("lib/settings.gradle.kts"), "rootProject.name = \"lib\"\n");
        Write(InAndroid("lib/notes.txt"), "one\n");
        var withLib = "includeBuild(\"lib\")\ninclude(\":Screens\")\n";
        var withoutLib = "include(\":Screens\")\n";
        Write(InAndroid("settings.gradle.kts"), withLib);
        Settle();
        var log = Path.Combine(Work, "gradle.log");

        Built(1);
        Assert.Contains("Configuration cache entry stored.", File.ReadAllText(log), StringComparison.Ordinal);
        Built(1);
        Write(InAndroid("settings.gradle.kts"), withoutLib);
        Built(2);
        Built(2);
        File.AppendAllText(InAndroid("lib/notes.txt"), "two\n");
        Settle();
        Built(2);

        Write(InAndroid("settings.gradle.kts"), withLib);
        Built(3);
        Assert.Contains("Configuration cache entry reused.", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.Contains($"build\t{InAndroid("lib")}\n", ReportText, StringComparison.Ordinal);
        Built(3);
        File.AppendAllText(InAndroid("lib/notes.txt"), "three\n");
        Built(4);
        Built(4);
    }

    // A module that is the project's folder, built through a link, as a repository reached by one: Gradle reports the
    // root with the link followed, and each reported path is taken in the .NET build's root, so the project's obj, which
    // Gradle's run changes, is left out, and the second build runs no Gradle.
    [Fact]
    public void Through_a_link_the_second_build_runs_no_Gradle_and_an_edit_reruns_it()
    {
        var app = Path.Combine(_app.Root, "App");
        GradleBuild(app, app);
        Write(Path.Combine(app, "settings.gradle.kts"), "rootProject.name = \"App\"\n");
        Settle(app);
        var link = Path.Combine(Path.GetTempPath(), $"oahu-link-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateSymbolicLink(link, _app.Root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This system does not let the test make a symbolic link.");
        }

        try
        {
            var project = Path.Combine(link, "App", "App.csproj");
            Built(1, project, "-p:Module=.");
            Assert.Contains($"build\t{app}\n", ReportText, StringComparison.Ordinal);
            Built(1, project, "-p:Module=.");

            File.AppendAllText(Path.Combine(app, "aar", "AndroidManifest.xml"), "\n");
            Built(2, project, "-p:Module=.");
        }
        finally
        {
            Directory.Delete(link);
        }
    }
}
