using System.Diagnostics;
using System.IO.Compression;
using Xunit;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// Where the init script has each Gradle project build when a project sets its own build folder: Oahu's work folder
/// wins, set again once the project's script ran, with the limits the init script states. From real Gradle runs of plain
/// Gradle builds: Gradle 9.9.2, the version Oahu supports, from the Gradle user home's wrapper distributions, where the
/// repository's wrappers put it. A machine without it skips them. The module applies a stand-in for
/// <c>com.android.library</c>, the Java library plugin under that id, which the init script requires of the module, so
/// that no build needs the Android plugin or a download.
/// </summary>
/// <remarks>
/// Each run is <c>--offline --no-daemon</c> in a Gradle user home of the tests' own, so that no script of the machine's
/// own user home takes part and no daemon is left running. The projects' folder that sets its own build folder is
/// <c>other/out</c>, inside the root.
/// </remarks>
public sealed class GradleBuildFolderTests : IClassFixture<GradleBuildFolderTests.RealGradle>, IDisposable
{
    private readonly RealGradle _gradle;
    private readonly string _folder;

    public GradleBuildFolderTests(RealGradle gradle)
    {
        Assert.SkipUnless(gradle.Launcher is not null, gradle.Missing);
        _gradle = gradle;
        _folder = Directory.CreateTempSubdirectory("oahu-gradle-folder-").FullName;
        Root = Path.Combine(AppBuild.Real(_folder), "android app");
        Work = Path.Combine(AppBuild.Real(_folder), "work") + Path.DirectorySeparatorChar;
        Write("fake-android/META-INF/gradle-plugins/com.android.library.properties",
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        Write("settings.gradle.kts", """include("module", "other")""" + "\n");
        Write("module/build.gradle.kts", """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            """);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A Gradle that was still ending holds a file. The folder is the system's temporary one.
        }
    }

    /// <summary>The main build's root, which holds its settings script.</summary>
    private string Root { get; }

    /// <summary>The work folder, outside the root, as the targets give it: with a separator at its end.</summary>
    private string Work { get; }

