using System.Collections;
using System.Reflection;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The exporter generator: the text it writes for a contract, that the text compiles in every kind of project, when it
/// writes nothing, and that it does no more work than an edit calls for.
/// </summary>
public sealed class ExporterGeneratorTests
{
    private const string Usings = "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing AdamE.Oahu;\n";

    private static readonly string BuiltInValuesDirectory = Path.Combine(AppContext.BaseDirectory, "GeneratorBuiltInValues");

    private static string BuiltInValuesSource => File.ReadAllText(Path.Combine(BuiltInValuesDirectory, "Contract.cs"));

    // ---- The text.

    [Fact]
    public void A_contract_of_built_in_values_gets_the_exporter_written_out_beside_it()
    {
        var run = Generated.Run(BuiltInValuesSource);

        var file = Assert.Single(run.Files);
        Assert.Equal("ClockViewModelExporter.g.cs", file.HintName);
        Assert.Equal(
            File.ReadAllText(Path.Combine(BuiltInValuesDirectory, "ClockViewModelExporter.g.cs")),
            WithoutVersion(file.Text));
    }

    [Fact]
    public void The_exporter_passes_its_contracts_native_name_and_hash_to_the_base()
    {
        var compilation = GeneratorCompilations.Compile(BuiltInValuesSource);
        var (model, _) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("App.Screens.IClockViewModel")!,
            ContractValues.Create(compilation)!,
            TestContext.Current.CancellationToken);

        var text = Assert.Single(Generated.Run(compilation).Files).Text;

