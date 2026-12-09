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
/// A type that another source generator writes. No generator sees what another writes, so Oahu's generator cannot find
/// the type, and the contract gets no exporter. The compiler finds it, so none of its errors gives the cause: the
/// generator's own error does, OAHU900, which names the type and both causes. A command-line build prints it, as
/// NoExporterBuildTests shows.
/// </summary>
public sealed class OtherGeneratorTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private const string Contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Detail> Value { get; } }";

    private const string Detail = "namespace App;\npublic sealed record Detail(int N);";

    /// <summary>What the generator's error says of a type it could not find, after the opening that names the exporter.</summary>
    internal const string Unfound =
        " The contract uses Detail, which could not be read while the source generators ran. If the compiler reports an " +
        "error on it, that error gives the cause. If not, another source generator may write it, or a using directive or " +
        "alias it is named through, and Oahu's generator does not see what another writes: declare it in source, in a " +
        "referenced assembly, or in that generator's post-initialization output; or, for a using directive or alias, write " +
        "its full name or put the directive in source.";

    [Fact]
    public async Task A_type_another_generator_writes_is_OAHU900_on_the_contract_naming_the_type()
    {
        var run = await Run([Contract], new Writes(Detail));

        Assert.Equal(["Detail.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        var error = Assert.Single(run.Generator);
        Assert.Equal(NoExporter.Id, error.Id);
        Assert.Equal("IScreen", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal(
            "No exporter is generated for contract App.IScreen, so the type ScreenExporter does not exist, and that is the " +
            "cause of each compiler error that names it, such as CS0246." + Unfound,
            error.GetMessage(CultureInfo.InvariantCulture));
    }

    // Another generator may write only the using directive a type in source is named through: the generator cannot find
    // the type either, the error says so, and naming the type in full gives the contract its exporter.
    [Theory]
    [InlineData("Detail", false)]
    [InlineData("ModelTypes.Detail", true)]
    public async Task A_using_directive_another_generator_writes_is_OAHU900_and_the_full_name_gets_the_exporter(string named, bool exported)
    {
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<" + named + "> Value { get; } }";
        var run = await Run([contract, "namespace ModelTypes;\npublic sealed record Detail(int N);"], new Writes("global using ModelTypes;"));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        if (exported)
        {
            Assert.Equal(["Detail.g.cs", "ScreenExporter.g.cs"], run.Files);
            Assert.Empty(run.Generator);
        }
        else
        {
            Assert.Equal(["Detail.g.cs"], run.Files);
            Assert.EndsWith(Unfound, Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    // A constructor the project declares is not read, so one that takes a type another generator writes, whatever its
    // arity, leaves the exporter to be written: the compilation the generated call is built in has the type.
    [Theory]
    [InlineData("public Holder(Report report, int n) : this(n) { }")]
    [InlineData("public Holder(Report report) : this(0) { }")]
    public async Task A_constructor_that_takes_a_type_another_generator_writes_gets_the_exporter(string overload)
    {
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { void Save(Holder value); }\n" +
            "public sealed record Holder(int N)\n{\n    " + overload + "\n}";
        var run = await Run([contract], new Writes("namespace App;\npublic sealed record Report(int Id);"));

        Assert.Equal(["Detail.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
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

    // The generator cannot tell a type nothing declares from one another generator writes: both are unknown to it. So
    // the compiler's error is beside its own, which gives both causes.
    [Fact]
    public async Task A_type_nothing_declares_is_the_compilers_error_and_OAHU900()
    {
        var run = await Run([Contract.Replace("Detail", "Detial")]);

        Assert.Empty(run.Files);
        Assert.Equal(["CS0246"], run.Compiler);
        Assert.Empty(run.Analyzer);
        var error = Assert.Single(run.Generator);
        Assert.EndsWith(Unfound.Replace("Detail", "Detial"), error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A failure of the generator is its own error, which says so.
    [Fact]
    public async Task A_contract_the_generator_fails_on_has_its_error_for_the_failure()
    {
        var failing = new ExporterGenerator((_, _, _) => throw new InvalidOperationException("Broken."), ExporterEmitter.Emit);
        var run = await Run([Contract], failing, new Writes(Detail));

        Assert.Equal(["Detail.g.cs"], run.Files);
        var error = Assert.Single(run.Generator);
        Assert.Contains("Broken.", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("could not be read", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // A clash of names is quoted in the generator's error, beside what it could not find.
    [Fact]
    public async Task A_contract_whose_name_clashes_has_the_clash_and_the_type_in_its_error()
    {
        var run = await Run([Contract, Usings + "namespace Other;\n[OahuContract] public interface IScreen { void Go(); }"], new Writes(Detail));

        Assert.Equal(["Detail.g.cs"], run.Files);
        Assert.Equal([NoExporter.Id, NoExporter.Id], run.Generator.Select(error => error.Id));
        Assert.Single(run.Generator, error => error.GetMessage(CultureInfo.InvariantCulture).EndsWith(Unfound, StringComparison.Ordinal));
        Assert.Equal([ContractRules.NativeNames, ContractRules.NativeNames], run.Analyzer.Select(error => error.Id));
    }

    // A clash that only the compilation with the other generator's type has is a cause of its own, which the analyzer
    // reports: the generator could not see the type whose name is another contract's.
    [Fact]
    public async Task A_clash_with_the_type_another_generator_writes_is_the_analyzers_beside_OAHU900()
    {
        var run = await Run([Contract, Usings + "namespace App;\n[OahuContract] public interface IDetail { void Go(); }"], new Writes(Detail));

        Assert.Equal(["Detail.g.cs", "DetailExporter.g.cs"], run.Files);
        Assert.Equal([NoExporter.Id], run.Generator.Select(error => error.Id));
        Assert.Equal([ContractRules.NativeNames], run.Analyzer.Select(error => error.Id));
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
            generator,
            [.. output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error)
                .Select(error => error.Id).Distinct().Order(StringComparer.Ordinal)],
            await output.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
    }

    private sealed record Ran(string[] Files, ImmutableArray<Diagnostic> Generator, string[] Compiler, ImmutableArray<Diagnostic> Analyzer);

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
