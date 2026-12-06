using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The model finds the same rules broken when the records, unions and enums a contract uses are in a compiled assembly
/// as when they are in source beside it: a contract may use the types of a project it refers to, and a build hands the
/// compiler that project's reference assembly. The contract itself is always in source, in the compilation that
/// declares it.
/// </summary>
public sealed class SourceAndCompiledTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    // A contract nested in a type cannot stay in source while that type is compiled, so these are read from source
    // only.
    private static readonly string[] NestedInAType =
    [
        "a contract nested in a generic type",
        "a contract nested in a private type",
        "a contract nested in a file-local type",
        "a public contract nested in a private type",
        "a contract nested in a record it uses",
        "two types with one name, in a record the contract is nested in",
    ];

    // Every broken contract of the rules' tests, by what it breaks.
    internal static IEnumerable<(string What, string Source)> All => ContractRulesTests.BrokenSources;

    public static TheoryData<string, string> Broken =>
        new(All.Where(broken => !NestedInAType.Contains(broken.What)).Select(broken => (broken.What, broken.Source)));

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_breaks_the_same_rules_over_compiled_types(string what, string source)
    {
        var inSource = Rules(Compile(source));

        foreach (var reference in new[] { false, true })
        {
            var overCompiled = Rules(Over(source, reference));

            Assert.True(
                inSource.SequenceEqual(overCompiled),
                $"{what}, over {(reference ? "a reference assembly" : "an assembly")}: [{string.Join(", ", overCompiled)}], " +
                $"and in source [{string.Join(", ", inSource)}].");
        }
    }

    [Fact]
    public void The_sources_left_out_are_those_whose_contract_is_nested_in_a_type()
    {
        var nested = All
            .Where(broken => CSharpSyntaxTree.ParseText(broken.Source, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InterfaceDeclarationSyntax>()
                .Any(type => type.Parent is TypeDeclarationSyntax && type.AttributeLists.SelectMany(list => list.Attributes)
                    .Any(attribute => attribute.Name.ToString() == "OahuContract")))
            .Select(broken => broken.What);

        Assert.Equal(NestedInAType, nested);
    }

    // A broken source's readings: all of it in source and, unless its contract is nested in a type, the contract in
    // source over the rest compiled, as an assembly and as a reference assembly.
    internal static IEnumerable<CSharpCompilation> Readings(string what, string source)
    {
        yield return Compile(source);
        if (NestedInAType.Contains(what))
            yield break;

        yield return Over(source, reference: false);
        yield return Over(source, reference: true);
    }

    private static CSharpCompilation Over(string source, bool reference) => ContractModelTests.OverCompiledTypes(source, reference);

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The rules each contract of the compilation breaks, as "contract: rules", in order.
    private static string[] Rules(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        return [.. Types(compilation.Assembly.GlobalNamespace).Where(values.IsContract)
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
