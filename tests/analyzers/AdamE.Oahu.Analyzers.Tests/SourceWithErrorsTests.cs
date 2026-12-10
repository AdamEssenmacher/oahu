using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// Source as it is typed does not compile most of the time, and that is what an editor gives whatever reads a contract.
/// The model is read from whatever symbols the compiler makes of such source, and does not fail on them.
/// </summary>
public sealed class SourceWithErrorsTests
{
    private const string Usings = "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing AdamE.Oahu;\n";

    // More uses than any of these sources has between a problem and its contract.
    private const int WayTooLong = 100;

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
        { "a case that is abstract, on its own", "[OahuContract] public interface IA { IOahuState<Root.Branch> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch : Root { public sealed record Leaf : Branch; } }" },
        { "a case that is abstract and takes itself, beside a type of its name", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch(Branch? Next, Holder.Branch Twin) : Root { public sealed record Leaf(Branch? Next, Holder.Branch Twin) : Branch(Next, Twin); } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "a case that is abstract, used before its union", "[OahuContract] public interface IA { IOahuState<Root.Branch> S { get; } IOahuState<Root> T { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch(Branch? Next, Holder.Branch Twin) : Root { public sealed record Leaf(Branch? Next, Holder.Branch Twin) : Branch(Next, Twin); } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "abstract cases two deep that take each other", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch(Branch.Twig? Down, Holder.Branch Twin) : Root { public abstract record Twig(Branch? Up, Twig? Next, Holder.Inner Other) : Branch(Next, null!) { public sealed record Leaf(Twig? Last) : Twig(null, Last, null!); } } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "a record inside a case that takes the case, beside a type of its name", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public sealed record Leaf(Leaf.Inner? In) : Root { public sealed record Inner(Leaf? Back, Root? Up, Inner? Next, Holder.Inner Twin); } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "a union inside its own case, with an abstract case that takes itself", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public sealed record Leaf(Leaf.Branch? In) : Root { public abstract record Branch(Branch? Next, Branch.Inner? Deep, Holder.Branch Twin) { public abstract record Inner(Inner? Again, Holder.Inner Twin2) : Branch(null, Again, null!) { public sealed record Last : Inner(null, null!); } } } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "an enum inside an abstract case, beside an enum of its name", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch(Branch.Kind Mine, Holder.Kind Other, Branch? Next) : Root { public enum Kind { A } public sealed record Leaf() : Branch(Kind.A, Holder.Kind.B, null); } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "a contract inside a record it uses, beside a type of its name", "public sealed record Branch(Holder.Branch Twin, Branch.Inner? In) { [OahuContract] public interface IA { IOahuState<Branch> S { get; } IOahuState<Missing> Z { get; } } public sealed record Inner(Branch? Back, Holder.Inner Twin); }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
        { "a generic case that takes itself, beside a type of its name", "[OahuContract] public interface IA { IOahuState<Root> S { get; } IOahuState<Root.Branch<int>> T { get; } IOahuState<Missing> Z { get; } }\npublic abstract record Root { public abstract record Branch<T>(Branch<T>? Next, T Value, Holder.Branch Twin) : Root { public sealed record Leaf() : Branch<T>(null, default!, null!); } }\npublic static class Holder { public sealed record Branch(int X); public sealed record Inner(int X); public enum Kind { B } }" },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public void Source_that_does_not_compile_is_read_without_failing(string what, string source)
    {
        var compilation = Compile(what, source);

        // A problem or a model, never an exception, and no problem twice, though such source can declare one type
        // twice.
        var values = ContractValues.Create(compilation)!;
        var contracts = values.Contracts(TestContext.Current.CancellationToken).ToArray();
        Assert.NotEmpty(contracts);
        foreach (var contract in contracts)
        {
            var (model, problems) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
            // A problem leaves no model. So does what the compiler could not read, which is the compiler's to report.
            Assert.True(problems.IsEmpty || model is null);
            PlacementTests.AssertEachOnce(problems);

            // The way from each problem to the contract is found when a problem is placed, so it is walked here: it
            // ends, and the problem has a place.
            Assert.All(problems, problem =>
            {
                Assert.InRange(problem.Uses.Take(WayTooLong).Count(), 0, WayTooLong - 1);
                Assert.True(compilation.ContainsSyntaxTree(problem.Place(contract, compilation).Location.SourceTree!));
            });
        }
    }

    // The source as a compilation, which has errors.
    internal static CSharpCompilation Compile(string what, string source)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(Usings + source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.True(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
            $"{what}: the source compiles.");
        return compilation;
    }
}
