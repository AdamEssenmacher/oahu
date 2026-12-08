using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A contract whose closure holds a type that cannot be found has no model, and no rule reads it: the compiler reports
/// the type where it is written in source, and OAHU045 where it is not. So the rules never meet such a type, which they
/// would otherwise draw a conclusion from. These hold the closure to that: every position the rules read is one the
/// closure walks.
/// </summary>
public sealed class ClosureTests
{
    // A type that cannot be found in each position the rules read, each source a contract and the types it uses.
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
        ("what a record derives from", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : Missing;"),
        ("an interface a record implements", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : IMissing;"),
        ("an interface's type argument", "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }\npublic interface ITag<T> { }\npublic sealed record Row(string Key) : ITag<Missing>;"),
        ("an interface an implemented interface extends", "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }\npublic interface ITag : IMissing { }\npublic sealed record Row(string Key) : ITag;"),
        ("a constructor's parameter", "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) { public R(Missing m) : this(0) { } }"),
        ("a union's own field", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape(Missing Label) { public sealed record Circle(string Label) : Shape(Label); }"),
        ("a case's field", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape { public sealed record Circle(Missing Center) : Shape; }"),
        ("an interface a case implements", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape { public sealed record Circle(int N) : Shape, IMissing; }"),
        ("what a union's nested record derives from", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }\npublic abstract record Shape(int N) { public sealed record Round(int N) : Shape(N); public sealed record Square(int N) : Shap(N); }"),
    ];

    public static TheoryData<string> Each => new(Positions.Select(position => position.Position));

    [Theory]
    [MemberData(nameof(Each))]
    public void The_closure_walks_each_position_the_rules_read(string position)
    {
        var source = Positions.Single(each => each.Position == position).Source;
        var compilation = GeneratorCompilations.Create(ExporterGeneratorTests.Usings + source);
        var values = ContractValues.Create(compilation)!;
        var contract = Assert.Single(values.Contracts(TestContext.Current.CancellationToken));

        var (unfound, _) = ContractModelBuilder.ReadUnfound(contract, values, TestContext.Current.CancellationToken);
        var (model, problems, types, unknown, names) = ContractModelBuilder.BuildWithTypes(contract, values, TestContext.Current.CancellationToken);

        Assert.True(unfound);
        Assert.Null(model);
        Assert.Empty(problems);
        Assert.Empty(types);
        Assert.True(unknown);
        Assert.NotEmpty(names);
    }

    // Over all the contract source the tests hold: the rules meet a type that cannot be found only in a contract whose
    // closure holds one, and such a contract has no model and nothing of the analyzer's but OAHU045.
    [Fact]
    public void The_rules_meet_no_type_that_the_closure_does_not_find_in_the_tests_sources()
    {
        int contracts = 0, unfound = 0;
        foreach (var held in TestSources.All)
        {
            foreach (var source in new[] { held, ExporterGeneratorTests.Usings + held })
            {
                var compilation = GeneratorCompilations.Create(source);
                if (ContractValues.Create(compilation) is not { } values)
                    continue;

                foreach (var contract in values.Contracts(TestContext.Current.CancellationToken))
                {
                    contracts++;
                    var (closed, met) = ContractModelBuilder.ReadUnfound(contract, values, TestContext.Current.CancellationToken);
                    Assert.False(met && !closed, $"The rules meet a type that cannot be found in {contract.Name}, and the closure finds none.\n{source}");
                    if (!closed)
                        continue;

                    unfound++;
                    var (model, problems, _, _, _) = ContractModelBuilder.BuildWithTypes(contract, values, TestContext.Current.CancellationToken);
                    Assert.Null(model);
                    Assert.All(problems, problem => Assert.Equal(ContractRules.ReferencedTypes, problem.Rule));
                }
            }
        }

        // Without these floors a harvest that found nothing would pass.
        var found = $"{contracts} contracts, {unfound} with a type that cannot be found.";
        Assert.True(contracts >= 500, found);
        Assert.True(unfound >= 40, found);
    }
}
