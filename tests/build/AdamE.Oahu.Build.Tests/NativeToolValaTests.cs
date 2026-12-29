using System.Text.Json.Nodes;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

public sealed class NativeToolValaTests : IDisposable
{
    private readonly StampReaderTests _stamps = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-vala-tool-");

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

    private (int Exit, string Error) Generate(string assembly, string ns, params string[] more)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = NativeTool.Run(["--assembly", assembly, "--vala-namespace", ns, "--vala-out", Output, .. more],
            _directory.FullName, output, error, NativeEmitters.All, TestContext.Current.CancellationToken);
        return (exit, error.ToString());
    }

    [Fact]
    public void Writes_the_registered_contract_hash_and_all_states_and_commands_then_checks_the_output()
    {
        var assembly = Contract("IOahuState<int> Count { get; } IOahuState<int> TotalCount { get; } void Add(); void Clear();");
        var model = Assert.Single(ContractSet.Read([assembly], TestContext.Current.CancellationToken).Contracts).Stamp.Model;
        Assert.Equal((0, ""), Generate(assembly, "App.Tally"));
        var path = Path.Combine(Output, "TallyViewModel.vala");
        var source = File.ReadAllText(path);
        Assert.Contains($"CONTRACT_HASH = 0x{model.Hash:x16}ULL", source, StringComparison.Ordinal);
        Assert.Contains("namespace App.Tally", source, StringComparison.Ordinal);
        Assert.Contains("public int count { get; private set; }", source, StringComparison.Ordinal);
        Assert.Contains("public int total_count { get; private set; }", source, StringComparison.Ordinal);
        Assert.Contains("observe (1);", source, StringComparison.Ordinal);
        Assert.Contains("send (0);", source, StringComparison.Ordinal);
        Assert.Contains("send (1);", source, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App.Tally", "--check"));
        Assert.Equal(1, Generate(assembly, "App.Other", "--check").Exit);
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Fact]
    public void Keeps_completion_state_and_a_command_named_like_a_private_setter()
    {
        var assembly = Contract("IOahuState<bool> Completed { get; } IOahuState<int> End { get; } void SetEnd(int value);");
        Assert.Equal((0, ""), Generate(assembly, "App"));
        var source = File.ReadAllText(Path.Combine(Output, "TallyViewModel.vala"));
        Assert.Contains("public bool completed { get; private set; }", source, StringComparison.Ordinal);
        Assert.Contains("public void call_set_end (int arg)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Generates_streams_and_members_in_declaration_order()
    {
        var assembly = Contract("""
            IOahuState<int?> Limit { get; }
            IOahuEditable<string> Title { get; }
            IOahuEvents<OahuUnit> Pings { get; }
            System.Threading.Tasks.Task Save(int value);
            """);
        Assert.Equal((0, ""), Generate(assembly, "App"));
        var source = File.ReadAllText(Path.Combine(Output, "TallyViewModel.vala"));
        Assert.Contains("OahuGtk.Box<int?>? limit", source, StringComparison.Ordinal);
        Assert.Contains("void edit_title (string arg)", source, StringComparison.Ordinal);
        Assert.Contains("send (0, w.data)", source, StringComparison.Ordinal);
        Assert.Contains("observe (2, false)", source, StringComparison.Ordinal);
        Assert.Contains("int64 save_awaited (int arg)", source, StringComparison.Ordinal);
        Assert.Contains("send_awaited (1, w.data)", source, StringComparison.Ordinal);
    }

    private string Capture(string assembly, params (string Id, string Name, string Title)[] fixtures)
    {
        var stamp = Assert.Single(ContractSet.Read([assembly], TestContext.Current.CancellationToken).Contracts).Stamp;
        var previews = fixtures.Select(fixture => new JsonObject
        {
            ["id"] = fixture.Id,
            ["name"] = fixture.Name,
            ["title"] = fixture.Title,
            ["source"] = "App.TallyPreviews." + fixture.Name,
            ["contract"] = new JsonObject
            {
                ["name"] = stamp.FullName,
                ["assembly"] = stamp.Assembly,
                ["hash"] = ContractSignature.HashText(stamp.Model.Hash),
            },
            ["streams"] = new JsonArray(PreviewCapturesTests.Stream(0, "Ug==")),
        });
        var path = Path.Combine(_directory.FullName, "capture.json");
        File.WriteAllText(path, PreviewCapturesTests.Capture([.. previews]));
        return path;
    }

    [Fact]
    public void Only_the_catalog_contains_the_fixtures_and_a_run_without_captures_removes_it()
    {
        var assembly = Contract("void Clear(); IOahuEditable<int> Count { get; } IOahuEvents<OahuUnit> Pings { get; }");
        var capture = Capture(assembly, ("b", "SecondCase", "Café ☕"), ("a", "FirstCase", "One \"quote\"\n\\two"));
        Assert.Equal((0, ""), Generate(assembly, "App", "--previews", capture));
        var model = Path.Combine(Output, "TallyViewModel.vala");
        var live = File.ReadAllText(model);
        Assert.DoesNotContain("Ug==", live, StringComparison.Ordinal);
        var path = Path.Combine(Output, "previews", "TallyViewModelPreviews.vala");
        var catalog = File.ReadAllText(path);
        Assert.Contains("return { first_case (), second_case () };", catalog, StringComparison.Ordinal);
        Assert.Contains("Café ☕", catalog, StringComparison.Ordinal);
        Assert.Contains("One \\\"quote\\\"\\n\\\\two", catalog, StringComparison.Ordinal);
        Assert.Contains("edit (1, 0);", catalog, StringComparison.Ordinal);
        Assert.Contains("Ug==", catalog, StringComparison.Ordinal);
        Assert.DoesNotContain("replay (1,", catalog, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App", "--previews", capture, "--check"));
        Assert.Equal(1, Generate(assembly, "App", "--check").Exit);
        Assert.True(File.Exists(path));
        Assert.Equal((0, ""), Generate(assembly, "App"));
        Assert.False(File.Exists(path));
        Assert.Equal(live, File.ReadAllText(model));
    }

    [Theory]
    [InlineData("Entries", "Title", "OAHU230")]
    [InlineData("AnotherCase", "Title", "OAHU231")]
    [InlineData("Sample", "Embedded\0NUL", "OAHU551")]
    public void Refuses_invalid_catalogs_before_writing_files(string name, string title, string diagnostic)
    {
        var assembly = Contract("IOahuState<int> Count { get; }");
        var capture = Capture(assembly, ("first", name, title), ("second", "Another_Case", "Other"));
        var result = Generate(assembly, "App", "--previews", capture);
        Assert.Equal(2, result.Exit);
        Assert.Contains(diagnostic, result.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Output));
    }

    [Theory]
    [InlineData("void Notify();", "App", "OAHU230")]
    [InlineData("void RequestClose();", "App", "OAHU230")]
    [InlineData("IOahuState<int> Count { get; } void GetCount();", "App", "OAHU231")]
    [InlineData("void CallCompleted();", "App", "OAHU230")]
    [InlineData("IOahuState<int> End { get; } void SetEnd(int value); void CallSetEnd();", "App", "OAHU231")]
    [InlineData("void CancelCall();", "App", "OAHU230")]
    [InlineData("void Save(int value); void EncodeSave();", "App", "OAHU231")]
    [InlineData("IOahuEditable<int> Count { get; } void EditCount();", "App", "OAHU231")]
    [InlineData("System.Threading.Tasks.Task Load(); void LoadAwaited();", "App", "OAHU231")]
    [InlineData("void Add();", "App..Bad", "OAHU550")]
    [InlineData("void Add();", "App.Bad-Name", "OAHU550")]
    public void A_refused_run_names_the_problem_and_writes_nothing(string body, string ns, string diagnostic)
    {
        var (exit, error) = Generate(Contract(body), ns);
        Assert.Equal(2, exit);
        Assert.Contains(diagnostic, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Output));
    }
}
