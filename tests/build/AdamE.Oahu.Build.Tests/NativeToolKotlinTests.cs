using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Build.Tests.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The tool as it ships, with its own registry, <see cref="NativeEmitters.All"/>, and the Kotlin emitter in it: a run
/// that gives <c>--kotlin-out</c> and <c>--kotlin-package</c> writes, checks and refuses as the pipeline says, with the
/// emitter's real files. The pipeline's own tests run with fake emitters; these hold the registered one to the same
/// steps, and to the checked-in sources: the JVM conformance module's, which hold the value types and models and set
/// the screen providers aside, and the Compose module's screens folder, which holds the providers too.
/// </summary>
public sealed class NativeToolKotlinTests : IDisposable
{
    // The contracts of the conformance module's oahu-nested folder, as an app writes them in C#.
    private const string Nested = """
        using AdamE.Oahu;

        namespace Conformance;

        [OahuContract]
        public interface IPreview
        {
            IOahuState<Shown> Shown { get; }
        }

        public sealed record Shown(int Size);

        [OahuContract]
        public interface ICompanion
        {
            IOahuEditable<string> Title { get; }
        }

        [OahuContract]
        public interface IOahuConnection
        {
            IOahuState<int> Value { get; }

            void Handler(int handler);
        }
        """;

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

        public enum SaveStatus { Editing, Saving, Saved, Refused }

        [OahuContract]
        public interface IEditor
        {
            IOahuState<SaveStatus> Status { get; }

            System.Threading.Tasks.Task Save();

