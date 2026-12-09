using System.Globalization;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// Each rule reads a type through Meet, and a contract whose rules met a type that cannot be found has no model and
/// none of its other problems: the compiler reports the type where the compilation's own source names it, and OAHU045
/// where it does not. These hold the rules to that: each position a rule reads leaves the contract unknown, and no
/// problem the analyzer reports depends on a type that cannot be found.
/// </summary>
public sealed partial class UnfoundTypeTests
{
    // A type that cannot be found in each position a rule reads, each source a contract and the types it uses.
    private static readonly (string Position, string Source)[] Positions =
    [
        ("a stream's value", "[OahuContract] public interface IScreen { IOahuState<Missing> Value { get; } }"),
        ("a stream's type", "[OahuContract] public interface IScreen { IOahuStat<int> Value { get; } }"),
        ("a method's return type", "[OahuContract] public interface IScreen { Missing Make(); }"),
        ("a method's parameter", "[OahuContract] public interface IScreen { void Pick(Missing value); }"),
        ("a method's token", "[OahuContract] public interface IScreen { Task Save(CancelationToken token); }"),
        ("an interface the contract extends", "[OahuContract] public interface IScreen : IMissing { IOahuState<int> Value { get; } }"),
        ("a record's field", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(Missing M);"),
        ("a list's item", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(OahuList<Missing> Ms);"),
        ("a nullable field", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(Missing? M);"),
        ("a pointer's element", "[OahuContract] public unsafe interface IScreen { void Pick(Missing* value); }"),
        ("a function pointer's signature", "[OahuContract] public unsafe interface IScreen { void Pick(delegate*<Missing, void> value); }"),
        ("an array's element", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(Missing[] Ms);"),
        ("a containing type's type argument", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic static class Outer<T> { public sealed record Inner(int N); }\npublic sealed record R(Outer<Missing>.Inner I);"),
        ("an interface an implemented interface extends", "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }\npublic interface ITag : IMissing { }\npublic sealed record Row(string Key) : ITag;"),
        ("a union's own field", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape(Missing Label) { public sealed record Circle(string Label) : Shape(Label); }"),
        ("a case's field", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape { public sealed record Circle(Missing Center) : Shape; }"),
        ("what a union's nested record derives from", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape(int N) { public sealed record Square(int N) : Shap(N); }"),
        ("a row's key", "[OahuContract] public interface IScreen { IOahuKeyedList<Shape> Rows { get; } }\npublic abstract record Shape(Missing Key) : IOahuKeyed { string IOahuKeyed.Key => \"\"; public sealed record Circle(Missing Key) : Shape(Key); }"),
    ];

    // A type that cannot be found where no rule reads in the project's own source: a constructor the project declares,
    // whose types are the compiler's, and what a union's nested record derives from, beside a case.
    private static readonly (string Position, string Source)[] Compilers =
    [
        ("what a union's nested record derives from, beside a case", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape(int N) { public sealed record Round(int N) : Shape(N); public sealed record Square(int N) : Shap(N); }"),
        ("a constructor's parameter", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) { public R(Missing m) : this(0) { } }"),
        ("an interface a case implements, which no rule asks of a union that is no row", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape { public sealed record Circle(int N) : Shape, IMissing; }"),
        ("what a record derives from", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : Missing;"),
        ("an interface a record implements", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : IMissing;"),
        ("a constructor's parameter's type argument", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) { public R(OahuList<Missing> m) : this(0) { } }"),
    ];

    public static TheoryData<string> Each => new(Positions.Select(position => position.Position));

    public static TheoryData<string> EachCompilers => new(Compilers.Select(position => position.Position));

    [Theory]
    [MemberData(nameof(Each))]
    public void A_type_that_cannot_be_found_where_a_rule_reads_leaves_the_contract_unknown(string position)
    {
        var source = Positions.Single(each => each.Position == position).Source;
        var compilation = GeneratorCompilations.Create(ExporterGeneratorTests.Usings + source);
        var values = ContractValues.Create(compilation)!;
        var contract = Assert.Single(values.Contracts(TestContext.Current.CancellationToken));

        var (model, problems, types, left, names) = ContractModelBuilder.BuildWithTypes(contract, values, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Empty(problems);
        Assert.Empty(types);
        Assert.NotEmpty(left);
        Assert.NotEmpty(names);
    }

    // A type that cannot be found in a constructor the project declares is the compiler's error there, and the call
    // generated code makes binds as if the constructor were not there; a union's nested record whose base cannot be found
    // is no case, beside one that is. Either way the contract has its model, and nothing is noted.
    [Theory]
    [MemberData(nameof(EachCompilers))]
    public void A_type_that_cannot_be_found_where_no_rule_reads_in_the_projects_source_leaves_the_model(string position)
    {
        var source = Compilers.Single(each => each.Position == position).Source;
        var compilation = GeneratorCompilations.Create(ExporterGeneratorTests.Usings + source);
        var values = ContractValues.Create(compilation)!;
        var contract = Assert.Single(values.Contracts(TestContext.Current.CancellationToken));

        var (model, problems, _, left, names) = ContractModelBuilder.BuildWithTypes(contract, values, TestContext.Current.CancellationToken);

        Assert.NotNull(model);
        Assert.Empty(problems);
        Assert.Empty(left);
        Assert.Empty(names);
    }

    // Of a type that cannot be found nothing more is read: its type arguments are named once it is found.
    [Fact]
    public void A_type_that_cannot_be_found_is_named_without_its_type_arguments()
    {
        var compilation = GeneratorCompilations.Create(ExporterGeneratorTests.Usings +
            "[OahuContract] public interface IScreen { IOahuState<Missing<Other>> Value { get; } }");
        var values = ContractValues.Create(compilation)!;
        var contract = Assert.Single(values.Contracts(TestContext.Current.CancellationToken));

        var (_, _, _, _, names) = ContractModelBuilder.BuildWithTypes(contract, values, TestContext.Current.CancellationToken);

        Assert.Equal(["Missing<Other>"], names);
    }

    // Over all the contract source the tests hold, and each position above: with a declaration of each type the
    // compiler cannot find, every problem the analyzer reported without it is still reported. A problem that goes away
    // depended on the type that could not be found, which a rule read without meeting it.
    [Fact]
    public void Declaring_each_type_that_cannot_be_found_takes_away_no_problem_the_analyzer_reported()
    {
        int sources = 0, contracts = 0, reported = 0;
        var held = TestSources.All.SelectMany(text => new[] { text, ExporterGeneratorTests.Usings + text })
            .Concat(Positions.Concat(Compilers).Select(position => ExporterGeneratorTests.Usings + position.Source));
        foreach (var source in held)
        {
            var without = GeneratorCompilations.Create(source);
            var stubs = Stubs(without);
            if (stubs.Length == 0 || ContractValues.Create(without) is not { } before)
                continue;

            sources++;
            var with = without.AddSyntaxTrees(CSharpSyntaxTree.ParseText(stubs, (CSharpParseOptions)without.SyntaxTrees.First().Options,
                cancellationToken: TestContext.Current.CancellationToken));
            var after = ContractValues.Create(with)!;
            var declared = after.Contracts(TestContext.Current.CancellationToken)
                .ToDictionary(contract => contract.ToDisplayString(), contract => contract, StringComparer.Ordinal);
            foreach (var contract in before.Contracts(TestContext.Current.CancellationToken))
            {
                contracts++;
                var was = Problems(contract, before);
                if (was.Length == 0)
                    continue;

                reported++;
                var still = declared.TryGetValue(contract.ToDisplayString(), out var again) ? Problems(again, after) : [];
                var gone = was.Except(still, StringComparer.Ordinal).ToArray();
                Assert.True(gone.Length == 0,
                    $"With {stubs.Trim()}, the analyzer no longer reports:\n{string.Join("\n", gone)}\nof {contract.Name} in:\n{source}");
            }
        }

        // Without these floors a harvest that found nothing would pass.
        var found = $"{sources} sources with a type that cannot be found, {contracts} contracts, {reported} with problems.";
        Assert.True(sources >= 300, found);
        Assert.True(reported >= 15, found);
    }

    // The problems of a contract, each as its rule, its symbol and its message.
    private static string[] Problems(INamedTypeSymbol contract, ContractValues values) =>
        [.. ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Problems
            .Select(problem => $"{problem.Rule} {problem.Symbol.ToDisplayString()}: {problem.Message}")];

    // A declaration of each type the compiler cannot find, with its arity: an interface where its name is an interface's,
    // as IMissing, and otherwise a record that can be derived from.
    private static string Stubs(Compilation compilation)
    {
        var names = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Id == "CS0246")
            .Select(diagnostic => Unfound().Match(diagnostic.GetMessage(CultureInfo.InvariantCulture)))
            .Where(match => match.Success)
            .Select(match => (Name: match.Groups["name"].Value, Arity: match.Groups["arity"].Success ? match.Groups["arity"].Value.Length + 1 : 0))
            .Distinct()
            .ToArray();
        return string.Concat(names.Select(each =>
        {
            var parameters = each.Arity == 0 ? "" : $"<{string.Join(", ", Enumerable.Range(0, each.Arity).Select(at => $"T{at}"))}>";
            return each.Name.Length > 1 && each.Name[0] == 'I' && char.IsUpper(each.Name[1])
                ? $"public interface {each.Name}{parameters} {{ }}\n"
                : $"public record {each.Name}{parameters};\n";
        }));
    }

    [GeneratedRegex(@"^The type or namespace name '(?<name>\w+)(?:<(?<arity>,*)>)?' could not be found")]
    private static partial Regex Unfound();
}
