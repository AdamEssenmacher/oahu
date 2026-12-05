using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// An editor runs the analyzer on source as it is typed, which most of the time does not compile. The model is read
/// from whatever symbols the compiler makes of such source, and neither it nor the analyzer fails on them.
/// </summary>
public sealed class SourceWithErrorsTests
{
    private const string Usings = "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing AdamE.Oahu;\n";

    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    public static TheoryData<string, string> Sources => new()
    {
        { "a type that does not exist", "[OahuContract] public interface IA { IOahuState<Missing> S { get; } }" },
        { "two records with one name", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X);\npublic sealed record R(int Y);" },
        { "two parameters with one name", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X, int X);" },
        { "a parameter list that is not closed", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X" },
        { "two streams and two methods with one name", "[OahuContract] public interface IA { IOahuState<R> S { get; } IOahuState<R> S { get; } void M(); void M(); }\npublic sealed record R(int X);" },
        { "an enum with repeated and unfinished members", "[OahuContract] public interface IA { IOahuState<E> S { get; } }\npublic enum E { A, A, B = , C = Missing }" },
        { "a case of a base that does not exist", "[OahuContract] public interface IA { IOahuState<U> S { get; } }\npublic abstract record U { public sealed record C(int X) : Missing; public sealed record D(Missing M) : U; }" },
        { "fields of types that do not exist", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(Missing X, OahuList<Missing> Y, Missing? Z);" },
        { "a record that derives from itself", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic record R : R;" },
        { "two records that derive from each other", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic record R(int X) : Q(X);\npublic record Q(int X) : R(X);" },
        { "streams with no, too few or too many type arguments", "[OahuContract] public interface IA { IOahuState<> S { get; } IOahuState T { get; } IOahuEvents<int, int> E { get; } }" },
        { "a partial record with two parameter lists", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic partial record R(int X);\npublic partial record R(int Y);" },
        { "a row with two keys that implements its interface twice", "[OahuContract] public interface IA { IOahuKeyedList<R> S { get; } }\npublic sealed record R(string Key, string Key) : IOahuKeyed, IOahuKeyed;" },
        { "a row whose key has no type and no body", "[OahuContract] public interface IA { IOahuKeyedList<R> S { get; } }\npublic sealed record R(Missing Key) : IOahuKeyed { string IOahuKeyed.Key => ; }" },
        { "methods with unknown types, two tokens and an unfinished default", "[OahuContract] public interface IA { void M(Missing m, CancellationToken c, CancellationToken d); Task<Missing> N(); Missing O(ref Missing x = ); }" },
        { "a record struct that holds itself", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic readonly record struct R(R X);" },
        { "a record with members declared twice", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X) { public int X { get; set; } public int X { get; init; } public void Deconstruct(out int X) { X = 0; } public R(R other) { } }" },
        { "a contract declared twice that extends itself", "[OahuContract] public interface IA : IA { IOahuState<int> S { get; } }\n[OahuContract] public interface IA { }" },
        { "a generic contract with a constraint that does not exist", "[OahuContract] public interface IA<T> where T : Missing { IOahuState<T> S { get; } class Inner { } }" },
        { "a union with a case declared twice", "[OahuContract] public interface IA { IOahuState<U> S { get; } }\npublic abstract record U(int X) { public sealed record C(int X, int X) : U(Missing); public sealed record C() : U(1); }" },
        { "streams of a tuple, an array, a function pointer and dynamic", "[OahuContract] public interface IA { IOahuState<(int, Missing)> S { get; } IOahuState<int[]> T { get; } IOahuState<delegate*<int>> P { get; } IOahuState<dynamic> D { get; } }" },
        { "a record with two indexers and an event", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X) { public required int Y { get; init; } event Action E; public int this[int i] { get => 0; set { } } public int this[int i] => 0; }" },
        { "an attribute that is not closed", "[OahuContract public interface IA { IOahuState<int> S { get; }" },
        { "a record with a base that does not exist", "[OahuContract] public interface IA { IOahuState<R> S { get; } }\npublic sealed record R(int X) : IOahuKeyed, Missing, System.IDisposable;" },
        { "a case named as its union", "[OahuContract] public interface IA { IOahuState<U> S { get; } }\npublic abstract record U { public sealed record U : U; public record V : U.U; }" },
        { "a keyed list of a string", "[OahuContract] public interface IA { IOahuKeyedList<string> S { get; } }" },
        { "a keyed list of an int", "[OahuContract] public interface IA { IOahuKeyedList<int> S { get; } }" },
        { "a keyed list of a list", "[OahuContract] public interface IA { IOahuKeyedList<OahuList<R>> S { get; } }\npublic sealed record R(int X);" },
        { "keyed lists of an enum, a record and a union that are not rows", "[OahuContract] public interface IA { IOahuKeyedList<E> S { get; } IOahuKeyedList<R> T { get; } IOahuKeyedList<U> V { get; } }\npublic enum E { A }\npublic sealed record R(int X);\npublic abstract record U { public sealed record C(int X) : U; }" },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Source_that_does_not_compile_is_read_without_failing(string what, string source)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(Usings + source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.True(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
            $"{what}: the source compiles.");

        // The model, read as a generator would read it: a problem or a model, never an exception, and no problem twice,
        // though such source can declare one type twice.
        var values = ContractValues.Create(compilation)!;
        var contracts = compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type, TestContext.Current.CancellationToken)
            .OfType<INamedTypeSymbol>().Where(values.IsContract).ToArray();
        Assert.NotEmpty(contracts);
        foreach (var contract in contracts)
        {
            var (model, problems) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
            Assert.Equal(model is null, problems.Length > 0);
            PlacementTests.AssertEachOnce(problems);
        }

        // The analyzer: an exception in it is reported by the compiler as AD0001, in the analyzer's name.
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.All(diagnostics, diagnostic => Assert.StartsWith("OAHU", diagnostic.Id, StringComparison.Ordinal));
    }
}
