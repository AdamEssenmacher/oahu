using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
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
    [InlineData("IVirtualPositionalInit", "OAHU002", "OAHU002", "Key")]
    [InlineData("IRequiredPositionalInit", "OAHU002", "OAHU002", "Text")]
    [InlineData("IObsoletePositionalInit", "OAHU002", "OAHU002", "Text")]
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

    // A record struct from Roslyn 4.0 or 4.1, the first C# 10 compilers, has no mark of the compiler's and is not told
    // from an ordinary struct, so it is no record to these rules: LegacyMutable has no diagnostic of theirs. The contract
    // model refuses such a struct as not a value, OAHU019, which this analyzer does not report.
    [Theory]
    [InlineData("CSharp9", "LegacyItem", null)]
    [InlineData("CSharp9", "LegacyUnion", null)]
    [InlineData("CSharp9", "LegacyMarkedUnion", null)]
    [InlineData("CSharp9", "LegacySubsetUnion", null)]
    [InlineData("CSharp9", "LegacyFieldlessUnion", "OAHU002")]
    [InlineData("CSharp9", "LegacyFieldlessUnionWithDeconstruct", "OAHU002")]
    [InlineData("CSharp9", "LegacyNonPositionalInit", "OAHU002")]
    [InlineData("CSharp9", "LegacySubsetEnvelope", "OAHU001")]
    [InlineData("CSharp9", "LegacyReorderedUnion", null)]
    [InlineData("CSharp9", "LegacyReorderedEnvelope", "OAHU001")]
    [InlineData("CSharp9", "LegacyEnvelope", "OAHU001")]
    [InlineData("CSharp10", "LegacyMutable", null)]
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

    [Theory]
    [InlineData("string Name")]
    [InlineData("in string Name")]
    [InlineData("ref readonly string Name")]
    public async Task Ignores_a_marked_deconstruct_overload_that_does_not_match_a_constructor(string positionalParameter)
    {
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Item> Current { get; } }
            """, cancellationToken: TestContext.Current.CancellationToken);
        var values = CSharpSyntaxTree.ParseText($$"""
            public sealed record Item({{positionalParameter}})
            {
                [System.Runtime.CompilerServices.CompilerGenerated]
                public void Deconstruct(out int Length) => Length = Name.Length;
            }
            """, cancellationToken: TestContext.Current.CancellationToken);

        await AssertDiagnostic(Compile("Source", contract, values), null);
        var library = Compile("Library", values);
        var consumer = Compile("Consumer", contract);
        foreach (var assembly in new[] { EmitAssembly(library), EmitAssembly(library, referenceOnly: false) })
            await AssertDiagnostic(consumer.AddReferences(assembly), null);
    }

    [Fact]
    public async Task Prefers_positional_properties_when_a_marked_deconstruct_matches_a_protected_constructor()
    {
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Row> Current { get; } }
            """, cancellationToken: TestContext.Current.CancellationToken);
        var values = CSharpSyntaxTree.ParseText("""
            public abstract record Row(string Key)
            {
                public record Item(string Key, string Name) : Row(Key)
                {
                    protected Item(int Count) : this("", Count.ToString()) { }
                    public int Count => Name.Length;
                    [System.Runtime.CompilerServices.CompilerGenerated]
                    public void Deconstruct(out int Count) => Count = this.Count;
                }
            }
            """, cancellationToken: TestContext.Current.CancellationToken);

        await AssertDiagnostic(Compile("Source", contract, values), null);
        var library = Compile("Library", values);
        var consumer = Compile("Consumer", contract);
        foreach (var assembly in new[] { EmitAssembly(library), EmitAssembly(library, referenceOnly: false) })
            await AssertDiagnostic(consumer.AddReferences(assembly), null);
    }

    [Theory]
    [InlineData("string Name", "\"\"")]
    [InlineData("string Name, string Key", "\"\", \"\"")]
    public async Task A_deconstruct_with_different_fields_does_not_hide_declared_accessors(
        string primaryParameters, string primaryArguments)
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public interface IView { IOahuState<Item> Current { get; } }
            """, cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText($$"""
            public abstract record Item({{primaryParameters}})
            {
                protected Item(int Count, int Size) : this({{primaryArguments}}) { }
                public int Count { get; init; }
                public int Size { get; init; }

                [System.Runtime.CompilerServices.CompilerGenerated]
                public void Deconstruct(out int Count, out int Size) => (Count, Size) = (this.Count, this.Size);
            }
            """, cancellationToken: token);
        var library = Compile("Library", value);
        var consumer = Compile("Consumer", contract);

        foreach (var assembly in new[] { EmitAssembly(library), EmitAssembly(library, referenceOnly: false) })
        {
            var diagnostics = await GetDiagnostics(consumer.AddReferences(assembly));
            Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU002" &&
                diagnostic.GetMessage().Contains("Item.Count", StringComparison.Ordinal));
            Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU002" &&
                diagnostic.GetMessage().Contains("Item.Size", StringComparison.Ordinal));
        }
    }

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

        await AssertDiagnostic(Compile("Source", contract, propertyTarget), null);
        await AssertDiagnostic(Compile("Source", contract, accessorTarget), "OAHU002", "Name");

        // Both declarations emit the annotation on the same accessor parameter or return value.
        var consumer = Compile("Consumer", contract);
        foreach (var value in new[] { propertyTarget, accessorTarget })
        {
            var library = Compile("Library", value);
            await AssertDiagnostic(consumer.AddReferences(EmitAssembly(library)), null);
            await AssertDiagnostic(consumer.AddReferences(EmitAssembly(library, referenceOnly: false)), null);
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

        foreach (var compilation in new[]
        {
            consumer.AddSyntaxTrees(value),
            consumer.AddReferences(EmitAssembly(values)),
            consumer.AddReferences(EmitAssembly(values, referenceOnly: false)),
        })
        {
            var diagnostics = await GetDiagnostics(compilation.WithOptions(options));
            Assert.Collection(diagnostics.OrderBy(diagnostic => diagnostic.Id, StringComparer.Ordinal),
                setter =>
                {
                    Assert.Equal("OAHU001", setter.Id);
                    Assert.Contains("Reading.Value", setter.GetMessage(), StringComparison.Ordinal);
                },
                init =>
                {
                    Assert.Equal("OAHU002", init.Id);
                    Assert.Contains("Reading.Y", init.GetMessage(), StringComparison.Ordinal);
                });
        }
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

    [Theory]
    [InlineData("public record Item { public int Count { get; set; } }",
        "public record Item { public int Count { get; } }", "OAHU001", "Count")]
    [InlineData("public record Item { public int Count { get; init; } }",
        "public record Item { public int Count { get; } }", "OAHU002", "Count")]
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
        var analyzer = new ContractRecordAnalyzer();

        var diagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, invalid, analyzer));
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(target, DiagnosticText(diagnostic));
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
        var declaration = CSharpSyntaxTree.ParseText("public partial record Item;",
            path: "Item.cs", cancellationToken: token);
        var members = CSharpSyntaxTree.ParseText("public partial record Item { public int Count { get; set; } }",
            path: "Item.Members.cs", cancellationToken: token);
        var compilation = Compile("Partial", contract, declaration, members);
        var analyzer = new ContractRecordAnalyzer();

        var diagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, members, analyzer));
        Assert.Equal("OAHU001", diagnostic.Id);
        Assert.Equal("Count", DiagnosticText(diagnostic));
        Assert.Empty(await GetDocumentDiagnostics(compilation, declaration, analyzer));
        await AssertDiagnostic(compilation, "OAHU001", "Count");
    }

    [Theory]
    [InlineData("")]
    [InlineData("partial ")]
    public async Task Reports_a_referenced_setter_on_a_single_declaration_interface(string modifier)
    {
        var token = TestContext.Current.CancellationToken;
        var contract = CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;
            [OahuContract]
            public {{modifier}}interface IView { IOahuState<Item> Current { get; } }
            """, path: "Contract.cs", cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText("""
            public record Item { public int Count { get; set; } }
            """, path: "Item.cs", cancellationToken: token);
        var compilation = Compile("Consumer", contract).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));

        var diagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, contract, new ContractRecordAnalyzer()));
        Assert.Equal("OAHU001", diagnostic.Id);
        Assert.Equal("IView", DiagnosticText(diagnostic));
    }

    [Theory]
    [InlineData("public record Item { public int Count { get; set; } }", "OAHU001", false)]
    [InlineData("public record Item { public int Count { get; set; } }", "OAHU001", true)]
    [InlineData("public record Item { public int Count { get; init; } }", "OAHU002", false)]
    [InlineData("public record Item { public int Count { get; init; } }", "OAHU002", true)]
    [InlineData("public record struct Item(int Count);", "OAHU003", false)]
    [InlineData("public record struct Item(int Count);", "OAHU003", true)]
    public async Task Reports_a_referenced_violation_on_the_member_of_a_partial_contract(
        string valueDeclaration, string id, bool membersFirst)
    {
        var token = TestContext.Current.CancellationToken;
        var declaration = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public partial interface IView { }
            """, path: "Contract.cs", cancellationToken: token);
        var members = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            public partial interface IView { IOahuState<Item> Current { get; } }
            """, path: "Contract.Members.cs", cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText(valueDeclaration, path: "Item.cs", cancellationToken: token);
        var compilation = (membersFirst ? Compile("Consumer", members, declaration) : Compile("Consumer", declaration, members))
            .AddReferences(EmitAssembly(Compile("ItemAssembly", value)));
        var analyzer = new ContractRecordAnalyzer();

        var diagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, members, analyzer));
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal("Current", DiagnosticText(diagnostic));
        Assert.Equal(id, Assert.Single(await GetDocumentDiagnostics(compilation, members, analyzer,
            filterSpan: diagnostic.Location.SourceSpan)).Id);
        Assert.Empty(await GetDocumentDiagnostics(compilation, declaration, analyzer));
        await AssertDiagnostic(compilation, id, "Current");
    }

    [Fact]
    public async Task Reports_each_referenced_violation_once_per_partial_declaration_that_reaches_it()
    {
        var token = TestContext.Current.CancellationToken;
        var streams = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public partial interface IView { }
            public partial interface IView
            {
                IOahuState<Item> Current { get; }
                IOahuEvents<Item> Changes { get; }
            }
            """, path: "Contract.cs", cancellationToken: token);
        var methods = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            public partial interface IView { void Send(OahuList<Wrapper> values); }
            public record Wrapper(Item Value);
            """, path: "Contract.Methods.cs", cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText("public record Item { public int Count { get; set; } }",
            path: "Item.cs", cancellationToken: token);
        var compilation = Compile("Consumer", streams, methods).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));
        var analyzer = new ContractRecordAnalyzer();

        var streamDiagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, streams, analyzer));
        Assert.Equal("OAHU001", streamDiagnostic.Id);
        Assert.Contains(DiagnosticText(streamDiagnostic), new[] { "Current", "Changes" });

        var methodDiagnostic = Assert.Single(await GetDocumentDiagnostics(compilation, methods, analyzer));
        Assert.Equal("OAHU001", methodDiagnostic.Id);
        Assert.Equal("Send", DiagnosticText(methodDiagnostic));

        var diagnostics = await GetDiagnostics(compilation);
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU001", diagnostic.Id));
    }

    [Theory]
    [InlineData(false, "Current")]
    [InlineData(true, null)]
    public async Task A_member_pragma_preserves_the_error_if_another_consumer_in_the_part_is_unsuppressed(
        bool suppressCurrent, string? expectedLocation)
    {
        var token = TestContext.Current.CancellationToken;
        var declaration = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;
            [OahuContract]
            public partial interface IView { }
            """, path: "Contract.cs", cancellationToken: token);
        var current = suppressCurrent
            ? """
              #pragma warning disable OAHU001
              IOahuState<Wrapper> Current { get; }
              #pragma warning restore OAHU001
              """
            : "IOahuState<Wrapper> Current { get; }";
        var members = CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;
            public partial interface IView
            {
                {{current}}
                IOahuState<int> Other { get; }
            #pragma warning disable OAHU001
                IOahuEvents<Item> Changes { get; }
            #pragma warning restore OAHU001
            }
            public record Wrapper(Item Value);
            """, path: "Contract.Members.cs", cancellationToken: token);
        var value = CSharpSyntaxTree.ParseText("public record Item { public int Count { get; set; } }",
            path: "Item.cs", cancellationToken: token);
        var compilation = Compile("Consumer", declaration, members).AddReferences(EmitAssembly(Compile("ItemAssembly", value)));

        await AssertDiagnostic(compilation, expectedLocation is null ? null : "OAHU001", expectedLocation);

        var analyzer = new ContractRecordAnalyzer();
        var diagnostics = await GetDocumentDiagnostics(compilation, members, analyzer);
        if (expectedLocation is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU001", diagnostic.Id);
        Assert.Equal(expectedLocation, DiagnosticText(diagnostic));
        Assert.Equal("OAHU001", Assert.Single(await GetDocumentDiagnostics(compilation, members, analyzer,
            filterSpan: diagnostic.Location.SourceSpan)).Id);
    }

    private static async Task<ImmutableArray<Diagnostic>> GetDocumentDiagnostics(
        CSharpCompilation compilation, SyntaxTree document, ContractRecordAnalyzer analyzer, TextSpan? filterSpan = null)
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