            System.Threading.Tasks.Task Load(System.Threading.CancellationToken cancellation);
        }
        """;

    // The folder of the screen providers under a Kotlin output folder, which the JVM module's folders set aside.
    private const string Providers = "com/adamessenmacher/oahu/screens/";

    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-kotlin-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Assembly => field ??= _stamps.Build("Conformance.Contracts", [Nested]).ImplementationPath;

    private string Out => Path.Combine(_directory.FullName, "Out");

    private static string CheckedIn =>
        Path.Combine(KotlinConformanceSourcesTests.Root, "src", "android", "oahu-emitter-vectors", "src", "oahu-nested", "kotlin");

    private static string ScreensCheckedIn =>
        Path.Combine(KotlinConformanceSourcesTests.Root, "src", "android", "oahu-compose", "src", "oahu-screens", "kotlin");

    // The provider of each contract of Nested, by its path from the output folder.
    private static readonly string[] NestedProviders = [$"{Providers}CompanionScreenProvider.kt", $"{Providers}OahuConnectionScreenProvider.kt", $"{Providers}PreviewScreenProvider.kt"];

    private (int Exit, string Output, string Error) Run(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(args, _directory.FullName, output, error, NativeEmitters.All, cancellationToken);
        return (exit, output.ToString(), error.ToString());
    }

    private (int Exit, string Output, string Error) Run(params string[] args) => Run(TestContext.Current.CancellationToken, args);

    private (int Exit, string Output, string Error) Write(params string[] more) =>
        Run(["--assembly", Assembly, "--kotlin-out", "Out", "--kotlin-package", "conformance.nested", .. more]);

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

    // A run's files without its screen providers, as the JVM module's folder holds them: each other file with its bytes,
    // and the marker without the providers' lines, which must be the lines of the providers given, and no others.
    private static SortedDictionary<string, string> WithoutProviders(SortedDictionary<string, string> files, IEnumerable<string> providers)
    {
        var marker = files[OwnedFolder.Marker].Split('\n');
        Assert.Equal(
            providers.Select(path => $"file {path}").Order(StringComparer.Ordinal),
            marker.Where(line => line.StartsWith($"file {Providers}", StringComparison.Ordinal)));
        var rest = new SortedDictionary<string, string>(files.Where(file => !file.Key.StartsWith(Providers, StringComparison.Ordinal)).ToDictionary(), StringComparer.Ordinal)
        {
            [OwnedFolder.Marker] = string.Join('\n', marker.Where(line => !line.StartsWith($"file {Providers}", StringComparison.Ordinal))),
        };
        return rest;
    }

    [Fact]
    public void The_registry_has_the_Kotlin_emitter()
    {
        Assert.IsType<Build.Emitters.Kotlin.KotlinEmitter>(NativeEmitters.All[NativeLanguage.Kotlin.Name]());
    }

    // The contracts compiled from C# record the signatures the conformance sources test emits from, and the tool writes
    // from them the folder the JVM module compiles, byte for byte, marker and all, and beside it the screen provider of
    // each contract, which that folder sets aside.
    [Fact]
    public void A_run_writes_the_conformance_module_s_checked_in_folder()
    {
        var read = StampReader.Read(Assembly);
        Assert.Equal(
            [("Conformance.ICompanion", KotlinConformanceSourcesTests.Companion), ("Conformance.IOahuConnection", KotlinConformanceSourcesTests.Connection), ("Conformance.IPreview", KotlinConformanceSourcesTests.Preview)],
            read.Contracts.Select(contract => (contract.FullName, contract.Signature)).Order());

        var (exit, output, error) = Write();

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        Assert.Equal($"kotlin: 7 written, 0 deleted, 0 unchanged in {Out}\n", output);
        var files = Files(Out);
        Assert.Equal(NestedProviders, files.Keys.Where(path => path.StartsWith(Providers, StringComparison.Ordinal)));
        Assert.Equal(Generated(CheckedIn), WithoutProviders(files, NestedProviders));
    }

    // The tool writes the Compose module's screens folder whole, its screen providers with their hashes and the marker
    // that lists them, byte for byte.
    [Fact]
    public void A_run_writes_the_Compose_module_s_checked_in_screens_folder()
    {
        var screens = _stamps.Build("Screens.Contracts", [Screens]).ImplementationPath;
        var read = StampReader.Read(screens);
        Assert.Equal(
            [("Conformance.IContext", KotlinConformanceSourcesTests.Context), ("Conformance.IEditor", KotlinConformanceSourcesTests.Editor), ("Conformance.IWelcome", KotlinConformanceSourcesTests.Welcome)],
            read.Contracts.Select(contract => (contract.FullName, contract.Signature)).Order());

        var (exit, output, error) = Run("--assembly", screens, "--kotlin-out", "Out", "--kotlin-package", "conformance.screens");

        Assert.Equal(0, exit);
        Assert.Equal("", error);
        Assert.Equal($"kotlin: 7 written, 0 deleted, 0 unchanged in {Out}\n", output);
        Assert.Equal(Generated(ScreensCheckedIn), Files(Out));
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

        Assert.Equal((0, $"kotlin: 0 written, 0 deleted, 7 unchanged in {Out}\n", ""), again);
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
        var preview = Path.Combine(Out, "conformance", "nested", "Preview.kt");
        File.AppendAllText(preview, "// changed\n");
        var fewer = _stamps.Build("Fewer.Contracts", [Nested.Replace("[OahuContract]\npublic interface ICompanion", "public interface ICompanion", StringComparison.Ordinal)]).ImplementationPath;

        var check = Run("--assembly", fewer, "--kotlin-out", "Out", "--kotlin-package", "conformance.nested", "--check");
        var repair = Run("--assembly", fewer, "--kotlin-out", "Out", "--kotlin-package", "conformance.nested");

        Assert.Equal(1, check.Exit);
        Assert.Equal("", check.Error);
        Assert.Contains("Preview.kt", check.Output, StringComparison.Ordinal);
        Assert.Contains("Companion.kt", check.Output, StringComparison.Ordinal);
        Assert.Contains("CompanionScreenProvider.kt", check.Output, StringComparison.Ordinal);
        Assert.Equal((0, $"kotlin: 1 written, 2 deleted, 4 unchanged in {Out}\n", ""), repair);
        Assert.False(File.Exists(Path.Combine(Out, "conformance", "nested", "Companion.kt")));
        Assert.False(File.Exists(Path.Combine(Out, "com", "adamessenmacher", "oahu", "screens", "CompanionScreenProvider.kt")));
        Assert.Equal(File.ReadAllText(Path.Combine(CheckedIn, "conformance", "nested", "Preview.kt")), File.ReadAllText(preview));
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
        Assert.Equal(Generated(CheckedIn), WithoutProviders(Files(Out), NestedProviders));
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

        var (exit, output, error) = Run(cancellation.Token, "--assembly", Assembly, "--kotlin-out", "Out", "--kotlin-package", "conformance.nested");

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

    private string PreviewsOut => Path.Combine(_directory.FullName, "Previews");

    // A capture of one preview of ICompanion, of the hash its assembly has, or of the one given.
    private string Capture(string? hash = null)
    {
        var set = ContractSet.Read([Assembly], TestContext.Current.CancellationToken);
        var companion = set.Contracts.Single(contract => contract.Stamp.FullName == "Conformance.ICompanion");
        var preview = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "companion-draft",
            ["title"] = "Draft",
            ["name"] = "Draft",
            ["source"] = "Conformance.CompanionPreviews.Draft",
            ["contract"] = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = "Conformance.ICompanion",
                ["assembly"] = companion.Stamp.Assembly,
                ["hash"] = hash ?? ContractSignature.HashText(companion.Stamp.Model.Hash),
            },
            ["streams"] = new System.Text.Json.Nodes.JsonArray(PreviewCapturesTests.Stream(0, "AA==")),
        };
        var path = Path.Combine(_directory.FullName, "previews.json");
        File.WriteAllText(path, PreviewCapturesTests.Capture(preview));
        return path;
    }

    // The catalogs are written to the previews folder, owned as kotlinpreviews, with a line of their own; a check covers
    // them; and a run whose previews are gone deletes the catalog it no longer plans.
    [Fact]
    public void Catalogs_are_written_checked_and_deleted_in_the_previews_folder()
    {
        var capture = Capture();
        var catalog = Path.Combine(PreviewsOut, "conformance", "nested", "CompanionPreviews.kt");

        var written = Write("--previews", capture, "--kotlin-previews-out", "Previews");
        var check = Write("--previews", capture, "--kotlin-previews-out", "Previews", "--check");
        File.AppendAllText(catalog, "// changed\n");
        var changed = Write("--previews", capture, "--kotlin-previews-out", "Previews", "--check");
        var gone = Write("--kotlin-previews-out", "Previews");

        Assert.Equal((0, $"kotlin: 7 written, 0 deleted, 0 unchanged in {Out}\nkotlinpreviews: 1 written, 0 deleted, 0 unchanged in {PreviewsOut}\n", ""), written);
        Assert.Contains("language kotlinpreviews\n", File.ReadAllText(Path.Combine(PreviewsOut, OwnedFolder.Marker)), StringComparison.Ordinal);
        Assert.Equal(0, check.Exit);
        Assert.Equal(1, changed.Exit);
        Assert.Contains("CompanionPreviews.kt", changed.Output, StringComparison.Ordinal);
        Assert.Equal((0, $"kotlin: 0 written, 0 deleted, 7 unchanged in {Out}\nkotlinpreviews: 0 written, 1 deleted, 0 unchanged in {PreviewsOut}\n", ""), gone);
        Assert.False(File.Exists(catalog));
    }

    // A stale capture is OAHU229, and neither folder is written.
    [Fact]
    public void A_stale_capture_is_OAHU229_and_writes_nothing()
    {
        var (exit, output, error) = Write("--previews", Capture("0000000000000000"), "--kotlin-previews-out", "Previews");

        Assert.Equal(2, exit);
        Assert.Equal("", output);
        Assert.Contains("error OAHU229: ", error, StringComparison.Ordinal);
        Assert.Contains("is stale: it was captured from another version of contract Conformance.ICompanion", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
        Assert.False(Directory.Exists(PreviewsOut));
    }

    // The previews folder is one more owned folder: it may not be the Kotlin output's own.
    [Fact]
    public void A_previews_folder_that_is_the_kotlin_folder_is_refused()
    {
        var (exit, _, error) = Write("--kotlin-previews-out", "Out");

        Assert.Equal(2, exit);
        Assert.Contains("error OAHU2", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Out));
    }
}