        Assert.Contains($": base(\"{model!.NativeName}\", 0x{ContractSignature.HashText(model.Hash)}UL)", text);
    }

    [Theory]
    [InlineData("namespace A.B { [OahuContract] public interface IScreen { void Go(); } }", "namespace A.B\n{\n", "    public sealed class ScreenExporter :", "global::A.B.IScreen")]
    [InlineData("namespace A.B { [OahuContract] internal interface IScreen { void Go(); } }", "namespace A.B\n{\n", "    internal sealed class ScreenExporter :", "global::A.B.IScreen")]
    [InlineData("namespace A { public static class Outer { [OahuContract] public interface IScreen { void Go(); } } }", "namespace A\n{\n", "    public sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace A { internal static class Outer { [OahuContract] public interface IScreen { void Go(); } } }", "namespace A\n{\n", "    internal sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace A { public static class Outer { [OahuContract] internal interface IScreen { void Go(); } } }", "namespace A\n{\n", "    internal sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace @namespace.Deep.@class { [OahuContract] public interface IScreen { void Go(); } }", "namespace @namespace.Deep.@class\n{\n", "    public sealed class ScreenExporter :", "global::@namespace.Deep.@class.IScreen")]
    [InlineData("[OahuContract] public interface IScreen { void Go(); }", "#nullable enable\n\n/// <summary>", "\npublic sealed class ScreenExporter :", "global::IScreen")]
    [InlineData("public static class Outer { [OahuContract] public interface IScreen { void Go(); } }", "#nullable enable\n\n/// <summary>", "\npublic sealed class ScreenExporter :", "global::Outer.IScreen")]
    public void The_exporter_is_at_the_top_of_its_contracts_namespace_and_as_visible_as_its_contract(
        string source, string opening, string declaration, string contract)
    {
        var run = Generated.Run("#nullable enable\n" + Usings + source);

        var file = Assert.Single(run.Files);
        Assert.Equal("ScreenExporter.g.cs", file.HintName);
        Assert.Contains(opening, file.Text);
        Assert.Contains(declaration, file.Text);
        Assert.Contains($"private readonly {contract} _viewModel;", file.Text);
        Assert.Contains($"ScreenExporter({contract} viewModel)", file.Text);
        AssertCompilesClean(run);
    }

    // ---- The text compiles, with no warning in it, whatever the project.

    private const string EveryShape = """
        #nullable enable
        namespace App.Screens
        {
            [global::AdamE.Oahu.OahuContract]
            public interface IEveryShape
            {
                global::AdamE.Oahu.IOahuState<int> Count { get; }
                global::AdamE.Oahu.IOahuEditable<string> Title { get; }
                global::AdamE.Oahu.IOahuEvents<global::AdamE.Oahu.OahuUnit> Refreshed { get; }
                global::AdamE.Oahu.IOahuState<bool> Running { get; }
                global::AdamE.Oahu.IOahuState<long> Ticks { get; }
                global::AdamE.Oahu.IOahuState<double> Fraction { get; }
                global::AdamE.Oahu.IOahuState<global::System.DateTimeOffset> Started { get; }
                global::AdamE.Oahu.IOahuEditable<global::System.TimeSpan> Interval { get; }
                global::AdamE.Oahu.IOahuState<global::AdamE.Oahu.OahuColor> Tint { get; }
                global::AdamE.Oahu.IOahuState<int> @lock { get; }
                global::AdamE.Oahu.IOahuEditable<string> @string { get; }

                void Reset();
                void Add(int amount);
                void @event(int @class);
                global::System.Threading.Tasks.Task Refresh();
                global::System.Threading.Tasks.Task Load(string name);
                global::System.Threading.Tasks.Task Sync(global::System.Threading.CancellationToken cancellation);
                global::System.Threading.Tasks.Task Find(string text, global::System.Threading.CancellationToken cancellation);
                internal void Hidden();
            }
        }
        """;

    // Types of the app's own with the names generated code would otherwise reach for.
    private const string NamesOfTheApps = """
        namespace App.Screens
        {
            public static class System { }
            public static class AdamE { }
            public static class Task { }
            public static class String { }
            public static class OahuWriter { }
            public static class OahuReader { }
            public static class OahuExporter { }
            public static class IDisposable { }
            public static class ArgumentNullException { }
        }
        """;

    [Theory]
    [InlineData(LanguageVersion.CSharp9, true)]
    [InlineData(LanguageVersion.CSharp10, true)]
    [InlineData(LanguageVersion.Latest, true)]
    [InlineData(LanguageVersion.Latest, false)]
    public void The_exporter_compiles_with_no_diagnostic_in_it(LanguageVersion language, bool nullable)
    {
        var parse = CSharpParseOptions.Default.WithLanguageVersion(language).WithDocumentationMode(DocumentationMode.Diagnose);
        var run = Generated.Run(GeneratorCompilations.Create([EveryShape, NamesOfTheApps], parse, nullable));

        Assert.Single(run.Files);
        AssertCompilesClean(run);
    }

    [Fact]
    public void A_contract_with_no_stream_and_no_member_gets_an_exporter_that_compiles()
    {
        var run = Generated.Run(Usings + "namespace A;\n[OahuContract] public interface IEmpty { }");

        Assert.Single(run.Files);
        AssertCompilesClean(run);
    }

    [Fact]
    public void Each_contract_gets_its_own_file()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IOne { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface ITwo { IOahuState<int> Count { get; } }");

        Assert.Equal(["OneExporter.g.cs", "TwoExporter.g.cs"], run.Files.Select(file => file.HintName).Order());
        AssertCompilesClean(run);
    }

    // ---- When nothing is written.

    [Theory]
    [InlineData("a method that returns a value", "[OahuContract] public interface IScreen { int Count(); }")]
    [InlineData("a generic contract", "[OahuContract] public interface IScreen<T> { void Go(); }")]
    [InlineData("a contract that extends an interface", "[OahuContract] public interface IScreen : IDisposable { void Go(); }")]
    [InlineData("a stream of a type that is not a value", "[OahuContract] public interface IScreen { IOahuState<object> Thing { get; } }")]
    public void A_contract_with_a_problem_gets_no_exporter_and_no_diagnostic_from_the_generator(string what, string source)
    {
        _ = what;
        var run = Generated.Run(Usings + "namespace A;\n" + source);

        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    [Theory]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface IScreen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface Screen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface ISCREEN { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface IS_creen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface IScreen { int Broken(); } }")]
    public void Contracts_with_one_native_name_get_no_exporter_any_of_them(string source)
    {
        var run = Generated.Run(Usings + source, Usings + "namespace C;\n[OahuContract] public interface IOther { void Go(); }");

        Assert.Equal("OtherExporter.g.cs", Assert.Single(run.Files).HintName);
        Assert.Empty(run.Diagnostics);
    }

    [Fact]
    public void An_attribute_of_the_same_name_that_is_not_the_cores_makes_no_contract()
    {
        var run = Generated.Run(
            "namespace Mine { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
            "namespace A { [Mine.OahuContract] public interface IScreen { void Go(); } }");

        Assert.Empty(run.Files);
    }

    // The app declares an attribute with the core's full name. The compiler binds the interface's attribute to the
    // app's, so the interface is no contract to the analyzer, and it is none here.
    [Fact]
    public void An_attribute_with_the_cores_full_name_declared_by_the_app_makes_no_contract()
    {
        var run = Generated.Run(
            "namespace AdamE.Oahu { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
            "namespace A { [AdamE.Oahu.OahuContract] public interface IScreen { void Go(); } }");

        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    [Fact]
    public void A_project_that_does_not_reference_the_core_gets_nothing()
    {
        var run = Generated.Run(GeneratorCompilations.Create(
            [
                "namespace AdamE.Oahu { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
                "namespace A { [AdamE.Oahu.OahuContract] public interface IScreen { void Go(); } }",
            ],
            CSharpParseOptions.Default,
            withCore: false));

        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    // Until the codecs of records, unions, enums, lists and nullable values are written, a contract that reaches one
    // gets no exporter. The test goes when they are.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<int?> Count { get; } }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<OahuList<int>> Counts { get; } }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<Mode> Mode { get; } }\npublic enum Mode { On, Off }")]
    [InlineData("[OahuContract] public interface IScreen { void Save(Place place); }\npublic sealed record Place(string Name);")]
    [InlineData("[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }\npublic sealed record Row(string Key) : IOahuKeyed;")]
    public void A_contract_that_reaches_a_value_with_no_codec_yet_gets_no_exporter(string source)
    {
        var compilation = GeneratorCompilations.Compile(Usings + "namespace A;\n" + source);

        Assert.Empty(Generated.Run(compilation).Files);
    }

    // ---- Source that does not compile.

    [Theory]
    [MemberData(nameof(SourceWithErrorsTests.Sources), MemberType = typeof(SourceWithErrorsTests))]
    public void Source_that_does_not_compile_is_generated_from_without_failing(string what, string source)
    {
        _ = what;

        // Generated.Run asserts that the generator threw nothing.
        var run = Generated.Run(Usings + source);

        Assert.Empty(run.Diagnostics);
    }

    [Theory]
    [InlineData(
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name",
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name); } }")]
    [InlineData(
        "namespace A { [OahuContract public interface IScreen { void Add(int amount); Task Load(string name); } }",
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name); } }")]
    public void A_line_being_typed_gives_the_exporter_the_finished_line_gives(string typed, string finished)
    {
        var whileTyping = Generated.Run(Usings + typed);
        var whenFinished = Generated.Run(Usings + finished);

        Assert.Equal(Assert.Single(whenFinished.Files), Assert.Single(whileTyping.Files));
    }

    // ---- No more work than an edit calls for.

    private const string One = Usings + "namespace A;\n[OahuContract] public interface IOne { void Go(); IOahuState<int> Count { get; } }";

    private const string Two = Usings + "namespace B;\n[OahuContract] public interface ITwo { void Stop(); }";

    [Fact]
    public void An_edit_in_another_file_runs_no_output_again()
    {
        var first = Generated.Run(One, Two, "namespace C; public static class Helper { public static int Value => 1; }");

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[2],
            Parse("namespace C; public static class Helper { public static int Value => 2; public static void More() { } }", first.Input.SyntaxTrees[2]));
        var second = Generated.Run(edited, first.Driver);

        Assert.All(second.Reasons(ExporterGenerator.ContractsStep), reason => Assert.Contains(reason, UnchangedOrCached));
        Assert.All(second.OutputReasons(), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.Equal(first.Files, second.Files);
    }

    [Fact]
    public void A_comment_typed_into_a_contract_reads_it_again_and_runs_no_output_again()
    {
        var first = Generated.Run(One, Two);

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[0],
            Parse(One.Replace("void Go();", "// A way to go.\n    void Go();"), first.Input.SyntaxTrees[0]));
        var second = Generated.Run(edited, first.Driver);

        // Each contract is read again, and each reading is equal to the one before, so nothing after it runs.
        Assert.Equal(
            [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Unchanged],
            second.Reasons(ExporterGenerator.ReadingsStep));
        Assert.All(second.Reasons(ExporterGenerator.ContractsStep), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.All(second.OutputReasons(), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
    }

    [Fact]
    public void A_change_to_one_contract_writes_its_exporter_again_and_no_other()
    {
        var first = Generated.Run(One, Two);

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[0], Parse(One.Replace("void Go();", "Task Go();"), first.Input.SyntaxTrees[0]));
        var second = Generated.Run(edited, first.Driver);

        Assert.Equal(
            [IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached],
            second.OutputReasons().Order());
        Assert.Contains("CallTask(argument, _viewModel.Go);", second.Files.Single(file => file.HintName == "OneExporter.g.cs").Text);
        Assert.Equal(
            first.Files.Single(file => file.HintName == "TwoExporter.g.cs"),
            second.Files.Single(file => file.HintName == "TwoExporter.g.cs"));
    }

    [Fact]
    public void A_second_contract_with_one_native_name_takes_both_exporters_away_and_removing_it_brings_them_back()
    {
        var first = Generated.Run(One, Two);
        Assert.Equal(2, first.Files.Count);

        var clash = Parse(Usings + "namespace C;\n[OahuContract] public interface IOne { void Other(); }", first.Input.SyntaxTrees[0]);
        var second = Generated.Run(first.Input.AddSyntaxTrees(clash), first.Driver);
        Assert.Equal("TwoExporter.g.cs", Assert.Single(second.Files).HintName);

        var third = Generated.Run(second.Input.RemoveSyntaxTrees(clash), second.Driver);
        Assert.Equal(first.Files.OrderBy(file => file.HintName), third.Files.OrderBy(file => file.HintName));
    }

    [Fact]
    public void Nothing_a_step_keeps_holds_a_symbol_a_syntax_node_or_a_compilation()
    {
        var run = Generated.Run(BuiltInValuesSource, One, Usings + "namespace D;\n[OahuContract] public interface IBroken { int Bad(); }");
        var steps = run.Driver.GetRunResult().Results.Single().TrackedSteps;

        // The generator's own steps. The driver also tracks the compiler's, which hold the compilation and the syntax
        // by design; the steps between the generator's own pass on only what these three hold.
        string[] own = [ExporterGenerator.ReadingsStep, ExporterGenerator.ClashingStep, ExporterGenerator.ContractsStep];
        var kept = own.SelectMany(name => steps[name]).SelectMany(step => step.Outputs).Select(output => output.Value);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var value in kept)
            AssertHoldsNothingOfTheCompiler(value, "a step's output", seen);
        Assert.True(seen.OfType<ContractModel>().Count() >= 2, "The walk did not reach the models.");
    }

    private static readonly IncrementalStepRunReason[] UnchangedOrCached =
        [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Cached];

    private static SyntaxTree Parse(string source, SyntaxTree like) =>
        CSharpSyntaxTree.ParseText(
            source, (CSharpParseOptions)like.Options, like.FilePath, cancellationToken: TestContext.Current.CancellationToken);

    private static string WithoutVersion(string text)
    {
        const string before = "GeneratedCodeAttribute(\"AdamE.Oahu\", \"";
        var start = text.IndexOf(before, StringComparison.Ordinal) + before.Length;
        return text[..start] + "VERSION" + text[text.IndexOf('"', start)..];
    }

    // The project compiles with the generated files added, and nothing at all is reported in a generated file: no
    // warning, and nothing a project that treats warnings as errors would stop on.
    private static void AssertCompilesClean(Generated run)
    {
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        var errors = diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));

        var generated = run.Output.SyntaxTrees.Where(tree => !run.Input.SyntaxTrees.Contains(tree)).ToHashSet();
        Assert.NotEmpty(generated);
        var inGenerated = diagnostics
            .Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden && diagnostic.Location.SourceTree is { } tree && generated.Contains(tree))
            .ToArray();
        Assert.True(inGenerated.Length == 0, string.Join(Environment.NewLine, inGenerated.Select(diagnostic => diagnostic.ToString())));
    }

    private static void AssertHoldsNothingOfTheCompiler(object? value, string path, HashSet<object> seen)
    {
        if (value is null or string || value.GetType().IsPrimitive || value.GetType().IsEnum)
            return;

        Assert.False(
            value is ISymbol or SyntaxNode or SyntaxTree or SemanticModel or Compilation or Location or SyntaxReference or Diagnostic,
            $"{path} is a {value.GetType().FullName}.");
        if (!value.GetType().IsValueType && !seen.Add(value))
            return;

        if (value.GetType() is { IsGenericType: true } immutable &&
            immutable.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>) &&
            (bool)immutable.GetProperty("IsDefault")!.GetValue(value)!)
        {
            return;
        }

        if (value is IEnumerable items)
        {
            var index = 0;
            foreach (var item in items)
                AssertHoldsNothingOfTheCompiler(item, $"{path}[{index++}]", seen);
            return;
        }

        for (var type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                AssertHoldsNothingOfTheCompiler(field.GetValue(value), $"{path}.{field.Name}", seen);
        }
    }
}

