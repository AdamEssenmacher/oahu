using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The example contract in tests/analyzers/generator-example: the one contract the generator's expected output is
/// written out for. Its signature and hash were worked out by hand, so the builder is asked for them first.
/// </summary>
public sealed class GeneratorExampleTests
{
    private static readonly string ExampleDirectory = Path.Combine(AppContext.BaseDirectory, "GeneratorExample");

    [Fact]
    public void The_builder_gives_the_example_contract_its_signature_and_hash()
    {
        var model = ExampleModel();

        Assert.Equal(File.ReadAllText(Path.Combine(ExampleDirectory, "signature.txt")).TrimEnd('\n'), model.Signature);
        Assert.Equal(File.ReadAllText(Path.Combine(ExampleDirectory, "hash.txt")).Trim(), ContractSignature.HashText(model.Hash));
    }

    [Fact]
    public void The_example_contract_is_in_its_namespace_and_public()
    {
        var model = ExampleModel();

        Assert.Equal("DownloadViewModel", model.NativeName);
        Assert.Equal("global::App.Screens.IDownloadViewModel", model.QualifiedName);
        Assert.Equal("App.Screens", model.Namespace);
        Assert.True(model.IsPublic);
    }

    internal static string ExampleSource => File.ReadAllText(Path.Combine(ExampleDirectory, "Contract.cs"));

    private static ContractModel ExampleModel()
    {
        var compilation = GeneratorCompilations.Compile(ExampleSource);
        var contract = compilation.GetTypeByMetadataName("App.Screens.IDownloadViewModel")!;
        var (model, problems) = ContractModelBuilder.Build(
            contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Select(problem => problem.Message)));
        return model!;
    }
}

/// <summary>Compilations of contract source for the generator's tests, with the references a contract needs.</summary>
internal static class GeneratorCompilations
{
    private static readonly MetadataReference[] References =
    [
        .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "refs"), "*.dll")
            .Select(path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    /// <summary>Compiles source that must have no error, with nullable reference types enabled.</summary>
    public static CSharpCompilation Compile(params string[] sources)
    {
        var compilation = Create(sources);
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        return compilation;
    }

    /// <summary>A compilation of the sources, whatever errors they have.</summary>
    public static CSharpCompilation Create(params string[] sources) => Create(sources, CSharpParseOptions.Default);

    /// <summary>A compilation of the sources as a project with these settings would compile them.</summary>
    public static CSharpCompilation Create(
        IEnumerable<string> sources, CSharpParseOptions parse, bool nullable = true, bool withCore = true) =>
        CSharpCompilation.Create(
            "Contracts",
            sources.Select((source, index) => CSharpSyntaxTree.ParseText(
                source, parse, path: $"Source{index}.cs", cancellationToken: TestContext.Current.CancellationToken)),
            withCore ? References : References.Take(References.Length - 1),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullable ? NullableContextOptions.Enable : NullableContextOptions.Disable));
}
