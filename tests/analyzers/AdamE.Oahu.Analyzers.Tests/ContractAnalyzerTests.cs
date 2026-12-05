using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of a contract's shape, as the analyzer reports them: one diagnostic for each, on what breaks it.
/// </summary>
public sealed class ContractAnalyzerTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    private const string Valid = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Shapes;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<string> Title { get; }
            IOahuEditable<int> Count { get; }
            IOahuEvents<OahuUnit> Pinged { get; }
            IOahuKeyedList<Row> Rows { get; }
            void Save();
            Task Find(Query query, CancellationToken cancellation);
        }

        public sealed record Row(string Key, string Text) : IOahuKeyed;

        public sealed record Query(string Text);

        public abstract record Pet
        {
            public sealed record Cat(string Name) : Pet;
        }

        public sealed record Pair(Query Left, Query Right);
        """;

    [Fact]
    public async Task A_contract_that_keeps_the_rules_has_no_diagnostic()
    {
        Assert.Empty(await Diagnostics(Valid));
    }

    public static TheoryData<string, string, string, string[]> Broken => new()
    {
        { "a generic contract", "public interface IScreen", "public interface IScreen<T>", ["OAHU004 IScreen"] },
        { "a contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Holder { [OahuContract] private interface IHidden { IOahuState<int> Count { get; } } }", ["OAHU005 IHidden"] },
        { "a file-local contract", "public interface IScreen", "file interface IScreen", ["OAHU005 IScreen"] },
        { "a contract nested in a file-local type", "namespace Shapes;", "namespace Shapes;\nfile static class Holder { [OahuContract] internal interface IInner { IOahuState<int> Count { get; } } }", ["OAHU005 IInner"] },
        { "a method with a variable argument list", "void Save();", "void Save(__arglist);", ["OAHU015 Save"] },
        { "two values, neither of them a value", "void Save();", "void Save(float left, decimal right);", ["OAHU013 Save", "OAHU019 left", "OAHU019 right"] },
        { "a public contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Outer { private static class Inner { [OahuContract] public interface IDeep { IOahuState<int> Count { get; } } } }", ["OAHU005 IDeep"] },
        { "a nested type", "void Save();", "void Save();\n    public enum Inner { A }", ["OAHU006 Inner"] },
        { "a partial contract", "public interface IScreen", "public partial interface IScreen", ["OAHU007 IScreen"] },
        { "a contract that extends an interface", "public interface IScreen", "public interface IScreen : IDisposable", ["OAHU007 IScreen"] },
        { "a property that is not a stream", "void Save();", "int Total { get; }\n    void Save();", ["OAHU008 Total"] },
        { "an indexer", "void Save();", "int this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "an indexer of a stream's type", "void Save();", "IOahuState<int> this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "a C# event", "void Save();", "event Action Changed;\n    void Save();", ["OAHU008 Changed"] },
        { "an event with accessors", "void Save();", "event Action Changed { add { } remove { } }\n    void Save();", ["OAHU008 Changed"] },
        { "an abstract operator", "void Save();", "static abstract IScreen operator +(IScreen left, IScreen right);\n    void Save();", ["OAHU008 +"] },
        { "a virtual operator", "void Save();", "static virtual IScreen operator -(IScreen left, IScreen right) => left;\n    void Save();", ["OAHU008 -"] },
        { "an operator with a body", "void Save();", "static bool operator !(IScreen screen) => false;\n    void Save();", ["OAHU008 !"] },
        { "a static constructor", "void Save();", "static IScreen() { }\n    void Save();", ["OAHU008 IScreen"] },
        { "a static field with an initializer", "void Save();", "static int Most = 3;\n    void Save();", ["OAHU008 Most"] },
        { "a constant", "void Save();", "const int Most = 3;\n    void Save();", ["OAHU008 Most"] },
        { "a static method", "void Save();", "static void Make() { }\n    void Save();", ["OAHU008 Make"] },
        { "a stream with a setter", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; set; }", ["OAHU009 Title"] },
        { "a stream with an init accessor", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; init; }", ["OAHU009 Title"] },
        { "a nullable stream", "IOahuState<string> Title { get; }", "IOahuState<string>? Title { get; }", ["OAHU009 Title"] },
        { "a nullable editable", "IOahuEditable<int> Count { get; }", "IOahuEditable<int>? Count { get; }", ["OAHU009 Count"] },
        { "a nullable events stream", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuUnit>? Pinged { get; }", ["OAHU009 Pinged"] },
        { "a nullable keyed list", "IOahuKeyedList<Row> Rows { get; }", "IOahuKeyedList<Row>? Rows { get; }", ["OAHU009 Rows"] },
        { "a default implementation", "void Save();", "void Save() { }", ["OAHU010 Save"] },
        { "a protected member", "void Save();", "protected void Save();", ["OAHU011 Save"] },
        { "a private member with a body", "void Save();", "void Save();\nprivate void Step() { }", ["OAHU010 Step", "OAHU011 Step"] },
        { "a private static member", "void Save();", "void Save();\nprivate static void Step() { }", ["OAHU008 Step", "OAHU011 Step"] },
        { "a method that returns a value", "void Save();", "int Save();", ["OAHU012 Save"] },
        { "a method that returns a Task of a value", "void Save();", "Task<int> Save();", ["OAHU012 Save"] },
        { "a method that returns a ValueTask", "void Save();", "ValueTask Save();", ["OAHU012 Save"] },
        { "a method that returns a nullable Task", "void Save();", "Task? Save();", ["OAHU012 Save"] },
        { "a method that returns by reference", "void Save();", "ref Task Save();", ["OAHU012 Save"] },
        { "a method that returns by readonly reference", "void Save();", "ref readonly Task Save();", ["OAHU012 Save"] },
        { "a method that takes two values", "void Save();", "void Save(Query left, Query right);", ["OAHU013 Save"] },
        { "a token on a void method", "void Save();", "void Save(CancellationToken cancellation);", ["OAHU014 cancellation"] },
        { "a token before the value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken cancellation, Query query);", ["OAHU014 cancellation"] },
        { "two tokens", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, CancellationToken cancellation);", ["OAHU014 first", "OAHU014 cancellation"] },
        { "a token with a default value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(Query query, CancellationToken cancellation = default);", ["OAHU014 cancellation"] },
        { "a ref parameter", "void Save();", "void Save(ref int count);", ["OAHU015 count"] },
        { "an in parameter", "void Save();", "void Save(in int count);", ["OAHU015 count"] },
        { "an optional parameter", "void Save();", "void Save(int count = 0);", ["OAHU016 count"] },
        { "a generic method", "void Save();", "void Save<T>();", ["OAHU017 Save"] },
        { "an overload", "void Save();", "void Save();\n    void Save(int count);", ["OAHU018 Save"] },
        { "a method named as a stream ignoring case", "void Save();", "void title();", ["OAHU018 title"] },
        { "a method named as another ignoring underscores", "void Save();", "void Save();\n    void Sa_ve();", ["OAHU018 Sa_ve"] },
        { "a type that is not a value", "IOahuState<string> Title { get; }", "IOahuState<float> Title { get; }", ["OAHU019 Title"] },
        { "a nullable token", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken? cancellation);", ["OAHU019 cancellation"] },
        { "a union's case on its own", "IOahuState<string> Title { get; }", "IOahuState<Pet.Cat> Title { get; }", ["OAHU020 Title"] },
        { "a field of a stream's record that is not a value", "public sealed record Row(string Key, string Text) : IOahuKeyed;", "public sealed record Row(string Key, float Text) : IOahuKeyed;", ["OAHU019 Text"] },
        { "a field of a parameter's record that is not a value", "public sealed record Query(string Text);", "public sealed record Query(float Text);", ["OAHU019 Text"] },
        { "a field that is not a value, two records in", "public sealed record Query(string Text);", "public sealed record Query(Inner Text);\npublic sealed record Inner(float Ratio);", ["OAHU019 Ratio"] },
        { "OahuUnit as a state", "IOahuState<string> Title { get; }", "IOahuState<OahuUnit> Title { get; }", ["OAHU021 Title"] },
        { "OahuUnit as a parameter", "void Save();", "void Save(OahuUnit nothing);", ["OAHU021 nothing"] },
        { "OahuUnit inside an events stream's value", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuList<OahuUnit>> Pinged { get; }", ["OAHU021 Pinged"] },
        { "a contract nested in a record it uses", "namespace Shapes;", "namespace Shapes;\npublic sealed record Outer(float Ratio) { [OahuContract] public interface IInner { IOahuState<Outer> Value { get; } } }", ["OAHU019 Ratio"] },
        { "two types whose names differ in case", "public sealed record Query(string Text);", "public sealed record Query(string Text, QUERY Other);\npublic enum QUERY { One }", ["OAHU022 query"] },
        { "two types with one name, in a record the contract is nested in", "namespace Shapes;", "namespace Shapes;\npublic sealed record Outer(Kind A, KIND B) { [OahuContract] public interface IInner { IOahuState<Outer> Value { get; } } }\npublic enum Kind { One }\npublic enum KIND { Two }", ["OAHU022 Value"] },
        { "two types with one name, reached through two members", "public sealed record Query(string Text);", "public sealed record Query(string Text, ROW Other);\npublic enum ROW { One }", ["OAHU022 query"] },
    };

    // Each broken contract, by what it breaks, for the tests that read it another way.
    internal static IEnumerable<(string What, string Source)> BrokenSources =>
        Broken.Select(row => ((string)row.Data.Item1, Valid.Replace(Indented(row.Data.Item2), Indented(row.Data.Item3), StringComparison.Ordinal)));

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Each_rule_a_contract_breaks_is_one_diagnostic_on_what_breaks_it(
        string what, string from, string to, string[] expected)
    {
        Assert.True(Valid.Contains(Indented(from), StringComparison.Ordinal), $"{what}: '{from}' is not in the contract.");
        var source = Valid.Replace(Indented(from), Indented(to), StringComparison.Ordinal);

        var diagnostics = await Diagnostics(source);

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    // What a nullable stream is told to write is a stream. A keyed list's row is never null, so it is not told to make
    // the row nullable: the compiler warns of that, which fails a build that treats warnings as errors.
    [Theory]
    [InlineData("IOahuState<string>? Title", "for a value that may be absent, make the value nullable, as in IOahuState<T?>.", "IOahuState<string?> Title")]
    [InlineData("IOahuEditable<int>? Title", "for a value that may be absent, make the value nullable, as in IOahuEditable<T?>.", "IOahuEditable<int?> Title")]
    [InlineData("IOahuEvents<Query>? Title", "for a value that may be absent, make the value nullable, as in IOahuEvents<T?>.", "IOahuEvents<Query?> Title")]
    [InlineData("IOahuKeyedList<Row>? Title", "write IOahuKeyedList<T>, without the `?`.", "IOahuKeyedList<Row> Title")]
    public async Task A_nullable_stream_is_told_what_to_write_and_that_is_a_stream(string declared, string told, string written)
    {
        var nullable = Valid.Replace("IOahuState<string> Title", declared, StringComparison.Ordinal);
        var diagnostic = Assert.Single(await Diagnostics(nullable));
        Assert.Equal("OAHU009", diagnostic.Id);
        Assert.Equal(
            "Stream Title is nullable. A stream is never null: " + told,
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

        var asTold = Valid.Replace("IOahuState<string> Title", written, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Compiled(asTold).GetDiagnostics(TestContext.Current.CancellationToken),
            compilers => compilers.Severity >= DiagnosticSeverity.Warning);
        Assert.Empty(await Diagnostics(asTold));
    }

    [Fact]
    public void The_compiler_warns_of_a_keyed_list_of_a_nullable_row()
    {
        var source = Valid.Replace("IOahuKeyedList<Row> Rows", "IOahuKeyedList<Row?> Rows", StringComparison.Ordinal);

        var warning = Assert.Single(
            Compiled(source).GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8631", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
    }

    [Fact]
    public void Every_rule_has_a_diagnostic_with_its_own_ID()
    {
        var ids = new ContractAnalyzer().SupportedDiagnostics.Select(rule => rule.Id).ToArray();

        Assert.Equal(Enumerable.Range(1, 43).Select(number => $"OAHU{number:000}"), ids);
    }

    private const string Shared = """
        using AdamE.Oahu;

        public sealed record Widget(float Ratio);
        """;

    private const string Consumers = """
        using AdamE.Oahu;

        [OahuContract]
        public interface IFirst
        {
            IOahuState<Widget> Widget { get; }
        }

        [OahuContract]
        public interface ISecond
        {
            IOahuState<Widget> Widget { get; }
        }
        """;

    // A problem of a record or an enum two contracts use is that type's: it is reported once, on what breaks the rule, in
    // a build and in the analysis of the type's own document, which an editor runs while it is open.
    [Theory]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019 Widget.cs Ratio")]
    [InlineData("public sealed record Widget(int Café);", "OAHU039 Widget.cs Café")]
    [InlineData("public sealed record Widget(int _Ratio);", "OAHU040 Widget.cs _Ratio")]
    [InlineData("public sealed record Widget(kind Kind);\npublic enum kind { One }", "OAHU041 Widget.cs kind")]
    [InlineData("public abstract record Widget\n{\n    public sealed record WIDGET() : Widget;\n}", "OAHU042 Widget.cs WIDGET")]
    public async Task A_problem_of_a_type_in_its_own_document_is_reported_once_there(string declarations, string expected)
    {
        var shared = CSharpSyntaxTree.ParseText(Shared.Replace("public sealed record Widget(float Ratio);", declarations, StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [shared, consumers]).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal([expected], Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal([expected], Described(await InDocument(analyzed, shared)));
        Assert.Empty(await InDocument(analyzed, consumers));
    }

    // Two types with one name break no rule alone: each contract that uses both does. So the problem is each contract's,
    // on the stream through which it reaches the second, and names the contract.
    [Fact]
    public async Task Two_types_with_one_name_are_a_problem_of_each_contract_that_uses_both()
    {
        var shared = CSharpSyntaxTree.ParseText(
            Shared.Replace("public sealed record Widget(float Ratio);",
                "public sealed record Widget(Kind Kind, KIND Other);\npublic enum Kind { One }\npublic enum KIND { Two }", StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [shared, consumers]).WithAnalyzers([new ContractAnalyzer()]);

        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["OAHU022 Contracts.cs Widget", "OAHU022 Contracts.cs Widget"], Described(diagnostics));
        Assert.Equal(
            ["Contract IFirst uses the types Kind and KIND,", "Contract ISecond uses the types Kind and KIND,"],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split(" whose")[0])
                .Order(StringComparer.Ordinal));
        Assert.Empty(await InDocument(analyzed, shared));
        Assert.Equal(["OAHU022 Contracts.cs Widget", "OAHU022 Contracts.cs Widget"], Described(await InDocument(analyzed, consumers)));
    }

    // A diagnostic can only be on the compilation's own source. A problem of a record from another project, a compiled
    // assembly or a reference assembly is reported on each stream that uses it, and the contract's own problems are still reported.
    [Theory]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsProject)]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsAssembly)]
    [InlineData("public sealed record Widget(float Ratio);", "OAHU019", Referenced.AsReferenceAssembly)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsProject)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsAssembly)]
    [InlineData("public sealed record Widget(int Café);", "OAHU039", Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_outside_the_compilation_is_reported_on_each_stream_that_uses_it(
        string declarations, string rule, Referenced how)
    {
        var consumers = CSharpSyntaxTree.ParseText(Consumers.Replace("IOahuState<Widget> Widget { get; }\n}\n\n[OahuContract]",
            "IOahuState<Widget> Widget { get; }\n    int Save();\n}\n\n[OahuContract]", StringComparison.Ordinal), path: "Contracts.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [consumers]).AddReferences(Refer(LibraryOf(declarations), how)).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(
            ["OAHU012 Contracts.cs Save", $"{rule} Contracts.cs Widget", $"{rule} Contracts.cs Widget"],
            Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
    }

    // When a record of the compilation has the field that uses it, the problem is on that field: it is the record's,
    // reported once, in the record's own document, however many contracts use the record.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_outside_the_compilation_is_reported_on_the_field_that_uses_it(Referenced how)
    {
        var holder = CSharpSyntaxTree.ParseText("public sealed record Holder(int Count, Widget Held);", path: "Holder.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(Consumers.Replace("IOahuState<Widget> Widget", "IOahuState<Holder> Holder", StringComparison.Ordinal),
            path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [holder, consumers]).AddReferences(Refer(Library, how)).WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await InDocument(analyzed, holder)));
        Assert.Empty(await InDocument(analyzed, consumers));
    }

    // The nearest use may be outside the compilation too: a record there holds the one with the problem. The problem is
    // then on the nearest use that is in the compilation, which is the field of a record here, or else the stream.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_problem_of_a_record_held_outside_the_compilation_is_reported_on_the_nearest_use_inside_it(Referenced how)
    {
        var library = Compile("Library", [CSharpSyntaxTree.ParseText(
            Shared + "\npublic sealed record Crate(Widget Inside);\npublic sealed record Pallet(Crate Top);",
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        var holder = CSharpSyntaxTree.ParseText("public sealed record Holder(int Count, Pallet Held);", path: "Holder.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        var consumers = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Pallet> Stacked { get; }
            }

            [OahuContract]
            public interface ISecond
            {
                IOahuState<Holder> Holder { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [holder, consumers])
            .AddReferences(Refer(library, how))
            .WithAnalyzers([new ContractAnalyzer()]);

        Assert.Equal(
            ["OAHU019 Contracts.cs Stacked", "OAHU019 Holder.cs Held"],
            Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Equal(["OAHU019 Holder.cs Held"], Described(await InDocument(analyzed, holder)));
        Assert.Equal(["OAHU019 Contracts.cs Stacked"], Described(await InDocument(analyzed, consumers)));
    }

    // The analyzer reads the contracts its compilation declares, and no other. A contract of a referenced project or
    // assembly is that project's to report. Here it breaks a rule there, and has the native name of a contract here,
    // and nothing is reported here.
    [Theory]
    [InlineData(Referenced.AsProject)]
    [InlineData(Referenced.AsAssembly)]
    [InlineData(Referenced.AsReferenceAssembly)]
    public async Task A_contract_outside_the_compilation_is_not_read(Referenced how)
    {
        var library = Compile("Library", [CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<float> Ratio { get; }
            }
            """, path: "Library.cs", cancellationToken: TestContext.Current.CancellationToken)]);
        Assert.Equal(
            ["OAHU019 Library.cs Ratio"],
            Described(await library.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));

        var contracts = CSharpSyntaxTree.ParseText(
            """
            using AdamE.Oahu;

            namespace Here;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<int> Count { get; }
            }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = Compile("Contracts", [contracts])
            .AddReferences(Refer(library, how))
            .WithAnalyzers([new ContractAnalyzer()]);

        Assert.Empty(Described(await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        Assert.Empty(Described(await InDocument(analyzed, contracts)));
    }

    /// <summary>
    /// How a compilation is given what it refers to: as a project of the same solution, which an editor hands over with
    /// its source; as a compiled assembly; or as a reference assembly, which a build hands the compiler.
    /// </summary>
    public enum Referenced
    {
        AsProject,
        AsAssembly,
        AsReferenceAssembly,
    }

    // The record with a problem, in a library of its own.
    private static CSharpCompilation Library => LibraryOf("public sealed record Widget(float Ratio);");

    private static CSharpCompilation LibraryOf(string declarations) =>
        Compile("Library", [CSharpSyntaxTree.ParseText(
            Shared.Replace("public sealed record Widget(float Ratio);", declarations, StringComparison.Ordinal),
            path: "Widget.cs", cancellationToken: TestContext.Current.CancellationToken)]);

    private static MetadataReference Refer(CSharpCompilation library, Referenced how)
    {
        if (how == Referenced.AsProject)
            return library.ToMetadataReference();

        using var image = new MemoryStream();
        var emitted = library.Emit(
            image,
            options: new EmitOptions(
                metadataOnly: how == Referenced.AsReferenceAssembly, includePrivateMembers: how != Referenced.AsReferenceAssembly),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // What the analysis of one document reports, which an editor runs while the document is open.
    private static Task<ImmutableArray<Diagnostic>> InDocument(CompilationWithAnalyzers analyzed, SyntaxTree document) =>
        analyzed.GetAnalyzerSemanticDiagnosticsAsync(
            analyzed.Compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken);

    private static string[] Described(ImmutableArray<Diagnostic> diagnostics) =>
        [.. diagnostics.Select(diagnostic => diagnostic.Location.SourceTree is { } tree
                ? $"{diagnostic.Id} {tree.FilePath} {tree.GetText().ToString(diagnostic.Location.SourceSpan)}"
                : $"{diagnostic.Id} {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")
            .Order(StringComparer.Ordinal)];

    private static CSharpCompilation Compile(string name, SyntaxTree[] trees) =>
        CSharpCompilation.Create(
            name, trees, References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static string Indented(string text) => text.Replace("\n", "\n    ", StringComparison.Ordinal);

    private static async Task<ImmutableArray<Diagnostic>> Diagnostics(string source) =>
        await Compiled(source).WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    private static CSharpCompilation Compiled(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
}
