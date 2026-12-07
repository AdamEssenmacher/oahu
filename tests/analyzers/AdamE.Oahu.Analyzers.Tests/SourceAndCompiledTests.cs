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
        "a contract nested in a generic type",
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
        ["a private union constructor of a higher overload resolution priority"] = NoProblem,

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
        ["a private setter on a record struct"] = NoProblem,
        ["a private field-like event"] = NoProblem,
        ["a field-like event that is private, beside one that implements an interface's explicitly"] = NoProblem,
        ["an indexer with a private setter"] = NoProblem,
        ["a partial property that stores through the field keyword"] = NoProblem,

        // What is internal or private protected is shown no more than what is private, without friend access.
        ["an internal field"] = NoProblem,
        ["an internal stored property"] = NoProblem,
        ["a private protected field of a union"] = NoProblem,

        // A field whose property is not shown is one generated code could not read: the compiler's Deconstruct gives
        // it, and the record has no member of its name to read it by.
        ["a redeclared positional property that is internal"] = ["IScreen: OAHU028"],
        ["a case parameter named like an internal property it inherits"] = ["IScreen: OAHU028"],
        ["a case parameter named like a private property it inherits"] = ["IScreen: OAHU028"],

        // Of a property with one accessor that is not shown, the other is: a getter the compiler wrote is storage, and
        // an init accessor the record declares is one.
        ["a stored property with an internal init accessor"] = ["IScreen: OAHU025"],
        ["a stored property with an internal getter"] = ["IScreen: OAHU002"],

        // A Deconstruct that is not shown is not one a reader could take for the compiler's.
        ["a private Deconstruct marked as the compiler's"] = NoProblem,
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

    // What is internal to the types' assembly, or private protected, is shown to a friend of it. So with friend access
    // each of these is read over a compiled assembly as it is in source.
    private static readonly string[] ShownToAFriend =
    [
        "an internal setter",
        "an internal field",
        "an internal stored property",
        "a private protected field of a union",
        "a redeclared positional property that is internal",
        "a case parameter named like an internal property it inherits",
        "a stored property with an internal init accessor",
        "a stored property with an internal getter",
    ];

    // The contract's assembly has to be a friend of the types' assembly for these to compile.
    private static readonly string[] OverAFriend = ["a record nested as protected internal"];

    // Every broken contract of the rules' tests, by what it breaks.
    internal static IEnumerable<(string What, string Source)> All =>
        ContractRulesTests.BrokenSources.Concat(ValueDeclarationTests.BrokenSources)
            .Concat(ValueGraphTests.BrokenSources).Concat(NameTests.BrokenSources);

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

    // An editor hands the compiler a referenced project itself, with its syntax and every member, where a build hands
    // it the project's reference assembly. A type the compilation does not declare is read as the reference assembly
    // shows it, however it comes, so that an editor and a build find the same rules broken: what decides whether a
    // contract has an exporter is the build. So over a referenced project a contract has the problems it has over the
    // reference assembly, each with the same rule and message in the same place, and the same model. With friend access
    // the reference assembly shows what is internal too, and so does the reading of the project.
    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_has_the_same_problems_over_a_referenced_project_as_over_its_reference_assembly(string what, string source)
    {
        foreach (var friend in new[] { false, true }.Where(friend => friend || !OverAFriend.Contains(what)))
        {
            var overReference = Problems(ContractModelTests.OverCompiledTypes(source, reference: true, friend, Parse));

            Assert.Equal(overReference, Problems(ContractModelTests.OverCompiledTypes(source, reference: false, friend, Parse)));
            Assert.Equal(overReference, Problems(ContractModelTests.OverCompiledTypes(source, reference: false, friend, Parse, project: true)));
        }
    }

    [Fact]
    public void What_is_internal_is_read_over_a_friend_as_it_is_in_source()
    {
        foreach (var what in ShownToAFriend)
        {
            var source = All.Single(broken => broken.What == what).Source;
            var inSource = Rules(Compile(source));
            Assert.NotEqual(inSource, InCompiledOnly[what]);

            foreach (var reference in new[] { false, true })
                Assert.Equal(inSource, Rules(ContractModelTests.OverCompiledTypes(source, reference, friend: true, Parse)));
            Assert.Equal(inSource, Rules(ContractModelTests.OverCompiledTypes(source, reference: false, friend: true, Parse, project: true)));
        }
    }

    // Each contract's signature, or else its problems: rule, place in the contract's source, and message.
    private static string[] Problems(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        return [.. values.Contracts(TestContext.Current.CancellationToken).SelectMany(contract =>
        {
            var (model, problems) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
            return problems
                .Select(problem => $"{contract.Name}: {problem.Rule} at {problem.Place(contract, compilation).Location.SourceSpan}: {problem.Message}")
                .Append($"{contract.Name}: {model?.Signature}");
        }).Order(StringComparer.Ordinal)];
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
    // source over the rest compiled, as an assembly and as a reference assembly, and over the rest as a referenced
    // project.
    internal static IEnumerable<CSharpCompilation> Readings(string what, string source)
    {
        yield return Compile(source);
        if (NestedInAType.Contains(what))
            yield break;

        yield return Over(what, source, reference: false);
        yield return Over(what, source, reference: true);
        yield return ContractModelTests.OverCompiledTypes(source, reference: false, OverAFriend.Contains(what), Parse, project: true);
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
