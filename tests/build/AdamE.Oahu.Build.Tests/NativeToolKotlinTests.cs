using AdamE.Oahu.Build.Tests.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool as it ships, with its own registry, <see cref="NativeEmitters.All"/>, and the Kotlin emitter in it: a run
/// that gives <c>--kotlin-out</c> and <c>--kotlin-package</c> writes, checks and refuses as the pipeline says, with the
/// emitter's real files. The pipeline's own tests run with fake emitters; these hold the registered one to the same
/// steps, and to the Compose module's checked-in screens folder, which holds the emitter's whole output for two
/// contracts, their screen providers with it.
/// </summary>
public sealed class NativeToolKotlinTests : IDisposable
{
    // The contracts of the Compose module's oahu-screens folder, as an app writes them in C#.
    private const string Screens = """
        using AdamE.Oahu;

        namespace Conformance;

        [OahuContract]
        public interface IWelcome
        {
            IOahuState<string> Greeting { get; }

            void Wave();
        }

        [OahuContract]
        public interface IContext
        {
            IOahuState<int> Shown { get; }
        }
        """;

    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-kotlin-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("Conformance.Contracts", [Screens]).ImplementationPath;

    private string Out => Path.Combine(_directory.FullName, "Out");

    private static string CheckedIn =>
        Path.Combine(KotlinConformanceSourcesTests.Root, "src", "android", "oahu-compose", "src", "oahu-screens", "kotlin");

    private (int Exit, string Output, string Error) Run(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(args, _directory.FullName, output, error, NativeEmitters.All, cancellationToken);
        return (exit, output.ToString(), error.ToString());
    }

    private (int Exit, string Output, string Error) Run(params string[] args) => Run(TestContext.Current.CancellationToken, args);

    private (int Exit, string Output, string Error) Write(params string[] more) =>
        Run(["--assembly", Assembly, "--kotlin-out", "Out", "--kotlin-package", "conformance.screens", .. more]);

