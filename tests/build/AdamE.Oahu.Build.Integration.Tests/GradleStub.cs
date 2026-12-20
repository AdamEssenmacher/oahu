using System.IO.Compression;

namespace AdamE.Oahu.Build.Integration.Tests;

/// <summary>
/// A Gradle build that stands in for the app's: a settings script, and a wrapper for each system that runs no Gradle.
/// Each run of the wrapper adds what it was given to <see cref="Runs"/>: its arguments, the folder it ran in, and the
/// environment variables the targets set. It makes each change that <c>stub-edit</c> lists, as one made while Gradle
/// runs: <c>append</c>, <c>delete</c> or <c>mkdir</c> and a path. Then it hands back the AAR and POM as the init script's task does, into the work folder's
/// <c>staged</c> folder, and writes the report of the run, <c>report/current.txt</c>, as the init script's task does:
/// a copy of <c>stub-report</c>, which by default names the build at the root alone, and which <see cref="Report"/>
/// replaces, or none when it holds <c>none</c>. A <c>stub-mode</c> file changes what it does: <c>fail</c> prints
/// <c>stub-output.txt</c> and exits with 1, and <c>nothing</c> exits with 0 and hands back nothing. Those files, the
/// record and what it hands back are in a folder of the stub's own, outside the root and the app's project folder: no
/// input of the build, and no file whose AAR the Android SDK would add to the app.
/// </summary>
internal sealed class GradleStub
{
    // The sh wrapper, run as /bin/sh gradlew. printf and the variables' plain expansion print each value as it is.
    private const string Shell = """
        #!/bin/sh
        here=$(cd "$(dirname "$0")/DATA" && pwd)
        {
            echo 'run'
            for argument in "$@"; do printf 'arg: %s\n' "$argument"; done
            printf 'cwd: %s\n' "$(pwd)"
            for name in OAHU_GRADLE_ROOT OAHU_GRADLE_WORK OAHU_GRADLE_MODULE OAHU_GRADLE_MODULE_FOLDER OAHU_GRADLE_VARIANT OAHU_GRADLE_ARTIFACT JAVA_HOME ANDROID_HOME; do
                eval "value=\${$name-}"
                printf 'env: %s=%s\n' "$name" "$value"
            done
        } >> "$here/gradle-runs.txt"
        mode=$(cat "$here/stub-mode" 2>/dev/null)
        if [ "$mode" = fail ]; then
            cat "$here/stub-output.txt" 2>/dev/null
            exit 1
        fi
        if [ -f "$here/stub-edit" ]; then
            while IFS= read -r line; do
                path=${line#* }
                case ${line%% *} in
                    append) printf 'edited while Gradle ran\n' >> "$path" ;;
                    delete) rm -f "$path" ;;
                    mkdir) mkdir -p "$path" ;;
                esac
            done < "$here/stub-edit"
        fi
        [ "$mode" = nothing ] && exit 0
        mkdir -p "$OAHU_GRADLE_WORK/staged" && cp "$here/stub.aar" "$OAHU_GRADLE_WORK/staged/module.aar" && cp "$here/stub.pom" "$OAHU_GRADLE_WORK/staged/module.pom" || exit 2
        if [ "$(cat "$here/stub-report")" != none ]; then
            mkdir -p "$OAHU_GRADLE_WORK/report" && cp "$here/stub-report" "$OAHU_GRADLE_WORK/report/current.txt"
        fi
        """;

    // The cmd wrapper. Delayed expansion prints a value with & or ' as it is, and set prints each variable so; the
    // code page 65001 writes the record in UTF-8, as the tests read it, and not in the console's OEM code page. cmd
    // splits an argument at an =, which the targets quote so that it reaches the wrapper whole, as Gradle's own wrapper
    // passes them on.
    private const string Batch = """
        @echo off
        chcp 65001 >nul
        setlocal EnableDelayedExpansion
        set "here=%~dp0DATA\"
        >>"%here%gradle-runs.txt" echo run
        :arguments
        if "%~1"=="" goto done
        set "argument=%~1"
        >>"%here%gradle-runs.txt" echo arg: !argument!
        shift
        goto arguments
        :done
        >>"%here%gradle-runs.txt" echo cwd: !cd!
        for %%n in (OAHU_GRADLE_ROOT OAHU_GRADLE_WORK OAHU_GRADLE_MODULE OAHU_GRADLE_MODULE_FOLDER OAHU_GRADLE_VARIANT OAHU_GRADLE_ARTIFACT JAVA_HOME ANDROID_HOME) do >>"%here%gradle-runs.txt" echo env: %%n=!%%n!
        set "mode="
        if exist "%here%stub-mode" set /p mode=<"%here%stub-mode"
        if "!mode!"=="fail" (
            if exist "%here%stub-output.txt" type "%here%stub-output.txt"
            exit /b 1
        )
        if exist "%here%stub-edit" for /f "usebackq tokens=1,* delims= " %%a in ("%here%stub-edit") do (
            if "%%a"=="append" >>"%%b" echo edited while Gradle ran
            if "%%a"=="delete" del /f /q "%%b" 2>nul
            if "%%a"=="mkdir" mkdir "%%b" 2>nul
        )
        if "!mode!"=="nothing" exit /b 0
        mkdir "!OAHU_GRADLE_WORK!staged" 2>nul
        copy /y "%here%stub.aar" "!OAHU_GRADLE_WORK!staged\module.aar" >nul || exit /b 2
        copy /y "%here%stub.pom" "!OAHU_GRADLE_WORK!staged\module.pom" >nul || exit /b 2
        set "report="
        set /p report=<"%here%stub-report"
        if "!report!"=="none" exit /b 0
        mkdir "!OAHU_GRADLE_WORK!report" 2>nul
        copy /y /b "%here%stub-report" "!OAHU_GRADLE_WORK!report\current.txt" >nul || exit /b 2
        exit /b 0
        """;

