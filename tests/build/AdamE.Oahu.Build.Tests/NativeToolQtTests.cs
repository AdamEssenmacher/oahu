using System.Text.Json.Nodes;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

public sealed class NativeToolQtTests : IDisposable
{
    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-qt-tool-");

    public void Dispose()
    {
        _stamps.Dispose();
        _directory.Delete(recursive: true);
    }

    private string Contract(string body) => _stamps.Build("App.Contracts", [$$"""
        using AdamE.Oahu;
        namespace App;
        [OahuContract]
        public interface ITallyViewModel
        {
            {{body}}
        }
        """]).ImplementationPath;

    private string Output => Path.Combine(_directory.FullName, "Generated");

    private (int Exit, string Error) Generate(string assembly, string module, params string[] more)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(["--assembly", assembly, "--qt-module", module, "--qt-out", Output, .. more],
            _directory.FullName, output, error, NativeEmitters.All, TestContext.Current.CancellationToken);
        return (exit, error.ToString());
    }

    [Fact]
    public void Writes_the_registered_contract_hash_and_all_states_and_commands_then_checks_the_output()
    {
        var assembly = Contract("IOahuState<int> Count { get; } IOahuState<int> Total { get; } void Add(); void Clear();");
        var model = Assert.Single(ContractSet.Read([assembly], TestContext.Current.CancellationToken).Contracts).Stamp.Model;
        Assert.Equal((0, ""), Generate(assembly, "App.Tally"));
        var path = Path.Combine(Output, "TallyViewModel.h");
        var header = File.ReadAllText(path);
        Assert.Contains($"contractHash = 0x{model.Hash:x16}ULL", header, StringComparison.Ordinal);
        Assert.Contains("moduleUri = \"App.Tally\"", header, StringComparison.Ordinal);
        Assert.Contains("Q_PROPERTY(int count READ count NOTIFY countChanged FINAL)", header, StringComparison.Ordinal);
        Assert.Contains("Q_PROPERTY(int total READ total NOTIFY totalChanged FINAL)", header, StringComparison.Ordinal);
        Assert.Contains("observe(1);", header, StringComparison.Ordinal);
        Assert.Contains("Q_INVOKABLE void add() { run(0); }", header, StringComparison.Ordinal);
        Assert.Contains("Q_INVOKABLE void clear() { run(1); }", header, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App.Tally", "--check"));
        Assert.Equal(1, Generate(assembly, "App.Other", "--check").Exit);
        Assert.Equal(header, File.ReadAllText(path));
    }

    [Fact]
    public void Generates_nullable_values_edits_events_and_both_forms_of_task_calls()
    {
        var assembly = Contract("""
            IOahuState<int?> Count { get; }
            IOahuEditable<string> Title { get; }
            IOahuEvents<long> Changes { get; }
            IOahuEvents<OahuUnit> Pings { get; }
            IOahuEvents<string> Finished { get; }
            void Add(int amount);
            System.Threading.Tasks.Task Save(long id, System.Threading.CancellationToken token);
            """);
        Assert.Equal((0, ""), Generate(assembly, "App.Screens"));
        var header = File.ReadAllText(Path.Combine(Output, "TallyViewModel.h"));
        Assert.Contains("Q_PROPERTY(QVariant count READ count NOTIFY countChanged FINAL)", header, StringComparison.Ordinal);
        Assert.Contains("void editTitle(QString value) { run(0, u\"string\", value); }", header, StringComparison.Ordinal);
        Assert.Contains("Q_SIGNAL void changes(QString value);", header, StringComparison.Ordinal);
        Assert.Contains("Q_SIGNAL void pings();", header, StringComparison.Ordinal);
        Assert.Contains("Q_SIGNAL void finished(QString value);", header, StringComparison.Ordinal);
        Assert.Contains("void oahuCallCompleted(const QString &id) override", header, StringComparison.Ordinal);
        Assert.Contains("Q_INVOKABLE void collectPings()", header, StringComparison.Ordinal);
        Assert.Contains("void add(int value) { run(1, u\"int\", value); }", header, StringComparison.Ordinal);
        Assert.Contains("void save(QString value) { run(2, u\"long\", value); }", header, StringComparison.Ordinal);
        Assert.Contains("QString awaitSave(QString value) { return runAwaited(2, u\"long\", value); }", header, StringComparison.Ordinal);
        Assert.Contains("void cancelCall(QString id)", header, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App.Screens", "--check"));
    }

    [Fact]
    public void A_completed_state_keeps_its_name_beside_async_calls()
    {
        var assembly = Contract("IOahuState<bool> Completed { get; } System.Threading.Tasks.Task Save();");
        Assert.Equal((0, ""), Generate(assembly, "App.Screens"));
        var header = File.ReadAllText(Path.Combine(Output, "TallyViewModel.h"));
        Assert.Contains("Q_PROPERTY(bool completed READ completed NOTIFY completedChanged FINAL)", header, StringComparison.Ordinal);
        Assert.Contains("Q_SIGNAL void callCompleted(QString id);", header, StringComparison.Ordinal);
        Assert.Contains("Q_EMIT callCompleted(id);", header, StringComparison.Ordinal);
    }

    private string Capture(string assembly, params (string Id, string Name)[] entries)
    {
        var set = ContractSet.Read([assembly], TestContext.Current.CancellationToken);
        var contract = Assert.Single(set.Contracts).Stamp;
        var path = Path.Combine(_directory.FullName, "previews.json");
        File.WriteAllText(path, PreviewCapturesTests.Capture([.. entries.Select(entry => new JsonObject
        {
            ["id"] = entry.Id,
            ["name"] = entry.Name,
            ["title"] = "A\"\n\0B\\🎨",
            ["source"] = "App.Fixtures." + entry.Name,
            ["contract"] = new JsonObject
            {
                ["name"] = contract.FullName,
                ["assembly"] = contract.Assembly,
                ["hash"] = PreviewCapturesTests.Hash(set),
            },
            ["streams"] = new JsonArray(PreviewCapturesTests.Stream(1, "Bg==")),
        })]));
        return path;
    }

    [Fact]
    public void Captured_catalogs_are_ordered_checked_and_removed_without_changing_the_live_header()
    {
        var assembly = Contract("void Add(); void Clear(); IOahuEvents<int> Hits { get; } IOahuEditable<int> Count { get; }");
        var capture = Capture(assembly, ("z", "Last"), ("a", "First"));
        var path = Path.Combine(Output, "TallyViewModelPreviews.h");
        var live = Path.Combine(Output, "TallyViewModel.h");
        Assert.Equal((0, ""), Generate(assembly, "App.Tally"));
        var original = File.ReadAllText(live);
        Assert.False(File.Exists(path));
        Assert.Equal((0, ""), Generate(assembly, "App.Tally", "--previews", capture));
        Assert.Equal(original, File.ReadAllText(live));
        var catalog = File.ReadAllText(path);
        Assert.Contains("#ifdef OAHU_QT_PREVIEWS", catalog, StringComparison.Ordinal);
        Assert.Contains("QStringLiteral(\"a\")", catalog, StringComparison.Ordinal);
        Assert.Contains("A\\x0022\\x000a\\x0000\"\"B\\x005c\\xd83c\\xdfa8", catalog, StringComparison.Ordinal);
        Assert.Contains("\"Bg==\"", catalog, StringComparison.Ordinal);
        Assert.Contains("{{2, 1}}", catalog, StringComparison.Ordinal);
        Assert.Contains("&first,\n            &last,", catalog, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App.Tally", "--previews", capture, "--check"));
        File.AppendAllText(path, "// stale\n");
        Assert.Equal(1, Generate(assembly, "App.Tally", "--previews", capture, "--check").Exit);
        Assert.Equal((0, ""), Generate(assembly, "App.Tally"));
        Assert.False(File.Exists(path));
        Assert.Equal(original, File.ReadAllText(live));
    }

    [Theory]
    [InlineData("Entries", "Other", "OAHU230")]
    [InlineData("Class", "Other", "OAHU230")]
    [InlineData("HTTPServer", "HttpServer", "OAHU231")]
    public void Catalog_case_errors_name_the_fixture_and_write_nothing(string name, string other, string id)
    {
        var assembly = Contract("IOahuEvents<int> Hits { get; } IOahuEditable<int> Count { get; }");
        var (exit, error) = Generate(assembly, "App.Screens", "--previews", Capture(assembly, ("a", name), ("b", other)));
        Assert.Equal(2, exit);
        Assert.Contains(id, error, StringComparison.Ordinal);
        Assert.Contains("App.Fixtures." + name, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("IOahuEditable<int> Count { get; } void EditCount();", "App", "OAHU231")]
    [InlineData("IOahuEvents<int> Hits { get; } void CollectHits();", "App", "OAHU231")]
    [InlineData("System.Threading.Tasks.Task Save(); void AwaitSave();", "App", "OAHU231")]
    [InlineData("System.Threading.Tasks.Task Save(); void Completed(); void CallCompleted();", "App", "OAHU231")]
    [InlineData("void DeleteLater();", "App", "OAHU230")]
    [InlineData("void Detaching();", "App", "OAHU230")]
    [InlineData("void OahuCallCompleted();", "App", "OAHU230")]
    [InlineData("IOahuState<int> Value_0 { get; }", "App", "OAHU230")]
    [InlineData("void Signals();", "App", "OAHU230")]
    [InlineData("IOahuState<int> Count { get; } void CountChanged();", "App", "OAHU231")]
    [InlineData("void Add();", "App..Bad", "OAHU500")]
    [InlineData("void Add();", "App.Bad-Name", "OAHU500")]
    public void A_refused_run_names_the_problem_and_writes_nothing(string body, string module, string diagnostic)
    {
        var (exit, error) = Generate(Contract(body), module);
        Assert.Equal(2, exit);
        Assert.Contains(diagnostic, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Output));
    }
}