    private string InRoot(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    private string InWork(string path) => Path.Combine(Work, path.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InRoot(path))!);
        File.WriteAllText(InRoot(path), text);
    }

    // The other project, a Java library, with the lines given after its plugins.
    private void Other(string lines) => Write("other/build.gradle.kts", "plugins { `java-library` }\n" + lines + "\n");

    /// <summary>Runs Gradle on the tasks given with the init script, and returns its output; the run must succeed.</summary>
    private string Succeeded(params string[] tasks)
    {
        var (exitCode, output) = _gradle.Run(Root, new Dictionary<string, string>
        {
            ["OAHU_GRADLE_ROOT"] = Root,
            ["OAHU_GRADLE_WORK"] = Work,
            ["OAHU_GRADLE_MODULE"] = ":module",
            ["OAHU_GRADLE_MODULE_FOLDER"] = InRoot("module"),
            ["OAHU_GRADLE_VARIANT"] = "debug",
            ["OAHU_GRADLE_ARTIFACT"] = "com.example:module:1.0",
        },
        [
            "--console=plain", "--init-script", AppBuild.Beside("BuildTargets", "oahu-gradle.init.gradle.kts"),
            "--project-cache-dir", InWork("project-cache"), .. tasks,
        ]);
        Assert.True(exitCode == 0, output);
        return output;
    }

    // The lines the init script writes to Gradle's output, which each start so.
    private static string[] Said(string output) =>
        [.. output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith("oahu: ", StringComparison.Ordinal))];

    // The script sets the folder after the init script did, and the init script sets its own again once the script ran:
    // the jar is in the work folder, nothing is in the project's, and the init script says nothing, as it reads nothing.
    [Fact]
    public void A_folder_that_a_projects_script_sets_gives_way_to_the_work_folders()
    {
        Other("""layout.buildDirectory.set(file("out"))""");

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
        Assert.Empty(Said(output));
    }

    // A project that sets no folder gets the same folder set again in the hook, which changes nothing a build shows: no
    // line, no deprecation with every warning shown, and a configuration cache entry that is stored and then reused.
    [Fact]
    public void Setting_the_same_folder_again_changes_nothing_a_build_shows()
    {
        Other("");
        string[] arguments = ["--configuration-cache", "--warning-mode", "all", ":other:jar", ":module:jar"];

        var stored = Succeeded(arguments);
        var reused = Succeeded(arguments);

        Assert.Contains("Configuration cache entry stored.", stored, StringComparison.Ordinal);
        Assert.Contains("Configuration cache entry reused.", reused, StringComparison.Ordinal);
        foreach (var output in new[] { stored, reused })
        {
            Assert.DoesNotContain("deprecat", output, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Said(output));
        }

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), stored);
    }

    // A root script that sets every project's folder, its own included, runs before each project's own script: the work
    // folder wins for each.
    [Fact]
    public void A_folder_that_the_roots_allprojects_sets_gives_way_to_the_work_folders()
    {
        Write("build.gradle.kts", """
            plugins { `java-library` }
            allprojects { layout.buildDirectory.set(file("out")) }
            """);
        Other("");

        var output = Succeeded(":jar", ":other:jar", ":module:jar");

        Assert.True(File.Exists(InWork("build/root/libs/android app.jar")), output);
        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.True(File.Exists(InWork("build/projects/module/libs/module.jar")), output);
        Assert.False(Directory.Exists(InRoot("out")));
        Assert.False(Directory.Exists(InRoot("other/out")));
        Assert.False(Directory.Exists(InRoot("module/out")));
    }

    // An output the script names through the folder lazily is resolved after the folder was set again, and follows it.
    [Fact]
    public void A_lazy_reference_to_the_folder_follows_it_into_the_work_folder()
    {
        Other("""
            layout.buildDirectory.set(file("out"))
            tasks.register("mark") {
                val mark = layout.buildDirectory.file("mark.txt")
                outputs.file(mark)
                doLast { mark.get().asFile.writeText("lazy") }
            }
            """);

        var output = Succeeded(":other:mark");

        Assert.True(File.Exists(InWork("build/projects/other/mark.txt")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
    }

    // A value the script read before the folder was set again is the script's folder still: the documented escape.
    [Fact]
    public void An_eager_read_of_the_folder_keeps_the_scripts_folder()
    {
        Other("""
            layout.buildDirectory.set(file("out"))
            val mark = layout.buildDirectory.get().file("mark.txt").asFile
            tasks.register("mark") {
                outputs.file(mark)
                doLast { mark.writeText("eager") }
            }
            """);

        var output = Succeeded(":other:mark", ":other:jar");

        Assert.True(File.Exists(InRoot("other/out/mark.txt")), output);
        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
    }

    // A hook that the project's script registers, as the Android plugin registers its own when it is applied, runs after
    // the init script's, and reads the work folder's even when it reads it eagerly: what Gradle's projectsEvaluated, which
    // runs after every project's hooks, would be too late for.
    [Fact]
    public void A_hook_that_the_script_registers_reads_the_work_folder()
    {
        Other("""
            afterEvaluate {
                val mark = layout.buildDirectory.get().file("mark.txt").asFile
                tasks.register("mark") {
                    outputs.file(mark)
                    doLast { mark.writeText("hook") }
                }
            }
            layout.buildDirectory.set(file("out"))
            """);

        var output = Succeeded(":other:mark");

        Assert.True(File.Exists(InWork("build/projects/other/mark.txt")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
    }

    // A folder the project sets in its own afterEvaluate, a hook after the init script's, wins: the documented escape.
    [Fact]
    public void A_folder_set_in_the_projects_own_afterEvaluate_wins()
    {
        Other("""afterEvaluate { layout.buildDirectory.set(file("out")) }""");

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InRoot("other/out/libs/other.jar")), output);
        Assert.False(Directory.Exists(InWork("build/projects/other")));
    }

    // The init script reads nothing of the folder, so a property marked to finalize on its first read is still not final
    // when it sets it, and a folder with no value is replaced: either moves, and the run succeeds.
    [Theory]
    [InlineData("""
        layout.buildDirectory.finalizeValueOnRead()
        layout.buildDirectory.set(file("out"))
        """)]
    [InlineData("""
        layout.buildDirectory.set(providers.environmentVariable("OAHU_TEST_NOT_SET").map { layout.projectDirectory.dir(it) })
        """)]
    public void A_folder_marked_to_finalize_on_read_or_with_no_value_moves(string lines)
    {
        Other(lines);

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
    }

    // A folder taken from another property, which finalizes on its first read and which the project changes in its own
    // afterEvaluate: the init script reads neither, so the change still succeeds, and the work folder wins.
    [Fact]
    public void A_folder_from_another_property_that_finalizes_on_read_is_not_read()
    {
        Other("""
            val dest = objects.directoryProperty()
            dest.set(file("out"))
            dest.finalizeValueOnRead()
            layout.buildDirectory.set(dest)
            afterEvaluate { dest.set(file("elsewhere")) }
            """);

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
        Assert.False(Directory.Exists(InRoot("other/elsewhere")));
    }

    // The root gives the module a property of its own that holds the module's work folder; a project evaluated later
    // changes that property. The init script set the module's folder to the work folder itself, not to the property, so
    // the change does not move it.
    [Fact]
    public void A_shared_property_that_holds_the_work_folder_and_changes_later_does_not_move_the_folder()
    {
        Write("build.gradle.kts", """
            val shared = objects.directoryProperty()
            shared.set(File(System.getenv("OAHU_GRADLE_WORK"), "build/projects/module"))
            project(":module") { layout.buildDirectory.set(shared) }
            extra["shared"] = shared
            """);
        Other("""(rootProject.extra["shared"] as DirectoryProperty).set(file("elsewhere"))""");

        var output = Succeeded(":module:jar");

        Assert.True(File.Exists(InWork("build/projects/module/libs/module.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/elsewhere")));
    }

    // A property that can no longer change keeps the project's folder: the run goes on as without the init script's hook,
    // and one line names the project and the work folder.
    [Theory]
    [InlineData("""
        layout.buildDirectory.set(file("out"))
        layout.buildDirectory.disallowChanges()
        """)]
    [InlineData("""
        layout.buildDirectory.finalizeValueOnRead()
        layout.buildDirectory.set(file("out"))
        println("read " + layout.buildDirectory.get())
        """)]
    public void A_folder_that_can_no_longer_change_stays_and_the_run_goes_on(string lines)
    {
        Other(lines);

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InRoot("other/out/libs/other.jar")), output);
        Assert.False(Directory.Exists(InWork("build/projects/other")));
        Assert.Equal(
            [
                "oahu: The build folder of the Gradle project :other can no longer be changed, so the .NET build builds it where " +
                    $"the project's script left it, and not in {InWork("build/projects/other")} unless that is the same folder.",
            ],
            Said(output));
    }

    // buildSrc and an included build run the init script as builds of their own, and their projects' folders are the
    // work folder's as the main build's are.
    [Fact]
    public void The_projects_of_buildSrc_and_an_included_build_build_in_the_work_folder_too()
    {
        Write("settings.gradle.kts", "includeBuild(\"lib\")\n" + """include("module", "other")""" + "\n");
        Other("");
        Write("buildSrc/build.gradle.kts", "plugins { `java-library` }\nlayout.buildDirectory.set(file(\"out\"))\n");
        Write("lib/settings.gradle.kts", "rootProject.name = \"lib\"\ninclude(\"core\")\n");
        Write("lib/core/build.gradle.kts", "plugins { `java-library` }\nlayout.buildDirectory.set(file(\"out\"))\n");

        var output = Succeeded(":lib:core:jar");

        Assert.True(File.Exists(InWork("build/projects/buildSrc/libs/buildSrc.jar")), output);
        Assert.True(File.Exists(InWork("build/projects/lib/core/libs/core.jar")), output);
        Assert.False(Directory.Exists(InRoot("buildSrc/out")));
        Assert.False(Directory.Exists(InRoot("lib/core/out")));
    }

    // The stand-in bundles just Counter's provider. The wrapper runs the real Gradle and records each run.
    private void PrepareModule(AppBuild app)
    {
        var android = Path.Combine(app.Root, "App", "Android");
        var module = Path.Combine(android, "Screens");
        var record = Path.Combine(app.Root, "gradle-runs.txt");
        var repository = Path.Combine(app.Root, "maven repo");
        Directory.CreateDirectory(repository);
        Directory.CreateDirectory(Path.Combine(android, "fake-android", "META-INF", "gradle-plugins"));
        File.WriteAllText(Path.Combine(android, "fake-android", "META-INF", "gradle-plugins", "com.android.library.properties"),
            "implementation-class=org.gradle.api.plugins.JavaLibraryPlugin\n");
        File.WriteAllText(Path.Combine(android, "settings.gradle.kts"), "include(\":Screens\")\n");
        File.WriteAllText(Path.Combine(android, "gradlew"), _gradle.Wrapper(record));
        Directory.CreateDirectory(Path.Combine(module, "aar"));
        File.WriteAllText(Path.Combine(module, "aar", "AndroidManifest.xml"), """<manifest package="com.example.screens" />""");
        using (var jar = ZipFile.Open(Path.Combine(module, "aar", "classes.jar"), ZipArchiveMode.Create))
            jar.CreateEntry("com/adamessenmacher/oahu/screens/CounterViewModelScreenProvider.class");
        // As the Android plugin does, the stand-in reads the folder in an afterEvaluate hook that it registers as it is
        // applied, before the line that sets the folder: so the work folder's must be set again before that hook.
        File.WriteAllText(Path.Combine(module, "build.gradle.kts"), """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            afterEvaluate {
                val aar = layout.buildDirectory.get().dir("outputs/aar")
                for (variant in listOf("debug", "release")) {
                    val capitalized = variant.replaceFirstChar { it.uppercase() }
                    configurations.create("${variant}RuntimeClasspath")
                    tasks.register("compile${capitalized}Kotlin")
                    tasks.register<Zip>("bundle${capitalized}Aar") {
                        from("aar")
                        archiveFileName.set("Screens-$variant.aar")
                        destinationDirectory.set(aar)
                    }
                }
            }
            layout.buildDirectory.set(file("out"))
            """);
        app.Build("-t:Restore").Succeeded();
    }

    private static BuildRun Build(AppBuild app, params string[] properties) => app.MSBuild(
    [
        "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
        $"-p:OahuAndroidMavenRepository={Path.Combine(app.Root, "maven repo")}", "-p:OahuAndroidVersion=1.2.3",
        $"-p:AndroidSdkDirectory={app.Root}", "-clp:NoSummary", .. properties,
    ]);

    [Theory]
    [InlineData("Debug")]
    [InlineData("Release")]
    public void A_variant_that_omits_one_generated_provider_fails_before_staging_its_AAR(string configuration)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test's wrapper is a shell script.");
        using var app = new AppBuild(
            contract: AppBuild.Counter + "\n[OahuContract] public interface ISecondViewModel { void Open(); }",
            folder: "oahu-gradle-providers-",
            appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" />""");
        PrepareModule(app);

        var result = Build(app, $"-p:Configuration={configuration}", "-p:OahuKotlinGeneratedFolder=Shared/Kotlin Models");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("error OAHU228", result.Output, StringComparison.Ordinal);
        Assert.Contains($"The {configuration.ToLowerInvariant()} AAR of :Screens", result.Output, StringComparison.Ordinal);
        Assert.Contains("com.adamessenmacher.oahu.screens.SecondViewModelScreenProvider", result.Output, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(app.Root, "App", "Shared", "Kotlin Models"), result.Output, StringComparison.Ordinal);
        Assert.Contains("OahuKotlinGeneratedFolder", result.Output, StringComparison.Ordinal);
        var work = Path.Combine(app.Root, "App", "obj", configuration, AppBuild.Framework, "oahu", "gradle");
        Assert.False(File.Exists(Path.Combine(work, "staged", "module.aar")));
        Assert.False(File.Exists(Path.Combine(work, "module.aar")));
    }

    // A .NET build of an app whose module sets its build folder inside its own folder: the AAR is built in the work
    // folder, nothing is written in the module's folder, and a second build runs Gradle again, whose tasks are up to date.
    [Fact]
    public void An_apps_module_that_sets_its_folder_inside_itself_builds_in_the_work_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test's wrapper is a shell script.");
        using var app = new AppBuild(
            folder: "oahu-gradle-folder-app-",
            appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" />""");
        PrepareModule(app);
        var module = Path.Combine(app.Root, "App", "Android", "Screens");
        var record = Path.Combine(app.Root, "gradle-runs.txt");
        var work = Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "gradle");
        int Runs() => File.Exists(record) ? File.ReadAllLines(record).Length : 0;

        var first = Build(app);
        var log = Path.Combine(work, "gradle.log");
        Assert.True(first.ExitCode == 0, first.Output + (File.Exists(log) ? File.ReadAllText(log) : ""));
        Assert.Equal(1, Runs());
        Assert.True(File.Exists(Path.Combine(work, "build", "projects", "Screens", "outputs", "aar", "Screens-debug.aar")));
        Assert.True(File.Exists(Path.Combine(work, "module.aar")));
        Assert.False(Directory.Exists(Path.Combine(module, "out")));

        Build(app).Succeeded();
        Assert.Equal(2, Runs());
        Assert.Contains("> Task :Screens:bundleDebugAar UP-TO-DATE", File.ReadAllText(log), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(module, "out")));
    }

    /// <summary>
    /// Gradle 9.9.2 from the Gradle user home's wrapper distributions, and a Gradle user home of the tests' own, which
    /// is deleted when the tests end.
    /// </summary>
    public sealed class RealGradle : IDisposable
    {
        private const string Version = "9.9.2";

        public RealGradle()
        {
            var home = Environment.GetEnvironmentVariable("GRADLE_USER_HOME") is { Length: > 0 } set
                ? set
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gradle");
            var distributions = Path.Combine(home, "wrapper", "dists", $"gradle-{Version}-bin");
            Missing = $"Gradle {Version} is not in {distributions}: run the repository's wrapper, src/android/gradlew, once to download it.";
            // The wrapper writes the .ok file once the distribution is whole.
            Launcher = Directory.Exists(distributions)
                ? Directory.EnumerateDirectories(distributions)
                    .Where(folder => File.Exists(Path.Combine(folder, $"gradle-{Version}-bin.zip.ok")))
                    .Select(folder => Path.Combine(folder, $"gradle-{Version}", "bin", OperatingSystem.IsWindows() ? "gradle.bat" : "gradle"))
                    .FirstOrDefault(File.Exists)
                : null;
            if (Launcher is not null)
                UserHome = AppBuild.Real(Directory.CreateTempSubdirectory("oahu-gradle-home-").FullName);
        }

        /// <summary>Gradle's launcher, <c>bin/gradle</c>, or null where the distribution is not there.</summary>
        internal string? Launcher { get; }

        /// <summary>Why the tests skip where the distribution is not there.</summary>
        internal string Missing { get; }

        /// <summary>The tests' own Gradle user home.</summary>
        internal string UserHome { get; } = "";

        // The JDK of the test run's environment, which the .NET build's JAVA_HOME would otherwise replace.
        private static readonly string? Java = Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } java ? java : null;

        /// <summary>Runs Gradle offline and with no daemon in a folder, with the variables given over the test's own.</summary>
        internal (int ExitCode, string Output) Run(string folder, Dictionary<string, string> variables, string[] arguments)
        {
            var start = new ProcessStartInfo(Launcher!)
            {
                WorkingDirectory = folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "--offline", "--no-daemon" }.Concat(arguments))
                start.ArgumentList.Add(argument);
            start.Environment["GRADLE_USER_HOME"] = UserHome;
            foreach (var (name, value) in variables)
                start.Environment[name] = value;

            using var run = Process.Start(start)!;
            var output = run.StandardOutput.ReadToEndAsync();
            var errors = run.StandardError.ReadToEndAsync();
            if (!run.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                run.Kill(entireProcessTree: true);
                throw new TimeoutException($"Gradle {string.Join(' ', arguments)} did not end in five minutes.");
            }

            return (run.ExitCode, output.Result + errors.Result);
        }

        /// <summary>
        /// A shell wrapper, as the targets run gradlew, that adds a line to <paramref name="record"/> and runs this Gradle
        /// offline, with no daemon, in the tests' user home, and with the test run's JDK.
        /// </summary>
        internal string Wrapper(string record)
        {
            static string Quoted(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
            return $"""
                #!/bin/sh
                echo run >> {Quoted(record)}
                {(Java is null ? "unset JAVA_HOME" : $"export JAVA_HOME={Quoted(Java)}")}
                export GRADLE_USER_HOME={Quoted(UserHome)}
                exec {Quoted(Launcher!)} --offline --no-daemon "$@"

                """.ReplaceLineEndings("\n");
        }

        public void Dispose()
        {
            if (Launcher is null)
                return;
            try
            {
                Directory.Delete(UserHome, recursive: true);
            }
            catch (IOException)
            {
                // A Gradle that was still ending holds a file. The folder is the system's temporary one.
            }
        }
    }
}
