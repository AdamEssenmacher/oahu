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
/// declares it. The rules that only source shows are listed here, one by one, and nothing else may differ.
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

    // A contract nested in a type cannot stay in source while that type is compiled, so these are read from source
    // only.
    private static readonly string[] NestedInAType =
    [
        "a contract nested in a private type",
        "a contract nested in a file-local type",
        "a public contract nested in a private type",
        "a contract nested in a record it uses",
        "two types with one name, in a record the contract is nested in",
    ];

    // What a compiled assembly shows instead, for each broken contract whose types it does not show as source does.
    // Each is a row of the table of rules that only source shows, on the contract model's page.
    private static readonly Dictionary<string, string[]> InCompiledOnly = new(StringComparer.Ordinal)
    {
        // A compiled assembly does not record in which declaration of a partial union a case was, or that a case had
        // two parts.
        ["a case in another declaration of the union"] = NoProblem,
        ["a case in another declaration of a union with no parameter list"] = NoProblem,
        ["a case declared in two parts"] = NoProblem,

        // Nor what a case passes to its union's constructor.
        ["a case that passes a changed value"] = NoProblem,
        ["a case that passes a value with !"] = NoProblem,
        ["a case that passes another parameter"] = NoProblem,

        // What is private does not show to another assembly, and a reference assembly leaves it out. Nor does what is
        // internal show to an assembly without friend access, as the contract's is here.
        ["an internal setter"] = NoProblem,
        ["a private setter"] = NoProblem,
        ["a private field"] = NoProblem,
        ["a private stored property"] = NoProblem,

        // A struct's fields are the exception: a compiled assembly shows them though they are private, so a record
        // struct's private field is refused there as in source. Its private stored property is not shown, and the field
        // behind it is the compiler's.
        ["a private stored property of a record struct"] = NoProblem,
        ["a partial property that stores through the field keyword"] = NoProblem,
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

    // The contract's assembly has to be a friend of the types' assembly for these to compile.
    private static readonly string[] OverAFriend = ["a record nested as protected internal"];

    // Every broken contract of the rules' tests, by what it breaks.
    internal static IEnumerable<(string What, string Source)> All =>
        ContractRulesTests.BrokenSources.Concat(ValueDeclarationTests.BrokenSources);

    public static TheoryData<string, string> Broken =>
        new(All.Where(broken => !NestedInAType.Contains(broken.What)).Select(broken => (broken.What, broken.Source)));

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_breaks_the_same_rules_over_compiled_types(string what, string source)
    {
        var inSource = Rules(Compile(source));
        var expected = InCompiledOnly.TryGetValue(what, out var differs) ? differs : inSource;

        foreach (var reference in new[] { false, true })
            Assert.Equal(expected, Rules(Over(what, source, reference)));
    }

    [Fact]
    public void The_sources_left_out_are_those_whose_contract_is_nested_in_a_type()
    {
        var nested = All
            .Where(broken => CSharpSyntaxTree.ParseText(broken.Source, Parse, cancellationToken: TestContext.Current.CancellationToken)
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

        yield return Over(what, source, reference: false);
        yield return Over(what, source, reference: true);
    }

    private static CSharpCompilation Over(string what, string source, bool reference) =>
        ContractModelTests.OverCompiledTypes(source, reference, OverAFriend.Contains(what), Parse);

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, Parse, cancellationToken: TestContext.Current.CancellationToken)],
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
