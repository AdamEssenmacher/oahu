using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A problem is in one place, whoever reports it: where its own <see cref="ModelProblem.Place"/> says. That is on what
/// breaks the rule when the contract's compilation declares it, and otherwise on the nearest use of it there.
/// </summary>
public sealed class PlacementTests
{
    public static TheoryData<string, string> Broken =>
        new(SourceAndCompiledTests.All.Select(broken => (broken.What, broken.Source)));

    // Where Place puts a problem, held to what is written here apart from it. Over compiled types only the contracts
    // are in source, so a problem is inside a contract's declaration. One that is the contract's own in source is on the
    // same member here. One that is on a type's declaration in source is here on a stream or a method of the contract
    // whose value reaches that type.
    [Theory]
    [MemberData(nameof(SourceAndCompiledTests.Broken), MemberType = typeof(SourceAndCompiledTests))]
    public void Over_compiled_types_a_problem_is_on_the_member_of_the_contract_that_uses_its_type(string what, string source)
    {
        var readings = SourceAndCompiledTests.Readings(what, source).ToArray();
        var inSource = readings[0];
        var ofSource = Placed(inSource).ToLookup(placed => (placed.Rule, placed.Message), placed => At(inSource, placed));

        foreach (var compilation in readings.Skip(1))
        {
            foreach (var problem in Placed(compilation))
            {
                var (contract, member, text, _) = At(compilation, problem);
                Assert.True(contract is not null, $"{problem} is not inside a contract's declaration.");

                var same = ofSource[(problem.Rule, problem.Message)].ToArray();
                if (same.Length == 0)
                    continue;

                if (same.Any(there => there.Contract is not null))
                {
                    // The contract's own: on the same thing as in source.
                    Assert.Contains(same, there => there.Contract == contract && there.Member == member && there.Text == text);
                    continue;
                }

                // A type's: on a member whose value reaches the type that has the problem in source.
                Assert.True(member is not null, $"{problem} is on the contract and not on a member of it.");
                var members = inSource.Assembly.GlobalNamespace.GetMembersRecursive()
                    .Single(type => type.ToDisplayString() == contract).GetMembers(member!);
                Assert.Contains(same, there => members.Any(used => Reached(used).Contains(there.Type!)));
            }
        }
    }

    // The count of a contract's problems is the count of what is wrong with it: no rule is given twice on one symbol
    // with one message. What quotes a contract's problems counts them as they are given.
    [Theory]
    [MemberData(nameof(Broken))]
    public void A_contract_has_each_problem_once(string what, string source)
    {
        foreach (var compilation in SourceAndCompiledTests.Readings(what, source))
        {
            var values = ContractValues.Create(compilation)!;
            foreach (var contract in values.Contracts(TestContext.Current.CancellationToken))
                AssertEachOnce(ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Problems);
        }
    }

    internal static void AssertEachOnce(IEnumerable<ModelProblem> problems) =>
        Assert.All(
            problems.GroupBy(problem => problem.Symbol, SymbolEqualityComparer.Default),
            ofSymbol => Assert.Equal(
                ofSymbol.Select(problem => $"{problem.Rule} {problem.Message}").Distinct(StringComparer.Ordinal),
                ofSymbol.Select(problem => $"{problem.Rule} {problem.Message}")));

    // The way from a problem to the contract is every use in turn, the nearest first. Each type on it was reached by
    // the type being read then, not by the first one read: three records in, no field between is left out.
    [Fact]
    public void The_uses_of_a_problem_are_each_field_on_the_way_to_the_contract_the_nearest_first()
    {
        var source = ContractRulesTests.Source(
            "three records in",
            "public sealed record Query(string Text);",
            "public sealed record Query(Middle In);\npublic sealed record Middle(Inner Deep);\npublic sealed record Inner(float Bad);");
        var compilation = SourceAndCompiledTests.Readings("three records in", source).First();
        var values = ContractValues.Create(compilation)!;
        var contract = values.Contracts(TestContext.Current.CancellationToken).Single();
        var problem = Assert.Single(ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Problems);

        Assert.Equal("Bad", problem.Symbol.Name);
        Assert.Equal(["Deep", "In", "query"], problem.Uses.Select(use => use.Name));
    }

    // A problem is placed in the compilation it was read in. Another compilation has none of its source.
    [Fact]
    public void A_problem_is_not_placed_in_a_compilation_that_does_not_declare_its_contract()
    {
        var (_, source) = SourceAndCompiledTests.All.First();
        var compilation = SourceAndCompiledTests.Readings("", source).First();
        var other = SourceAndCompiledTests.Readings("", source).First();
        var values = ContractValues.Create(compilation)!;
        var contract = values.Contracts(TestContext.Current.CancellationToken).First();
        var problem = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Problems[0];

        Assert.Throws<ArgumentException>("contract", () => problem.Place(contract, other));
        Assert.NotNull(problem.Place(contract, compilation).Location.SourceTree);
    }

