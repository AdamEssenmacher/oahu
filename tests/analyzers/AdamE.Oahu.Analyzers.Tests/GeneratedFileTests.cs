using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// What a generated file promises: it compiles with nothing reported in it whenever the project's own code compiles
/// and keeps the contract rules, whatever the app names its types, namespaces and aliases, and whatever attributes it
/// puts on the things the file names. The three things outside the promise are pinned at the end.
/// </summary>
/// <remarks>
/// The file keeps the promise two ways. It turns its warnings off, so a warning about something of the app's is not
/// given where the app cannot answer it. And it writes no name that an app's name could take: every name is reached
/// through <c>global::</c>, or is one the file declares, or is a member of the exporter's base.
/// </remarks>
public sealed class GeneratedFileTests
{
    // ---- No name of the app's takes a name the file writes.

    // C# looks a bare name up from the inside out: locals and parameters, then the members of the class it is in and of
    // the classes around it, with the members they inherit, and only then the namespaces, usings and aliases, which is
    // where an app's names are. So a bare name is safe when the file declares it or the exporter's base does, and no
    // other bare name is: a contextual keyword such as var or nameof is the app's type or namespace when it has one.
    [Fact]
    public void Every_bare_name_in_a_generated_file_is_declared_in_it_or_is_a_member_of_the_exporters_base()
    {
        var run = Generated.Run(
            ExporterGeneratorTests.EveryShape,
            ExporterGeneratorTests.ValueShapes,
            ExporterGeneratorTests.StructShapes,
            GeneratorExampleTests.ExampleSource);
        Assert.Equal(4, run.Files.Count);

        var names = BareNames(run);

        // The walk saw the kinds of name there are: the base's members, the codecs' class, a codec's local function.
        Assert.Contains("Forward", names);
        Assert.Contains("CallEdit", names);
        Assert.Contains("Codec", names);
        Assert.Contains("WriteCase1", names);
        Assert.Contains("_viewModel", names);
        Assert.DoesNotContain("var", names);
        Assert.DoesNotContain("nameof", names);
    }

