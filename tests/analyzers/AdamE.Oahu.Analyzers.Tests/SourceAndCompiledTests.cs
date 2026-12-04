using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The model finds the same rules broken when it reads a contract from a compiled assembly as when it reads it from
/// source, so that the native code generator, which reads compiled assemblies, refuses what the analyzer refuses. The
/// rules that only source shows are listed here, one by one, and nothing else may differ.
/// </summary>
public sealed class SourceAndCompiledTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    // The field keyword is a preview feature of the compiler the tests run.
    private static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    private static readonly string[] NoProblem = ["IScreen: "];

    // What a compiled assembly shows instead, for each broken contract that it does not show as source does. Each is a
    // row of the table of rules that only source shows, on the contract model's page.
    private static readonly Dictionary<string, string[]> InCompiledOnly = new(StringComparer.Ordinal)
    {
        // A compiled assembly does not record that an interface was partial.
        ["a partial contract"] = NoProblem,

        // Nor does it show another assembly a contract's private member, which has a body or is static, and a reference
        // assembly leaves it out. The members that are numbered are never private, so they are all there.
        ["a private member with a body"] = NoProblem,
        ["a private static member"] = NoProblem,

        // Nor in which declaration of a partial union a case was, or that a case had two parts.
        ["a case in another declaration of the union"] = NoProblem,
        ["a case in another declaration of a union with no parameter list"] = NoProblem,
        ["a case declared in two parts"] = NoProblem,

        // Nor what a case passes to its union's constructor.
        ["a case that passes a changed value"] = NoProblem,
        ["a case that passes a value with !"] = NoProblem,
        ["a case that passes another parameter"] = NoProblem,

        // What is private does not show to another assembly, and a reference assembly leaves it out. Nor does what is
        // internal show to an assembly without friend access, as the one that reads here is.
        ["an internal setter"] = NoProblem,
        ["a private setter"] = NoProblem,
        ["a private field"] = NoProblem,
        ["a private stored property"] = NoProblem,
        ["a stored EqualityContract"] = NoProblem,
        ["a copy constructor of its own"] = NoProblem,
        ["a property that stores through the field keyword"] = NoProblem,
        ["a property whose getter keeps a value in its field"] = NoProblem,

        // A positional property that is redeclared as the compiler would have written it looks like the compiler's. With
        // a private setter, it looks like one with no setter, which the compiler's never is.
        ["a redeclared positional property"] = NoProblem,
        ["a redeclared positional property with a private setter"] = ["IScreen: OAHU025"],

        // A record that declares the Deconstruct the compiler would have written shows no fields, so it is refused, but
        // as a record with no parameter list whose properties are all its own.
        ["a Deconstruct of the primary constructor's parameters"] = ["IScreen: OAHU002 OAHU025 OAHU028"],
        ["a Deconstruct with renamed parameters"] = ["IScreen: OAHU002 OAHU025 OAHU028"],
        ["a Deconstruct that differs in nullability"] = ["IScreen: OAHU002 OAHU025 OAHU028"],
    };

    public static TheoryData<string, string> Broken =>
        new(ContractAnalyzerTests.BrokenSources.Concat(ValueDeclarationTests.BrokenSources).Concat(ValueGraphTests.BrokenSources)
            .Concat(NameTests.BrokenSources)
            .Select(broken => (broken.What, broken.Source)));

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_breaks_the_same_rules_read_from_a_compiled_assembly(string what, string source)
    {
        var compilation = Compile("Contracts", source);
        var inSource = Rules(compilation);

        foreach (var metadataOnly in new[] { false, true })
        {
            var reading = CSharpCompilation.Create(
                "Reading", [], [.. References, Emitted(compilation, metadataOnly)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var expected = InCompiledOnly.TryGetValue(what, out var differs) ? differs : inSource;
            Assert.Equal(expected, Rules(reading));
        }
    }

    // A contract's members that are not public are numbered too, and a compiled assembly shows them to any assembly,
    // a reference assembly included: the contract's signature is the same wherever it is read.
    [Fact]
    public void A_contracts_internal_members_are_read_from_a_compiled_assembly()
    {
        var compilation = Compile("Contracts", """
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<int> Count { get; }
                internal IOahuEditable<int> Level { get; }
                internal void Step();
                protected internal void Hop();
                void Save();
            }
            """);
        var inSource = Signature(compilation);
        Assert.Contains("member 1 method Step()", inSource, StringComparison.Ordinal);

        foreach (var metadataOnly in new[] { false, true })
        {
            var reading = CSharpCompilation.Create(
                "Reading", [], [.. References, Emitted(compilation, metadataOnly)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            Assert.Equal(inSource, Signature(reading));
        }
    }

    private static string Signature(Compilation compilation)
    {
        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IScreen")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.Empty(problems);
        return model!.Signature;
    }

    // Generated code is in the contract's assembly, wherever the model is read from. So what is internal to that assembly
    // is accessible to it, and a type there that derives from a union of another assembly, outside the union, is found.
    [Fact]
    public void Access_is_from_the_contracts_assembly_when_it_is_read_from_a_compiled_assembly()
    {
        var values = Compile("Values", """
            public abstract record Shape
            {
                public sealed record Dot(int N) : Shape;
            }
            """);
        var library = Emitted(values, metadataOnly: false);
        var compilation = Compile("Contracts", """
            using AdamE.Oahu;

            [OahuContract]
            internal interface IScreen
            {
                IOahuState<Item> Item { get; }
            }

            [OahuContract]
            public interface IPicker
            {
                IOahuState<Pick> Pick { get; }
            }

            [OahuContract]
            public interface IShaper
            {
                IOahuState<Shape> Shape { get; }
            }

            internal sealed record Item(int N);

            public abstract record Pick
            {
                public sealed record A(int N) : Pick;
            }

            internal sealed record Beside(int N) : Pick;

            internal sealed record Line(int N) : Shape;
            """, library);
        string[] expected = ["IPicker: OAHU030", "IScreen: ", "IShaper: OAHU030"];
        Assert.Equal(expected, Rules(compilation));

        foreach (var metadataOnly in new[] { false, true })
        {
            var reading = CSharpCompilation.Create(
                "Reading", [], [.. References, library, Emitted(compilation, metadataOnly)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            Assert.Equal(expected, Rules(reading));
        }
    }

    private static CSharpCompilation Compile(string name, string source, params MetadataReference[] more) =>
        CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source, Parse, cancellationToken: TestContext.Current.CancellationToken)],
            [.. References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The compilation's assembly: the assembly itself, or a reference assembly, which has no private member.
    private static MetadataReference Emitted(CSharpCompilation compilation, bool metadataOnly)
    {
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, options: new EmitOptions(metadataOnly: metadataOnly, includePrivateMembers: !metadataOnly),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // The rules each contract of the assembly named Contracts breaks, as "contract: rules", in order.
    private static string[] Rules(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        var assembly = compilation.AssemblyName == "Contracts"
            ? compilation.Assembly
            : compilation.SourceModule.ReferencedAssemblySymbols.Single(referenced => referenced.Name == "Contracts");
        return [.. Types(assembly.GlobalNamespace).Where(values.IsContract)
            .Select(contract => $"{contract.Name}: " + string.Join(" ", ContractModelBuilder
                .Build(contract, values, TestContext.Current.CancellationToken).Problems
                .Select(problem => problem.Rule).Distinct().Order(StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol container) =>
        container.GetMembers().SelectMany(member => member switch
        {
            INamespaceSymbol @namespace => Types(@namespace),
            INamedTypeSymbol type => Types(type).Prepend(type),
            _ => [],
        });
}
