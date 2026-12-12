// The generators here stand for another package's, beside Oahu's in a build: a test assembly is not shipped to a
// compiler, so the rules for one that is do not apply.
#pragma warning disable RS1036, RS1041

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The exporter in a build is the one Oahu's generator writes for its contract as built. Another generator's ordinary
/// output can change how the contract binds after Oahu's generator read it, keeping its wire signature, or make it break
/// a rule. When no diagnostic that names a cause explains it, the analyzer writes the exporter from its own model and
/// compares, and reports OAHU047 on the contract.
/// </summary>
public sealed class ExporterMatchesBuildTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private const string Extension = """
        using Old;
        namespace Old { public sealed record Detail(int X); }
        namespace New { public sealed record Detail(int X); }
        namespace App
        {
            [OahuContract] public interface IScreen { void Apply(Detail item); }
            public static class Extensions { public static void Apply(this IScreen screen, Old.Detail item) { } }
        }
        """;

    private const string Alias = "global using Detail = New.Detail;";

    // An extension method beside the contract takes the call the exporter makes with the record Oahu's generator read.
    [Fact]
    public async Task An_alias_that_moves_a_method_call_to_an_extension_is_reported()
    {
        var late = await Run([Usings + Extension], new Writes(Alias));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Contains("Call<global::Old.Detail>(argument,", late.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(late.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("IScreen", Spanned(error));
        Assert.Equal(
            "Exporter ScreenExporter is not the one Oahu's generator writes for App.IScreen as built. The first difference is " +
            "'Call<global::Old.Detail>(argument,' in the exporter and 'Call<global::New.Detail>(argument,' in the one for the built contract. " +
            "Another source generator's ordinary output changed the contract after Oahu's generator read it, and no generator sees that output. " +
            "Declare the part, type, base class or alias it adds in project source, or have that generator write it in its " +
            "post-initialization output, which every generator sees.",
            error.GetMessage(CultureInfo.InvariantCulture));

        var early = await Run([Usings + Extension, Alias]);
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Contains("Call<global::New.Detail>(argument,", early.Exporter, StringComparison.Ordinal);
    }

    private const string ReaderConversion = """
        using Old;
        namespace Old { public sealed record Detail(int Amount); }
        namespace New
        {
            public sealed record Detail(int Amount)
            {
                public static implicit operator Detail(Old.Detail value) => new(0);
            }
        }
        namespace App
        {
            public sealed record Shape(Detail Item);
            [OahuContract] public interface IScreen { void Apply(Shape value); }
        }
        """;

    // The reader reads the record Oahu's generator read, and the constructor converts it to the one the build has.
    [Fact]
    public async Task An_alias_that_makes_a_reader_convert_a_field_is_reported()
    {
        var late = await Run([Usings + ReaderConversion], new Writes(Alias));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal(0, Amount(Read(late.Output, "ReadShape", [0x0E])));
        AssertNotAsBuilt(Assert.Single(late.Analyzer));

        var early = await Run([Usings + ReaderConversion, Alias]);
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Equal(7, Amount(Read(early.Output, "ReadShape", [0x0E])));
    }

    private const string ConvertsBothWays = """
        using Old;
        namespace Old { public sealed record Detail(int Amount); }
        namespace New
        {
            public sealed record Detail(int Amount)
            {
                public static implicit operator Detail(Old.Detail value) => new(0);
                public static implicit operator Old.Detail(Detail value) => new(0);
            }
        }
        namespace App
        {
            public sealed record Shape(Detail Item);
            public sealed record Holder(Detail Item);
            [OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } void Move(Holder value); }
        }
        """;

    // A writer and a reader that convert between types with the same wire definition: the general error is the one
    // diagnostic.
    [Fact]
    public async Task A_conversion_both_ways_is_the_general_error()
    {
        var source = Usings + ConvertsBothWays;
        var late = await Run([source], new Writes(Alias));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal(0, Amount(Read(late.Output, "ReadHolder", [0x0E])));
        AssertNotAsBuilt(Assert.Single(late.Analyzer));
        Assert.Empty(late.Suppressed);
    }

    private const string ShadowedImport = """
        using Old;
        namespace Old { public sealed record Detail(int Amount); }
        namespace App
        {
            public sealed record Shape(Detail Item);
            [OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }
        }
        """;

    private const string ShadowingDetail =
        "namespace App { public sealed record Detail(int Amount) { public static implicit operator Old.Detail(Detail value) => new(0); } }";

    // A generated type in the contract's namespace takes the name a field had from an import, with no alias.
    [Fact]
    public async Task A_generated_type_that_shadows_an_import_and_makes_a_writer_convert_is_reported()
    {
        var late = await Run([Usings + ShadowedImport], new Writes(ShadowingDetail));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal([0x00], Written(late.Output, "App.Shape", "App.Detail"));
        AssertNotAsBuilt(Assert.Single(late.Analyzer));

        var early = await Run([Usings + ShadowedImport, ShadowingDetail]);
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Equal([0x0E], Written(early.Output, "App.Shape", "App.Detail"));
    }

    private const string InheritedDetail = """
        namespace App;

        [OahuContract] public interface IScreen { IOahuState<Outer.Shape> Value { get; } }
        public sealed record Detail(int Amount);
        public partial class Outer { public sealed record Shape(Detail Item); }
        public class Parent
        {
            public sealed record Detail(int Amount)
            {
                public static implicit operator global::App.Detail(Detail value) => new(0);
            }
        }
        """;

    private const string GeneratedBase = "namespace App; public partial class Outer : Parent { }";

    // A generated base gives a field an inherited record of the same wire definition, which converts to the one the
    // exporter writes.
    [Fact]
    public async Task A_generated_base_that_makes_a_writer_convert_is_reported()
    {
        var late = await Run([Usings + InheritedDetail], new Writes(GeneratedBase));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal([0x00], Written(late.Output, "App.Outer+Shape", "App.Parent+Detail"));
        AssertNotAsBuilt(Assert.Single(late.Analyzer));

        var initial = await Run([Usings + InheritedDetail], new Writes("", initialization: GeneratedBase));
        Assert.Empty(initial.Compiler);
        Assert.Empty(initial.Generator);
        Assert.Empty(initial.Analyzer);
        Assert.Equal([0x0E], Written(initial.Output, "App.Outer+Shape", "App.Parent+Detail"));
    }

    private const string KeyedPart = "namespace App; public sealed partial record Shape : AdamE.Oahu.IOahuKeyed;";

    // Another generator's part makes the record a row, which a row's rule refuses as built. Oahu's generator saw a plain
    // record and wrote its exporter: that is an error of its own, which a #pragma on the row's rule leaves.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_exporter_for_a_contract_that_breaks_a_rule_as_built_is_reported(bool suppressed)
    {
        var shape = "namespace App;\n" + (suppressed ? "#pragma warning disable OAHU037\n" : "") +
            "public sealed partial record Shape(string Key, int Id);";
        var run = await Run([Contract("IOahuState<Shape> Value { get; }"), shape], new Writes(KeyedPart));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("0xafec2d72f39903c3UL", run.Exporter, StringComparison.Ordinal);
        Assert.Equal(
            suppressed ? [ContractRules.UnseenParts] : [ContractRules.Rows, ContractRules.UnseenParts],
            run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        var error = Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts);
        Assert.Equal("IScreen", Spanned(error));
        Assert.StartsWith(
            "Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built, so Oahu's generator writes no exporter for it. " +
            "The rule's own error says which. Another source generator's ordinary output changed the contract after Oahu's generator read it",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(suppressed ? [ContractRules.Rows] : [], run.Suppressed.Select(diagnostic => diagnostic.Id));
    }

    // In a keyed list the row's rule is broken where Oahu's generator reads it too: there is no exporter to compare.
    [Fact]
    public async Task A_keyed_list_whose_row_breaks_the_rule_has_no_exporter_to_compare()
    {
        var run = await Run([Contract("IOahuKeyedList<Shape> Value { get; }"), "namespace App; public sealed partial record Shape(string Key, int Id);"],
            new Writes(KeyedPart));
        Assert.Equal("", run.Exporter);
        Assert.Equal([NoExporter.Id], run.Generator);
        Assert.DoesNotContain(ContractRules.UnseenParts, run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    private const string RootAlias = "global using RootAlias = App.Shape;";

    private const string GeneratedRootAlias = "namespace App; public record RootAlias;";

    // A type another generator writes in the union's namespace takes the alias's name from a nested record's base list,
    // so the record the exporter writes as a case is not one in the build. The error names the record and the type it now
    // derives from, on the stream, and does not quote the union's wire signatures.
    [Theory]
    [InlineData(RootAlias, "Helper")]
    [InlineData(RootAlias, "Helper(int N)")]
    [InlineData("", "Helper")]
    public async Task A_case_whose_base_a_generated_type_takes_from_an_alias_is_reported_beside_a_visible_case(string alias, string helper)
    {
        var fileAlias = alias.Length == 0 ? "using RootAlias = App.Shape;\n" : "";
        var union = fileAlias + "namespace App;\npublic abstract record Shape { public sealed record End(int N) : Shape; " +
            $"public sealed record {helper} : RootAlias; }}";
        var run = await Run([alias, Contract("IOahuState<Shape> Value { get; }"), union], new Writes(GeneratedRootAlias));
        Assert.Contains("CS8121", run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("case global::App.Shape.Helper ", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", Spanned(error));
        Assert.Equal(HelperNotACase, error.GetMessage(CultureInfo.InvariantCulture));
    }

    // The error for Shape.Helper, which the exporter writes as a case and which derives from App.RootAlias as built.
    private const string HelperNotACase =
        "Oahu's generator reads case Shape.Helper of union Shape and writes it in exporter ScreenExporter, but the built contract " +
        "does not have it: Shape.Helper now derives from App.RootAlias. Another source generator's ordinary output changes the " +
        "case's base in the build, and no generator sees that output. Name the union directly in the case's base list, or have that generator write what " +
        "it adds in its post-initialization output, which every generator sees.";

    // A generic nested type of the same name ahead of the case is not the case: the error names the case's own base.
    [Fact]
    public async Task A_case_whose_base_a_generated_type_takes_is_named_beside_a_generic_namesake()
    {
        var union = "namespace App;\npublic abstract record Shape { public sealed record Helper<T> { } public sealed record End(int N) : Shape; " +
            "public sealed record Helper : RootAlias; }";
        var run = await Run([RootAlias, Contract("IOahuState<Shape> Value { get; }"), union], new Writes(GeneratedRootAlias));
        Assert.Empty(run.Generator);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal("Value", Spanned(error));
        Assert.Equal(HelperNotACase, error.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_union_whose_only_case_a_generated_type_takes_from_an_alias_is_reported_beside_its_rule()
    {
        var union = "namespace App;\npublic abstract record Shape { public sealed record Helper : RootAlias; }";
        var run = await Run([RootAlias, Contract("IOahuState<Shape> Value { get; }"), union], new Writes(GeneratedRootAlias));
        Assert.Contains("CS8121", run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Equal([ContractRules.Unions, ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_union_whose_alias_is_not_shadowed_keeps_its_exporter()
    {
        var union = "namespace App;\npublic abstract record Shape { public sealed record End(int N) : Shape; public sealed record Helper : RootAlias; }";
        var run = await Run([RootAlias, Contract("IOahuState<Shape> Value { get; }"), union], new Writes("namespace App; public static class Unrelated { }"));
        var alone = await Run([RootAlias, Contract("IOahuState<Shape> Value { get; }"), union]);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
        Assert.Equal(alone.Exporter, run.Exporter);
        Assert.Contains("case global::App.Shape.Helper _:", run.Exporter, StringComparison.Ordinal);
        Assert.Equal([0x01], OtherGeneratorTests.Written(run.Output, "App.ScreenExporter", "WriteShape",
            assembly => Activator.CreateInstance(assembly.GetType("App.Shape+Helper", throwOnError: true)!)!));
    }

    // Another generator's class that the contract does not use changes nothing.
    [Fact]
    public async Task An_unrelated_generated_class_is_not_reported()
    {
        var run = await Run(
            [Contract("IOahuState<Shape> Value { get; } void Apply(Shape shape);"), Usings + "namespace App; public sealed record Shape(int N, string? Name, OahuList<int> Items);"],
            new Writes("namespace App; public static partial class Navigation { public static int Count => 1; }"));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
        Assert.NotEqual("", run.Exporter);
    }

    // A source edit the generator has not run on yet leaves the exporter it wrote before: that exporter is not the one
    // for the contract as built, and the next run writes it again, so nothing is reported.
    [Fact]
    public async Task A_pending_source_edit_is_not_reported()
    {
        var run = await Run([Usings + Extension]);
        Assert.Empty(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Alias + "\n" + source.GetText(TestContext.Current.CancellationToken), (CSharpParseOptions)source.Options,
            source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(await Analyze(stale, [edited]));
    }

    // An exporter that an earlier package wrote can carry constants this one no longer reads: the parts it read, the
    // partial classes without a base class, the types it read from references, the global aliases it saw and the
    // methods that took only the screen's token. The
    // analyzer reads it without complaint: it is not the exporter this generator writes, so the comparison waits for it.
    [Fact]
    public async Task An_exporter_with_constants_this_package_no_longer_reads_is_read_without_complaint()
    {
        var run = await Run([Contract("IOahuState<int> Value { get; }")]);
        Assert.Empty(run.Analyzer);
        var exporter = run.Output.SyntaxTrees.Single(tree => tree.ToString().Contains("internal const string OahuSignature = ", StringComparison.Ordinal));
        var text = exporter.ToString();
        var signature = text.IndexOf("        internal const string OahuSignature = ", StringComparison.Ordinal);
        var older = text.Insert(signature, """
                    private const string OahuRead = "0 global::App.Shape type Shape = record {}";
                    private const string OahuClassesWithoutBase = "App.Outer";
                    private const string OahuReferencedTypes = "Shape";
                    private const string OahuGlobalAliases = "Detail=global::Old.Detail";
                    private const string OahuTokenOnlyMethods = "Apply";

            """);
        var stale = run.Output.ReplaceSyntaxTree(exporter, exporter.WithChangedText(Microsoft.CodeAnalysis.Text.SourceText.From(older)));
        Assert.Empty(stale.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(stale, run.ProjectSources));
    }

    // An edit the generator has not run on yet can make the contract break a rule while the exporter it wrote before is
    // still in the compilation: the rule's own error is reported, and the next run writes no exporter.
    [Fact]
    public async Task A_pending_edit_that_breaks_a_rule_reports_only_the_rule()
    {
        var run = await Run([Contract("IOahuState<int> Value { get; }")]);
        Assert.Empty(run.Analyzer);
        Assert.NotEqual("", run.Exporter);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Contract("IOahuState<int> Value { get; set; }"), (CSharpParseOptions)source.Options,
            source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Equal([ContractRules.StreamShape], (await Analyze(stale, [edited])).Select(diagnostic => diagnostic.Id));
    }

    // Another generator declares the alias that the union's only case names as its base a second time: the compiler's
    // error, and nothing of the analyzer's beside it.
    [Fact]
    public async Task A_second_declaration_of_a_case_s_alias_is_left_to_the_compiler()
    {
        var union = "namespace App;\npublic abstract record Shape { public sealed record End : RootAlias; }";
        var run = await Run([RootAlias, Contract("IOahuState<Shape> Value { get; }"), union], new Writes(RootAlias));
        Assert.NotEqual("", run.Exporter);
        Assert.NotEmpty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    private const string StopContract = "namespace App;\n[OahuContract] public interface IScreen { Task Stop(); }";

    private const string GeneratedTask = "namespace App; public class Task : System.Threading.Tasks.Task { public Task() : base(() => { }) { } }";

    // A contract with no value still names the type its method returns, which another generator's type can take. The
    // exporter records the generator's inputs for it too, so the interface in post-initialization output is one of them.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_contract_with_no_value_whose_return_type_another_generator_takes_is_reported(bool initialization, bool suppressed)
    {
        var contract = (suppressed ? "#pragma warning disable OAHU012\n" : "") + Usings + StopContract;
        var run = initialization
            ? await Run([Usings], new Writes(GeneratedTask, initialization: contract))
            : await Run([contract], new Writes(GeneratedTask));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.NotEqual("", run.Exporter);
        Assert.Equal(suppressed ? [ContractRules.UnseenParts] : [ContractRules.MethodReturns, ContractRules.UnseenParts],
            run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
    }

    private const string ItemScreen = "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Item> Value { get; } }\npublic sealed record Item(int N);";

    private const string ItemContract = "namespace Other;\n[OahuContract] public interface IItem { void Go(); }";

    // A contract another generator writes can take a name of the module the contracts share: the generator, which
    // compares the contracts it reads, writes no exporter for either when it sees both. The exporter it wrote is for a
    // contract the build refuses.
    [Fact]
    public async Task An_exporter_for_a_contract_whose_names_clash_with_a_late_contract_is_reported()
    {
        var late = await Run([Usings + ItemScreen], new Writes(Usings + ItemContract));
        Assert.Empty(late.Compiler);
        Assert.NotEqual("", late.Exporter);
        Assert.Contains(ContractRules.NativeNames, late.Analyzer.Select(diagnostic => diagnostic.Id));
        var error = Assert.Single(late.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts);
        Assert.Equal("IScreen", Spanned(error));
        Assert.StartsWith("Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var initial = await Run([Usings + ItemScreen], new Writes("", initialization: Usings + ItemContract));
        Assert.Equal("", initial.Exporter);
        Assert.DoesNotContain(ContractRules.UnseenParts, initial.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // The same contract added in source while the exporter written before it is still in the compilation: the next run
    // writes none, and only the clash is reported.
    [Fact]
    public async Task A_pending_edit_that_adds_a_clashing_contract_reports_only_the_clash()
    {
        var run = await Run([Usings + ItemScreen]);
        Assert.Empty(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Usings + ItemScreen + "\n[OahuContract] public interface IItem { void Go(); }",
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        var found = (await Analyze(stale, [edited])).Select(diagnostic => diagnostic.Id).ToArray();
        Assert.Contains(ContractRules.NativeNames, found);
        Assert.DoesNotContain(ContractRules.UnseenParts, found);
    }

    // Oahu's generator does not see its own output: the exporter it writes for one contract can take a type name that
    // another contract's parameter had from an import. The message names the member, the type the generator read, and
    // the exporter that took its name, with an assembly where two types have one name, and says to qualify the type.
    // Qualified by hand, it keeps the type: a namespace of the project's own can have the import's name, and an
    // assembly referenced under an extern alias, with global or without, is reached through that alias.
    [Theory]
    [InlineData("global", "global::Lib.DetailExporter", "{0}")]
    [InlineData("alias", "L::Lib.DetailExporter", "{0}")]
    [InlineData("alias elsewhere", "L::Lib.DetailExporter", "{0}")]
    [InlineData("alias and global", "L::Lib.DetailExporter", "{0}")]
    [InlineData("same full name", "L::App.DetailExporter", "{0}")]
    [InlineData("same full name", "L::App.DetailExporter", "{0}?")]
    [InlineData("same full name", "L::App.DetailExporter", "OahuList<{0}?>")]
    public async Task A_parameter_type_that_one_of_Oahu_s_own_exporters_takes_is_reported_with_the_exporter(string reached, string qualified, string shape)
    {
        string Shaped(string name) => string.Format(CultureInfo.InvariantCulture, shape, name);
        var argument = shape.StartsWith("OahuList", StringComparison.Ordinal);
        var space = reached == "same full name" ? "App" : "Lib";
        var library = GeneratorCompilations.Create($"namespace {space}; public sealed record DetailExporter(int Count);").WithAssemblyName("LibPackage")
            .ToMetadataReference(aliases: reached switch { "global" => default, "alias and global" => ["L", "global"], _ => ["L"] });
        var opening = reached switch
        {
            "global" => Usings + "using Lib;\n",
            "alias elsewhere" => Usings,
            "same full name" => "extern alias L;\n" + Usings + "using L::App;\n",
            _ => "extern alias L;\n" + Usings + "using L::Lib;\n",
        };
        var screen = $"namespace App;\n[OahuContract] public interface IScreen {{ void Take({Shaped("DetailExporter")} value); }}\n" +
            "[OahuContract] public interface IDetail { void Go(); }\n";
        // The exporter passes the imported type, so that the build compiles beside the generated type that takes its name.
        var local = (reached == "global" ? "" : "extern alias L;\n") + (reached == "alias elsewhere" ? "global using L::Lib;\n" : "") + "using AdamE.Oahu;\n" +
            (reached == "alias and global" ? "namespace Lib { public sealed record DetailExporter(string Text); }\n" : "") +
            (reached == "same full name" ? "" : "namespace App.Lib { public sealed record DetailExporter(string Text); }\n") +
            $"namespace App {{ public static class Extensions {{ public static void Take(this IScreen screen, {Shaped(qualified)} value) {{ }} }} }}";
        var run = await Run([opening + screen, local], null, library);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Equal([ContractRules.NotAValue, ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        var (read, taken) = reached switch
        {
            "alias and global" => ("Lib.DetailExporter, in LibPackage", "App.DetailExporter"),
            "same full name" => ($"{Shaped("App.DetailExporter").Replace("OahuList<", "", StringComparison.Ordinal).TrimEnd('>')}, in LibPackage",
                $"App.DetailExporter, in {run.Output.AssemblyName}"),
            _ => ("Lib.DetailExporter", "App.DetailExporter"),
        };
        Assert.Equal(
            $"Exporter ScreenExporter was written for App.IScreen when {(argument ? "a type argument of the type of" : "the type of")} parameter value " +
            $"of App.IScreen.Take bound to {read}. In the build that name binds to {taken}, the exporter Oahu's generator writes for App.IDetail, " +
            $"which no generator sees when it reads a contract. Qualify {(argument ? "that type argument" : "the type")} where the contract names it, " +
            "so that the name no longer binds to the exporter, or rename one of the two.",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture));

        // Qualified where the contract names it, the type is the one the exporter was written with.
        var fixedRun = await Run([(reached == "alias elsewhere" ? "extern alias L;\n" : "") + opening +
            screen.Replace($"Take({Shaped("DetailExporter")}", $"Take({Shaped(qualified)}", StringComparison.Ordinal), local], null, library);
        Assert.Empty(fixedRun.Compiler);
        Assert.Empty(fixedRun.Analyzer);
        var before = ExporterSignature.Recorded(run.Output.GetTypeByMetadataName("App.ScreenExporter")!, ExporterSignature.Signature);
        Assert.Contains("Count", before, StringComparison.Ordinal);
        Assert.Equal(before, ExporterSignature.Recorded(fixedRun.Output.GetTypeByMetadataName("App.ScreenExporter")!, ExporterSignature.Signature));
    }

    // The name the exporter takes can be a type argument of the member's type, at any depth, or a nullable reference.
    // The message says which; qualified by hand, the type is kept.
    [Theory]
    [InlineData("IOahuState<{0}> Value {{ get; }}", "DetailExporter", "a type argument of the type of App.IScreen.Value", "that type argument", "Lib.DetailExporter", "global::Lib.DetailExporter")]
    [InlineData("void Take(OahuList<{0}> value);", "DetailExporter", "a type argument of the type of parameter value of App.IScreen.Take", "that type argument", "Lib.DetailExporter", "global::Lib.DetailExporter")]
    [InlineData("void Take({0} value);", "DetailExporter?", "the type of parameter value of App.IScreen.Take", "the type", "Lib.DetailExporter?", "global::Lib.DetailExporter?")]
    [InlineData("IOahuState<{0}> Value {{ get; }}", "DetailExporter?", "a type argument of the type of App.IScreen.Value", "that type argument", "Lib.DetailExporter?", "global::Lib.DetailExporter?")]
    [InlineData("IOahuState<OahuList<{0}>> Value {{ get; }}", "DetailExporter", "a type argument of the type of App.IScreen.Value", "that type argument", "Lib.DetailExporter", "global::Lib.DetailExporter")]
    public async Task A_type_argument_or_nullable_type_that_one_of_Oahu_s_own_exporters_takes_is_named_as_it_is_written(
        string member, string name, string place, string written, string read, string qualified)
    {
        var library = GeneratorCompilations.Create("namespace Lib; public sealed record DetailExporter(int Count);").WithAssemblyName("Lib").ToMetadataReference();
        string Screen(string type) => Usings + "using Lib;\nnamespace App;\n[OahuContract] public interface IScreen { " +
            string.Format(CultureInfo.InvariantCulture, member, type) + " }\n[OahuContract] public interface IDetail { void Go(); }\n";
        var run = await Run([Screen(name)], null, library);
        Assert.Empty(run.Generator);
        Assert.Equal([ContractRules.NotAValue, ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(
            $"Exporter ScreenExporter was written for App.IScreen when {place} bound to {read}. " +
            "In the build that name binds to App.DetailExporter, the exporter Oahu's generator writes for App.IDetail, which no generator sees " +
            $"when it reads a contract. Qualify {written} where the contract names it, so that the name no longer binds to the exporter, or rename one of the two.",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture));

        var fixedRun = await Run([Screen(qualified)], null, library);
        Assert.Empty(fixedRun.Compiler);
        Assert.Empty(fixedRun.Analyzer);
        var before = ExporterSignature.Recorded(run.Output.GetTypeByMetadataName("App.ScreenExporter")!, ExporterSignature.Signature);
        Assert.Contains("Count", before, StringComparison.Ordinal);
        Assert.Equal(before, ExporterSignature.Recorded(fixedRun.Output.GetTypeByMetadataName("App.ScreenExporter")!, ExporterSignature.Signature));
    }

    // One pending edit shortens a parameter's type to a name that another generator's alias rebinds to a type of the
    // same wire definition, and adds a contract that takes that type. In the build the two contracts agree, so the
    // exporter's text differs; in the generator's inputs their names clash, so the next run writes no exporter. Only
    // what that run says is reported.
    [Fact]
    public async Task A_pending_edit_whose_contracts_clash_in_the_generators_inputs_does_not_report_the_old_exporter()
    {
        const string Records = "namespace Old { public sealed record Detail(int Count); }\nnamespace New { public sealed record Detail(int Count); }\n";
        var run = await Run([Usings + "using Old;\n" + Records + "namespace App { [OahuContract] public interface IScreen { void Take(Old.Detail value); } }"],
            new Writes("global using Detail = New.Detail;"));
        Assert.Empty(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Usings + "using Old;\n" + Records +
            "namespace App { [OahuContract] public interface IScreen { void Take(Detail value); }\n" +
            "[OahuContract] public interface IOther { void Give(New.Detail value); } }",
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var found = await Analyze(run.Output.ReplaceSyntaxTree(source, edited), [edited]);
        Assert.DoesNotContain(ContractRules.UnseenParts, found.Select(diagnostic => diagnostic.Id));
    }

    // An exporter of a referenced assembly was in every generator's view: only the alias that now names it came late,
    // so the general message applies, not the one for Oahu's own output.
    [Fact]
    public async Task A_parameter_type_that_a_referenced_exporter_takes_through_a_late_alias_is_reported_as_a_broken_rule()
    {
        var remote = (await Run([Usings + "namespace Remote; [OahuContract] public interface IDetail { void Go(); }"])).Output
            .WithAssemblyName("Remote").ToMetadataReference();
        var run = await Run([Usings + "using Old;\nnamespace Old { public sealed record Detail(int Count); }\n" +
            "namespace App { [OahuContract] public interface IScreen { void Take(Detail value); } }"],
            new Writes("global using Detail = Remote.DetailExporter;"), remote);
        Assert.NotEqual("", run.Exporter);
        Assert.Equal([ContractRules.NotAValue, ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(
            "Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built, so Oahu's generator writes no exporter for it. " +
            "The rule's own error says which. Another source generator's ordinary output changed the contract after Oahu's generator read it, " +
            "and no generator sees that output. Declare the part, type, base class or alias it adds in project source, or have that generator " +
            "write it in its post-initialization output, which every generator sees.",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture));
    }

    // A generated exporter copied into the project's source is a class of the exporter's name that the generator reads,
    // so it writes no exporter. The copy is no exporter to compare with the contract: the name taken is the one cause,
    // also where the copy's contract is refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copied_exporter_in_project_source_is_reported_as_the_name_taken_and_not_compared(bool clashing)
    {
        var contract = Contract("IOahuState<int> Count { get; }");
        var copy = Generated.Run(contract).Files.Single().Text;
        var run = await Run([contract, copy],
            clashing ? new Writes(Usings + "namespace Other { [OahuContract] public interface IScreen { void Go(); } }") : null);
        Assert.Equal("", run.Exporter);
        Assert.Contains(ContractRules.ExporterName, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.DoesNotContain(ContractRules.UnseenParts, run.Analyzer.Select(diagnostic => diagnostic.Id));
        if (!clashing)
            Assert.Equal([ContractRules.ExporterName], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A copy of a referenced exporter that another generator writes at its initialization is one Oahu's generator read,
    // which wrote no exporter of its own beside it. A late alias that names the copy changed the contract: the general
    // message applies, not the one for an exporter Oahu's generator wrote in this build.
    [Fact]
    public async Task A_parameter_type_that_a_copied_exporter_takes_through_a_late_alias_is_reported_as_a_broken_rule()
    {
        const string Detail = "namespace Remote { [OahuContract] public interface IDetail { void Go(); } }";
        var copy = Generated.Run(Usings + Detail).Files.Single().Text;
        var run = await Run([Usings + "using Old;\n" + Detail + "\nnamespace Old { public sealed record Payload(int Count); }\n" +
            "namespace App { [OahuContract] public interface IScreen { void Take(Payload value); } }"],
            new Writes("global using Payload = Remote.DetailExporter;", initialization: copy));
        Assert.NotEqual("", run.Exporter);
        Assert.Contains(ContractRules.ExporterName, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Equal(
            "Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built, so Oahu's generator writes no exporter for it. " +
            "The rule's own error says which. Another source generator's ordinary output changed the contract after Oahu's generator read it, " +
            "and no generator sees that output. Declare the part, type, base class or alias it adds in project source, or have that generator " +
            "write it in its post-initialization output, which every generator sees.",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture));
    }

    // Another generator's class takes the exporter's name in its ordinary output, beside the exporter Oahu's generator
    // writes: the name taken is the one cause, and the same in whichever order the generators run.
    [Fact]
    public async Task A_class_of_the_exporters_name_in_another_generators_output_is_reported_alike_in_either_order()
    {
        const string Taker = "namespace App { public class ScreenExporter { } }";
        var first = await Run([Contract("IOahuState<int> Count { get; }")], new Writes(Taker), otherFirst: false);
        var second = await Run([Contract("IOahuState<int> Count { get; }")], new Writes(Taker), otherFirst: true);
        Assert.Contains("CS0101", first.Compiler);
        Assert.Equal(first.Compiler, second.Compiler);
        Assert.Equal([ContractRules.ExporterName], first.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Equal(
            first.Analyzer.Select(diagnostic => diagnostic.Id + " " + diagnostic.GetMessage(CultureInfo.InvariantCulture)),
            second.Analyzer.Select(diagnostic => diagnostic.Id + " " + diagnostic.GetMessage(CultureInfo.InvariantCulture)));
    }

    // A generated exporter the project compiles again from where the generator wrote it has the path of the file the
    // generator writes, but it is a file the generator read: the generator writes no exporter of its own for that
    // contract. A Compile item is one whichever its marker says; without a marker, the files the screen's exporter
    // records as read tell it. A late alias that names it gets the general message, not the one for Oahu's own output.
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData(null)]
    public async Task A_generated_exporter_compiled_again_from_its_own_path_is_no_exporter_of_this_run(string? marker)
    {
        const string Detail = "namespace Remote { [OahuContract] public interface IDetail { void Go(); } }";
        var project = CSharpSyntaxTree.ParseText(Usings + "using Old;\n" + Detail + "\nnamespace Old { public sealed record Payload(int Count); }\n" +
            "namespace App { [OahuContract] public interface IScreen { void Take(Payload value); } }",
            path: "Screen.cs", cancellationToken: TestContext.Current.CancellationToken);
        var copy = CSharpSyntaxTree.ParseText(Generated.Run(Usings + Detail).Files.Single().Text,
            path: $"obj/generated/AdamE.Oahu.Analyzers/{typeof(ExporterGenerator).FullName}/DetailExporter.g.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var compilation = GeneratorCompilations.Create(Usings).RemoveAllSyntaxTrees().AddSyntaxTrees(project, copy);
        var options = new ProjectSourceOptions(marker == "true" ? [project, copy] : [project], marker == "false" ? [copy] : []);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes("global using Payload = Remote.DetailExporter;").AsSourceGenerator()],
            optionsProvider: options, parseOptions: (CSharpParseOptions)project.Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generator, TestContext.Current.CancellationToken);
        Assert.Contains(output.SyntaxTrees, tree => tree.FilePath.EndsWith("ScreenExporter.g.cs", StringComparison.Ordinal));
        Assert.Contains("Problem: OAHU053 ", Assert.Single(generator).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var found = await output.WithAnalyzers([new ContractAnalyzer()], new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([], options), onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.StartsWith("Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built",
            Assert.Single(found, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains(ContractRules.NotAValue, found.Select(diagnostic => diagnostic.Id));
        // A copy that is a Compile item is the name taken, as the generator says. Without a marker, the contract of the
        // copy has no exporter of this run to say which files the generator read, so the copy is not told apart.
        Assert.Equal(marker is not null, found.Any(diagnostic => diagnostic.Id == ContractRules.ExporterName));
    }

    // A field that another generator's part adds names an exporter the generator never read there: no type was bound
    // that the exporter took, so the rule's own error is the cause, as for any rule a late part breaks.
    [Fact]
    public async Task A_field_that_another_generator_adds_with_an_exporters_type_is_reported_as_a_broken_rule()
    {
        const string Screen = "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }\n" +
            "[OahuContract] public interface IDetail { void Go(); }\npublic sealed partial record Holder;";
        var run = await Run([Usings + Screen], new Writes("namespace App; public sealed partial record Holder(global::App.DetailExporter Item);"));
        Assert.Empty(run.Compiler);
        Assert.Contains(ContractRules.NotAValue, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.StartsWith("Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // An edit that unmarks the contract in the generator's inputs, while another generator's aliases mark it again in
    // the build and bind its parameter to a type of the same wire definition: the next run writes no exporter, so the
    // one in the build is not compared, though the inputs still read the old exporter from the interface.
    [Fact]
    public async Task An_exporter_for_an_interface_the_generator_s_inputs_no_longer_mark_is_not_compared()
    {
        const string Records = "namespace Old { public sealed record Detail(int Count); }\nnamespace New { public sealed record Detail(int Count); }\n" +
            "namespace Marks { public sealed class MarkAttribute : System.Attribute { } }\n";
        const string Aliases = "global using MarkAttribute = AdamE.Oahu.OahuContractAttribute;\nglobal using Detail = New.Detail;";
        var run = await Run([Usings + "using Marks;\n" + Records + "namespace App { [OahuContract] public interface IScreen { void Take(Old.Detail value); } }"],
            new Writes(Aliases));
        Assert.Empty(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(
            Usings + "using Marks;\nusing Old;\n" + Records + "namespace App { [Mark] public interface IScreen { void Take(Detail value); } }",
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var found = await Analyze(run.Output.ReplaceSyntaxTree(source, edited), [edited]);
        Assert.DoesNotContain(ContractRules.UnseenParts, found.Select(diagnostic => diagnostic.Id));
    }

    // Another generator's ordinary output declares a class of the attribute's name in the contract's namespace, which
    // takes the name from Oahu's: the interface Oahu's generator read as a contract, and wrote and registered an
    // exporter for, is none in the build. The exporter is reported on the interface, with what the attribute binds to.
    [Fact]
    public async Task An_exporter_for_an_interface_whose_attribute_another_generator_takes_is_reported()
    {
        var run = await Run([Contract("IOahuState<int> Count { get; }")], new Writes(TakesTheAttribute));
        Assert.NotEqual("", run.Exporter);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(
            "Exporter ScreenExporter was written for App.IScreen, which is not a contract in the build: Oahu's generator read its " +
            "[OahuContract] as Oahu's contract attribute, and in the build it binds to App.OahuContractAttribute, declared in another " +
            "generator's ordinary output, which Oahu's generator does not read. The build registers the exporter for an interface that " +
            "no contract describes. If the interface is a contract, rename that type or alias. If it is not, have that generator write " +
            "it in its post-initialization output, which every generator sees, so that Oahu's generator writes no exporter for it.",
            error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("IScreen", Spanned(error));
        var registered = Assert.Single(run.Output.Assembly.GetAttributes(), attribute => attribute.AttributeClass?.Name == "RegistrationAttribute");
        Assert.Equal("App.ScreenExporter", registered.AttributeClass!.ContainingType.ToDisplayString());
    }

    // The same class in another generator's post-initialization output is one Oahu's generator reads: the interface is
    // no contract to it either, so there is no exporter, and nothing to report.
    [Fact]
    public async Task An_interface_whose_attribute_another_generator_takes_at_its_initialization_has_no_exporter()
    {
        var run = await Run([Contract("IOahuState<int> Count { get; }")], new Writes("", initialization: TakesTheAttribute));
        Assert.Equal("", run.Exporter);
        Assert.DoesNotContain(run.Output.Assembly.GetAttributes(), attribute => attribute.AttributeClass?.Name == "RegistrationAttribute");
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // An edit the generator has not run on yet that removes the attribute leaves the exporter it wrote before: the next
    // run writes none, so nothing is reported.
    [Fact]
    public async Task A_pending_edit_that_removes_the_contract_attribute_is_not_reported()
    {
        var run = await Run([Contract("IOahuState<int> Count { get; }")]);
        Assert.Empty(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Usings + "namespace App;\npublic interface IScreen { IOahuState<int> Count { get; } }",
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Contains(stale.Assembly.GetAttributes(), attribute => attribute.AttributeClass?.Name == "RegistrationAttribute");
        Assert.Empty(await Analyze(stale, [edited]));
    }

    // An edit the generator has not run on yet that changes the contract, where another generator takes its attribute:
    // the exporter in the build is not the one the next run writes, so it is not reported until that run.
    [Fact]
    public async Task A_pending_edit_to_an_interface_whose_attribute_another_generator_takes_is_not_reported()
    {
        var run = await Run([Contract("IOahuState<int> Count { get; }")], new Writes(TakesTheAttribute));
        Assert.Single(run.Analyzer);
        var source = run.ProjectSources.Single();
        var edited = CSharpSyntaxTree.ParseText(Contract("IOahuState<int> Count { get; } void Go();"),
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), [edited]));
    }

    // A global using alias of the attribute's name in another generator's ordinary output takes the name from the import
    // of Oahu's namespace: the attribute binds to the alias's class, which the project declares, the same output
    // declares, or a referenced assembly declares. The alias is named, and where each declaration is.
    [Theory]
    [InlineData("project")]
    [InlineData("generated")]
    [InlineData("referenced")]
    public async Task An_exporter_for_an_interface_whose_attribute_a_generated_alias_takes_is_reported(string declared)
    {
        const string Mark = "namespace Marks { public sealed class MarkAttribute : System.Attribute { } }";
        const string Alias = "global using OahuContractAttribute = Marks.MarkAttribute;";
        var references = declared == "referenced"
            ? new[] { GeneratorCompilations.Create(Mark).WithAssemblyName("Marks").ToMetadataReference() }
            : [];
        var run = await Run(declared == "project" ? [Contract("IOahuState<int> Count { get; }"), Mark] : [Contract("IOahuState<int> Count { get; }")],
            new Writes(declared == "generated" ? Alias + "\n" + Mark : Alias), references);
        Assert.NotEqual("", run.Exporter);
        Assert.Empty(run.Compiler);
        var bound = declared switch
        {
            "project" => "Marks.MarkAttribute, through the alias OahuContractAttribute declared in another generator's ordinary output, " +
                "which Oahu's generator does not read",
            "generated" => "Marks.MarkAttribute, through the alias OahuContractAttribute, both declared in another generator's ordinary " +
                "output, which Oahu's generator does not read",
            _ => "Marks.MarkAttribute of assembly Marks, through the alias OahuContractAttribute declared in another generator's ordinary " +
                "output, which Oahu's generator does not read",
        };
        Assert.Equal(NoContract + bound + GeneratedAdvice,
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture));
        Assert.Single(run.Analyzer);
    }

    // A namespace alias the generator read qualifies the attribute, dotted or alias-qualified; another generator's
    // namespace inside the contract's takes the alias's target. The alias is named as the namespace alias it is.
    [Theory]
    [InlineData("Marker.OahuContract")]
    [InlineData("Marker::OahuContract")]
    public async Task An_exporter_for_an_interface_whose_namespace_alias_another_generator_takes_is_reported(string attribute)
    {
        var run = await Run(
            [Usings + $"namespace App {{ using Marker = AdamE.Oahu; [{attribute}] public interface IScreen {{ IOahuState<int> Count {{ get; }} }} }}"],
            new Writes("namespace App.AdamE.Oahu { public sealed class OahuContractAttribute : System.Attribute { } }"));
        Assert.NotEqual("", run.Exporter);
        Assert.Empty(run.Compiler);
        Assert.Equal(
            $"Exporter ScreenExporter was written for App.IScreen, which is not a contract in the build: Oahu's generator read its [{attribute}] " +
            "as Oahu's contract attribute, and in the build it binds to App.AdamE.Oahu.OahuContractAttribute, declared in another " +
            "generator's ordinary output, which Oahu's generator does not read, through the namespace alias Marker" + GeneratedAdvice,
            Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture));
    }

    // An alias the generator read, inside the contract's namespace, whose target another generator's class in that
    // namespace takes: the class is the other generator's, the alias the project's.
    [Fact]
    public async Task An_exporter_for_an_interface_whose_alias_target_another_generator_takes_is_reported()
    {
        var run = await Run(
            [
                "global using OahuMark = AdamE.Oahu.OahuContractAttribute;",
                Usings + "namespace App { using OahuContractAttribute = OahuMark; [OahuContract] public interface IScreen { IOahuState<int> Count { get; } } }",
            ],
            new Writes("namespace App { public sealed class OahuMark : System.Attribute { } }"));
        Assert.NotEqual("", run.Exporter);
        Assert.Empty(run.Compiler);
        Assert.Equal(NoContract + "App.OahuMark, declared in another generator's ordinary output, which Oahu's generator does not read, " +
            "through the alias OahuContractAttribute" + GeneratedAdvice, Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture));
    }

    // Another generator's base for the class the contract is nested in brings a nested class of the attribute's name,
    // which the project declares: nothing the other generator wrote is named, as no declaration is only in the build.
    [Fact]
    public async Task An_exporter_for_an_interface_whose_attribute_an_inherited_class_takes_is_reported()
    {
        var run = await Run(
            [Usings + "namespace App;\npublic class Base { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
                "public partial class Outer { [OahuContract] public interface IScreen { IOahuState<int> Count { get; } } }"],
            new Writes("namespace App { public partial class Outer : Base { } }"));
        Assert.NotEqual("", run.Exporter);
        Assert.Empty(run.Compiler);
        Assert.Equal(
            "Exporter ScreenExporter was written for App.Outer.IScreen, which is not a contract in the build: Oahu's generator read its " +
            "[OahuContract] as Oahu's contract attribute, and in the build it binds to App.Base.OahuContractAttribute. The build " +
            "registers the exporter for an interface that no contract describes. If the interface is a contract, make its attribute " +
            "bind to AdamE.Oahu.OahuContractAttribute.",
            Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture));
    }

    // Another generator's import makes the attribute's name ambiguous: the compiler's error is at the cause, and the
    // attribute binds to no class, so nothing is said beside it.
    [Fact]
    public async Task An_interface_whose_attribute_another_generator_makes_ambiguous_is_the_compilers_alone()
    {
        var run = await Run(
            [Contract("IOahuState<int> Count { get; }"), "namespace Marks { public sealed class OahuContractAttribute : System.Attribute { } }"],
            new Writes("global using Marks;"));
        Assert.NotEqual("", run.Exporter);
        Assert.Equal(["CS0104"], run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    private const string NoContract = "Exporter ScreenExporter was written for App.IScreen, which is not a contract in the build: Oahu's " +
        "generator read its [OahuContract] as Oahu's contract attribute, and in the build it binds to ";

    private const string GeneratedAdvice = ". The build registers the exporter for an interface that no contract describes. If the " +
        "interface is a contract, rename that type or alias. If it is not, have that generator write it in its post-initialization " +
        "output, which every generator sees, so that Oahu's generator writes no exporter for it.";

    // A referenced assembly's exporter is registered on that assembly, not this one: the check starts from this
    // assembly's registrations, so it is not read, though the consumer's interfaces lose the attribute.
    [Fact]
    public async Task A_referenced_assembly_s_exporter_is_not_reported()
    {
        var library = GeneratorCompilations.Create(Usings + "namespace Lib { [OahuContract] public interface IScreen { void Go(); } }");
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new ExporterGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)library.SyntaxTrees.First().Options);
        driver.RunGeneratorsAndUpdateCompilation(library, out var built, out _, TestContext.Current.CancellationToken);
        Assert.Contains(built.Assembly.GetAttributes(), attribute => attribute.AttributeClass?.Name == "RegistrationAttribute");
        var run = await Run([Usings + "namespace App { public sealed class Uses { public Lib.ScreenExporter? Exporter { get; set; } } }"],
            new Writes(TakesTheAttribute), built.ToMetadataReference());
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // A generated exporter copied into the project's source or written by another generator at its initialization is
    // the class of the exporter's name that the generator reads: it writes none of its own, and says why. Its
    // registration is in the build, but it is no exporter of this run, so it is not reported when another generator
    // takes its interface's attribute. The documented limit: compiled again from where the generator wrote it without
    // the package's props, the file has no OahuProjectSource marker and carries the record of the run that wrote it,
    // so it is not told from the generator's own, and OAHU047 is reported beside the generator's OAHU900.
    [Theory]
    [InlineData("project source")]
    [InlineData("initialization")]
    [InlineData("recompiled without the props")]
    public async Task A_copied_exporter_whose_interface_another_generator_unmarks_is_not_reported(string copied)
    {
        var contract = Contract("IOahuState<int> Count { get; }");
        var copy = Generated.Run(contract).Files.Single().Text;
        if (copied == "recompiled without the props")
        {
            var project = CSharpSyntaxTree.ParseText(contract, path: "Screen.cs", cancellationToken: TestContext.Current.CancellationToken);
            var options = new ProjectSourceOptions([], []);
            // The previous run's exporter, from the same project file, as the project then compiles it again.
            GeneratorDriver previous = CSharpGeneratorDriver.Create([new ExporterGenerator().AsSourceGenerator()], optionsProvider: options,
                parseOptions: (CSharpParseOptions)project.Options);
            previous.RunGeneratorsAndUpdateCompilation(GeneratorCompilations.Create(Usings).RemoveAllSyntaxTrees().AddSyntaxTrees(project),
                out var written, out _, TestContext.Current.CancellationToken);
            copy = written.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("ScreenExporter.g.cs", StringComparison.Ordinal))
                .GetText(TestContext.Current.CancellationToken).ToString();
            var recompiled = CSharpSyntaxTree.ParseText(copy,
                path: $"obj/generated/AdamE.Oahu.Analyzers/{typeof(ExporterGenerator).FullName}/ScreenExporter.g.cs",
                cancellationToken: TestContext.Current.CancellationToken);
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                [new ExporterGenerator().AsSourceGenerator(), new Writes(TakesTheAttribute).AsSourceGenerator()],
                optionsProvider: options, parseOptions: (CSharpParseOptions)project.Options);
            driver.RunGeneratorsAndUpdateCompilation(GeneratorCompilations.Create(Usings).RemoveAllSyntaxTrees().AddSyntaxTrees(project, recompiled),
                out var output, out var generator, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(output.SyntaxTrees, tree => tree != recompiled && tree.FilePath.EndsWith("ScreenExporter.g.cs", StringComparison.Ordinal));
            Assert.Equal(["OAHU900"], generator.Select(diagnostic => diagnostic.Id));
            var found = await output.WithAnalyzers([new ContractAnalyzer()], new CompilationWithAnalyzersOptions(
                    new AnalyzerOptions([], options), onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false))
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
            Assert.Equal(NoContract + "App.OahuContractAttribute, declared in another generator's ordinary output, which Oahu's generator " +
                "does not read" + GeneratedAdvice, Assert.Single(found).GetMessage(CultureInfo.InvariantCulture));
            return;
        }

        var run = await Run(copied == "initialization" ? [contract] : [contract, copy],
            new Writes(TakesTheAttribute, initialization: copied == "initialization" ? copy : null));
        Assert.Equal("", run.Exporter);
        Assert.Contains(run.Output.Assembly.GetAttributes(), attribute => attribute.AttributeClass?.Name == "RegistrationAttribute");
        Assert.Equal(["OAHU900"], run.Generator);
        Assert.Empty(run.Analyzer);
    }

    // Each exporter registered for an interface that is no contract in the build is reported on its own interface.
    [Fact]
    public async Task Two_exporters_for_interfaces_whose_attribute_another_generator_takes_are_each_reported()
    {
        var run = await Run(
            [Usings + "namespace App;\n[OahuContract] public interface IScreen { void Go(); }\n[OahuContract] public interface IPanel { void Stop(); }"],
            new Writes(TakesTheAttribute));
        Assert.Empty(run.Compiler);
        Assert.Equal(
            [
                "OAHU047 IPanel: Exporter PanelExporter was written for App.IPanel",
                "OAHU047 IScreen: Exporter ScreenExporter was written for App.IScreen",
            ],
            run.Analyzer.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture) is var message
                    ? $"{diagnostic.Id} {Spanned(diagnostic)}: {message[..message.IndexOf(", which", StringComparison.Ordinal)]}"
                    : "")
                .Order(StringComparer.Ordinal));
    }

    // A contract nested in a class is one: its exporter is reported the same, on the nested interface. A generic
    // interface is no contract, and has no exporter to report.
    [Fact]
    public async Task An_exporter_for_a_nested_interface_whose_attribute_another_generator_takes_is_reported()
    {
        var run = await Run([Usings + "namespace App;\npublic static class Outer { [OahuContract] public interface IScreen { void Go(); } }"],
            new Writes(TakesTheAttribute));
        Assert.Empty(run.Compiler);
        Assert.StartsWith(
            "Exporter ScreenExporter was written for App.Outer.IScreen, which is not a contract in the build: Oahu's generator read its " +
            "[OahuContract] as Oahu's contract attribute, and in the build it binds to App.OahuContractAttribute, declared in another",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Single(run.Analyzer);
    }

    private const string TakesTheAttribute = "namespace App { public sealed class OahuContractAttribute : System.Attribute { } }";

    // Only whitespace differs: the lines are shown as they are, so the quotes show the difference.
    [Fact]
    public void A_difference_in_whitespace_alone_is_shown_with_the_whitespace()
    {
        Assert.Equal(("b", "c"), ExporterMatch.FirstDifference("a\n  b\nx ", "a\n c\nx"));
        Assert.Equal(("  b", " b"), ExporterMatch.FirstDifference("a\n  b\nx ", "a\n b\nx"));
        Assert.Equal(("x ", "x"), ExporterMatch.FirstDifference("a\nx ", "a\nx"));
        Assert.Equal(("\\tb", "  b"), ExporterMatch.FirstDifference("a\n\tb", "a\n  b"));
        Assert.Equal(("a\\r", "a"), ExporterMatch.FirstDifference("a\r\nb", "a\nb"));
        Assert.Equal(("(end of file)", "c"), ExporterMatch.FirstDifference("a\nb", "a\nb\nc"));
    }

    // Another generator's type takes the name of the namespace alias a case's base is written with, so the compiler
    // binds the base to nothing. The union's missing case is left to the compiler's error at that base, so no rule of
    // the builder's is reported, and nothing is said beside it, though the exporter writes the case.
    [Fact]
    public async Task An_exporter_for_a_union_left_to_the_compilers_error_at_a_nested_base_is_not_reported()
    {
        var union = "using X = App;\nnamespace App;\npublic abstract record Shape { public sealed record End : X.Shape; }";
        var run = await Run([Contract("IOahuState<Shape> Value { get; }"), union], new Writes("namespace App; public class X { }"));
        Assert.Contains("case global::App.Shape.End _:", run.Exporter, StringComparison.Ordinal);
        Assert.NotEmpty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // The same union beside a contract of another generator's with the same native name: the clash is the generator's
    // refusal whatever the compiler says at the base, so the exporter is reported.
    [Fact]
    public async Task An_exporter_for_a_union_left_to_the_compiler_whose_contract_clashes_is_reported()
    {
        var union = "using X = App;\nnamespace App;\npublic abstract record Shape { public sealed record End : X.Shape; }";
        var run = await Run([Contract("IOahuState<Shape> Value { get; }"), union],
            new Writes("namespace App { public class X { } }\nnamespace Other { [AdamE.Oahu.OahuContract] public interface IScreen { void Go(); } }"));
        Assert.NotEqual("", run.Exporter);
        Assert.Contains(ContractRules.NativeNames, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.StartsWith("Exporter ScreenExporter was written for App.IScreen, which breaks a rule as built",
            Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == ContractRules.UnseenParts).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // A type of the project's with the exporter's name that the contract uses takes the exporter's name, a rule of its
    // own: the generator writes no exporter, so there is none to compare.
    [Fact]
    public async Task A_project_type_of_the_exporters_name_leaves_no_exporter_to_compare()
    {
        var run = Generated.Run(Usings + "namespace A { [OahuContract] public interface IScreen { IOahuState<ScreenExporter> At { get; } } }",
            "namespace A { public sealed record ScreenExporter(int X); }");
        Assert.Empty(run.Files);
        var found = (await Analyze(run.Output, run.Input.SyntaxTrees)).Select(diagnostic => diagnostic.Id).ToArray();
        Assert.Contains(ContractRules.ExporterName, found);
        Assert.DoesNotContain(ContractRules.UnseenParts, found);
    }

    // The analyzer compares the exporter of each contract with the generator's: an equal text needs no compilation of
    // the generator's inputs. A measurement, not a bound: the test output gives the numbers.
    [Fact]
    public void Writing_and_comparing_a_large_exporter_is_measured()
    {
        var contract = new StringBuilder(Usings + "namespace App;\n[OahuContract] public interface IScreen\n{\n");
        var types = new StringBuilder(Usings + "namespace App;\n");
        for (var i = 0; i < 24; i++)
        {
            contract.Append(CultureInfo.InvariantCulture, $"    IOahuState<R{i}> S{i} {{ get; }}\n    void M{i}(R{i} value);\n");
            types.Append(CultureInfo.InvariantCulture,
                $"public sealed record R{i}(int A, string B, double? C, OahuList<Leaf{i}> D, Kind{i} E, Leaf{i}? F);\n" +
                $"public sealed record Leaf{i}(int X, string Y, long Z);\npublic enum Kind{i} {{ One, Two, Three }}\n");
        }

        var run = Generated.Run(contract.Append("}\n").ToString(), types.ToString());
        var values = ContractValues.Create(run.Output)!;
        var screen = run.Output.GetTypeByMetadataName("App.IScreen")!;
        var read = ContractModelBuilder.BuildWithTypes(screen, values, TestContext.Current.CancellationToken);
        Assert.True(read.Model is not null, string.Join(" ", read.Problems.Select(problem => problem.Message)));
        var model = read.Model;
        var exporter = ExporterMatch.Find(screen, model.NativeName)!;
        Assert.Null(ExporterMatch.FirstDifference(exporter, model, TestContext.Current.CancellationToken));

        const int Rounds = 200;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Rounds; i++)
            ContractModelBuilder.BuildWithTypes(screen, values, TestContext.Current.CancellationToken);
        var build = clock.Elapsed.TotalMilliseconds / Rounds;
        clock.Restart();
        for (var i = 0; i < Rounds; i++)
            ExporterMatch.FirstDifference(exporter, model, TestContext.Current.CancellationToken);
        var compare = clock.Elapsed.TotalMilliseconds / Rounds;
        var length = exporter.DeclaringSyntaxReferences[0].SyntaxTree.Length;
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"Exporter of {length} characters: reading the model {build:F3} ms, writing and comparing the exporter {compare:F3} ms.");
    }

    // The exporter's signature constant is internal, so that the registration attribute can name it. A referenced
    // assembly that lets the consumer see its internals shows the consumer the signature its exporter recorded, where a
    // private constant showed nothing. Whether the consumer uses the referenced contract or has a contract whose
    // exporter has the same full name, its generator writes and its analyzer reports the same with that access as
    // without it, whether the assembly is referenced compiled or as a project.
    [Theory]
    [InlineData("public", "uses", false)]
    [InlineData("public", "uses", true)]
    [InlineData("public", "same exporter name", false)]
    [InlineData("public", "same exporter name", true)]
    [InlineData("internal", "same exporter name", false)]
    [InlineData("internal", "same exporter name", true)]
    public async Task A_referenced_contract_s_signature_seen_through_InternalsVisibleTo_changes_nothing_of_the_consumer(
        string access, string consumer, bool compiled)
    {
        var source = consumer switch
        {
            "uses" => """
                namespace Consumer
                {
                    public sealed class Host
                    {
                        public App.IScreen? Screen { get; set; }

                        public OahuExporter Lookup(App.IScreen screen) => OahuExporter.Create<App.IScreen>(screen);

                        public OahuExporter Direct(App.IScreen screen) => new App.ScreenExporter(screen);
                    }

                    public sealed record Holder(App.Shape Shape, App.Row Row);

                    [OahuContract]
                    public interface IPanel
                    {
                        IOahuState<App.Shape> Shape { get; }
                        IOahuKeyedList<App.Row> Rows { get; }
                        void Pick(App.Shape shape);
                    }
                }
                """,
            "same exporter name" => """
                namespace App
                {
                    [OahuContract]
                    public interface Screen
                    {
                        IOahuState<Shape> Shape { get; }
                        void Pick(Shape shape);
                    }
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(consumer)),
        };

        // A project's symbols are its source, whose private members the consumer's compilation has, as before.
        var without = await Seen(source, ReferencedContract(access, friend: false, compiled), seesSignature: !compiled);
        var with = await Seen(source, ReferencedContract(access, friend: true, compiled), seesSignature: true);

        Assert.NotEmpty(without);
        Assert.Equal(without, with);
    }

    // The library's contract with its exporter, as Oahu's generator writes it in the library's build.
    private static MetadataReference ReferencedContract(string access, bool friend, bool compiled)
    {
        var library = Generated.Run(GeneratorCompilations.Create(
            Usings + (friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Contracts\")]\n" : "") + $$"""
            namespace App
            {
                public abstract record Shape
                {
                    public sealed record Circle(double Radius) : Shape;
                    public sealed record Square(double Side) : Shape;
                }

                public sealed record Row(string Key, string Name) : IOahuKeyed;

                [OahuContract]
                {{access}} interface IScreen
                {
                    IOahuState<Shape> Shape { get; }
                    IOahuKeyedList<Row> Rows { get; }
                    void Pick(Shape shape);
                }
            }
            """).WithAssemblyName("Lib"));
        library.AssertCompilesClean();
        if (!compiled)
            return library.Output.ToMetadataReference();

        using var image = new MemoryStream();
        Assert.True(library.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // What the consumer's build gives: the files Oahu's generator writes, its diagnostics, the compiler's and the analyzer's.
    private static async Task<string[]> Seen(string consumer, MetadataReference library, bool seesSignature)
    {
        var run = await Run([Usings + "using AdamE.Oahu.Hosting;\n" + consumer], null, library);

        // The case is the one in question: the consumer sees the library's exporter, and of a compiled library its
        // signature only as a friend.
        var referenced = (IAssemblySymbol)run.Output.GetAssemblyOrModuleSymbol(library)!;
        var exporter = referenced.GetTypeByMetadataName("App.ScreenExporter")!;
        Assert.True(ExporterEmitter.IsExporter(exporter));
        Assert.Equal(seesSignature, ExporterSignature.Recorded(exporter, ExporterSignature.Signature).Length > 0);

        var sources = run.ProjectSources.ToHashSet();
        return
        [
            .. run.Output.SyntaxTrees.Where(tree => !sources.Contains(tree))
                .Select(tree => $"{tree.FilePath}\n{tree.GetText(TestContext.Current.CancellationToken)}"),
            .. run.Generator.Select(id => "generator " + id),
            .. Shown("compiler", run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Hidden)),
            .. Shown("analyzer", run.Analyzer),
            .. Shown("suppressed", run.Suppressed),
        ];

        // In no particular order, as the compiler and the analyzer give them.
        static IEnumerable<string> Shown(string from, IEnumerable<Diagnostic> diagnostics) => diagnostics
            .Select(diagnostic => $"{from} {diagnostic.Id} {diagnostic.Location.GetLineSpan()} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal);

    }

    // The general comparison's error, on the contract.
    private static void AssertNotAsBuilt(Diagnostic error)
    {
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("IScreen", Spanned(error));
        Assert.StartsWith("Exporter ScreenExporter is not the one Oahu's generator writes for App.IScreen as built. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static string Contract(string members) => Usings + $"namespace App;\n[OahuContract] public interface IScreen {{ {members} }}";

    private static string Spanned(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan);

    // The bytes the exporter's writer of the contract's record writes for one that holds a Detail of 7.
    private static byte[] Written(Compilation output, string shape, string detail) =>
        OtherGeneratorTests.Written(output, "App.ScreenExporter", "WriteShape", assembly => Activator.CreateInstance(
            assembly.GetType(shape, throwOnError: true)!,
            Activator.CreateInstance(assembly.GetType(detail, throwOnError: true)!, 7))!);

    // The value the exporter's reader reads from the bytes, through a delegate the reader's by-reference argument allows.
    private static object Read(Compilation output, string reader, byte[] bytes)
    {
        var probe = CSharpSyntaxTree.ParseText(
            "public static class ReadProbe\n{\n    public delegate object Reader(ref AdamE.Oahu.Wire.OahuReader reader);\n" +
            "    public static object Read(System.Reflection.MethodInfo method, byte[] bytes)\n    {\n" +
            "        var read = (Reader)method.CreateDelegate(typeof(Reader));\n        var input = new AdamE.Oahu.Wire.OahuReader(bytes);\n" +
            "        return read(ref input);\n    }\n}\n",
            (CSharpParseOptions)output.SyntaxTrees.First().Options, cancellationToken: TestContext.Current.CancellationToken);
        using var image = new MemoryStream();
        var emitted = output.AddSyntaxTrees(probe).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var context = new System.Runtime.Loader.AssemblyLoadContext(null, isCollectible: true);
        try
        {
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            var codec = assembly.GetType("App.ScreenExporter", throwOnError: true)!.GetNestedType("Codec", BindingFlags.NonPublic)!;
            return assembly.GetType("ReadProbe", throwOnError: true)!.GetMethod("Read")!.Invoke(null, [codec.GetMethod(reader)!, bytes])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static int Amount(object shape)
    {
        var item = shape.GetType().GetProperty("Item")!.GetValue(shape)!;
        return (int)item.GetType().GetProperty("Amount")!.GetValue(item)!;
    }

    // A record whose declaration names a type another generator's ordinary output supplies has a compiler error only in
    // the compilation Oahu's generator reads. The generated call's own error, an interface of an argument's type in an
    // assembly the project does not reference, does not depend on it: Oahu's generator writes no exporter, and the
    // analyzer reports the call's error, so the two agree.
    [Fact]
    public async Task A_call_s_error_is_the_same_whether_or_not_another_generator_has_run()
    {
        var detail = Library("Detail", "public interface IDetail { }");
        var values = Library("Values", "public sealed record Entry(int N) : IDetail;", detail);
        const string source = Usings + "namespace App;\n" +
            "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } public static Thing? Make() => null; }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder value); }";

        var run = await Run([source], new Writes("namespace App; public sealed class Thing { }"), values);

        Assert.Empty(run.Compiler);
        Assert.Equal("", run.Exporter);
        Assert.Equal(["OAHU045"], run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Contains("does not compile here: CS0012", run.Analyzer[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static MetadataReference Library(string name, string source, params MetadataReference[] references)
    {
        var compilation = GeneratorCompilations.Create(source).WithAssemblyName(name).AddReferences(references)
            .WithOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static Task<Ran> Run(string[] sources, IIncrementalGenerator? other = null, params MetadataReference[] references) =>
        Run(sources, other, otherFirst: false, references);

    private static async Task<Ran> Run(string[] sources, IIncrementalGenerator? other, bool otherFirst, params MetadataReference[] references)
    {
        var compilation = GeneratorCompilations.Create(sources).AddReferences(references);
        ISourceGenerator[] generators = other is null
            ? [new ExporterGenerator().AsSourceGenerator()]
            : otherFirst
                ? [other.AsSourceGenerator(), new ExporterGenerator().AsSourceGenerator()]
                : [new ExporterGenerator().AsSourceGenerator(), other.AsSourceGenerator()];
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, []),
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generator, TestContext.Current.CancellationToken);
        ExporterPurity.Check(compilation);
        var exporter = driver.GetRunResult().Results.SelectMany(result => result.GeneratedSources)
            .SingleOrDefault(source => source.HintName == "ScreenExporter.g.cs").SourceText?.ToString() ?? "";
        var diagnostics = await Analyze(output, compilation.SyntaxTrees);
        return new Ran(
            output,
            compilation.SyntaxTrees,
            exporter,
            [.. generator.Select(diagnostic => diagnostic.Id)],
            [.. output.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => diagnostic.Id).Distinct().Order(StringComparer.Ordinal)],
            [.. diagnostics.Where(diagnostic => !diagnostic.IsSuppressed)],
            [.. diagnostics.Where(diagnostic => diagnostic.IsSuppressed)]);
    }

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(Compilation compilation, IEnumerable<SyntaxTree> projectSources)
    {
        var options = new AnalyzerOptions([], new ProjectSourceOptions(projectSources, []));
        return await compilation.WithAnalyzers([new ContractAnalyzer()], new CompilationWithAnalyzersOptions(
                options, onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    private sealed record Ran(
        Compilation Output,
        IEnumerable<SyntaxTree> ProjectSources,
        string Exporter,
        IReadOnlyList<string> Generator,
        IReadOnlyList<string> Compiler,
        IReadOnlyList<Diagnostic> Analyzer,
        IReadOnlyList<Diagnostic> Suppressed);

    // Another package's generator, which writes one file in its ordinary output, which no other generator sees, and
    // another at its initialization, which every generator sees, if given one.
    private sealed class Writes(string written, string? initialization = null) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            if (initialization is not null)
                context.RegisterPostInitializationOutput(each => each.AddSource("Initial.g.cs", initialization));
            context.RegisterSourceOutput(context.CompilationProvider, (each, _) => each.AddSource("Added.g.cs", written));
        }
    }
}

/// <summary>
/// With no other generator, the exporter Oahu's generator writes is the one the analyzer writes from its model of the
/// contract as built: otherwise the analyzer's comparison would report an exporter nothing changed. The test harnesses
/// that run the generator check this of every compilation they run it on.
/// </summary>
internal static class ExporterPurity
{
    private static bool NamesAnExporter(ISymbol symbol) => Names(symbol switch
    {
        IParameterSymbol parameter => parameter.Type,
        IPropertySymbol property => property.Type,
        IFieldSymbol field => field.Type,
        _ => null,
    });

    private static bool Names(ITypeSymbol? type) =>
        type is INamedTypeSymbol named && (ExporterEmitter.IsExporter(named) || named.TypeArguments.Any(Names));

    /// <summary>Runs Oahu's generator alone on the compilation, and checks each exporter it writes.</summary>
    public static void Check(Compilation inputs)
    {
        if (ContractValues.Create(inputs) is null)
            return;

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new ExporterGenerator().AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(inputs.SyntaxTrees, []),
            parseOptions: (CSharpParseOptions)inputs.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(inputs, out var output, out _, TestContext.Current.CancellationToken);
        Check(output, driver.GetRunResult().Results[0].GeneratedSources.Select(source => source.SyntaxTree));
    }

    /// <summary>Checks each exporter Oahu's generator wrote in these files of a compilation it ran on alone.</summary>
    public static void Check(Compilation output, IEnumerable<SyntaxTree> written)
    {
        var files = written.ToHashSet();
        if (files.Count == 0 || ContractValues.Create(output) is not { } values)
            return;

        var token = TestContext.Current.CancellationToken;
        foreach (var contract in values.Contracts(token))
        {
            var (model, problems, _, _, _) = ContractModelBuilder.BuildWithTypes(contract, values, token);
            if (ExporterMatch.Find(contract, model?.NativeName ?? ContractModelBuilder.NativeName(contract.Name)) is not { } exporter ||
                !exporter.DeclaringSyntaxReferences.Any(part => files.Contains(part.SyntaxTree)))
                continue;

            // With no model and no problem, the builder left the contract to the compiler, whose error is in the build.
            // A type name of the contract's that one of Oahu's own exporters takes is said by the general check itself.
            Assert.True(model is not null || problems.IsEmpty || problems.Any(problem => NamesAnExporter(problem.Symbol)),
                $"Exporter {exporter.Name} has no model of {contract.ToDisplayString()} as built: {string.Join(", ", problems.Select(problem => problem.Rule))}.");
            if (model is null)
                continue;

            var difference = ExporterMatch.FirstDifference(exporter, model, token);
            Assert.True(difference is null, $"Exporter {exporter.Name} differs from the analyzer's: '{difference?.Exporter}' and '{difference?.Built}'.");
        }
    }
}
