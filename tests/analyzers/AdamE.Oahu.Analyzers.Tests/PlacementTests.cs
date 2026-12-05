using System.Globalization;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A problem is in one place, whoever reports it: where its own <see cref="ModelProblem.Place"/> says. The analyzer
/// reports there, and so does anything else that tells a user of a contract's problems.
/// </summary>
public sealed class PlacementTests
{
    public static TheoryData<string, string> Broken =>
        new(SourceAndCompiledTests.All.Select(broken => (broken.What, broken.Source)));

    // Over every broken contract, with its types in source and in a compiled assembly, where a problem of a compiled
    // type is placed on the nearest use of it in source.
    [Theory]
    [MemberData(nameof(Broken))]
    public async Task The_analyzer_reports_each_problem_where_it_is_placed(string what, string source)
    {
        foreach (var compilation in SourceAndCompiledTests.Readings(what, source))
        {
            var reported = (await compilation.WithAnalyzers([new ContractAnalyzer()])
                    .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken))
                .Select(diagnostic => Line(diagnostic.Id, diagnostic.Location, diagnostic.GetMessage(CultureInfo.InvariantCulture)))
                .Order(StringComparer.Ordinal);

            Assert.Equal(Placed(compilation), reported);
        }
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

    // Every problem of every contract the compilation declares, a clash of native names included, where it is placed,
    // each once.
    private static IEnumerable<string> Placed(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        var contracts = values.Contracts(TestContext.Current.CancellationToken).ToArray();
        return ContractModelBuilder.NativeNameClashes(contracts)
            .Select(clash => Line(clash.Rule, clash.Place((INamedTypeSymbol)clash.Symbol, compilation).Location, clash.Message))
            .Concat(contracts.SelectMany(contract => ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Problems
                .Select(problem => Line(problem.Rule, problem.Place(contract, compilation).Location, problem.Message))))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
    }

    private static string Line(string rule, Location location, string message) =>
        $"{rule} {location.GetLineSpan().Span} {message}";
}
