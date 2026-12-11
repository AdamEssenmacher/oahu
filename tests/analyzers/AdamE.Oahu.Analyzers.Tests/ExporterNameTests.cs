// The generators here stand for another package's, beside Oahu's in a build: a test assembly is not shipped to a
// compiler, so the rules for one that is do not apply.
#pragma warning disable RS1036, RS1041

using System.Globalization;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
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

    // A module linked into the contract's assembly is the assembly's too: what it declares takes the name, and has no
    // place in source, so the problem names the module.
    [Theory]
    [InlineData("namespace A { public sealed class ScreenExporter { } }", "class")]
    [InlineData("namespace A.ScreenExporter { public sealed class Inner { } }", "namespace")]
    public async Task A_type_or_a_namespace_of_a_linked_module_takes_the_name(string module, string kind)
    {
        var run = await Run([Contract()], module: module);

        Assert.Empty(run.Files);
        Assert.Empty(run.Compiler);
        var withheld = Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(
            $"No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's {kind} A.ScreenExporter: ",
            withheld,
            StringComparison.Ordinal);
        var reported = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.ExporterName, reported.Id);
        Assert.Empty(reported.AdditionalLocations);
        Assert.Equal(
            $"Contract A.IScreen's exporter is A.ScreenExporter, and the project declares the {kind} A.ScreenExporter as well, in its " +
            $"module Taker.netmodule. The app constructs the exporter by that name, so the generator does not choose another: rename " +
            $"the {kind} or the interface.",
            reported.GetMessage(CultureInfo.InvariantCulture));
        Assert.EndsWith(reported.GetMessage(CultureInfo.InvariantCulture), withheld, StringComparison.Ordinal);
    }

    // A type that cannot be found leaves the contract's other problems unread, but not the exporter's name taken, which
    // depends on nothing the contract uses: the generator's error says what the name is, and quotes the problem.
    [Fact]
    public async Task A_type_that_cannot_be_found_leaves_the_exporters_name_taken()
    {
        var run = await Run([Contract("void Go(Missing value);"), "namespace A { public sealed class ScreenExporter { } }"]);

        Assert.Empty(run.Files);
        Assert.Equal(["CS0246"], run.Compiler);
        var withheld = Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture);
        Assert.StartsWith(
            "No exporter is generated for contract A.IScreen, and its name, ScreenExporter, is the project's class A.ScreenExporter: " +
            "code that names the exporter names that instead, and that is the cause of each compiler error there. The contract has " +
            "1 problem. Problem: OAHU053 on interface A.IScreen at ",
            withheld,
            StringComparison.Ordinal);
        Assert.Contains("The contract uses Missing, which could not be read", withheld, StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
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
    // no exporter beside it, which would be the compiler's CS0101. The analyzer asks the generator's input too, and
    // reports the problem.
    [Fact]
    public async Task A_class_in_source_that_looks_like_the_exporter_takes_the_name()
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
        var reported = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.ExporterName, reported.Id);
        Assert.Equal("Source1.cs", Assert.Single(reported.AdditionalLocations).SourceTree!.FilePath);
        Assert.EndsWith(reported.GetMessage(CultureInfo.InvariantCulture), Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A generated file copied into the project as the generator wrote it, with what it read, is a copy all the same.
    [Fact]
    public async Task A_generated_exporter_copied_into_the_project_takes_the_name()
    {
        var generated = Generated.Run(Contract("IOahuState<int> Count { get; }")).Files.Single().Text;

        var run = await Run([Contract("IOahuState<int> Count { get; }"), generated]);

        Assert.Empty(run.Files);
        Assert.Contains("Problem: OAHU053 ", Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A generated file the compiler wrote to disk, which the project then compiles, is where the generator writes the
    // exporter, but it is the project's source, which the generator reads: it is a copy all the same.
    [Fact]
    public async Task A_generated_exporter_the_project_compiles_from_where_the_generator_writes_it_takes_the_name()
    {
        var generated = Generated.Run(Contract("IOahuState<int> Count { get; }")).Files.Single().Text;

        var run = await Run(
            [Contract("IOahuState<int> Count { get; }"), generated],
            arrange: compilation => compilation.ReplaceSyntaxTree(
                compilation.SyntaxTrees.Last(),
                compilation.SyntaxTrees.Last().WithFilePath($"obj/generated/AdamE.Oahu.Analyzers/{typeof(ExporterGenerator).FullName}/ScreenExporter.g.cs")));

        Assert.Empty(run.Files);
        Assert.Contains("Problem: OAHU053 ", Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A copy that another generator writes at its initialization is one Oahu's generator reads, whatever the copy
    // records of what it was generated from: no exporter is written, and both report the name taken. One that another
    // generator writes in its ordinary output is one it does not read: it writes the exporter beside the copy, the
    // compiler reports CS0101, and the analyzer reports the name taken, as for any type of the name written there.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_generated_exporter_copied_by_another_generator_takes_the_name_where_it_is_read(bool initialization)
    {
        var generated = Generated.Run(Contract("IOahuState<int> Count { get; }")).Files.Single().Text;

        var run = await Run([Contract("IOahuState<int> Count { get; }")], new Writes(generated, initialization));

        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
        if (initialization)
        {
            Assert.Equal(["Other.g.cs"], run.Files);
            Assert.Empty(run.Compiler);
            Assert.Contains("Problem: OAHU053 ", Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(["Other.g.cs", "ScreenExporter.g.cs"], run.Files);
            Assert.Empty(run.Generator);
            Assert.Contains("CS0101", run.Compiler);
        }
    }

    // A linked module's type or namespace of one exporter's name is no type of the project's beside every exporter
    // when another contract's value is named through it: that exporter is not written, so the other contract's value
    // keeps its name, and its exporter is written and compiles.
    [Theory]
    [InlineData("namespace A.ScreenExporter { public enum Point { X } }")]
    [InlineData("namespace A { public sealed class ScreenExporter { public enum Point { X } } }")]
    public async Task A_linked_modules_type_of_one_exporters_name_names_another_contracts_value(string module)
    {
        var run = await Run(
            [Contract(), Usings + "namespace A { [OahuContract] public interface IOther { IOahuState<ScreenExporter.Point> At { get; } } }"],
            module: module);

        Assert.Equal(["OtherExporter.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Contains("Problem: OAHU053 ", Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // The exporter the generator wrote is not in its input, as a file the project's source has: it takes no name, before
    // an edit the generator has not run on yet as after it.
    [Fact]
    public async Task The_exporter_the_generator_wrote_takes_no_name_before_or_after_a_pending_edit()
    {
        var run = Generated.Run(Contract("IOahuState<int> Count { get; }"));
        var contract = run.Output.SyntaxTrees.First();
        var edited = run.Output.ReplaceSyntaxTree(contract, contract.WithChangedText(SourceText.From(Contract("IOahuState<int> Count { get; } void Go();"))));
        var sources = edited.SyntaxTrees.Where(tree => !run.GeneratedTrees.Contains(tree)).ToArray();

        foreach (var compilation in new[] { run.Output, edited })
        {
            var analyzed = await compilation.WithAnalyzers(
                    [new ContractAnalyzer()], new AnalyzerOptions([], new ProjectSourceOptions(compilation == edited ? sources : run.Input.SyntaxTrees, [])))
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(analyzed, diagnostic => diagnostic.Id == ContractRules.ExporterName);
        }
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

    // The generator's run, the compiler's errors after it, and the analyzer's diagnostics, with the given sources marked
    // as the project's, as a build marks them, and the files generators write not.
    private static async Task<Ran> Run(
        string[] sources, IIncrementalGenerator? other = null, string library = "", string module = "",
        Func<CSharpCompilation, CSharpCompilation>? arrange = null)
    {
        var input = GeneratorCompilations.Create(sources);
        input = arrange?.Invoke(input) ?? input;
        if (module.Length > 0)
        {
            var compiled = CSharpCompilation.Create(
                "Taker", [CSharpSyntaxTree.ParseText(module, cancellationToken: TestContext.Current.CancellationToken)], input.References,
                new CSharpCompilationOptions(OutputKind.NetModule));
            using var image = new MemoryStream();
            var emitted = compiled.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            input = input.AddReferences(ModuleMetadata.CreateFromImage(image.ToArray()).GetReference(display: "Taker.netmodule"));
        }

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
            await output.WithAnalyzers(
                    [new ContractAnalyzer()], new AnalyzerOptions([], new ProjectSourceOptions(input.SyntaxTrees, [])))
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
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