    // The same property from the other side: an app that has every one of those names, as a type, a namespace, an alias
    // and a static member in scope of the whole project, in each place a name can be.
    [Theory]
    [InlineData("a type beside the contract")]
    [InlineData("a type in the global namespace")]
    [InlineData("a namespace beneath the contract's")]
    [InlineData("a namespace at the top")]
    [InlineData("an alias for the whole project")]
    [InlineData("a static member in scope of the whole project")]
    public void An_app_that_names_its_own_things_as_the_file_names_its_own_still_compiles(string place)
    {
        string[] sources = [ExporterGeneratorTests.EveryShape, ExporterGeneratorTests.ValueShapes, ExporterGeneratorTests.StructShapes];
        var plain = GeneratorCompilations.Create(sources);
        // A type at the top with the name of a namespace hides the namespace from the app's own code, which then does
        // not compile, so such a name is not tried there.
        var names = BareNames(Generated.Run(plain))
            .Concat(ContextualWords)
            .Concat(QualifiedWords)
            .Where(name => plain.GetTypeByMetadataName("App.Screens." + name) is null && plain.GetTypeByMetadataName(name) is null)
            .Where(name => place != "a type in the global namespace" || plain.GlobalNamespace.GetNamespaceMembers().All(top => top.Name != name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(names.Length > 20, string.Join(' ', names));

        var hostile = place switch
        {
            "a type beside the contract" =>
                "namespace App.Screens\n{\n" + Each(names, name => $"    public sealed class {name} {{ }}") + "}\n",
            "a type in the global namespace" =>
                Each(names, name => $"public sealed class {name} {{ }}"),
            "a namespace beneath the contract's" =>
                Each(names, name => $"namespace App.Screens.{name} {{ public sealed class Inner {{ }} }}"),
            "a namespace at the top" =>
                Each(names, name => $"namespace {name} {{ public sealed class Inner {{ }} }}"),
            "an alias for the whole project" =>
                Each(names, name => $"global using {name} = global::App.Screens.Place;"),
            "a static member in scope of the whole project" =>
                "global using static App.Hostile.Statics;\nnamespace App.Hostile\n{\n    public static class Statics\n    {\n" +
                Each(names, name => $"        public static int {name} => 0;") + "    }\n}\n",
            _ => throw new ArgumentOutOfRangeException(nameof(place)),
        };

        var run = Generated.Run(GeneratorCompilations.Create([.. sources, hostile]));

        Assert.Equal(3, run.Files.Count);
        run.AssertCompilesClean();
    }

    // Words that are keywords only where the language expects one, and an app's name everywhere else.
    private static readonly string[] ContextualWords =
    [
        "var", "nameof", "dynamic", "global", "_", "async", "await", "when", "and", "or", "not", "with", "init", "unmanaged",
        "notnull", "nint", "nuint", "managed", "value", "partial", "yield", "where", "get", "set", "add", "remove", "alias",
    ];

    // Words the file writes after global::, where an app's name of the same spelling is not looked at.
    private static readonly string[] QualifiedWords = ["System", "AdamE", "Oahu", "Hosting", "Wire", "Threading", "Diagnostics"];

    private static string Each(IEnumerable<string> names, Func<string, string> line) =>
        string.Concat(names.Select(name => line(name) + "\n"));

    // Every bare name of the run's generated files, each checked to be the file's own or the base's.
    private static SortedSet<string> BareNames(Generated run)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var exporter = run.Output.GetTypeByMetadataName("AdamE.Oahu.Hosting.OahuExporter");
        Assert.NotNull(exporter);
        foreach (var tree in run.GeneratedTrees)
        {
            var semantic = run.Output.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<SimpleNameSyntax>())
            {
                // The name of the namespace the file declares its class in is no use of a name.
                SyntaxNode whole = name;
                while (whole.Parent is NameSyntax outer)
                    whole = outer;
                if (whole.Parent is BaseNamespaceDeclarationSyntax)
                    continue;

                switch (name.Parent)
                {
                    // Reached through the name to its left, which is checked itself.
                    case QualifiedNameSyntax qualified when qualified.Right == name:
                    case MemberAccessExpressionSyntax access when access.Name == name:
                        continue;

                    // Reached through global::, which is the global namespace whatever the app declares.
                    case AliasQualifiedNameSyntax aliased:
                        Assert.True(aliased.Alias.Identifier.IsKind(SyntaxKind.GlobalKeyword), $"{aliased} is not reached through global::.");
                        continue;
                }

                var where = $"{name.Identifier.ValueText} at {name.GetLocation().GetLineSpan()}";
                var symbol = semantic.GetSymbolInfo(name, TestContext.Current.CancellationToken).Symbol;
                Assert.True(symbol is not null, $"{where} is the name of nothing the compiler knows: a contextual keyword?");
                Assert.False(name is IdentifierNameSyntax { IsVar: true }, $"{where} is var.");

                var ofTheFile = symbol!.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == tree);
                var ofTheBase = SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition.ContainingType, exporter);
                Assert.True(
                    ofTheFile || ofTheBase,
                    $"{where} is {symbol.ToDisplayString()}, which the file does not declare and the exporter's base does not have.");
                names.Add(name.Identifier.ValueText);
            }
        }

        Assert.NotEmpty(names);
        return names;
    }

    // ---- No attribute of the app's is reported in the file.

    // Each thing a generated file names, with a place before it for an attribute.
    private const string Marked = """
        #pragma warning disable CS0612, CS0618, X1
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace App.Marked;

        /*contract*/[OahuContract]
        public interface IMarked
        {
            /*stream*/IOahuState<Shape> Shape { get; }
            /*editable*/IOahuEditable<Item> Item { get; }
            IOahuEvents<Mode> Mode { get; }
            IOahuKeyedList<Row> Rows { get; }
            IOahuState<Point> Point { get; }

            /*method*/void Take(Item item);
            Task Find(Shape shape);
            void Set(Mode mode);
            void Move(Point point);
        }

        /*record*/public sealed record Item(/*field*/string Name, int Count);

        /*struct*/public readonly record struct Point(/*struct field*/double X, double Y);

        /*union*/public abstract record Shape
        {
            /*case*/public sealed record Dot(/*case field*/string Label) : Shape;

            public sealed record Line(double Length) : Shape;
        }

        /*enum*/public enum Mode
        {
            /*member*/On,
            Off,
        }

        /*row*/public sealed record Row(/*key*/string Key, string Text) : IOahuKeyed;
        """;

    /// <summary>
    /// Each place an app can put an attribute on something a generated file names: what it is, the place in the
    /// source, the attribute's target, and whether the compiler reports a use of it in the generated file.
    /// </summary>
    /// <remarks>
    /// The compiler reports no use of a positional parameter's property, whatever the attribute on it. Those rows say
    /// so, and they are the ones to change if a later compiler does report it.
    /// </remarks>
    public static TheoryData<string, string, string, bool> Places => new()
    {
        { "the contract", "contract", "", true },
        { "a stream", "stream", "", true },
        { "an editable stream", "editable", "", true },
        { "a method", "method", "", true },
        { "a record", "record", "", true },
        { "a record's constructor", "record", "method: ", true },
        { "a record's field", "field", "property: ", false },
        { "a record struct", "struct", "", true },
        { "a record struct's constructor", "struct", "method: ", true },
        { "a record struct's field", "struct field", "property: ", false },
        { "a union", "union", "", true },
        { "a case", "case", "", true },
        { "a case's constructor", "case", "method: ", true },
        { "a case's field", "case field", "property: ", false },
        { "an enum", "enum", "", true },
        { "an enum's member", "member", "", true },
        { "a row", "row", "", true },
        { "a row's key", "key", "property: ", false },
    };

    [Theory]
    [MemberData(nameof(Places))]
    public void A_thing_marked_obsolete_or_experimental_is_reported_nowhere_in_the_file(string what, string place, string target, bool reported)
    {
        foreach (var (attribute, id) in new[] { ("Obsolete", "CS0612"), ("Obsolete(\"Use another.\")", "CS0618"), ("Experimental(\"X1\")", "X1") })
        {
            var run = Generated.Run(Mark(place, $"[{target}{attribute}] "));

            // As the file is written: nothing, and the project compiles, the app's own source having said that it
            // knows what it marked.
            Assert.Single(run.Files);
            run.AssertCompilesClean(alsoWithWarningsOn: false);

            // With the file's warnings on, the compiler does report the use, so it is the file's line that keeps it out.
            var ids = run.InGenerated(warningsOn: true).Select(diagnostic => diagnostic.Id).Distinct();
            Assert.True(
                reported ? ids.SequenceEqual([id]) : !ids.Any(),
                $"{what} with [{target}{attribute}]: {string.Join(' ', ids)}{Environment.NewLine}{Generated.Lines(run.InGenerated(warningsOn: true))}");
        }
    }

    private static string Mark(string place, string attribute)
    {
        var at = $"/*{place}*/";
        Assert.Contains(at, Marked, StringComparison.Ordinal);
        return Marked.Replace(at, attribute, StringComparison.Ordinal);
    }

    // ---- The project's settings.

    [Fact]
    public void The_file_has_nothing_to_report_at_the_highest_warning_level_with_checked_arithmetic_and_warnings_as_errors()
    {
        var compilation = GeneratorCompilations.Create(
            ExporterGeneratorTests.EveryShape, ExporterGeneratorTests.ValueShapes, ExporterGeneratorTests.StructShapes);
        var strict = compilation.WithOptions(compilation.Options
            .WithWarningLevel(9999)
            .WithOverflowChecks(true)
            .WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        var run = Generated.Run(strict);

        Assert.Equal(3, run.Files.Count);
        run.AssertCompilesClean();
    }

    // An assembly that says it keeps the Common Language Specification is told of each public thing that names a type
    // of an assembly that does not say so. The exporter is such a thing, and so is the contract the app wrote.
    [Fact]
    public void An_assembly_marked_CLS_compliant_is_told_nothing_in_the_file()
    {
        var run = Generated.Run("[assembly: System.CLSCompliant(true)]\n" + ExporterGeneratorTests.EveryShape, ExporterGeneratorTests.ValueShapes);

        Assert.Equal(2, run.Files.Count);
        run.AssertCompilesClean(alsoWithWarningsOn: false);

        // With the file's warnings on, the exporter's base is reported, so it is the file's line that keeps it out.
        Assert.Equal(["CS3009"], run.InGenerated(warningsOn: true).Select(diagnostic => diagnostic.Id).Distinct());
    }

    // ---- Outside the promise, as the contracts page says.

    // A member that nothing may use cannot be used by the exporter either, and no line of the file can say otherwise.
    [Theory]
    [MemberData(nameof(Places))]
    public void A_thing_marked_obsolete_as_an_error_is_the_compilers_error_in_the_file(string what, string place, string target, bool reported)
    {
        var source = Mark(place, $"[{target}Obsolete(\"Use another.\", error: true)] ");

        var ids = Generated.Run(source).InGenerated().Select(diagnostic => diagnostic.Id).Distinct().ToArray();

        Assert.True(reported ? ids.SequenceEqual(["CS0619"]) : ids.Length == 0, $"{what}: {string.Join(' ', ids)}");
    }

    // The file is written in C# 9. An older language version is the compiler's error at each thing that is newer.
    [Theory]
    [InlineData(LanguageVersion.CSharp8, "CS8400")]
    [InlineData(LanguageVersion.CSharp7_3, "CS8370")]
    public void A_project_below_CSharp_9_gets_the_compilers_error_for_the_language_version(LanguageVersion language, string expected)
    {
        const string source =
            "namespace A { [global::AdamE.Oahu.OahuContract] public interface IScreen { global::AdamE.Oahu.IOahuState<int> Count { get; } void Go(); } }";
        var run = Generated.Run(GeneratorCompilations.Create([source], CSharpParseOptions.Default.WithLanguageVersion(language)));

        var ids = run.InGenerated().Select(diagnostic => diagnostic.Id).Distinct().Order().ToArray();

        Assert.Single(run.Files);
        Assert.Equal(expected.Split(' '), ids);
    }

    // The app constructs the exporter by its name, so the generator cannot choose another when the name is taken. A
    // value named through the name is named as the project's code names it, whatever kind of type or namespace has it,
    // and the file is the compiler's error, not a contract with no exporter.
    [Theory]
    [InlineData("namespace A { public sealed record ScreenExporter(int X); }", "void Go();")]
    [InlineData("namespace A.ScreenExporter { public sealed class Inner { } }", "void Go();")]
    [InlineData("namespace A { public readonly record struct ScreenExporter(int X); }", "IOahuState<ScreenExporter> At { get; }")]
    [InlineData("namespace A { public sealed record ScreenExporter(int X); }", "IOahuState<ScreenExporter> At { get; }")]
    [InlineData("namespace A { public struct ScreenExporter { public sealed record Point(int X); } }", "IOahuState<ScreenExporter.Point> At { get; }")]
    [InlineData("namespace A.ScreenExporter { public sealed record Point(int X); }", "IOahuState<ScreenExporter.Point> At { get; }")]
    public void A_type_or_a_namespace_with_the_exporters_name_is_the_compilers_error(string taken, string member)
    {
        var compilation = GeneratorCompilations.Create(
            ExporterGeneratorTests.Usings + $"namespace A {{ [OahuContract] public interface IScreen {{ {member} }} }}", taken);
        var built = ContractModelBuilder.BuildWithTypes(
            compilation.GetTypeByMetadataName("A.IScreen")!, ContractValues.Create(compilation)!, recordCaseCandidates: true, TestContext.Current.CancellationToken);
        Assert.Empty(built.Problems);
        var run = Generated.Run(compilation);

        var ids = run.InGenerated().Select(diagnostic => diagnostic.Id).Distinct().ToArray();

        Assert.Single(run.Files);
        Assert.Equal(["CS0101"], ids);
    }
}
