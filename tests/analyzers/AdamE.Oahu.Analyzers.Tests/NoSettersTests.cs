using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

public sealed class NoSettersTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    private static readonly SyntaxTree Values = ReadFixture("Values.cs");
    private static readonly CompilationUnitSyntax Contracts = ReadFixture("Contracts.cs").GetCompilationUnitRoot();
    private static readonly Lazy<MetadataReference> ReferenceValues = new(() =>
        EmitAssembly(Compile("FixtureValues", Values)));
    private static readonly Lazy<MetadataReference> ImplementationValues = new(() =>
        EmitAssembly(Compile("FixtureValues", Values), referenceOnly: false));

    private static MetadataReference EmitAssembly(CSharpCompilation values, bool referenceOnly = true)
    {
        using var stream = new MemoryStream();
        var result = values.Emit(stream, options: referenceOnly ? new EmitOptions(metadataOnly: true, includePrivateMembers: false) : null);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    // The table of the conformance cases: what each root breaks with its values in source, and with them in a referenced
    // assembly, where a problem is on the stream or parameter that uses the value.
    [Theory]
    [InlineData("IValid", "", "")]
    [InlineData("IPositionalSetter", "OAHU001 Name, OAHU025 Name", "OAHU001 History, OAHU025 History")]
    [InlineData("IBaseSetter", "OAHU001 Level", "OAHU001 Signals")]
    [InlineData("ICaseIndexer", "OAHU001 this", "OAHU001 command")]
    [InlineData("IComputedInit", "OAHU002 Upper", "OAHU002 Current")]
    [InlineData("IExplicitPositionalInit", "OAHU002 Text, OAHU025 Text", "")]
    [InlineData("IVirtualPositionalInit", "OAHU002 Key, OAHU025 Key", "OAHU002 Current, OAHU025 Current")]
    [InlineData("IRequiredPositionalInit", "OAHU002 Text, OAHU025 Text, OAHU029 Text", "OAHU002 Current, OAHU025 Current, OAHU029 Current")]
    [InlineData("IObsoletePositionalInit", "OAHU002 Text, OAHU025 Text", "OAHU002 Current, OAHU025 Current")]
    [InlineData("IHiddenPositionalInit", "OAHU002 Key, OAHU025 Key", "OAHU002 Current, OAHU025 Current")]
    [InlineData("IReferencedInternalSetter", "OAHU001 Name, OAHU025 Name", "OAHU025 Current")]
    [InlineData("IMutableStruct", "OAHU003 MutableReading", "OAHU003 reading")]
    [InlineData("IPrivateSetterInSource", "OAHU001 Computed", "OAHU001 Computed")]
    [InlineData("IPrivateSetterInValues", "OAHU001 Computed", "")]
    public async Task Each_contract_has_its_expected_diagnostics_in_source_and_with_referenced_values(
        string contract, string inSource, string referenced)
    {
        // Leave the other values in the input, but analyze only the specified contract as a root.
        var interfaces = Contracts.DescendantNodes().OfType<InterfaceDeclarationSyntax>().ToArray();
        Assert.Single(interfaces, declaration => declaration.Identifier.ValueText == contract);
        var declarations = Contracts.RemoveNodes(
            interfaces.Where(declaration => declaration.Identifier.ValueText != contract), SyntaxRemoveOptions.KeepNoTrivia)!;
        var tree = CSharpSyntaxTree.Create(declarations, path: "Contracts.cs");

        Assert.Equal(inSource, await Described(Compile("ContractWithSourceValues", tree, Values)));

        var consumer = Compile("ContractWithReferencedValues", tree);
        foreach (var assembly in new[] { ReferenceValues.Value, ImplementationValues.Value })
            Assert.Equal(referenced, await Described(consumer.AddReferences(assembly)));
    }

    [Theory]
    [InlineData("IOahuEditable<Row?>")]
    [InlineData("IOahuKeyedList<Row>")]
    public async Task Finds_a_setter_in_a_recursive_row(string stream)
    {
        var tree = CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;
            [OahuContract]
            public interface IBoard { {{stream}} Rows { get; } }
            public sealed record Row(string Key, OahuList<Row> Children, Detail Item) : IOahuKeyed;
            public sealed record Detail(int Count)
            {
                public int Total { get => Count; private set { } }
            }
            """, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("OAHU001 Total", await Described(Compile("RecursiveRow", tree)));
    }

    // A positional parameter can put a nullability attribute on its property, and a compiled assembly has it on the
    // accessor, where a declared accessor has it too. So a redeclared property with one is told in source only.
    [Theory]
    [InlineData("AllowNull", "string Name", "get; [param: AllowNull] init;")]
    [InlineData("DisallowNull", "string? Name", "get; [param: DisallowNull] init;")]
    [InlineData("MaybeNull", "string Name", "[return: MaybeNull] get; init;")]
    [InlineData("NotNull", "string Name", "[return: NotNull] get; init;")]
    public async Task Distinguishes_nullability_annotations_on_redeclared_accessors_in_source(
        string attribute, string parameter, string accessors)
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Item> Current { get; } }
            """, cancellationToken: token);
        var propertyTarget = CSharpSyntaxTree.ParseText($$"""
            using System.Diagnostics.CodeAnalysis;
            public sealed record Item([property: {{attribute}}] {{parameter}});
            """, cancellationToken: token);
        var accessorTarget = CSharpSyntaxTree.ParseText($$"""
            using System.Diagnostics.CodeAnalysis;
            public sealed record Item({{parameter}})
            {
                public {{parameter}} { {{accessors}} } = Name;
            }
            """, cancellationToken: token);

        var conflicts = attribute is "AllowNull" or "MaybeNull";
        Assert.Equal(conflicts ? "OAHU038 Name" : "", await Described(Compile("Source", contract, propertyTarget)));
        Assert.Equal("OAHU002 Name, OAHU025 Name", await Described(Compile("Source", contract, accessorTarget)));

        // Both declarations emit the annotation on the same accessor parameter or return value.
        var consumer = Compile("Consumer", contract);
        foreach (var value in new[] { propertyTarget, accessorTarget })
        {
            var library = Compile("Library", value);
            Assert.Equal(conflicts ? "OAHU038 Current" : "", await Described(consumer.AddReferences(EmitAssembly(library))));
            Assert.Equal(conflicts ? "OAHU038 Current" : "", await Described(consumer.AddReferences(EmitAssembly(library, referenceOnly: false))));
        }
    }

    [Fact]
    public async Task Ignores_unrelated_values_returned_by_computed_getters()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IBoard { IOahuState<Row> Current { get; } }
            public sealed record Row(int Count)
            {
                public Helper Computed => new(Count);
            }
            public sealed record Helper(int Count)
            {
                public int Count { get; set; } = Count;
            }
            """, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("", await Described(Compile("ComputedGetter", tree)));
    }

    [Fact]
    public async Task Reports_a_setter_reached_from_a_contract_in_a_generated_value()
    {
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Item> Current { get; } }
            """, path: "Contract.cs", cancellationToken: TestContext.Current.CancellationToken);
        var value = CSharpSyntaxTree.ParseText("""
            // <auto-generated/>
            public sealed record Item(int Count)
            {
                public int Twice { get => Count * 2; set { } }
            }
            """, path: "Value.g.cs", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("OAHU001 Twice", await Described(Compile("GeneratedValue", contract, value)));
    }

    // OAHU003 covers the setters the compiler writes for a record struct that is not readonly, and no accessor that the
    // record declares: on such a struct the compiler's accessor is set, so a declared init is told from it, compiled too.
    [Fact]
    public async Task Suppressing_the_readonly_rule_preserves_explicit_accessor_errors()
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IMeter { IOahuState<Reading> Current { get; } }
            """, cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText("""
            public record struct Reading(int X, int Y)
            {
                public int Y { get; init; } = Y;
                public int Value { get => X; set { } }
            }
            """, cancellationToken: token);
        var values = Compile("MeterValues", value);
        var consumer = Compile("Consumer", contract);
        var options = consumer.Options.WithSpecificDiagnosticOptions(
            consumer.Options.SpecificDiagnosticOptions.Add("OAHU003", ReportDiagnostic.Suppress));

        Assert.Equal("OAHU001 Value, OAHU002 Y, OAHU003 Reading, OAHU025 Y", await Described(consumer.AddSyntaxTrees(value)));
        Assert.Equal("OAHU001 Value, OAHU002 Y, OAHU025 Y", await Described(consumer.AddSyntaxTrees(value).WithOptions(options)));
        foreach (var assembly in new[] { EmitAssembly(values), EmitAssembly(values, referenceOnly: false) })
        {
            var diagnostics = await GetDiagnostics(consumer.AddReferences(assembly).WithOptions(options));
            Assert.Equal(["OAHU001", "OAHU002", "OAHU025"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
            Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU001" &&
                diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith("Reading.Value, in MeterValues: Reading.Value has a set accessor.", StringComparison.Ordinal));
            Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU002" &&
                diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith("Reading.Y, in MeterValues: Reading.Y declares an init accessor.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Reports_a_shared_setter_once_in_source_and_on_each_stream_for_a_referenced_value()
    {
        var contracts = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IFirst { IOahuState<Item> Current { get; } }
            [OahuContract]
            public interface ISecond { IOahuEvents<Item> Changes { get; } }
            """, path: "Contracts.cs", cancellationToken: TestContext.Current.CancellationToken);
        var value = CSharpSyntaxTree.ParseText("""
            public sealed record Item(int Count)
            {
                public int Twice { get => Count * 2; set { } }
            }
            """, path: "Item.cs", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("OAHU001 Twice", await Described(Compile("SharedSource", contracts, value)));

        var metadata = Compile("SharedMetadata", contracts).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));
        Assert.Equal("OAHU001 Changes, OAHU001 Current", await Described(metadata));
        Assert.Equal("OAHU001 Changes, OAHU001 Current",
            string.Join(", ", (await GetDocumentDiagnostics(metadata, contracts, new ContractAnalyzer())).Select(Described).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("public sealed record Item { public int Count { get => 0; set { } } }",
        "public sealed record Item { public int Count { get => 0; } }", "OAHU001", "Count")]
    [InlineData("public sealed record Item { public int Count { get => 0; init { } } }",
        "public sealed record Item { public int Count { get => 0; } }", "OAHU002", "Count")]
    [InlineData("public record struct Item(int Count);",
        "public readonly record struct Item(int Count);", "OAHU003", "Item")]
    public async Task Reports_and_clears_errors_in_the_record_document(
        string invalidDeclaration, string validDeclaration, string id, string target)
    {
        var token = TestContext.Current.CancellationToken;
        var contracts = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IFirst { IOahuState<Item> Current { get; } }
            [OahuContract]
            public interface ISecond { IOahuEvents<Item> Changes { get; } }
            """, path: "Contracts.cs", cancellationToken: token);
        var invalid = CSharpSyntaxTree.ParseText(invalidDeclaration, path: "Item.cs", cancellationToken: token);
        var valid = CSharpSyntaxTree.ParseText(validDeclaration, path: "Item.cs", cancellationToken: token);
        var compilation = Compile("Source", contracts, invalid);
        var analyzer = new ContractAnalyzer();

        var diagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, invalid, analyzer));
        Assert.Equal($"{id} {target}", Described(diagnostic));
        Assert.Equal(id, Assert.Single(await GetDocumentDiagnostics(compilation, invalid, analyzer,
            filterSpan: diagnostic.Location.SourceSpan)).Id);
        Assert.Empty(await GetDocumentDiagnostics(compilation, contracts, analyzer));
        Assert.Empty(await GetDocumentDiagnostics(compilation.ReplaceSyntaxTree(invalid, valid), valid, analyzer));
        Assert.Empty(await GetDocumentDiagnostics(compilation.RemoveSyntaxTrees(contracts), invalid, analyzer));
    }

    [Fact]
    public async Task Reports_a_setter_in_its_part_of_a_partial_record()
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Item> Current { get; } }
            """, path: "Contract.cs", cancellationToken: token);
        var declaration = CSharpSyntaxTree.ParseText("public sealed partial record Item;",
            path: "Item.cs", cancellationToken: token);
        var members = CSharpSyntaxTree.ParseText("public sealed partial record Item { public int Count { get => 0; set { } } }",
            path: "Item.Members.cs", cancellationToken: token);
        var compilation = Compile("Partial", contract, declaration, members);
        var analyzer = new ContractAnalyzer();

        Assert.Equal("OAHU001 Count", Described(Assert.Single(await GetDocumentDiagnostics(compilation, members, analyzer))));
        Assert.Empty(await GetDocumentDiagnostics(compilation, declaration, analyzer));
        Assert.Equal("OAHU001 Count", await Described(compilation));
    }

    // A record of a referenced assembly is checked once for a contract, where the contract first reaches it.
    [Fact]
    public async Task Reports_a_referenced_setter_on_the_first_use_in_each_contract()
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView
            {
                IOahuState<Wrapper> Current { get; }
                IOahuEvents<Item> Changes { get; }
                void Send(OahuList<Item> values);
            }
            public sealed record Wrapper(Item Value);
            """, path: "Contract.cs", cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText("public sealed record Item(int N) { public int Count { get => N; set { } } }",
            path: "Item.cs", cancellationToken: token);
        var compilation = Compile("Consumer", contract).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));

        Assert.Equal("OAHU001 Value", await Described(compilation));
    }

    private static async Task<ImmutableArray<Diagnostic>> GetDocumentDiagnostics(
        CSharpCompilation compilation, SyntaxTree document, ContractAnalyzer analyzer, TextSpan? filterSpan = null)
    {
        var result = await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer))
            .GetAnalysisResultAsync(compilation.GetSemanticModel(document), filterSpan, TestContext.Current.CancellationToken);
        return result.SemanticDiagnostics.TryGetValue(document, out var diagnostics) &&
            diagnostics.TryGetValue(analyzer, out var localDiagnostics) ? localDiagnostics : [];
    }

    private static SyntaxTree ReadFixture(string name) =>
        CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)), path: name);

    private static CSharpCompilation Compile(string name, params SyntaxTree[] trees) =>
        CSharpCompilation.Create(name, trees, References, new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static async Task<ImmutableArray<Diagnostic>> GetDiagnostics(CSharpCompilation compilation)
    {
        var token = TestContext.Current.CancellationToken;
        var errors = compilation.GetDiagnostics(token).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Empty(errors);
        var diagnostics = await compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ContractAnalyzer())).GetAnalyzerDiagnosticsAsync(token);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.True(diagnostic.Location.IsInSource);
        });
        return diagnostics;
    }

    // Each diagnostic as its ID and the text it is on, in order.
    private static async Task<string> Described(CSharpCompilation compilation) =>
        string.Join(", ", (await GetDiagnostics(compilation)).Select(Described).Order(StringComparer.Ordinal));

    private static string Described(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}";
}