    /// <summary>A POM of no dependencies, as the stub hands back.</summary>
    internal const string Pom = """
        <project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion>
        <groupId>oahu.gradle.module</groupId><artifactId>Screens</artifactId><version>0</version><packaging>aar</packaging></project>
        """;

    /// <summary>Writes the build at <paramref name="root"/>, which needs to exist, with the stub's files in <paramref name="data"/>.</summary>
    internal GradleStub(string root, string data)
    {
        Data = data;
        Directory.CreateDirectory(Data);
        var relative = Path.GetRelativePath(root, data);
        File.WriteAllText(Path.Combine(root, "settings.gradle.kts"), "include(\":Screens\")\n");
        File.WriteAllText(Path.Combine(root, "gradlew"), Shell.Replace("DATA", relative.Replace('\\', '/'), StringComparison.Ordinal).ReplaceLineEndings("\n") + "\n");
        File.WriteAllText(Path.Combine(root, "gradlew.bat"), Batch.Replace("DATA", relative.Replace('/', '\\'), StringComparison.Ordinal).ReplaceLineEndings("\r\n") + "\r\n");
        File.WriteAllText(Path.Combine(Data, "stub.pom"), Pom);
        WriteAar(Path.Combine(Data, "stub.aar"), "com.example.screens");
        Root = root;
        Report();
    }

    /// <summary>The build's root, as Gradle reports it: with no separator at its end.</summary>
    private string Root { get; }

    /// <summary>
    /// The report each later run writes, as the init script writes it: its lines after the header and the user home, each
    /// a line's tab-separated fields; by default the build at the root alone. <c>none</c> alone writes no report.
    /// </summary>
    internal void Report(params string[][] lines)
    {
        var path = Path.Combine(Data, "stub-report");
        if (lines is [["none"]])
        {
            File.WriteAllText(path, "none");
            return;
        }

        string[][] all = [["oahu-gradle-report", "1"], ["user-home", "stub"], .. lines.Length == 0 ? new[] { new[] { "build", Root } } : lines];
        File.WriteAllText(path, string.Concat(all.Select(line => string.Join('\t', line) + "\n")));
    }

    /// <summary>The report each later run writes, as text, written as it is.</summary>
    internal void ReportText(string text) => File.WriteAllText(Path.Combine(Data, "stub-report"), text);

    /// <summary>
    /// Makes each later run make the changes given while it runs, each <c>append</c>, <c>delete</c> or <c>mkdir</c>, a
    /// space and a path; or, with none, none.
    /// </summary>
    internal void EditWhileRunning(params string[] changes)
    {
        var path = Path.Combine(Data, "stub-edit");
        if (changes.Length == 0)
            File.Delete(path);
        else
            File.WriteAllText(path, string.Concat(changes.Select(change => change + "\n")));
    }

    // The stub's own files.
    private string Data { get; }

    /// <summary>Each run of the wrapper, the lines it recorded, in order.</summary>
    internal IReadOnlyList<string[]> Runs
    {
        get
        {
            var path = Path.Combine(Data, "gradle-runs.txt");
            if (!File.Exists(path))
                return [];
            var runs = new List<List<string>>();
            foreach (var line in File.ReadAllLines(path))
            {
                if (line == "run")
                    runs.Add([]);
                else
                    runs[^1].Add(line);
            }

            return [.. runs.Select(run => run.ToArray())];
        }
    }

    /// <summary>The value of one variable or the folder in the last run, as the wrapper saw it.</summary>
    internal string Last(string name) =>
        Runs[^1].Single(line => line.StartsWith($"{name}: ", StringComparison.Ordinal) || line.StartsWith($"env: {name}=", StringComparison.Ordinal))
            .Split(name == "cwd" ? ": " : "=", 2)[1];

    /// <summary>The arguments of the last run, in order.</summary>
    internal string[] LastArguments => [.. Runs[^1].Where(line => line.StartsWith("arg: ", StringComparison.Ordinal)).Select(line => line[5..])];

    /// <summary>Makes the next runs fail and print <paramref name="output"/>, hand back nothing, or succeed.</summary>
    internal void Mode(string? mode, string output = "")
    {
        var path = Path.Combine(Data, "stub-mode");
        if (mode is null)
        {
            File.Delete(path);
            return;
        }

        File.WriteAllText(path, mode);
        File.WriteAllText(Path.Combine(Data, "stub-output.txt"), output);
    }

    /// <summary>An AAR the Android SDK packages: a manifest and an empty classes jar.</summary>
    internal static void WriteAar(string path, string package)
    {
        using var classes = new MemoryStream();
        using (var jar = new ZipArchive(classes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(jar.CreateEntry("META-INF/MANIFEST.MF").Open());
            writer.Write("Manifest-Version: 1.0\n");
        }

        using var aar = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(aar.CreateEntry("AndroidManifest.xml").Open()))
            writer.Write($"""<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="{package}" />""");
        using var entry = aar.CreateEntry("classes.jar").Open();
        classes.Position = 0;
        classes.CopyTo(entry);
    }
}
