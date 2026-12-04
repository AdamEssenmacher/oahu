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

    // What a compiled assembly shows instead, for each broken contract that it does not show as source does.
    private static readonly Dictionary<string, string[]> InCompiledOnly = new(StringComparer.Ordinal)
    {
        // A compiled assembly does not record that an interface was partial.
        ["a partial contract"] = ["IScreen: "],
    };

    public static TheoryData<string, string> Broken =>
        new(ContractAnalyzerTests.BrokenSources.Select(broken => (broken.What, broken.Source)));

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_breaks_the_same_rules_read_from_a_compiled_assembly(string what, string source)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var inSource = Rules(compilation);

        foreach (var metadataOnly in new[] { false, true })
        {
            using var image = new MemoryStream();
            var emitted = compilation.Emit(image, options: new EmitOptions(metadataOnly: metadataOnly, includePrivateMembers: !metadataOnly),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, $"{what}: {string.Join(Environment.NewLine, emitted.Diagnostics)}");
            var reading = CSharpCompilation.Create(
                "Reading", [], [.. References, MetadataReference.CreateFromImage(image.ToArray())],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var expected = InCompiledOnly.TryGetValue(what, out var differs) ? differs : inSource;
            Assert.Equal(expected, Rules(reading));
        }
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
