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

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, false)]
    [InlineData(9, true)]
    public async Task List_depth_is_checked_before_reading_the_item(int depth, bool union)
    {
        var type = Enumerable.Range(0, depth).Aggregate("Detail", (item, _) => $"OahuList<{item}>?");
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { void Save(" +
            (union ? "Shape" : type) + " value); }";
        if (union)
            contract += $"\npublic abstract record Shape({type} Items) {{ public sealed record End({type} Items) : Shape(Items); }}";

        var peer = await Run([contract], new Writes(Detail));
        var source = await Run([contract, Detail]);
        Assert.Empty(peer.Compiler);
        Assert.Empty(source.Compiler);
        var withheld = Assert.Single(peer.Generator);
        Assert.Equal(NoExporter.Id, withheld.Id);
        Assert.Equal(["Detail.g.cs"], peer.Files);
        if (depth == 8)
        {
            Assert.EndsWith(Unfound, withheld.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Empty(peer.Analyzer);
            Assert.Empty(source.Analyzer);
            Assert.Empty(source.Generator);
            Assert.Equal(["ScreenExporter.g.cs"], source.Files);
        }
        else
        {
            Assert.Contains("OAHU044", withheld.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("OAHU044", Assert.Single(source.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal(["OAHU044"], peer.Analyzer.Select(diagnostic => diagnostic.Id));
            Assert.Equal(["OAHU044"], source.Analyzer.Select(diagnostic => diagnostic.Id));
            Assert.Empty(source.Files);
        }
    }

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

    [Fact]
    public async Task A_contract_extending_an_interface_another_generator_writes_is_refused_for_inheritance()
    {
        var contract = Usings + "namespace App; [OahuContract] public interface IScreen : IGenerated { }";
        var run = await Run([contract], new Writes("namespace App; public interface IGenerated { }"));

        Assert.Equal(["Detail.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Equal(ContractRules.OneDeclaration, Assert.Single(run.Analyzer).Id);
        var error = Assert.Single(run.Generator);
        Assert.Equal(NoExporter.Id, error.Id);
        Assert.Contains("OAHU007", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("A contract extends no interface", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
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

    // A union's nested record whose base another generator writes is no case: that base is not the union. Beside a case,
    // the union gets its exporter; with none, the union has no case, which the generator quotes and the analyzer, which
    // sees the base, says too. A generated base that derives from the union is not the union either: generated code that
    // knows the union's cases is written, and the analyzer reports the nested record, as it does where nothing is
    // generated.
    [Theory]
    [InlineData("public sealed record End(int N) : Shape(N);", "public abstract record GeneratedBase<T>(int N);", true, "", "")]
    [InlineData("", "public abstract record GeneratedBase<T>(int N);", false, "Problem: OAHU030 on record App.Shape ", "OAHU030")]
    [InlineData("public sealed record End(int N) : Shape(N);", "public abstract record GeneratedBase<T>(int N) : Shape(N);", true, "", "OAHU030 OAHU047")]
    public async Task A_union_s_nested_record_whose_base_another_generator_writes_is_no_case(
        string @case, string generated, bool exported, string named, string analyzer)
    {
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
            "public abstract record Shape(int N)\n{\n    " + @case + "\n    public sealed record Helper(int N) : GeneratedBase<int>(N);\n}";
        var run = await Run([contract], new Writes("namespace App;\n" + generated));

        Assert.Equal(exported ? ["Detail.g.cs", "ScreenExporter.g.cs"] : ["Detail.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Equal(analyzer.Length == 0 ? [] : analyzer.Split(' '), run.Analyzer.Select(error => error.Id).Order(StringComparer.Ordinal));
        if (named.Length == 0)
            Assert.Empty(run.Generator);
        else
            Assert.Contains(named, Assert.Single(run.Generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A union's nested record whose base another generator writes may be a case: an alias of the union, as here. The
    // generator cannot know it, and writes no case for it: the union's known cases never end it, and the generator says
    // so, naming the record whose base it could not read and where a base that names the union is seen, though the
    // analyzer, which sees the alias, says nothing. A known case that ends the union is enough on its own, and the alias
    // in source is the union, whose exporter writes each case.
    [Theory]
    [InlineData("public sealed record End(int N) : RootAlias(N);", true, false)]
    [InlineData("public sealed record End(int N) : Shape(N);", true, true)]
    [InlineData("public sealed record End(int N) : RootAlias(N);", false, true)]
    public async Task A_union_whose_only_case_that_ends_it_derives_from_an_alias_another_generator_writes_gets_no_exporter(
        string end, bool generated, bool exported)
    {
        const string Alias = "global using RootAlias = App.Shape;";
        var contract = (generated ? "" : Alias + "\n") + Usings + "namespace App;\n" +
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\n" +
            "public abstract record Shape(int N)\n{\n    public sealed record Loop(int N, Shape Inner) : Shape(N);\n    " + end + "\n}";
        var input = GeneratorCompilations.Create(contract);
        IIncrementalGenerator[] others = generated ? [new Writes(Alias)] : [];
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), .. others.Select(other => other.AsSourceGenerator())],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        ExporterPurity.Check(input);
        var oahu = driver.GetRunResult().Results[0];

        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await output.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        if (!exported)
        {
            Assert.Empty(oahu.GeneratedSources);
            var text = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("Problem: OAHU034 on record App.Shape ", text, StringComparison.Ordinal);
            Assert.Contains(" Shape.End, which derives from RootAlias, is not read as a case: Oahu's generator cannot resolve its base. A nested " +
                "record is a case once its base names the union in source or in a generator's post-initialization output, which " +
                "Oahu's generator sees.", text, StringComparison.Ordinal);
            return;
        }

        Assert.Empty(diagnostics);
        Assert.Equal([0x01, 0x02], Written(output, "App.ScreenExporter", "WriteShape", "App.Shape+End", 1));
    }

    // A union whose only nested record that could be a case derives from a type another generator writes gets no
    // exporter: the generator cannot tell whether that type is the union. It says so, naming the record. The analyzer
    // sees the build: where the type is an alias of the union, the record is a case, and it reports nothing; where it is
    // another record, the union has no case there either, and it reports that, as it did.
    [Theory]
    [InlineData("public sealed record End(int N) : RootAlias(N);", "global using RootAlias = App.Shape;", "OAHU030", "End", "RootAlias", "")]
    [InlineData("public sealed record Helper(int N) : GeneratedBase<int>(N);", "namespace App; public abstract record GeneratedBase<T>(T N);", "OAHU030", "Helper", "GeneratedBase<int>", "OAHU030")]
    [InlineData("public sealed record Loop(int N, Shape Inner) : Shape(N);\n    public sealed record Helper(int N) : GeneratedBase<int>(N);",
        "namespace App; public abstract record GeneratedBase<T>(T N);", "OAHU034", "Helper", "GeneratedBase<int>", "OAHU034")]
    public async Task A_union_whose_only_possible_case_derives_from_a_type_another_generator_writes_is_said_to_rest_on_it(
        string nested, string other, string rule, string record, string @base, string analyzer)
    {
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\n" +
            "public abstract record Shape(int N)\n{\n    " + nested + "\n}";
        var input = GeneratorCompilations.Create(contract);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes(other).AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        ExporterPurity.Check(input);

        Assert.Empty(driver.GetRunResult().Results[0].GeneratedSources);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        Assert.Equal(analyzer.Length == 0 ? [] : [analyzer],
            (await output.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).Select(error => error.Id));
        var text = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($" Problem: {rule} on record App.Shape at ", text, StringComparison.Ordinal);
        Assert.EndsWith($" Shape.{record}, which derives from {@base}, is not read as a case: Oahu's generator cannot resolve its base. A nested " +
            "record is a case once its base names the union in source or in a generator's post-initialization output, which Oahu's " +
            "generator sees.", text, StringComparison.Ordinal);
    }

    // A record a case holds is no case, whatever its base: when another generator writes an interface it implements,
    // the union is read from its cases, and gets an exporter that writes the record as any other.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_record_a_case_holds_implementing_an_interface_another_generator_writes_leaves_the_exporter(bool loop)
    {
        var contract = Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\n" +
            "public abstract record Shape\n{\n    " + (loop ? "public sealed record Loop(Shape Inner) : Shape;\n    " : "") +
            "public sealed record End(Helper Item) : Shape;\n    public sealed record Helper(int N) : IMarker;\n}";
        var input = GeneratorCompilations.Create(contract);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes("namespace App;\npublic interface IMarker { }").AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options);
        driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        ExporterPurity.Check(input);

        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        Assert.Equal([loop ? (byte)0x01 : (byte)0x00, 0x0E], Written(output, "App.ScreenExporter", "WriteShape",
            assembly => Activator.CreateInstance(assembly.GetType("App.Shape+End", throwOnError: true)!,
                Activator.CreateInstance(assembly.GetType("App.Shape+Helper", throwOnError: true)!, 7))!));
    }

    // A nested class that derives from the union as Oahu's generator sees it is no case, and the union gets no exporter.
    // Another generator may make the class derive from another type, and then the build has no error: the generator's
    // OAHU900 says why, quoting OAHU030, so that the exporter is never withheld in silence. With no case, the analyzer,
    // which sees the build, says the union has none.
    [Theory]
    [InlineData("public sealed record End(int N) : Shape;\n    ", "")]
    [InlineData("", "OAHU030")]
    public async Task A_nested_class_another_generator_makes_derive_from_another_type_is_said_to_leave_no_exporter(string @case, string analyzer)
    {
        var contract = "global using RootAlias = App.Shape;\n" + Usings + "namespace App;\n" +
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\n" +
            "public abstract record Shape\n{\n    " + @case + "public sealed class Helper : RootAlias { }\n}";
        var input = GeneratorCompilations.Create(contract);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes("namespace App;\npublic class RootAlias { }").AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        ExporterPurity.Check(input);

        Assert.Empty(driver.GetRunResult().Results[0].GeneratedSources);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        Assert.Equal(analyzer.Length == 0 ? [] : [analyzer],
            (await output.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).Select(error => error.Id));
        Assert.Contains(" Problem: OAHU030 on class App.Shape.Helper at ",
            Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // The bytes the exporter's codec writes for a value of the type named, built from the arguments, read through the
    // compiled output as an app runs it.
    private static byte[] Written(Compilation output, string exporter, string writer, string type, params object[] arguments) =>
        Written(output, exporter, writer, assembly => Activator.CreateInstance(assembly.GetType(type, throwOnError: true)!, arguments)!);

    // The bytes the exporter's codec writes for the value built in the compiled output, read through it as an app runs it.
    internal static byte[] Written(Compilation output, string exporter, string writer, Func<System.Reflection.Assembly, object> value)
    {
        using var image = new MemoryStream();
        var emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var context = new System.Runtime.Loader.AssemblyLoadContext(null, isCollectible: true);
        try
        {
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            var codec = assembly.GetType(exporter, throwOnError: true)!
                .GetNestedType("Codec", System.Reflection.BindingFlags.NonPublic)!;
            var bytes = new AdamE.Oahu.Wire.OahuWriter();
            codec.GetMethod(writer)!.Invoke(null, [bytes, value(assembly)]);
            return bytes.WrittenSpan.ToArray();
        }
        finally
        {
            context.Unload();
        }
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

    // A constructor the project declares is not read, though the exporter's call to build the record can bind it: a type
    // its parameter names that another generator writes is found by the time the call is bound, so the exporter compiles.
    // The same holds for a base another generator writes: the analyzer reads it on the final compilation.
    [Fact]
    public async Task A_constructor_taking_a_type_another_generator_writes_leaves_the_exporter()
    {
        var contract = Usings + "namespace App; [OahuContract] public interface IScreen { void Save(Holder value); }\n" +
            "public sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }";
        var run = await Run([contract], new Writes("namespace App; public sealed record Detail(int N);"));

        Assert.Equal(["Detail.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Empty(run.Generator);
    }

    [Fact]
    public async Task A_record_deriving_from_another_generator_s_record_keeps_its_exporter_and_is_refused_by_the_analyzer()
    {
        var contract = Usings + "namespace App; [OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }\n" +
            "public sealed record Holder(int M) : Generated;";
        var run = await Run([contract], new Writes("namespace App; public abstract record Generated;"));

        Assert.Equal(["Detail.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        // The exporter was written for a contract the build refuses, which is an error of its own.
        Assert.Equal([ContractRules.DerivedRecords, ContractRules.UnseenParts], run.Analyzer.Select(error => error.Id).Order(StringComparer.Ordinal));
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
        ExporterPurity.Check(input);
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
