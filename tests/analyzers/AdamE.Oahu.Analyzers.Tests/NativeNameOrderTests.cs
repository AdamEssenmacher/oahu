using System.Globalization;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// OAHU043 is the same whichever order two contracts are declared in: what each message names first, and the one
/// group of labels that covers every message of the rule, in either contract.
/// </summary>
public sealed class NativeNameOrderTests
{
    // A contract Lib.IWidget uses the Lib.IWidget of a referenced assembly, and a contract Lib.IOther uses
    // Models.IWidget, declared in either order: each OAHU043 names the contract Lib.IWidget and the type it reads as
    // with their assemblies, whichever contract's problem it is, and the two messages are the same in both orders.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_contracts_whose_types_clash_are_reported_alike_in_either_order(bool widgetFirst)
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record IWidget(int N);");
        const string Widget = "[OahuContract] public interface IWidget { IOahuState<other::Lib.IWidget> Shown { get; } }";
        const string Other = "[OahuContract] public interface IOther { IOahuState<Models.IWidget> Shown { get; } }";

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Models { public sealed record IWidget(int N); }\n" +
            $"namespace Lib {{ {(widgetFirst ? Widget : Other)} {(widgetFirst ? Other : Widget)} }}",
            other.WithAliases(["other"]));

        Assert.Equal(
            [
                "Contract Lib.IOther uses the type Models.IWidget, and contract Lib.IWidget, in Contracts, uses the type " +
                "Lib.IWidget, in Other, whose names are equal compared ignoring letter case and underscores. Native code names " +
                "a type by its name alone, and every contract's types are in one generated module: rename one.",
                "Contract Lib.IWidget, in Contracts, uses the type Lib.IWidget, in Other, and contract Lib.IOther uses the type " +
                "Models.IWidget, whose names are equal compared ignoring letter case and underscores. Native code names a " +
                "type by its name alone, and every contract's types are in one generated module: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }

    // Three contracts share a native name, declared in either order: each names the first of the others by full name
    // and counts the rest, the same in both orders.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Contracts_of_one_native_name_are_reported_alike_in_either_order(bool forward)
    {
        string[] contracts =
        [
            "namespace A { [OahuContract] public interface IScreen { IOahuState<int> Count { get; } } }",
            "namespace B { [OahuContract] public interface IScreen { IOahuState<int> Count { get; } } }",
            "namespace C { [OahuContract] public interface ISCREEN { IOahuState<int> Count { get; } } }",
        ];

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "using AdamE.Oahu;\n" + string.Join("\n", forward ? contracts : contracts.Reverse()));

        Assert.Equal(
            [
                "Contract A.IScreen has the native name Screen, and so do B.IScreen and 1 other contract, compared ignoring " +
                "letter case and underscores. Every contract's native model is in one generated module: rename all but one of the interfaces.",
                "Contract B.IScreen has the native name Screen, and so do A.IScreen and 1 other contract, compared ignoring " +
                "letter case and underscores. Every contract's native model is in one generated module: rename all but one of the interfaces.",
                "Contract C.ISCREEN has the native name SCREEN, and so do A.IScreen and 1 other contract, compared ignoring " +
                "letter case and underscores. Every contract's native model is in one generated module: rename all but one of the interfaces.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }
}
