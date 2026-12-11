using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// For every model the builder gives, from source that compiles or not, the emitter writes code and does not throw.
/// A generator that throws loses every file it would have written, so one contract would take the others' exporters
/// with it.
/// </summary>
/// <remarks>
/// The models are the builder's own, from all the contract source this project's tests hold: each test class's
/// contracts, the conformance vectors and fixtures, and the source that does not compile. A contract a new test adds
/// is read here with no change to this file. A test that edits its source as it runs is seen as written, before the
/// edit.
/// </remarks>
public sealed class EveryModelTests
{
    private const string Good =
        ExporterGeneratorTests.Usings + "namespace Good { [OahuContract] public interface IGood { IOahuState<int> Count { get; } void Go(); } }\n";

    [Fact]
    public void For_every_model_the_builder_gives_from_the_tests_sources_the_emitter_writes_code()
    {
        var sources = TestSources.All;
        int contracts = 0, models = 0, fromSourceWithErrors = 0, compiledClean = 0;
        foreach (var held in sources)
        {
            // A source held in pieces has no usings of its own: it is read again with them when it gives no model.
            var read = Read(held);
            if (read.Models.Count == 0)
                read = Read(ExporterGeneratorTests.Usings + held);

            contracts += read.Contracts;
            models += read.Models.Count;
            foreach (var model in read.Models)
                AssertEmits(model, held);

            if (read.Models.Count == 0)
                continue;

            // Run asserts that the generator threw nothing.
            var run = Generated.Run(read.Compilation);
            Assert.All(run.Diagnostics, diagnostic => Assert.Equal(NoExporter.Id, diagnostic.Id));
            if (read.HasErrors)
            {
                fromSourceWithErrors += read.Models.Count;
            }
            else if (run.Files.Count > 0 && !TestSources.IsOutsideThePromise(held))
            {
                // Source that compiles gets exporters that compile, with nothing reported in them. Where the source
                // has an attribute that warns wherever its target is named, that is so of the file as it is written.
                try
                {
                    run.AssertCompilesClean(alsoWithWarningsOn: !TestSources.HasAnAttributeThatWarns(held));
                }
                catch (Exception exception)
                {
                    Assert.Fail($"{exception.Message}{Environment.NewLine}The source:{Environment.NewLine}{held}");
                }

                compiledClean += run.Files.Count;
            }
        }

        // The harvest found the tests' sources. Without these floors, a harvest that found nothing would pass.
        var found = $"{sources.Count} sources, {contracts} contracts, {models} models, {fromSourceWithErrors} from source with errors, {compiledClean} exporters compiled.";
        Assert.True(sources.Count >= 300, found);
        Assert.True(models >= 120, found);
        Assert.True(fromSourceWithErrors >= 3, found);
        Assert.True(compiledClean >= 90, found);
    }

    // Source the compiler rejects still gets a model where the contract's own rules are kept, and the generator writes
    // from it or writes nothing. It never throws, and the contract beside it keeps its exporter: the compiler's errors
    // are the report.
    [Theory]
    [MemberData(nameof(SourceWithErrorsTests.Sources), MemberType = typeof(SourceWithErrorsTests))]
    public void For_every_model_the_builder_gives_from_source_that_does_not_compile_the_emitter_writes_code(string what, string source)
    {
        var read = Read(ExporterGeneratorTests.Usings + source, Good);
        Assert.True(read.HasErrors, $"{what}: the source compiles.");
        foreach (var model in read.Models)
            AssertEmits(model, what);

        var run = Generated.Run(read.Compilation);

        Assert.All(run.Diagnostics, diagnostic => Assert.Equal(NoExporter.Id, diagnostic.Id));
        Assert.Contains(run.Files, file => file.HintName == "GoodExporter.g.cs");
    }

    private static void AssertEmits(ContractModel model, string from)
    {
        string text;
        try
        {
            text = ExporterEmitter.Emit(model);
        }
        catch (Exception exception)
        {
            Assert.Fail($"The emitter threw for {model.QualifiedName}: {exception}{Environment.NewLine}From:{Environment.NewLine}{from}");
            return;
        }

        Assert.Contains($"class {ExporterEmitter.ClassName(model)} ", text, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(ExporterEmitter.HintName(model)));

        // A model breaks no rule across its records and unions, and nor does the model its signature is read back as.
        Assert.Empty(ContractChecks.CheckGraph(ContractChecks.GraphOf(model), TestContext.Current.CancellationToken));
        var (read, problem) = ContractSignature.Parse(model.Signature);
        Assert.Null(problem);
        Assert.Empty(ContractChecks.CheckGraph(ContractChecks.GraphOf(read!), TestContext.Current.CancellationToken));

        // Nor does it break a rule of its shape, read either way.
        Assert.Empty(ContractChecks.CheckShape(model));
        Assert.Empty(ContractChecks.CheckShape(read!));
        Assert.Empty(ContractChecks.CheckNames(model));
        Assert.Empty(ContractChecks.CheckNames(read!));
    }