    // Every problem of every contract the compilation declares, a clash of names across its contracts included, where it
    // is placed.
    // A problem that more than one contract has, at one place with one message, is given once, as whatever reports the
    // problems gives it.
    internal static IEnumerable<(string Rule, Location Location, string Message)> Placed(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        var read = values.Contracts(TestContext.Current.CancellationToken)
            .Select(contract => (Contract: contract, Built: ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken)))
            .ToArray();
        return read.SelectMany(contract => contract.Built.Problems.Select(problem => (contract.Contract, Problem: problem)))
            .Concat(ContractModelBuilder.NativeNameClashes(read.Select(contract => (contract.Contract, contract.Built.Types))))
            .Select(placed => (placed.Problem.Rule, placed.Problem.Place(placed.Contract, compilation).Location, placed.Problem.Message))
            .Distinct();
    }

    // The same problems as Placed, each with the message its compilation shows there, as an analyzer reports it.
    internal static IEnumerable<(string Rule, Location Location, string Message)> Shown(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        var read = values.Contracts(TestContext.Current.CancellationToken)
            .Select(contract => (Contract: contract, Built: ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken)))
            .ToArray();
        return read.SelectMany(contract => contract.Built.Problems.Select(problem => (contract.Contract, Problem: problem)))
            .Concat(ContractModelBuilder.NativeNameClashes(read.Select(contract => (contract.Contract, contract.Built.Types))))
            .Select(placed => (placed.Problem.Rule, Shown: placed.Problem.Shown(placed.Contract, compilation)))
            .Select(placed => (placed.Rule, placed.Shown.Location, placed.Shown.Message))
            .Distinct();
    }

    // Where a problem is: the contract whose declaration it is inside and the member of that contract, if any; the
    // text it is on; and the type whose declaration it is inside.
    private static (string? Contract, string? Member, string Text, INamedTypeSymbol? Type) At(
        Compilation compilation, (string Rule, Location Location, string Message) placed)
    {
        var tree = placed.Location.SourceTree;
        Assert.True(tree is not null && compilation.ContainsSyntaxTree(tree), $"{placed} is not in the compilation.");
        var model = compilation.GetSemanticModel(tree);
        var node = tree.GetRoot(TestContext.Current.CancellationToken).FindNode(placed.Location.SourceSpan);
        var type = node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault() is { } declaration
            ? model.GetDeclaredSymbol(declaration, TestContext.Current.CancellationToken)
            : null;
        var contract = node.AncestorsAndSelf().OfType<InterfaceDeclarationSyntax>().FirstOrDefault(IsContract);
        var member = contract is null
            ? null
            : node.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault(candidate => candidate.Parent == contract);
        return (
            contract is null ? null : model.GetDeclaredSymbol(contract, TestContext.Current.CancellationToken)!.ToDisplayString(),
            member is null ? null : model.GetDeclaredSymbol(member, TestContext.Current.CancellationToken)?.Name,
            tree.GetText(TestContext.Current.CancellationToken).ToString(placed.Location.SourceSpan),
            type);
    }

    private static bool IsContract(InterfaceDeclarationSyntax type) =>
        type.AttributeLists.SelectMany(list => list.Attributes).Any(attribute => attribute.Name.ToString() == "OahuContract");

    // Every type a member's value reaches: the types its stream or its parameters name, and from each of those the types
    // of its properties, its fields and its constructors' parameters, the types nested in it, the types it derives from
    // and the types that derive from it.
    private static HashSet<INamedTypeSymbol> Reached(ISymbol member)
    {
        var reached = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var next = new Stack<ITypeSymbol>(member switch
        {
            IPropertySymbol property => [property.Type],
            IMethodSymbol method => method.Parameters.Select(parameter => parameter.Type),
            _ => [],
        });
        var declared = member.ContainingAssembly.GlobalNamespace.GetMembersRecursive().ToArray();
        while (next.TryPop(out var type))
        {
            if (type is IArrayTypeSymbol array)
                next.Push(array.ElementType);
            if (type is not INamedTypeSymbol named || !reached.Add(named.OriginalDefinition))
                continue;

            foreach (var argument in named.TypeArguments)
                next.Push(argument);
            if (!SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, member.ContainingAssembly))
                continue;

            foreach (var inside in named.OriginalDefinition.GetMembers())
            {
                switch (inside)
                {
                    case IPropertySymbol property:
                        next.Push(property.Type);
                        break;
                    case IFieldSymbol field:
                        next.Push(field.Type);
                        break;
                    case IMethodSymbol { MethodKind: MethodKind.Constructor } constructor:
                        foreach (var parameter in constructor.Parameters)
                            next.Push(parameter.Type);
                        break;
                    case INamedTypeSymbol nested:
                        next.Push(nested);
                        break;
                }
            }

            if (named.BaseType is { } @base)
                next.Push(@base);
            foreach (var derived in declared.Where(candidate => SymbolEqualityComparer.Default.Equals(candidate.BaseType?.OriginalDefinition, named.OriginalDefinition)))
                next.Push(derived);
        }

        return reached;
    }

}
