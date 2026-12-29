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

    [Theory]
    [InlineData("IOahuState<string> Count { get; }", "App", "OAHU501")]
    [InlineData("IOahuState<int?> Count { get; }", "App", "OAHU501")]
    [InlineData("IOahuEditable<int> Count { get; }", "App", "OAHU501")]
    [InlineData("void Add(int amount);", "App", "OAHU501")]
    [InlineData("System.Threading.Tasks.Task Save();", "App", "OAHU501")]
    [InlineData("void DeleteLater();", "App", "OAHU230")]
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
