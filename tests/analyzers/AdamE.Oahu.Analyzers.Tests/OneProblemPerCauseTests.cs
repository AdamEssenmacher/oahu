using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// Each cause is one problem, on the symbol that declares it, and nothing is reported of what depends on input another
/// rule, or the compiler, refuses: the rule of the contract model's page. Each row is a cause with every diagnostic it
/// gives, the compiler's beside the analyzer's, read with its types in source and, where they compile on their own, from
/// a referenced assembly as a build gives it. The rows where one rule refuses what another reads are the ones the rule
/// is for. The rest show one problem per cause where a review could take two for one cause, or one for two causes.
/// </summary>
public sealed class OneProblemPerCauseTests
{
    private const string Head = "using System;\nusing AdamE.Oahu;\n\n";

    private static readonly string[] None = [];

    // What breaks no rule of the analyzer's but the compiler's: the compiler reports it, and nothing else does.
    private static readonly Row[] Unknown =
    [
        new("values of a type that does not exist",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<Missing> Value { get; }\n    IOahuState<R> Held { get; }\n    IOahuKeyedList<Tag> Tags { get; }\n    void Pick(Missing m);\n    Missing Make();\n}",
            "public sealed record R(Missing M, OahuList<Missing> Ms, Missing? Maybe);\npublic sealed record Tag(Missing Key) : IOahuKeyed;",
            ["CS0246", "CS0738"], None, null),
        new("a stream whose own type does not exist",
            "[OahuContract] public interface IScreen { IOahuStat<int> Value { get; } }", null,
            ["CS0246"], None, null),
        new("a parameter with no name",
            "[OahuContract] public interface IScreen { void Save(int); }", null,
            ["CS1001"], None, null),
    ];

    // A name declared twice is the compiler's, and no name rule compares the two. Names equal only when letter case and
    // underscores are ignored compile, and so do methods of one name with other parameters: the rules report those.
    private static readonly Row[] DeclaredTwice =
    [
        new("two streams of one name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    IOahuState<int> Count { get; }\n}", null,
            ["CS0102"], None, null),
        new("a stream and a method of one name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    void Count();\n}", null,
            ["CS0102"], None, null),
        new("two methods of one name and one signature",
            "[OahuContract] public interface IScreen\n{\n    void Save(int value);\n    void Save(int other);\n}", null,
            ["CS0111"], None, null),
        new("two methods of one name and other signatures",
            "[OahuContract] public interface IScreen\n{\n    void Save();\n    void Save(int value);\n}", null,
            None, ["OAHU018 Save"], null),
        new("two methods whose names differ in case",
            "[OahuContract] public interface IScreen\n{\n    void Save();\n    void save();\n}", null,
            None, ["OAHU018 save"], null),
        new("two fields of one name",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int Count, int Count);",
            ["CS0100", "CS0102"], None, null),
        new("two fields whose names differ in case",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int Count, int count);",
            None, ["OAHU033 count"], ["OAHU033 Value"]),
        new("two enum members of one name",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low, Low }",
            ["CS0102"], None, null),
        new("two enum members whose names differ in case",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low, LOW }",
            None, ["OAHU032 LOW"], ["OAHU032 Level"]),
        new("a case with its union's name",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record Shape : global::Shape;\n    public sealed record Square(double Side) : global::Shape;\n}",
            ["CS0542"], None, null),
        new("a case with the name of its union's field",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Circle)\n{\n    public sealed record Circle(int Size) : Shape(Size);\n}",
            ["CS0102"], None, null),
        new("a case whose name differs in case from its union's field",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Circle)\n{\n    public sealed record CIRCLE(int Circle) : Shape(Circle);\n}",
            None, ["OAHU042 CIRCLE"], ["OAHU042 Shape"]),
    ];

    // A type parameter is declared only by what is generic, and each way one can reach a value is refused once, where
    // the generic method, contract, value or case is declared.
    private static readonly Row[] TypeParameters =
    [
        new("a generic method",
            "[OahuContract] public interface IScreen\n{\n    void Pick<T>(T value);\n    T Make<T>();\n}", null,
            None, ["OAHU017 Pick", "OAHU017 Make"], null),
        new("a generic contract",
            "[OahuContract] public interface IScreen<T>\n{\n    IOahuState<T> Value { get; }\n    T Other { get; }\n    void Pick(T value);\n}", null,
            None, ["OAHU004 IScreen"], null),
        new("a contract nested in a generic type",
            "public static class Outer<T>\n{\n    [OahuContract] public interface IScreen\n    {\n        IOahuState<T> Value { get; }\n        void Pick(T value);\n    }\n}", null,
            None, ["OAHU004 IScreen"], null),
        new("a generic value",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<Box<int>> Boxed { get; }\n    IOahuState<Outer<int>.Item> Nested { get; }\n}",
            "public sealed record Box<T>(T Item);\npublic static class Outer<T> { public sealed record Item(T Value); }",
            None, ["OAHU023 Boxed", "OAHU023 Nested"], ["OAHU023 Boxed", "OAHU023 Nested"]),
        new("a generic case",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record Circle<T>(T Radius) : Shape;\n    public sealed record Square(double Side) : Shape;\n}",
            None, ["OAHU023 Circle"], ["OAHU023 Shape"]),
        new("a generic case with a field of its own type",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record Circle<T>(Circle<T>? Next, int Size) : Shape;\n    public sealed record Square(double Side) : Shape;\n}",
            None, ["OAHU023 Circle"], ["OAHU023 Shape"]),
    ];

    // A field without a nullable annotation is OAHU038, of the type that declares it. What its annotation would be is
    // not known, so nothing compares it.
    private static readonly Row[] Annotations =
    [
        new("a union without annotations, with a case that has them",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "#nullable disable\npublic abstract record Shape(string Label)\n{\n#nullable restore\n    public sealed record Circle(string Label, double Radius) : Shape(Label);\n#nullable disable\n}\n#nullable restore",
            None, ["OAHU038 Shape"], ["OAHU038 Shape"]),
        new("a union with annotations, with a case without them",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(string Label)\n{\n#nullable disable\n    public sealed record Circle(string Label, double Radius) : Shape(Label);\n#nullable restore\n}",
            None, ["OAHU038 Circle"], ["OAHU038 Shape"]),
        new("a row whose Key has no annotation",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "#nullable disable\npublic sealed record Tag(string Key, int Count) : IOahuKeyed;\n#nullable restore",
            None, ["OAHU038 Tag"], ["OAHU038 Tags"]),
    ];

    // A row's key that is not a string never null is OAHU037 alone. Such a key cannot implement IOahuKeyed, so an
    // implementation of its own follows from it, and is not reported.
    private static readonly Row[] Keys =
    [
        new("a row whose Key is an int, with an implementation of its own",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(int Key, int Count) : IOahuKeyed { string IOahuKeyed.Key => Key.ToString(); }",
            None, ["OAHU037 Key"], ["OAHU037 Tags"]),
        new("a row whose Key is nullable, with an implementation of its own",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(string? Key, int Count) : IOahuKeyed { string IOahuKeyed.Key => Key ?? \"\"; }",
            None, ["OAHU037 Key"], ["OAHU037 Tags"]),
        new("a row whose Key is an int, with no implementation",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(int Key, int Count) : IOahuKeyed;",
            ["CS0738"], ["OAHU037 Key"], null),
    ];

    // A type with its own contract's native name is OAHU022, of that contract. With two contracts of that native name,
    // what else it clashes with follows from that and from the contracts' own clash, OAHU043.
    private static readonly Row[] NativeNames =
    [
        new("two contracts of one native name, each using a type of that name",
            "namespace A { [OahuContract] public interface IView { IOahuState<View> V { get; } } }\nnamespace B { [OahuContract] public interface IView { IOahuState<View> V { get; } } }",
            "namespace A { public sealed record View(int N); }\nnamespace B { public sealed record View(int N); }",
            None, ["OAHU043 IView", "OAHU022 V", "OAHU043 IView", "OAHU022 V"], ["OAHU043 IView", "OAHU022 V", "OAHU043 IView", "OAHU022 V"]),
        new("a type with the contract's native name, used through two streams",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<Screen> First { get; }\n    IOahuState<Screen> Second { get; }\n}",
            "public sealed record Screen(int N);",
            None, ["OAHU022 First"], ["OAHU022 First"]),
    ];

    // One cause, already one problem: what a rule refuses is read no further.
    private static readonly Row[] Refused =
    [
        new("a union with no case, held by a record",
            "[OahuContract] public interface IScreen { IOahuState<Holder> Held { get; } }",
            "public sealed record Holder(Empty E);\npublic abstract record Empty;",
            None, ["OAHU030 Empty"], ["OAHU030 Held"]),
        new("an enum with no member",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { }",
            None, ["OAHU032 Level"], ["OAHU032 Level"]),
        new("a field typed as a case",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(Shape.Circle C);\npublic abstract record Shape(string Label) { public sealed record Circle(string Label) : Shape(Label); }",
            None, ["OAHU020 C"], ["OAHU020 Value"]),
        new("a record that generated code cannot reach, with a field",
            "[OahuContract] public interface IScreen { IOahuState<Outer.Deep> Deep { get; } }",
            "public class Outer { protected internal sealed record Deep(Inner I); }\npublic sealed record Inner(int N);",
            ["CS0053"], ["OAHU024 Deep"], null),
        new("a compiled row with two Deconstructs marked as the compiler's",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(string Key, int N) : IOahuKeyed { [System.Runtime.CompilerServices.CompilerGenerated] public void Deconstruct(out string Key) { Key = this.Key; } }",
            None, ["OAHU028 Deconstruct"], ["OAHU028 Tags"]),
    ];

    // Two causes, so two problems.
    private static readonly Row[] TwoCauses =
    [
        new("a params array",
            "[OahuContract] public interface IScreen { void Add(params int[] values); }", null,
            None, ["OAHU015 values", "OAHU019 values"], null),
        new("two values, one of them not a value",
            "[OahuContract] public interface IScreen { void Pick(int a, object b); }", null,
            None, ["OAHU013 Pick", "OAHU019 b"], null),
    ];

    // One problem where each fix is made: on each record of a cycle, as the compiler reports a struct layout cycle on
    // each struct; on each list of a record that is no bytes; and on each type of an assembly without annotations. A
    // compiled type's problem is each contract's that uses it, at its own use. A compiled record that declares the
    // compiler's Deconstruct shows no fields, and is read as a record with no parameter list, as the contract model's
    // page lists.
    private static readonly Row[] ByDesign =
    [
        new("a cycle that two contracts reach from different ends",
            "[OahuContract] public interface IOne { IOahuState<A> A { get; } }\n[OahuContract] public interface ITwo { IOahuState<C> C { get; } }",
            "public sealed record A(B B, C C);\npublic sealed record B(A A);\npublic sealed record C(A A);",
            None, ["OAHU035 A", "OAHU035 B", "OAHU035 C"],
            ["OAHU035 A", "OAHU035 A", "OAHU035 A", "OAHU035 C", "OAHU035 C", "OAHU035 C"]),
        new("two lists of a record that is no bytes",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<OahuList<Blank>> First { get; }\n    IOahuState<OahuList<Blank>> Second { get; }\n}",
            "public sealed record Blank;",
            None, ["OAHU036 First", "OAHU036 Second"], ["OAHU036 First", "OAHU036 Second"]),
        new("a union and its case, both without annotations",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "#nullable disable\npublic abstract record Shape(string Label) { public sealed record Circle(string Label, double Radius) : Shape(Label); }\n#nullable restore",
            None, ["OAHU038 Shape", "OAHU038 Circle"], ["OAHU038 Shape", "OAHU038 Shape"]),
        new("a row that declares the compiler's Deconstruct",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(string Key, int N) : IOahuKeyed { public void Deconstruct(out string Key, out int N) { Key = this.Key; N = this.N; } }",
            None, ["OAHU028 Deconstruct"], ["OAHU002 Tags", "OAHU002 Tags", "OAHU025 Tags", "OAHU025 Tags", "OAHU028 Tags", "OAHU037 Tags"]),
        new("a case that declares the compiler's Deconstruct",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(string Label) { public sealed record Circle(string Label, double R) : Shape(Label) { public void Deconstruct(out string Label, out double R) { Label = this.Label; R = this.R; } } }",
            None, ["OAHU028 Deconstruct"], ["OAHU002 Shape", "OAHU025 Shape", "OAHU027 Shape", "OAHU028 Shape"]),
    ];

    private static readonly Row[] Rows = [.. Unknown, .. DeclaredTwice, .. TypeParameters, .. Annotations, .. Keys, .. NativeNames, .. Refused, .. TwoCauses, .. ByDesign];

    public static TheoryData<string> InSource => new(Rows.Select(row => row.What));

    public static TheoryData<string> OverCompiledTypes => new(Rows.Where(row => row.Compiled is not null).Select(row => row.What));

    [Theory]
    [MemberData(nameof(InSource))]
    public async Task Each_cause_is_one_problem_with_its_types_in_source(string what)
    {
        var row = Rows.Single(each => each.What == what);
        var compilation = Compile(Head + row.Contract + (row.Types is null ? "" : "\n" + row.Types));

        Assert.Equal(row.Errors, Errors(compilation));
        Assert.Equal(row.Source, await Diagnostics(compilation));

        // Each contract has a problem, or reaches what the compiler could not read, and so has no model either way.
        var values = ContractValues.Create(compilation)!;
        Assert.All(values.Contracts(TestContext.Current.CancellationToken), contract =>
            Assert.Null(ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Model));
    }

    [Theory]
    [MemberData(nameof(OverCompiledTypes))]
    public async Task Each_cause_is_one_problem_with_its_types_compiled(string what)
    {
        var row = Rows.Single(each => each.What == what);
        var library = CSharpCompilation.Create("Values", [CSharpSyntaxTree.ParseText(Head + row.Types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = library.Emit(image, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

        var compilation = Compile(Head + row.Contract, MetadataReference.CreateFromImage(image.ToArray()));
        Assert.Empty(Errors(compilation));
        Assert.Equal(row.Compiled!, await Diagnostics(compilation));
    }

    private static CSharpCompilation Compile(string source, params MetadataReference[] more) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
            [.. ValueDeclarationTests.References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The compiler's errors, each kind once, in order of their IDs.
    private static string[] Errors(Compilation compilation) =>
        [.. compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.Id).Distinct().Order(StringComparer.Ordinal)];

    // The analyzer's diagnostics in the order of the source, each as its ID and the text it is on.
    private static async Task<string[]> Diagnostics(Compilation compilation)
    {
        ImmutableArray<Diagnostic> diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start).ThenBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .Select(diagnostic => $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")];
    }

    /// <summary>A cause, and what it gives.</summary>
    /// <param name="What">The cause, which names the row.</param>
    /// <param name="Contract">The contracts, in source.</param>
    /// <param name="Types">The records, unions and enums the contracts use, or null when they use none.</param>
    /// <param name="Errors">The compiler's errors with the types in source, each kind once.</param>
    /// <param name="Source">The analyzer's diagnostics with the types in source.</param>
    /// <param name="Compiled">The analyzer's diagnostics with the types in a reference assembly, or null when they do not compile on their own.</param>
    private sealed record Row(string What, string Contract, string? Types, string[] Errors, string[] Source, string[]? Compiled);
}
