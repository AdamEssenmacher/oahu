using AdamE.Oahu.Build.Tests.Emitters.Kotlin;
using AdamE.Oahu.Build.Tests.Emitters.TypeScript;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool as it ships, with its own registry, <see cref="NativeEmitters.All"/>, and the TypeScript emitter in it: a
/// run that gives <c>--typescript-out</c> writes, checks and refuses as the pipeline says, with the emitter's real
/// files, and is held to a checked-in folder of the conformance package <c>tests/web/emitter-conformance</c>, which
/// compiles and runs it. The pipeline's own tests run with fake emitters.
/// </summary>
public sealed class NativeToolTypeScriptTests : IDisposable
{
    // The contracts of the conformance package's models folder, as an app writes them in C#.
    private const string Models = """
        using AdamE.Oahu;

        namespace Conformance;

        [OahuContract]
        public interface IPromise
        {
            IOahuEditable<string> Title { get; }

            System.Threading.Tasks.Task Save();

            System.Threading.Tasks.Task Rename(string title);
        }

        [OahuContract]
        public interface IOahuScreenProvider
        {
            IOahuState<int> Count { get; }

            void Add(int by);
        }

        [OahuContract]
        public interface IOahuScreen
        {
            IOahuEvents<OahuUnit> Pinged { get; }
        }
        """;

    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-typescript-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("Conformance.Contracts", [Models]).ImplementationPath;

    private string Out => Path.Combine(_directory.FullName, "Out");

    private static string CheckedIn =>
        Path.Combine(KotlinConformanceSourcesTests.Root, "tests", "web", "emitter-conformance", "generated", "models");

    private (int Exit, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(args, _directory.FullName, output, error, NativeEmitters.All, TestContext.Current.CancellationToken);
        return (exit, output.ToString(), error.ToString());
    }

    private (int Exit, string Output, string Error) Write(params string[] more) =>
        Run(["--assembly", Assembly, "--typescript-out", "Out", .. more]);

    // Every file under the folder, by its path from the folder, with its bytes.
    private static SortedDictionary<string, string> Files(string folder) =>
        new(
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(folder, path).Replace('\\', '/'), File.ReadAllText),
            StringComparer.Ordinal);

    // The files of the checked-in folder that the tool writes, by path, with their bytes: those its marker lists, the
    // marker and the folder's .gitattributes. A file Git ignores there is not the tool's.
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
    public void The_registry_has_the_TypeScript_emitter()
    {
        Assert.IsType<Build.Emitters.TypeScript.TypeScriptEmitter>(NativeEmitters.All[NativeLanguage.TypeScript.Name]());
    }

    // The contracts compiled from C# record the signatures the conformance sources test emits from, and the tool writes
    // from them, with no option but the folder, the folder the conformance package compiles, byte for byte, marker and all.
    [Fact]
    public void A_run_writes_the_conformance_package_s_checked_in_folder()
    {
        var read = StampReader.Read(Assembly);
        Assert.Equal(
            TypeScriptConformanceSourcesTests.Models.Order(),
            read.Contracts.Select(contract => (contract.FullName, contract.Signature)).Order());

        var (exit, output, error) = Write();

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        Assert.Equal($"typescript: 4 written, 0 deleted, 0 unchanged in {Out}\n", output);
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

        Assert.Equal((0, $"typescript: 0 written, 0 deleted, 4 unchanged in {Out}\n", ""), again);
        Assert.Equal(written, NativePipelineTests.Snapshot(Out));
        Assert.Equal(0, check.Exit);
        Assert.Equal("", check.Error);
    }

    // A file changed by hand: a check reports it and is exit 1, and a run writes it back.
    [Fact]
    public void A_check_reports_a_changed_file_and_a_run_repairs_it()
    {
        Write();
        var model = Path.Combine(Out, "Promise.ts");
        File.AppendAllText(model, "// changed\n");

        var check = Write("--check");
        var repair = Write();

        Assert.Equal(1, check.Exit);
        Assert.Contains("Promise.ts", check.Output, StringComparison.Ordinal);
        Assert.Equal((0, $"typescript: 1 written, 0 deleted, 3 unchanged in {Out}\n", ""), repair);
        Assert.Equal(File.ReadAllText(Path.Combine(CheckedIn, "Promise.ts")), File.ReadAllText(model));
    }

    // The runtime's module is the run's to name: every file imports the runtime from it, and nothing else differs.
    [Fact]
    public void A_run_that_names_the_runtime_s_module_imports_it_in_every_file()
    {
        var (exit, _, error) = Write("--typescript-runtime=@example/oahu-runtime");

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        var expected = Generated(CheckedIn)
            .ToDictionary(file => file.Key, file => file.Value.Replace("\"@oahu/runtime\"", "\"@example/oahu-runtime\"", StringComparison.Ordinal));
        Assert.Equal(new SortedDictionary<string, string>(expected, StringComparer.Ordinal), Files(Out));
        Assert.All(
            Files(Out).Where(file => file.Key.EndsWith(".ts", StringComparison.Ordinal)),
            file => Assert.Contains("from \"@example/oahu-runtime\";", file.Value, StringComparison.Ordinal));
    }

    // A module that is a path, which would be another file from each folder that imports it, fails the run before it
    // writes anything.
    [Fact]
    public void A_runtime_module_that_is_a_path_fails_the_run_and_writes_nothing()
    {
        var (exit, output, error) = Write("--typescript-runtime", "./runtime");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Contains("OAHU600", error, StringComparison.Ordinal);
        Assert.Contains("./runtime", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
    }

    // The tool has every emitter: a run that also asks for Swift writes both folders, a line for each.
    [Fact]
    public void A_run_that_also_asks_for_Swift_writes_both_folders()
    {
        var (exit, output, error) = Write("--swift-out", "Swift", "--swift-module", "ConformanceModels");

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("swift: ", lines[0], StringComparison.Ordinal);
        Assert.Equal($"typescript: 4 written, 0 deleted, 0 unchanged in {Out}", lines[1]);
        Assert.Equal(Generated(CheckedIn), Files(Out));
    }
}
