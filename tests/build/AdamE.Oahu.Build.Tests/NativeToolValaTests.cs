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
        Assert.Contains("void add () { send (0); }", source, StringComparison.Ordinal);
        Assert.Contains("void clear () { send (1); }", source, StringComparison.Ordinal);
        Assert.Equal((0, ""), Generate(assembly, "App.Tally", "--check"));
        Assert.Equal(1, Generate(assembly, "App.Other", "--check").Exit);
        Assert.Equal(source, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("IOahuState<string> Count { get; }", "App", "OAHU551")]
    [InlineData("IOahuState<int?> Count { get; }", "App", "OAHU551")]
    [InlineData("IOahuEditable<int> Count { get; }", "App", "OAHU551")]
    [InlineData("void Add(int amount);", "App", "OAHU551")]
    [InlineData("System.Threading.Tasks.Task Save();", "App", "OAHU551")]
    [InlineData("void Notify();", "App", "OAHU230")]
    [InlineData("void RequestClose();", "App", "OAHU230")]
    [InlineData("IOahuState<int> Count { get; } void GetCount();", "App", "OAHU231")]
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
