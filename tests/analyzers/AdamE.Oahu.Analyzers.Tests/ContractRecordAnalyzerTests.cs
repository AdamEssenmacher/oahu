using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

public sealed class ContractRecordAnalyzerTests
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

    [Theory]
    [InlineData("IValid", null, null, null)]
    [InlineData("IPositionalSetter", "OAHU001", "OAHU001", "Name")]
    [InlineData("IBaseSetter", "OAHU001", "OAHU001", "Level")]
    [InlineData("ICaseIndexer", "OAHU001", "OAHU001", "this")]
    [InlineData("IComputedInit", "OAHU002", "OAHU002", "Upper")]
    [InlineData("IExplicitPositionalInit", "OAHU002", null, "Text")]
    [InlineData("IHiddenPositionalInit", "OAHU002", "OAHU002", "Key")]
    [InlineData("IReferencedInternalSetter", "OAHU001", null, "Name")]
    [InlineData("IMutableStruct", "OAHU003", "OAHU003", "MutableReading")]
    [InlineData("IPrivateSetter", "OAHU001", "OAHU001", "Computed")]
    [InlineData("IReferencedPrivateSetter", "OAHU001", null, "Computed")]
    public async Task Each_contract_has_its_expected_diagnostic_in_source_and_metadata(
        string contract, string? sourceId, string? metadataId, string? member)
    {
        // Leave the other values in the input, but analyze only the specified contract as a root.
        var interfaces = Contracts.DescendantNodes().OfType<InterfaceDeclarationSyntax>().ToArray();
        Assert.Single(interfaces, declaration => declaration.Identifier.ValueText == contract);
        var declarations = Contracts.RemoveNodes(
            interfaces.Where(declaration => declaration.Identifier.ValueText != contract), SyntaxRemoveOptions.KeepNoTrivia)!;
        var tree = CSharpSyntaxTree.Create(declarations, path: "Contracts.cs");

        var source = Compile("ContractWithSourceValues", tree, Values);
        await AssertDiagnostic(source, sourceId, member);

        var consumer = Compile("ContractWithReferencedValues", tree);
        foreach (var assembly in new[] { ReferenceValues.Value, ImplementationValues.Value })
            await AssertDiagnostic(consumer.AddReferences(assembly), metadataId, contract == "IPrivateSetter" ? member : contract);
    }

    [Theory]
    [InlineData("CSharp9", "LegacyItem", null)]
    [InlineData("CSharp9", "LegacyEnvelope", "OAHU001")]
    [InlineData("CSharp10", "LegacyMutable", "OAHU003")]
    [InlineData("CSharp10", "LegacyReading", null)]
    [InlineData("CSharp10", "Ordinary", null)]
    public async Task Checks_records_imported_from_legacy_compilers(string assembly, string value, string? expectedId)
    {
        var contract = CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<{{value}}> Current { get; } }
            """, cancellationToken: TestContext.Current.CancellationToken);
        var reference = MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", assembly + ".dll"));
        await AssertDiagnostic(Compile("Consumer", contract).AddReferences(reference), expectedId, "IView");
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
                public int Count { get; private set; } = Count;
            }
            """, cancellationToken: TestContext.Current.CancellationToken);
        await AssertDiagnostic(Compile("RecursiveRow", tree), "OAHU001", "Count");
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
        await AssertDiagnostic(Compile("ComputedGetter", tree), null);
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
                public int Count { get; set; } = Count;
            }
            """, path: "Value.g.cs", cancellationToken: TestContext.Current.CancellationToken);
        await AssertDiagnostic(Compile("GeneratedValue", contract, value), "OAHU001");
    }

    [Fact]
    public async Task Reports_a_shared_setter_once_in_source_and_at_each_contract_for_a_referenced_value()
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
                public int Count { get; set; } = Count;
            }
            """, path: "Item.cs", cancellationToken: TestContext.Current.CancellationToken);

        await AssertDiagnostic(Compile("SharedSource", contracts, value), "OAHU001", "Count");

        var metadata = Compile("SharedMetadata", contracts).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));
        var diagnostics = await GetDiagnostics(metadata);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU001", diagnostic.Id));
        Assert.Equal(["IFirst", "ISecond"], diagnostics.Select(DiagnosticText).Order(StringComparer.Ordinal));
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
        return await compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new ContractRecordAnalyzer())).GetAnalyzerDiagnosticsAsync(token);
    }

    private static async Task AssertDiagnostic(CSharpCompilation compilation, string? expectedId, string? expectedLocation = null)
    {
        var diagnostics = await GetDiagnostics(compilation);
        if (expectedId is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expectedId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.True(diagnostic.Location.IsInSource);
        if (expectedLocation is not null)
            Assert.Equal(expectedLocation, DiagnosticText(diagnostic));
    }

    private static string DiagnosticText(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan);
}
