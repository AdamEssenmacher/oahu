// The generators here stand for another package's, beside Oahu's in a build: a test assembly is not shipped to a
// compiler, so the rules for one that is do not apply.
#pragma warning disable RS1036, RS1041

using System.Globalization;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A type or a namespace that takes a contract's exporter's full name, OAHU053. The exporter is a class that is not
/// partial, so any other declaration of its full name is the compiler's error beside it, whatever another generator adds,
/// and the generator writes no exporter there: the contract has the problem, and the generator's error quotes it. A
/// declaration that another generator writes in its ordinary output is one the generator does not see: the exporter is
/// written, the compiler reports CS0101, and the analyzer reports the problem.
/// </summary>
public sealed class ExporterNameTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private static string Contract(string member = "void Go();") =>
        Usings + $"namespace A {{ [OahuContract] public interface IScreen {{ {member} }} }}";

    // Each kind of type, and a namespace, that takes the name, with what the message calls it. The last four name a
    // value through it, as the contract's source binds the name, which is the project's own once no exporter is written.
    public static TheoryData<string, string, string> Takers => new()
    {
        { "namespace A { public sealed class ScreenExporter { } }", "void Go();", "class" },
        { "namespace A { public partial class ScreenExporter { } }", "void Go();", "class" },
        { "namespace A { public static class ScreenExporter { } }", "void Go();", "class" },
        { "namespace A { internal struct ScreenExporter { } }", "void Go();", "struct" },
        { "namespace A { public interface ScreenExporter { } }", "void Go();", "interface" },
        { "namespace A { public enum ScreenExporter { X } }", "void Go();", "enum" },
        { "namespace A { public delegate void ScreenExporter(); }", "void Go();", "delegate" },
        { "namespace A { public sealed record ScreenExporter(int X); }", "void Go();", "record" },
        { "namespace A.ScreenExporter { public sealed class Inner { } }", "void Go();", "namespace" },
        { "namespace A.ScreenExporter;\npublic sealed class Inner { }", "void Go();", "namespace" },
        { "namespace A { namespace ScreenExporter { } }", "void Go();", "namespace" },
        { "namespace A { public readonly record struct ScreenExporter(int X); }", "IOahuState<ScreenExporter> At { get; }", "record struct" },
        { "namespace A { public sealed record ScreenExporter(int X); }", "IOahuState<ScreenExporter> At { get; }", "record" },
        { "namespace A { public struct ScreenExporter { public sealed record Point(int X); } }", "IOahuState<ScreenExporter.Point> At { get; }", "struct" },
        { "namespace A.ScreenExporter { public sealed record Point(int X); }", "IOahuState<ScreenExporter.Point> At { get; }", "namespace" },
    };

    [Theory]
    [MemberData(nameof(Takers))]
    public async Task A_type_or_a_namespace_with_the_exporters_name_is_OAHU053_and_the_exporter_is_not_written(string taker, string member, string kind)
    {
        var run = await Run([Contract(member), taker]);

        Assert.Empty(run.Files);
        Assert.Empty(run.Compiler);
        var withheld = Assert.Single(run.Generator);
        Assert.Equal(NoExporter.Id, withheld.Id);
        Assert.StartsWith(
            $"No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's {kind} A.ScreenExporter: " +
            "code that names the exporter names that instead, and that is the cause of each compiler error there. The contract has " +
            "1 problem. Problem: OAHU053 on interface A.IScreen at Source0.cs(",
            withheld.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);

        // The analyzer reads the project as built, which has no exporter, and binds the name as the generator does: it
        // reports this problem alone, and no OAHU019 or OAHU046 of a value named through it.
        var reported = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.ExporterName, reported.Id);
        Assert.Equal(withheld.Location, reported.Location);
        var at = Assert.Single(reported.AdditionalLocations);
        Assert.Equal("Source1.cs", at.SourceTree!.FilePath);
        Assert.Equal("ScreenExporter", at.SourceTree.ToString().Substring(at.SourceSpan.Start, at.SourceSpan.Length).Split('.').Last());
        var line = at.GetLineSpan().StartLinePosition;
        Assert.Equal(
            $"Contract A.IScreen's exporter is A.ScreenExporter, and the project declares the {kind} A.ScreenExporter as well, at " +
            $"Source1.cs({line.Line + 1},{line.Character + 1}). The app constructs the exporter by that name, so the generator does " +
            $"not choose another: rename the {kind} or the interface.",
            reported.GetMessage(CultureInfo.InvariantCulture));
        Assert.EndsWith(reported.GetMessage(CultureInfo.InvariantCulture), withheld.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // What does not take the name: a type with type parameters, one nested in a type, a file-local one, one in another
    // namespace, and a type or a namespace of a referenced assembly, which the exporter hides.
    [Theory]
    [InlineData("namespace A { public sealed class ScreenExporter<T> { } }", "")]
    [InlineData("namespace A { public static class Outer { public sealed class ScreenExporter { } } }", "")]
    [InlineData("namespace A { file sealed class ScreenExporter { } }", "")]
    [InlineData("namespace B { public sealed class ScreenExporter { } }", "")]
    [InlineData("namespace A { public sealed class Other { } }", "namespace A { public sealed class ScreenExporter { } }")]
    [InlineData("namespace A { public sealed class Other { } }", "namespace A { internal sealed class ScreenExporter { } }")]
    [InlineData("namespace A { public sealed class Other { } }", "namespace A.ScreenExporter { public sealed class Inner { } }")]
    public async Task What_does_not_take_the_exporters_name_leaves_the_exporter_written(string source, string library)
    {
        var run = await Run([Contract(), source], library: library);

        Assert.Equal(["ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // A contract in the global namespace has its exporter there, and a type there takes its name.
    [Theory]
    [InlineData("public sealed class ScreenExporter { }", true)]
    [InlineData("namespace A { public sealed class ScreenExporter { } }", false)]
    public async Task A_contract_in_the_global_namespace_has_its_exporters_name_there(string source, bool taken)
    {
        var run = await Run([Usings + "[OahuContract] public interface IScreen { void Go(); }", source]);

        Assert.Empty(run.Compiler);
        if (taken)
        {
            Assert.Empty(run.Files);
            Assert.StartsWith(
                "No exporter is generated for contract IScreen, and its name, ScreenExporter, is the project's class ScreenExporter: ",
                Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
            Assert.StartsWith(
                "Contract IScreen's exporter is ScreenExporter, and the project declares the class ScreenExporter as well, at Source1.cs(1,21).",
                Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.ExporterName).GetMessage(CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(["ScreenExporter.g.cs"], run.Files);
            Assert.Empty(run.Generator);
            Assert.Empty(run.Analyzer);
        }
    }

    // A class and a namespace that both take the name are one problem, which names the first by its place, and shows
    // each of them.
    [Fact]
    public async Task Two_that_take_the_name_are_one_problem_that_shows_both()
    {
        var run = await Run([Contract(), "namespace A.ScreenExporter { }", "namespace A { public sealed class ScreenExporter { } }"]);

        Assert.Empty(run.Files);
        var reported = Assert.Single(run.Analyzer);
        Assert.Contains("declares the namespace A.ScreenExporter as well, at Source1.cs(1,13)", reported.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(["Source1.cs", "Source2.cs"], reported.AdditionalLocations.Select(location => location.SourceTree!.FilePath));

        // The generator's error names the same one first, in its opening and in the problem it quotes.
        var withheld = Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(
            "No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's namespace A.ScreenExporter: ",
            withheld,
            StringComparison.Ordinal);
        Assert.EndsWith(reported.GetMessage(CultureInfo.InvariantCulture), withheld, StringComparison.Ordinal);
    }

    // A class in source that looks like the exporter, as a generated file copied into the project, is not the exporter:
    // the generator's input never has the exporter it writes, so there the class takes the name, and the generator writes
    // no exporter beside it, which would be the compiler's CS0101.
    [Fact]
    public async Task A_class_in_source_that_looks_like_the_exporter_takes_the_name_for_the_generator()
    {
        const string LookAlike = """
            namespace A
            {
                [global::System.CodeDom.Compiler.GeneratedCodeAttribute("AdamE.Oahu", "1.0.0.0")]
                public sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter
                {
                    public ScreenExporter() : base(null!, 0) { }
                }
            }
            """;
        var run = await Run([Contract(), LookAlike]);

        // The class has errors of its own, as it implements no member of its base, but none of a name taken twice.
        Assert.Empty(run.Files);
        Assert.DoesNotContain("CS0101", run.Compiler);
        Assert.StartsWith(
            "No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's class A.ScreenExporter: ",
            Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);

        // The analyzer's compilation can have the exporter the generator wrote, and it takes a class that looks like one
        // for one, as it does to compare what the generator read: it reports nothing. The generator's error, which a
        // build prints, gives the cause.
        Assert.Empty(run.Analyzer);
    }

    // Another contract's interface that has the name takes it: the first contract has no exporter, and the second has
    // its own. Generator and analyzer read alike, and nothing is reported of the second.
    [Fact]
    public async Task A_contract_interface_with_another_contracts_exporters_name_takes_it()
    {
        var run = await Run([Contract(), Usings + "namespace A { [OahuContract] public interface ScreenExporter { void Go(); } }"]);

        Assert.Equal(["ScreenExporterExporter.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.StartsWith(
            "No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's interface A.ScreenExporter: ",
            Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // Two contracts whose exporters would have one name have one native name, which is OAHU043 alone.
    [Fact]
    public async Task Two_contracts_with_one_exporters_name_are_OAHU043_alone()
    {
        var run = await Run([Contract(), Usings + "namespace A { [OahuContract] public interface Screen { void Go(); } }"]);

        Assert.Empty(run.Files);
        Assert.All(run.Generator, error => Assert.Contains("Problem: OAHU043 ", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.Equal([ContractRules.NativeNames, ContractRules.NativeNames], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A declaration another generator writes at its initialization is one Oahu's generator sees.
    [Fact]
    public async Task A_declaration_another_generator_writes_at_its_initialization_takes_the_name()
    {
        var run = await Run([Contract()], new Writes("namespace A { public sealed class ScreenExporter { } }", initialization: true));

        Assert.Equal(["Other.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Contains("Problem: OAHU053 ", Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // One that another generator writes in its ordinary output is one Oahu's generator does not see: it writes the
    // exporter, and the compiler reports CS0101. The analyzer sees both, counts the exporter's own declaration out, and
    // reports the other's, on the contract.
    [Theory]
    [InlineData("namespace A { public sealed class ScreenExporter { } }", "class")]
    [InlineData("namespace A { public partial class ScreenExporter { } }", "class")]
    [InlineData("namespace A.ScreenExporter { public sealed class Inner { } }", "namespace")]
    public async Task A_declaration_another_generator_writes_in_its_ordinary_output_is_the_analyzers_alone(string declaration, string kind)
    {
        var run = await Run([Contract()], new Writes(declaration));

        Assert.Equal(["Other.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Contains(run.Compiler, id => id is "CS0101" or "CS0260");
        var reported = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.ExporterName, reported.Id);
        Assert.Equal("Source0.cs", reported.Location.SourceTree!.FilePath);
        var at = Assert.Single(reported.AdditionalLocations);
        Assert.EndsWith("Other.g.cs", at.SourceTree!.FilePath, StringComparison.Ordinal);
        Assert.Contains($"the project declares the {kind} A.ScreenExporter as well, at ", reported.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("Other.g.cs(", reported.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A value named through another generator's type of the name is a type the generator cannot read, the error for
    // that alone, and no file. The project as built has the type and no exporter, so the analyzer reports the name taken.
    [Fact]
    public async Task A_value_named_through_another_generators_type_of_the_name_is_a_type_the_generator_cannot_read()
    {
        var run = await Run([Contract("IOahuState<ScreenExporter> At { get; }")], new Writes("namespace A { public sealed record ScreenExporter(int X); }"));

        Assert.Equal(["Other.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        var withheld = Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("The contract uses ScreenExporter, which could not be read while the source generators ran.", withheld, StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // The generator reads the contract again when another file of the project changes, so a declaration added in
    // another file withholds the exporter, and taking it away writes it again.
    [Fact]
    public void A_declaration_added_in_another_file_withholds_the_exporter_and_taking_it_away_writes_it()
    {
        var first = Generated.Run(Contract());
        Assert.Equal(["ScreenExporter.g.cs"], first.Files.Select(file => file.HintName));

        var taker = CSharpSyntaxTree.ParseText(
            "namespace A { public sealed class ScreenExporter { } }", (CSharpParseOptions)first.Input.SyntaxTrees.First().Options,
            path: "Taker.cs", cancellationToken: TestContext.Current.CancellationToken);
        var second = Generated.Run(first.Input.AddSyntaxTrees(taker), first.Driver);
        Assert.Empty(second.Files);
        Assert.Contains("Problem: OAHU053 ", Assert.Single(second.Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(second.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var third = Generated.Run(second.Input.RemoveSyntaxTrees(taker), second.Driver);
        Assert.Equal(["ScreenExporter.g.cs"], third.Files.Select(file => file.HintName));
        Assert.Empty(third.Diagnostics);
    }

    // With no exporter, the app's code that names it names the project's own type, and the compiler's errors there are
    // about that type: the generator's error says so. OahuExporter.Create with the contract compiles, with nothing
    // reported, as for any contract with no exporter, and fails when it runs, as the contracts page says.
    [Theory]
    [InlineData("namespace A { public sealed class ScreenExporter { } }", "CS1729")]
    [InlineData("namespace A.ScreenExporter { public sealed class Inner { } }", "CS0118")]
    public async Task Code_that_names_the_exporter_names_the_projects_own_type(string taker, string error)
    {
        const string App = """
            namespace A
            {
                public static class Shell
                {
                    public static object Export(IScreen screen) => new ScreenExporter(screen);

                    public static object Create(IScreen screen) => global::AdamE.Oahu.Hosting.OahuExporter.Create<IScreen>(screen);
                }
            }
            """;
        var run = await Run([Contract(), taker, App]);

        Assert.Empty(run.Files);
        Assert.Equal([error], run.Compiler);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    private static async Task<Ran> Run(string[] sources, IIncrementalGenerator? other = null, string library = "")
    {
        var input = GeneratorCompilations.Create(sources);
        if (library.Length > 0)
        {
            var compiled = CSharpCompilation.Create(
                "Library", [CSharpSyntaxTree.ParseText(library, cancellationToken: TestContext.Current.CancellationToken)], input.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var image = new MemoryStream();
            Assert.True(compiled.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            input = input.AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        }

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), .. other is null ? [] : new[] { other.AsSourceGenerator() }],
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

    private sealed record Ran(string[] Files, System.Collections.Immutable.ImmutableArray<Diagnostic> Generator, string[] Compiler, System.Collections.Immutable.ImmutableArray<Diagnostic> Analyzer);

    // Another package's generator, which writes the source given in its ordinary output, or at its initialization.
    private sealed class Writes(string source, bool initialization = false) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            if (initialization)
                context.RegisterPostInitializationOutput(output => output.AddSource("Other.g.cs", source));
            else
                context.RegisterSourceOutput(context.CompilationProvider, (output, _) => output.AddSource("Other.g.cs", source));
        }
    }
}