    // Every contract of the sources, read as the generator reads it.
    private static Reading Read(params string[] sources)
    {
        var compilation = GeneratorCompilations.Create(sources);
        var models = new List<ContractModel>();
        var contracts = 0;
        if (ContractValues.Create(compilation) is { } values)
        {
            foreach (var tree in compilation.SyntaxTrees)
            {
                var semantic = compilation.GetSemanticModel(tree);
                var declarations = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InterfaceDeclarationSyntax>();
                foreach (var declaration in declarations)
                {
                    if (semantic.GetDeclaredSymbol(declaration, TestContext.Current.CancellationToken) is not { } contract ||
                        !values.IsContract(contract))
                    {
                        continue;
                    }

                    contracts++;
                    var (model, _) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
                    if (model is not null)
                        models.Add(model);
                }
            }
        }

        var hasErrors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return new Reading(compilation, contracts, models, hasErrors);
    }

    private sealed record Reading(CSharpCompilation Compilation, int Contracts, List<ContractModel> Models, bool HasErrors);
}

/// <summary>All the contract source this project's tests hold.</summary>
internal static class TestSources
{
    private const string Marker = "OahuContract";

    /// <summary>
    /// Each text with a contract in it: the string literals of this assembly's code, the strings its theories are
    /// given, and the source files copied beside it.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = Harvest();

    /// <summary>
    /// Whether the source has what the contracts page says a generated file does not compile with: a member marked
    /// obsolete as an error.
    /// </summary>
    public static bool IsOutsideThePromise(string source) => source.Contains("error: true", StringComparison.Ordinal);

    /// <summary>Whether the source has an attribute that makes the compiler warn wherever its target is named.</summary>
    public static bool HasAnAttributeThatWarns(string source) =>
        source.Contains("Obsolete", StringComparison.Ordinal) ||
        source.Contains("Experimental", StringComparison.Ordinal) ||
        source.Contains("CLSCompliant", StringComparison.Ordinal);

    private static List<string> Harvest()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var assembly = typeof(TestSources).Assembly;

        // The literals of the code: a constant, and a constant joined to others, is one literal.
        using (var file = File.OpenRead(assembly.Location))
        using (var image = new PEReader(file))
        {
            var metadata = image.GetMetadataReader();
            var handle = MetadataTokens.UserStringHandle(0);
            do
            {
                Add(found, metadata.GetUserString(handle));
                handle = metadata.GetNextHandle(handle);
            }
            while (!handle.IsNil);
        }

        // The strings given to theories, and constants that no code reads. Many theories are given pairs of text, each
        // an edit to a source their class holds: every such source is taken with each row's edits made to it. A row's
        // strings are read as pairs from its first and from its second, and an array among them as pairs of its own.
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var type in assembly.GetTypes())
        {
            var constants = new List<string>();
            foreach (var field in type.GetFields(all))
            {
                if (field.IsLiteral && field.GetRawConstantValue() is string constant)
                {
                    Add(found, constant);
                    constants.Add(constant);
                }
            }

            var rows = new List<object?[]>();
            foreach (var method in type.GetMethods(all))
            {
                foreach (var attribute in method.CustomAttributes)
                    rows.Add([.. attribute.ConstructorArguments.Select(Value)]);
            }

            foreach (var property in type.GetProperties(all))
            {
                if (property.GetMethod is { IsStatic: true } && typeof(IEnumerable<ITheoryDataRow>).IsAssignableFrom(property.PropertyType))
                    rows.AddRange(((IEnumerable<ITheoryDataRow>)property.GetValue(null)!).Select(row => row.GetData()));
            }

            foreach (var row in rows)
            {
                var strings = new List<string>();
                var edits = new List<List<string>>();
                foreach (var item in row)
                {
                    if (item is string text)
                    {
                        strings.Add(text);
                    }
                    else if (item is IEnumerable<object?> items)
                    {
                        var array = items.OfType<string>().ToList();
                        strings.AddRange(array);
                        edits.Add(array);
                    }
                }

                foreach (var text in strings)
                    Add(found, text);
                foreach (var constant in constants)
                {
                    Add(found, Edited(constant, strings, 0));
                    Add(found, Edited(constant, strings, 1));
                    foreach (var array in edits)
                        Add(found, Edited(constant, array, 0));
                }
            }
        }

        foreach (var path in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.cs", SearchOption.AllDirectories))
            Add(found, File.ReadAllText(path));

        return [.. found];
    }

    private static string Edited(string source, List<string> row, int first)
    {
        for (var index = first; index + 1 < row.Count; index += 2)
        {
            if (row[index].Length > 0)
                source = source.Replace(row[index], row[index + 1], StringComparison.Ordinal);
        }

        return source;
    }

    private static object? Value(CustomAttributeTypedArgument argument) =>
        argument.Value is IEnumerable<CustomAttributeTypedArgument> items ? items.Select(Value).ToArray() : argument.Value;

    private static void Add(SortedSet<string> found, string text)
    {
        if (text.Contains(Marker, StringComparison.Ordinal) && text.Contains("interface", StringComparison.Ordinal))
            found.Add(text);
    }
}
