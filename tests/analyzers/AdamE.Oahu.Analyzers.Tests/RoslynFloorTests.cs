using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The Roslyn the analyzer is built against. An editor whose Roslyn is older than that does not load the analyzer or
/// the generator, so it must be no newer than the Roslyn of the oldest Visual Studio the minimum SDK accepts.
/// </summary>
public sealed class RoslynFloorTests
{
    // The .NET 11.0.100 SDK accepts MSBuild 18.7 and later. Visual Studio 18.7 runs Roslyn 5.7, as inferred from the
    // SDK bands, which pair MSBuild 18.N with Roslyn 5.N.
    private static readonly Version OldestEditorRoslyn = new(5, 7, 0, 0);

    [Fact]
    public void The_analyzer_references_no_newer_Roslyn_than_the_oldest_Visual_Studio_the_SDK_accepts()
    {
        var reference = typeof(ContractAnalyzer).Assembly.GetReferencedAssemblies()
            .Single(name => name.Name == "Microsoft.CodeAnalysis");

        Assert.True(
            reference.Version <= OldestEditorRoslyn,
            $"The analyzer references Microsoft.CodeAnalysis {reference.Version}, newer than {OldestEditorRoslyn}.");
    }
}