/// <summary>A run of the generator over a compilation, and what it produced.</summary>
internal sealed record Generated(
    CSharpCompilation Input,
    CSharpCompilation Output,
    IReadOnlyList<(string HintName, string Text)> Files,
    IReadOnlyList<Diagnostic> Diagnostics,
    GeneratorDriver Driver)
{
    /// <summary>Runs the generator over the sources, which may have errors.</summary>
    public static Generated Run(params string[] sources) => Run(GeneratorCompilations.Create(sources));

    /// <summary>
    /// Runs the generator over a compilation, tracking its steps: with a driver from an earlier run, as the next run
    /// of that driver.
    /// </summary>
    public static Generated Run(CSharpCompilation compilation, GeneratorDriver? driver = null)
    {
        driver ??= CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult().Results.Single();
        Assert.Null(result.Exception);
        return new Generated(
            compilation,
            (CSharpCompilation)output,
            [.. result.GeneratedSources.Select(file => (file.HintName, file.SourceText.ToString()))],
            diagnostics,
            driver);
    }

    /// <summary>Why each output of a named step was made in this run.</summary>
    public IEnumerable<IncrementalStepRunReason> Reasons(string step) =>
        Driver.GetRunResult().Results.Single().TrackedSteps.TryGetValue(step, out var runs)
            ? runs.SelectMany(run => run.Outputs).Select(output => output.Reason)
            : [];

    /// <summary>Why each file was written, or not written again, in this run.</summary>
    public IEnumerable<IncrementalStepRunReason> OutputReasons() =>
        Driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(runs => runs).SelectMany(run => run.Outputs).Select(output => output.Reason);
}
