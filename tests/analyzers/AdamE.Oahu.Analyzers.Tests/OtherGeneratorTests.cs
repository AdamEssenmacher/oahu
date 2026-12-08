// The generators here stand for another package's, beside Oahu's in a build: a test assembly is not shipped to a
// compiler, so the rules for one that is do not apply.
#pragma warning disable RS1036, RS1041

using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A type that another source generator writes. No generator sees what another writes, so Oahu's generator finds the
/// type unknown and leaves the cause to the compiler's errors, which give none: the compiler finds the type. The
/// generator marks such a contract, and the analyzer, which reads the compilation with every generator's files,
/// reports OAHU046 for a marked contract it reads with no problem.
/// </summary>
public sealed class OtherGeneratorTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private const string Contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Detail> Value { get; } }";

    private const string Detail = "namespace App;\npublic sealed record Detail(int N);";

    [Fact]
    public async Task A_type_another_generator_writes_is_OAHU046_on_the_contract_with_the_mark_and_no_exporter()
    {
        var run = await Run([Contract], new Writes(Detail));

        Assert.Equal(["Detail.g.cs", "ScreenExporter.unread.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(Unread.Id, error.Id);
        Assert.Equal("IScreen", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.StartsWith(
            "Contract App.IScreen has no exporter: Oahu's generator could not find a type the contract uses, and the compilation has it",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("// Oahu's generator wrote no ScreenExporter for contract App.IScreen:", run.Mark, StringComparison.Ordinal);
    }

    // Every generator sees what another writes at its initialization.
    [Fact]
    public async Task A_type_another_generator_writes_at_its_initialization_gets_the_exporter()
    {
        var run = await Run([Contract], new Writes(Detail, initialization: true));

        Assert.Equal(["Detail.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // The compiler cannot find a type that nothing declares, and its error gives the cause: the contract has the mark,
    // and no model, so no OAHU046.
    [Fact]
    public async Task A_type_nothing_declares_has_the_mark_and_only_the_compilers_error()
    {
        var run = await Run([Contract.Replace("Detail", "Detial")]);

        Assert.Equal(["ScreenExporter.unread.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Equal(["CS0246"], run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // A failure of the generator is its own error, OAHU900, and leaves no mark.
    [Fact]
    public async Task A_contract_the_generator_fails_on_has_its_error_and_no_mark()
    {
        var failing = new ExporterGenerator((_, _, _) => throw new InvalidOperationException("Broken."), ExporterEmitter.Emit);
        var run = await Run([Contract], failing, new Writes(Detail));

        Assert.Equal(["Detail.g.cs"], run.Files);
        Assert.Equal([NoExporter.Id], run.Generator.Select(error => error.Id));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // A clash of names is quoted in the generator's error, and leaves no mark.
    [Fact]
    public async Task A_contract_whose_name_clashes_has_its_error_and_no_mark()
    {
        var run = await Run([Contract, Usings + "namespace Other;\n[OahuContract] public interface IScreen { void Go(); }"], new Writes(Detail));

        Assert.Equal(["Detail.g.cs"], run.Files);
        Assert.Equal([NoExporter.Id, NoExporter.Id], run.Generator.Select(error => error.Id));
        Assert.Equal([ContractRules.NativeNames, ContractRules.NativeNames], run.Analyzer.Select(error => error.Id));
    }

    // A clash that only the compilation with the other generator's type has is a cause of its own, beside OAHU046:
    // the generator could not see the type whose name is another contract's.
    [Fact]
    public async Task A_clash_with_the_type_another_generator_writes_is_reported_beside_OAHU046()
    {
        var run = await Run([Contract, Usings + "namespace App;\n[OahuContract] public interface IDetail { void Go(); }"], new Writes(Detail));

        Assert.Equal(["Detail.g.cs", "DetailExporter.g.cs", "ScreenExporter.unread.g.cs"], run.Files);
        Assert.Equal([ContractRules.NativeNames, Unread.Id], run.Analyzer.Select(error => error.Id).Order(StringComparer.Ordinal));
    }

    // Without Oahu's generator there is no mark, and a contract the analyzer reads with no problem has no error, as in
    // every analyzer run without generators. A file of the mark's name that the generator did not write is no mark.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_the_generators_mark_the_analyzer_reports_nothing(bool fileOfTheMarksName)
    {
        var compilation = GeneratorCompilations.Create(Contract, Detail);
        if (fileOfTheMarksName)
        {
            compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                "// Not the generator's.", path: Path.Combine(typeof(ExporterGenerator).Namespace!, "ScreenExporter.unread.g.cs"),
                cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Empty(await Analyzed(compilation));
    }

    private static async Task<Ran> Run(string[] sources, params IIncrementalGenerator[] others) =>
        await Run(sources, new ExporterGenerator(), others);

    private static async Task<Ran> Run(string[] sources, ExporterGenerator oahu, params IIncrementalGenerator[] others)
    {
        var input = GeneratorCompilations.Create(sources);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [oahu.AsSourceGenerator(), .. others.Select(other => other.AsSourceGenerator())],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var generator, TestContext.Current.CancellationToken);
        var files = driver.GetRunResult().Results.SelectMany(result => result.GeneratedSources).ToArray();
        return new Ran(
            [.. files.Select(file => file.HintName).Order(StringComparer.Ordinal)],
            files.SingleOrDefault(file => file.HintName.EndsWith(".unread.g.cs", StringComparison.Ordinal)).SourceText?.ToString() ?? "",
            generator,
            [.. output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error)
                .Select(error => error.Id).Distinct().Order(StringComparer.Ordinal)],
            await Analyzed(output));
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyzed(Compilation compilation) =>
        await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    private sealed record Ran(string[] Files, string Mark, ImmutableArray<Diagnostic> Generator, string[] Compiler, ImmutableArray<Diagnostic> Analyzer);

    // Another package's generator, which writes the source given in its ordinary output, or at its initialization.
    private sealed class Writes(string source, bool initialization = false) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            if (initialization)
                context.RegisterPostInitializationOutput(output => output.AddSource("Detail.g.cs", source));
            else
                context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource("Detail.g.cs", source));
        }
    }
}