    // Every file under the folder, by its path from the folder, with its bytes.
    private static SortedDictionary<string, string> Files(string folder) =>
        new(
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(folder, path).Replace('\\', '/'), File.ReadAllText),
            StringComparer.Ordinal);

    // The files of the checked-in folder that the tool writes, by path, with their bytes: those its marker lists, the
    // marker and the folder's .gitattributes. A file Git ignores there, such as Finder's .DS_Store, is not the tool's.
    // A run's own output is compared whole, so a file a run writes and the checked-in folder lacks still fails.
    private static SortedDictionary<string, string> Generated(string folder) =>
        new(
            File.ReadAllLines(Path.Combine(folder, OwnedFolder.Marker))
                .Where(line => line.StartsWith("file ", StringComparison.Ordinal))
                .Select(line => line["file ".Length..])
                .Append(OwnedFolder.Marker)
                .Append(".gitattributes")
                .ToDictionary(path => path, path => File.ReadAllText(Path.Combine(folder, path))),
            StringComparer.Ordinal);

    [Fact]
    public void The_registry_has_the_Kotlin_emitter()
    {
        Assert.IsType<Build.Emitters.Kotlin.KotlinEmitter>(NativeEmitters.All[NativeLanguage.Kotlin.Name]());
    }

    // The contracts compiled from C# record the signatures the conformance sources test emits from, and the tool writes
    // from them the folder the Compose module compiles, byte for byte, marker and all.
    [Fact]
    public void A_run_writes_the_conformance_module_s_checked_in_folder()
    {
        var read = StampReader.Read(Assembly);
        Assert.Equal(
            [("Conformance.IContext", KotlinConformanceSourcesTests.Context), ("Conformance.IWelcome", KotlinConformanceSourcesTests.Welcome)],
            read.Contracts.Select(contract => (contract.FullName, contract.Signature)).Order());

        var (exit, output, error) = Write();

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        Assert.Equal($"kotlin: 4 written, 0 deleted, 0 unchanged in {Out}\n", output);
        Assert.Equal(Generated(CheckedIn), Files(Out));
    }

    // A second run of the same contracts writes nothing, and leaves every file as it was; a check of the folder then is
    // exit 0.
    [Fact]
    public void A_second_run_changes_nothing_and_a_check_of_it_passes()
    {
        Write();
        var written = NativePipelineTests.Snapshot(Out);

        var again = Write();
        var check = Write("--check");

        Assert.Equal((0, $"kotlin: 0 written, 0 deleted, 4 unchanged in {Out}\n", ""), again);
        Assert.Equal(written, NativePipelineTests.Snapshot(Out));
        Assert.Equal(0, check.Exit);
        Assert.Equal("", check.Error);
    }

    // A file changed by hand, and a file a run no longer plans, which the folder's marker names as written by the tool:
    // a check reports each and is exit 1; a run writes the one back and deletes the other.
    [Fact]
    public void A_check_reports_a_changed_file_and_a_stale_one_and_a_run_repairs_both()
    {
        Write();
        var welcome = Path.Combine(Out, "conformance", "screens", "Welcome.kt");
        File.AppendAllText(welcome, "// changed\n");
        var fewer = _stamps.Build("Fewer.Contracts", [Screens.Replace("[OahuContract]\npublic interface IContext", "public interface IContext", StringComparison.Ordinal)]).ImplementationPath;

        var check = Run("--assembly", fewer, "--kotlin-out", "Out", "--kotlin-package", "conformance.screens", "--check");
        var repair = Run("--assembly", fewer, "--kotlin-out", "Out", "--kotlin-package", "conformance.screens");

        Assert.Equal(1, check.Exit);
        Assert.Equal("", check.Error);
        Assert.Contains("Welcome.kt", check.Output, StringComparison.Ordinal);
        Assert.Contains("Context.kt", check.Output, StringComparison.Ordinal);
        Assert.Contains("ContextScreenProvider.kt", check.Output, StringComparison.Ordinal);
        Assert.Equal((0, $"kotlin: 1 written, 2 deleted, 1 unchanged in {Out}\n", ""), repair);
        Assert.False(File.Exists(Path.Combine(Out, "conformance", "screens", "Context.kt")));
        Assert.False(File.Exists(Path.Combine(Out, "com", "adamessenmacher", "oahu", "screens", "ContextScreenProvider.kt")));
        Assert.Equal(File.ReadAllText(Path.Combine(CheckedIn, "conformance", "screens", "Welcome.kt")), File.ReadAllText(welcome));
    }

    // The tool has both emitters: a run that also asks for Swift writes both folders, a line for each.
    [Fact]
    public void A_run_that_also_asks_for_Swift_writes_both_folders()
    {
        var swift = Path.Combine(_directory.FullName, "Swift");

        var (exit, output, error) = Write("--swift-out", "Swift", "--swift-module", "App");

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        var lines = output.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Single(lines, line => line.StartsWith("kotlin: ", StringComparison.Ordinal) && line.EndsWith($" in {Out}", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith("swift: ", StringComparison.Ordinal) && line.EndsWith($" in {swift}", StringComparison.Ordinal));
        Assert.Equal(Generated(CheckedIn), Files(Out));
        Assert.True(File.Exists(Path.Combine(swift, ".oahu-generated")));
    }

    // A Kotlin folder that is another language's owned folder, by its marker, is OAHU204, and is left as it is.
    [Fact]
    public void A_folder_another_language_owns_is_OAHU204()
    {
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, ".oahu-generated"), "oahu-generated 2\ntool AdamE.Oahu.Build\nlanguage swift\n");
        var before = NativePipelineTests.Snapshot(Out);

        var (exit, output, error) = Write();

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.StartsWith("oahu-native : error OAHU204: ", error, StringComparison.Ordinal);
        Assert.Equal(before, NativePipelineTests.Snapshot(Out));
    }

    // A cancelled run is one diagnostic, and the Kotlin folder is not made.
    [Fact]
    public void A_cancelled_Kotlin_run_is_OAHU214_and_writes_nothing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var (exit, output, error) = Run(cancellation.Token, "--assembly", Assembly, "--kotlin-out", "Out", "--kotlin-package", "conformance.screens");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Equal("oahu-native : error OAHU214: The run was cancelled. A folder it had begun to write is made current by the next run.\n", error);
        Assert.False(Directory.Exists(Out));
    }

    // A package the Kotlin emitter refuses is its option's error, and nothing is written.
    [Fact]
    public void A_package_the_emitter_refuses_is_OAHU205_and_writes_nothing()
    {
        var (exit, output, error) = Run("--assembly", Assembly, "--kotlin-out", "Out", "--kotlin-package", "kotlin.app");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.StartsWith("oahu-native : error OAHU205: [kotlin] the option package cannot be \"kotlin.app\": ", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
    }
}
