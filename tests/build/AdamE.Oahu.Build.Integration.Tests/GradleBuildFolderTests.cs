using System.Diagnostics;
using System.Text.RegularExpressions;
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

    // The lines of the init script's that name a project, which each start so.
    private static string[] Said(string output, string project) =>
        [.. output.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith($"oahu: The Gradle project {project} ", StringComparison.Ordinal))];

    private string Moved(string project, string chosen, string work) =>
        $"oahu: The Gradle project {project} set its build folder to {chosen}; the .NET build builds it in {work}. " +
        "A value its script read from the folder before then is still the old one.";

    private string Kept(string project, string chosen, string work) =>
        $"oahu: The Gradle project {project} set its build folder to {chosen} and can no longer change it, so the .NET build " +
        $"builds it there and not in {work}.";

    // The script sets the folder after the init script did, and the init script sets its own again once the script ran:
    // the jar is in the work folder, nothing is in the project's, and the project is named once with both folders.
    [Fact]
    public void A_folder_that_a_projects_script_sets_gives_way_to_the_work_folders_and_is_named_once()
    {
        Other("""layout.buildDirectory.set(file("out"))""");

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
        Assert.Equal([Moved(":other", InRoot("other/out"), InWork("build/projects/other"))], Said(output, ":other"));
        Assert.Empty(Said(output, ":module"));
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
        Assert.Equal([Moved(":", InRoot("out"), InWork("build/root"))], Said(output, ":"));
        Assert.Equal([Moved(":other", InRoot("other/out"), InWork("build/projects/other"))], Said(output, ":other"));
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

    // A value the script read before the folder was set again is the script's folder still: the documented escape, which
    // the line in Gradle's output explains.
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
        Assert.Single(Said(output, ":other"));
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
    // The folder was the work folder's when the init script's hook ran, so no line names the project.
    [Fact]
    public void A_folder_set_in_the_projects_own_afterEvaluate_wins()
    {
        Other("""afterEvaluate { layout.buildDirectory.set(file("out")) }""");

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InRoot("other/out/libs/other.jar")), output);
        Assert.False(Directory.Exists(InWork("build/projects/other")));
        Assert.Empty(Said(output, ":other"));
    }

    // Reading the folder to name it neither finalizes a property marked to finalize on its first read, which the init
    // script then sets, nor fails on a folder with no value, which it replaces.
    [Theory]
    [InlineData("""
        layout.buildDirectory.finalizeValueOnRead()
        layout.buildDirectory.set(file("out"))
        """, "other/out")]
    [InlineData("""
        layout.buildDirectory.set(providers.environmentVariable("OAHU_TEST_NOT_SET").map { layout.projectDirectory.dir(it) })
        """, null)]
    public void The_folder_is_read_without_finalizing_it_or_failing_on_no_value(string lines, string? chosen)
    {
        Other(lines);

        var output = Succeeded(":other:jar");

        Assert.True(File.Exists(InWork("build/projects/other/libs/other.jar")), output);
        Assert.False(Directory.Exists(InRoot("other/out")));
        Assert.Equal([Moved(":other", chosen is null ? "no folder" : InRoot(chosen), InWork("build/projects/other"))], Said(output, ":other"));
    }

    // A property that can no longer change keeps the project's folder: the run goes on as without the init script's hook,
    // and the line says why the project builds there.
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
        Assert.Equal([Kept(":other", InRoot("other/out"), InWork("build/projects/other"))], Said(output, ":other"));
    }

    // buildSrc and an included build run the init script as builds of their own, and their projects' folders are the
    // work folder's as the main build's are, named by their path in the build tree.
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
        Assert.Equal([Moved(":buildSrc", InRoot("buildSrc/out"), InWork("build/projects/buildSrc"))], Said(output, ":buildSrc"));
        Assert.Equal([Moved(":lib:core", InRoot("lib/core/out"), InWork("build/projects/lib/core"))], Said(output, ":lib:core"));
    }

    // A .NET build of an app whose module sets its build folder inside its own folder, which is an input of the Gradle
    // run: the AAR is built in the work folder, nothing is written among the inputs, and a second build runs no Gradle.
    // The module's stand-in for the Android plugin has the tasks and configuration the hand-back needs. The wrapper runs
    // the real Gradle and records each run.
    [Fact]
    public void An_apps_module_that_sets_its_folder_inside_itself_builds_in_the_work_folder_and_a_second_build_runs_no_Gradle()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test's wrapper is a shell script.");
        using var app = new AppBuild(
            folder: "oahu-gradle-folder-app-",
            appItems: """<OahuGradleModule Include="Android/Screens" Package="com.example.screens" />""");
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
        // As the Android plugin does, the stand-in reads the folder in an afterEvaluate hook that it registers as it is
        // applied, before the line that sets the folder: so the work folder's must be set again before that hook.
        File.WriteAllText(Path.Combine(module, "build.gradle.kts"), """
            buildscript { dependencies { classpath(files("../fake-android")) } }
            apply(plugin = "com.android.library")
            configurations.create("debugRuntimeClasspath")
            tasks.register("compileDebugKotlin")
            afterEvaluate {
                val aar = layout.buildDirectory.get().dir("outputs/aar")
                tasks.register<Zip>("bundleDebugAar") {
                    from("aar")
                    archiveFileName.set("Screens-debug.aar")
                    destinationDirectory.set(aar)
                }
            }
            layout.buildDirectory.set(file("out"))
            """);
        app.Build("-t:Restore").Succeeded();
        var work = Path.Combine(app.Root, "App", "obj", "Debug", AppBuild.Framework, "oahu", "gradle");
        BuildRun Build() => app.MSBuild(
            "-t:OahuBuildGradleModule", "-p:TargetPlatformIdentifier=android", "-p:SupportedOSPlatformVersion=28",
            $"-p:OahuAndroidMavenRepository={repository}", "-p:OahuAndroidVersion=1.2.3", $"-p:AndroidSdkDirectory={app.Root}",
            "-clp:NoSummary");
        int Runs() => File.Exists(record) ? File.ReadAllLines(record).Length : 0;

        var first = Build();
        var log = Path.Combine(work, "gradle.log");
        Assert.True(first.ExitCode == 0, first.Output + (File.Exists(log) ? File.ReadAllText(log) : ""));
        Assert.Equal(1, Runs());
        Assert.True(File.Exists(Path.Combine(work, "build", "projects", "Screens", "outputs", "aar", "Screens-debug.aar")));
        Assert.True(File.Exists(Path.Combine(work, "module.aar")));
        Assert.False(Directory.Exists(Path.Combine(module, "out")));
        Assert.Matches(new Regex(@"^oahu: The Gradle project :Screens set its build folder to .*out; ", RegexOptions.Multiline), File.ReadAllText(log));

        Build().Succeeded();
        Assert.Equal(1, Runs());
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
