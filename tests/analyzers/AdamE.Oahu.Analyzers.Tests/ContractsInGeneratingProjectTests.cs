using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A contract declared in a project that generates native code, OAHU055: the generator reads the contracts of the
/// assemblies the project references, so it writes nothing for the project's own. AdamE.Oahu.Build's targets say that the
/// project generates with the compiler-visible property OahuGeneratesNative; a project without it is never flagged.
/// </summary>
public sealed class ContractsInGeneratingProjectTests
{
    private const string Contract = ExporterGeneratorTests.Usings + """
        namespace App;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<int> Count { get; }

            void Save();
        }

        """;

    [Theory]
    [InlineData("true", 1)]
    [InlineData("True", 1)]
    [InlineData("false", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public async Task Only_a_project_that_generates_reports_its_contract(string? generates, int expected)
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract), generates);

        Assert.Equal(expected, diagnostics.Count(diagnostic => diagnostic.Id == "OAHU055"));
    }

    [Fact]
    public async Task The_error_is_on_the_contracts_name_and_says_to_move_it_to_a_library()
    {
        var diagnostic = Assert.Single(await Analyzed(GeneratorCompilations.Compile(Contract)));

        Assert.Equal(("OAHU055", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Equal("IScreen", Text(diagnostic));
        Assert.Equal(
            "Contract App.IScreen is declared in a project that generates native code. The generator reads the contracts of the assemblies the " +
            "project references, before the project compiles, so it writes no native model for this one, and its screen fails when it is " +
            "opened. Move the contract to a library that the project references.",
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // Each contract once, a nested one too; an interface that is no contract, as one whose attribute is another type of
    // the same name, is not reported.
    [Fact]
    public async Task Each_contract_is_reported_once_and_nothing_else()
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract, """
            using AdamE.Oahu;

            namespace App;

            public static class Screens
            {
                [OahuContract]
                public interface IDetail
                {
                    void Close();
                }
            }

            public interface IPlain
            {
                void Close();
            }

            [Other.OahuContract]
            public interface ILookalike
            {
                void Close();
            }
            """, """
            namespace Other;

            [System.AttributeUsage(System.AttributeTargets.Interface)]
            public sealed class OahuContractAttribute : System.Attribute { }
            """));

        Assert.Equal(["IDetail", "IScreen"], diagnostics.Where(diagnostic => diagnostic.Id == "OAHU055").Select(Text).Order(StringComparer.Ordinal));
    }

    // The rule is the project's, not the contract's: a contract that breaks a rule has both reported.
    [Fact]
    public async Task A_contract_with_another_problem_reports_both()
    {
        var diagnostics = await Analyzed(GeneratorCompilations.Compile(Contract.Replace("void Save();", "int Save();", StringComparison.Ordinal)));

        Assert.Equal(["OAHU012", "OAHU055"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
    }

    // A partial contract breaks OAHU007, and is in the wrong project once, on its name in its first part.
    [Fact]
    public async Task A_partial_contract_is_reported_once_on_its_first_part()
    {
        var compilation = GeneratorCompilations.Compile(
            Contract.Replace("public interface IScreen", "public partial interface IScreen", StringComparison.Ordinal),
            "namespace App;\n\npublic partial interface IScreen\n{\n    void Load();\n}\n");

        var diagnostics = await Analyzed(compilation);

        var diagnostic = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU055");
        Assert.Equal(("IScreen", compilation.SyntaxTrees.First()), (Text(diagnostic), diagnostic.Location.SourceTree));
        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU007");
    }

    // The project that generates references the contract's library, in source or compiled, as an app does: nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_contract_of_a_referenced_library_is_not_reported(bool compiled)
    {
        var library = GeneratorCompilations.Compile(Contract).WithAssemblyName("Library");
        MetadataReference reference = library.ToMetadataReference();
        if (compiled)
        {
            using var image = new MemoryStream();
            Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            reference = MetadataReference.CreateFromImage(image.ToArray());
        }
        var app = GeneratorCompilations.Create("""
            namespace Host;

            public sealed class Screen : App.IScreen
            {
                public AdamE.Oahu.IOahuState<int> Count => throw new System.NotSupportedException();

                public void Save() { }
            }
            """).AddReferences(reference);
        Assert.Empty(app.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.DoesNotContain(await Analyzed(app), diagnostic => diagnostic.Id == "OAHU055");
    }

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan);

    private static Task<ImmutableArray<Diagnostic>> Analyzed(Compilation compilation, string? generates = "true") =>
        compilation.WithAnalyzers([new ContractAnalyzer()], new AnalyzerOptions([], new GeneratingOptions(generates)))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    // The analyzer config as the SDK writes it, with the one property, or none.
    private sealed class GeneratingOptions(string? generates) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(generates);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class Options(string? generates) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                value = generates is not null && KeyComparer.Equals(key, "build_property.OahuGeneratesNative") ? generates : null;
                return value is not null;
            }
        }
    }
}
