using System.Collections.Immutable;
using System.Globalization;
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
public sealed partial class OneProblemPerCauseTests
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
        new("a record's two fields with no name",
            "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }", "public sealed record Holder(int, int);",
            ["CS0102", "CS1001"], None, null),
        new("a field that starts with an underscore beside one of its name without it",
            "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }", "public sealed record Holder(int _Count, int Count);",
            [], ["OAHU040 _Count"], null),
        new("a record that starts with an underscore beside one of its name without it",
            "[OahuContract] public interface IScreen { IOahuState<_Item> First { get; } IOahuState<Item> Second { get; } }",
            "public sealed record _Item(int N);\npublic sealed record Item(int N);", [], ["OAHU040 _Item"], null),
        new("two records not ASCII that would be one name if they were",
            "[OahuContract] public interface IScreen { IOahuState<Café> First { get; } IOahuState<CAFé> Second { get; } }",
            "public sealed record Café(int N);\npublic sealed record CAFé(int N);", [], ["OAHU039 Café", "OAHU039 CAFé"], null),
        new("two streams with no name",
            "[OahuContract] public interface IScreen { IOahuState<int> { get; } IOahuState<long> { get; } }", null,
            ["CS0102", "CS1001"], None, null),
        new("a union's field with no name, which its case takes by another",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record A(int V) : Shape(V); }", ["CS1001"], None, null),
        new("a union's field with no name, and its case's",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record A(int) : Shape(0); }", ["CS1001"], None, null),
        new("a case named with an underscore beside a union's field with no name",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record _(int V) : Shape(V); }", ["CS1001"], ["OAHU040 _"], null),

        // What a declaration derives from or implements, and a union's own fields, which no field of a case reads.
        new("a union whose only type that derives from it is a class",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape\n{\n    public sealed class End : Shape { }\n}", ["CS8865"], ["OAHU030 End"], null),
        new("a union whose only case that ends it is a class",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape\n{\n    public sealed record Next(Shape Child) : Shape;\n    public sealed class End : Shape { }\n}",
            ["CS8865"], ["OAHU030 End"], null),
        new("a keyed list's row implementing only an interface that does not exist",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(string Key) : IMissing;", ["CS0246", "CS0311"], None, null),
        new("a keyed list's row implementing an interface whose own interface does not exist",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public interface IFoo : IMissing { }\npublic sealed record Tag(string Key) : IFoo;", ["CS0246", "CS0311"], None, null),
        new("a union's own field of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(Missing Label)\n{\n    public sealed record Circle(string Label) : Shape(Label);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
        new("a keyed union's own key of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Item> Items { get; } }",
            "public abstract record Item(Missing Key) : IOahuKeyed\n{\n    public sealed record A(string Key) : Item(Key);\n}",
            ["CS0246", "CS0738", "CS1503", "CS8866"], None, null),
        new("a union's own list of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(OahuList<Missing> Labels)\n{\n    public sealed record Circle(OahuList<string> Labels) : Shape(Labels);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
    ];

    // A name declared twice is the compiler's error, and the name rule reports it too, beside the error: the analyzer
    // does not repeat the compiler's comparison of declarations, and leaves it nothing it is not sure the compiler
    // reports. Names equal only when letter case and underscores are ignored compile, and so do methods of one name with
    // other parameters: the rules report those alike.
    private static readonly Row[] DeclaredTwice =
    [
        new("two streams of one name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    IOahuState<int> Count { get; }\n}", null,
            ["CS0102"], ["OAHU018 Count"], null),
        new("a stream and a method of one name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    void Count();\n}", null,
            ["CS0102"], ["OAHU018 Count"], null),
        new("two methods of one name and one signature",
            "[OahuContract] public interface IScreen\n{\n    void Save(int value);\n    void Save(int other);\n}", null,
            ["CS0111"], ["OAHU018 Save"], null),
        new("two methods of one name and other signatures",
            "[OahuContract] public interface IScreen\n{\n    void Save();\n    void Save(int value);\n}", null,
            None, ["OAHU018 Save"], null),
        new("two methods whose names differ in case",
            "[OahuContract] public interface IScreen\n{\n    void Save();\n    void save();\n}", null,
            None, ["OAHU018 save"], null),
        new("two fields of one name",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int Count, int Count);",
            ["CS0100", "CS0102"], ["OAHU033 Count"], null),
        new("two fields whose names differ in case",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int Count, int count);",
            None, ["OAHU033 count"], ["OAHU033 Value"]),
        new("two enum members of one name",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low, Low }",
            ["CS0102"], ["OAHU032 Low"], null),
        new("two enum members whose names differ in case",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low, LOW }",
            None, ["OAHU032 LOW"], ["OAHU032 Level"]),
        new("a case with its union's name",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record Shape : global::Shape;\n    public sealed record Square(double Side) : global::Shape;\n}",
            ["CS0542"], ["OAHU042 Shape"], null),
        new("a case with the name of its union's field",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Circle)\n{\n    public sealed record Circle(int Size) : Shape(Size);\n}",
            ["CS0102"], ["OAHU027 Circle", "OAHU042 Circle"], null),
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
            None, ["OAHU023 Box", "OAHU023 Item"], ["OAHU023 Boxed", "OAHU023 Nested"]),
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

    // One problem where each fix is made: once for the records of a cycle, at the one whose full name comes first, as
    // fixing a field on its way back is the fix, and a way back from each record would cost the square of the cycle's
    // size; on each list of a record that is no bytes; and on each type of an assembly without annotations. A
    // compiled type's problem is each contract's that uses it, at its own use. A compiled record that declares the
    // compiler's Deconstruct shows no fields, and is read as a record with no parameter list, as the contract model's
    // page lists.
    private static readonly Row[] ByDesign =
    [
        new("a cycle that two contracts reach from different ends",
            "[OahuContract] public interface IOne { IOahuState<A> A { get; } }\n[OahuContract] public interface ITwo { IOahuState<C> C { get; } }",
            "public sealed record A(B B, C C);\npublic sealed record B(A A);\npublic sealed record C(A A);",
            None, ["OAHU035 A"], ["OAHU035 A", "OAHU035 C"]),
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

    // What the first review of the rule found, each where a suppression reached past what depends on the refused
    // input, or fell short of it. A name declared twice is now reported beside the compiler's error, as above.
    private static readonly Row[] Narrowed =
    [
        new("an enum member declared twice, whose number another member has",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low = 0, Low = 1, High = 1 }",
            ["CS0102"], ["OAHU032 Low", "OAHU032 High"], null),
        new("an enum member declared twice, with the number of a member before it",
            "[OahuContract] public interface IScreen { IOahuState<Level> Level { get; } }",
            "public enum Level { Low = 0, High = 1, Low = 1 }",
            ["CS0102"], ["OAHU032 Low", "OAHU032 Low"], null),
        new("a case with the name of its union's field, beside a field it does not take",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Circle, int Size)\n{\n    public sealed record Circle(int N) : Shape(N, 0);\n}",
            ["CS0102"], ["OAHU027 Circle", "OAHU027 Circle", "OAHU042 Circle"], null),
        new("generic methods of one signature, their type parameters named apart",
            "[OahuContract] public interface IScreen\n{\n    void Save<T>(T item);\n    void Save<U>(U item);\n    void Load<T>(OahuList<T> items);\n    void Load<U>(OahuList<U> items);\n    void Keep<T>(T[] items);\n    void Keep<U>(U[] items);\n    void Pick<T>(Outer<T>.Inner item);\n    void Pick<U>(Outer<U>.Inner item);\n}",
            "public static class Outer<T> { public sealed class Inner { } }",
            ["CS0111"],
            ["OAHU017 Save", "OAHU017 Save", "OAHU018 Save", "OAHU017 Load", "OAHU017 Load", "OAHU018 Load", "OAHU017 Keep", "OAHU019 items", "OAHU017 Keep", "OAHU018 Keep", "OAHU019 items", "OAHU017 Pick", "OAHU019 item", "OAHU017 Pick", "OAHU018 Pick", "OAHU019 item"],
            null),
        new("methods of one signature through dynamic and object, and through tuples named apart",
            "[OahuContract] public interface IScreen\n{\n    void Save(dynamic item);\n    void Save(object item);\n    void Pair((int A, int B) item);\n    void Pair((int C, int D) item);\n}", null,
            ["CS0111", "CS1980"], ["OAHU019 item", "OAHU018 Save", "OAHU019 item", "OAHU019 item", "OAHU018 Pair", "OAHU019 item"], null),
        new("a case with the name of its union's field, passing the union's other field",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Circle, int Size)\n{\n    public sealed record Circle(int Size) : Shape(0, Size);\n}",
            ["CS0102"], ["OAHU027 Circle", "OAHU042 Circle"], null),
        new("a type with its contract's native name, and one of that name another contract uses",
            "[OahuContract] public interface IView { IOahuState<A.View> V { get; } }\n[OahuContract] public interface IOther { IOahuState<B.View> W { get; } }",
            "namespace A { public sealed record View(int N); }\nnamespace B { public sealed record View(int N); }",
            None, ["OAHU022 V", "OAHU043 W"], ["OAHU022 V", "OAHU043 W"]),
        new("a case's parameter of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(string Label)\n{\n    public sealed record Circle(Missing Label) : Shape(Label);\n}",
            ["CS0246", "CS8866"], None, null),
        new("a union whose only case is generic, and holds the union",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record More<T>(Shape Next) : Shape;\n}",
            None, ["OAHU023 More"], ["OAHU023 Shape"]),
        new("a keyed union with a generic case that implements the key otherwise and has an Id",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Shape> Shapes { get; } }",
            "public abstract record Shape(string Key) : IOahuKeyed\n{\n    public sealed record More<T>(string Key, int Id) : Shape(Key), IOahuKeyed { string IOahuKeyed.Key => \"\"; }\n    public sealed record Plain(string Key) : Shape(Key);\n}",
            None, ["OAHU023 More"], ["OAHU023 Shapes"]),
        new("a generic case that breaks the rules of a case",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public record more<T>(int N) : Shape;\n    public sealed record Plain(int N) : Shape;\n}",
            None, ["OAHU023 more"], ["OAHU023 Shape"]),
        new("a generic case that is a row with a key of its own",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record More<T>(int Key) : Shape, IOahuKeyed { string IOahuKeyed.Key => \"\"; }\n    public sealed record Plain(int N) : Shape;\n}",
            None, ["OAHU023 More"], ["OAHU023 Shape"]),
    ];

    // Four causes the review filed under the rule.
    private static readonly Row[] Filed =
    [
        new("a misspelled token beside a value",
            "[OahuContract] public interface IScreen { System.Threading.Tasks.Task Save(int item, CancelationToken token); }", null,
            ["CS0246"], None, null),
        new("a token with no name",
            "[OahuContract] public interface IScreen { System.Threading.Tasks.Task Save(System.Threading.CancellationToken); }", null,
            ["CS1001"], None, null),
        new("a token with no name beside a second token",
            "[OahuContract] public interface IScreen { System.Threading.Tasks.Task Save(System.Threading.CancellationToken, System.Threading.CancellationToken second); }", null,
            ["CS1001"], ["OAHU014 Save"], null),
        new("a generic record that two streams use",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<Box<int>> First { get; }\n    IOahuState<Box<string>> Second { get; }\n}",
            "public sealed record Box<T>(T Item);",
            None, ["OAHU023 Box"], ["OAHU023 First", "OAHU023 Second"]),
    ];

    // What the second review of the rule found: what is unknown is taken as what reports nothing, the compiler is left
    // only what it certainly reports, and what does not read the unknown is still read.
    private static readonly Row[] Reviewed =
    [
        new("a union that a generic case would end",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape\n{\n    public sealed record End<T>(int Size) : Shape;\n    public sealed record More(Shape Next) : Shape;\n}",
            None, ["OAHU023 End"], ["OAHU023 Shape"]),
        new("a generic case reached through its union and alone",
            "[OahuContract] public interface IOne { IOahuState<Shape> Shape { get; } }\n[OahuContract] public interface ITwo { IOahuState<Shape.End<int>> End { get; } }",
            "public abstract record Shape\n{\n    public sealed record End<T>(int Size) : Shape;\n    public sealed record Plain(int N) : Shape;\n}",
            None, ["OAHU023 End"], ["OAHU023 Shape", "OAHU023 End"]),
        new("a case's list of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(OahuList<string> Labels)\n{\n    public sealed record More(OahuList<Missing> Labels) : Shape(Labels);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
        new("a case's list of a type that does not exist, where its union takes no list",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(string Labels)\n{\n    public sealed record More(OahuList<Missing> Labels) : Shape(Labels);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
        new("a method and one of its name with a variable argument list",
            "[OahuContract] public interface IScreen\n{\n    void Save();\n    void Save(__arglist);\n}", null,
            None, ["OAHU015 Save", "OAHU018 Save"], null),
        new("generic methods of one signature through pointers, their type parameters named apart",
            "[OahuContract] public unsafe interface IScreen\n{\n    void Save<T>(T* item) where T : unmanaged;\n    void Save<U>(U* item) where U : unmanaged;\n}", null,
            ["CS0111", "CS0227"], ["OAHU017 Save", "OAHU019 item", "OAHU017 Save", "OAHU018 Save", "OAHU019 item"], null),
        new("a misspelled token with a name a value may not have",
            "[OahuContract] public interface IScreen { System.Threading.Tasks.Task Save(int value, CancelationToken _token); }", null,
            ["CS0246"], None, null),
        new("a case's parameter of a type in another constructed type, where the known part differs",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public static class Outer<T> { public sealed record Field<U>(U V); }\npublic abstract record Shape(Outer<int>.Field<string> Item)\n{\n    public sealed record More(Outer<long>.Field<Missing> Item) : Shape(Item);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
        new("a case's parameter of a type that does not exist, in its containing type",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public static class Outer<T> { public sealed record Field(int N); }\npublic abstract record Shape(Outer<int>.Field Item)\n{\n    public sealed record More(Outer<Missing>.Field Item) : Shape(Item);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
        new("a case without its union's optional field, passing the other",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Size, int Circle = 0)\n{\n    public sealed record Round(int Size) : Shape(Size);\n}",
            None, ["OAHU027 Round"], ["OAHU027 Shape"]),
        new("a case that takes its union's optional field, and passes nothing",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Size = 0)\n{\n    public sealed record Round(int Size) : Shape();\n}",
            None, ["OAHU027 Round"], null),
        new("a case with the name of its union's optional field, passing the other",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Size, int Circle = 0)\n{\n    public sealed record Circle(int Size) : Shape(Size);\n}",
            ["CS0102"], ["OAHU027 Circle", "OAHU042 Circle"], null),
        new("a case that takes none of its union's fields, with no argument list",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Size = 0)\n{\n    public sealed record Round(int N) : Shape;\n}",
            None, ["OAHU027 Round"], ["OAHU027 Shape"]),
        new("a case that takes none of its union's fields, calling another of its constructors",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int Size = 0)\n{\n    protected Shape(int size, int scale) : this(size * scale) { }\n    public sealed record Round(int N) : Shape(N, 2);\n}",
            None, ["OAHU027 Round"], null),
        new("a property of a type that does not exist, beside a method of its name",
            "[OahuContract] public interface IScreen\n{\n    IOahuStat<int> Count { get; }\n    void count();\n}", null,
            ["CS0246"], None, null),
        new("a method beside a property of a type that does not exist, of its name",
            "[OahuContract] public interface IScreen\n{\n    void count();\n    IOahuStat<int> Count { get; }\n}", null,
            ["CS0246"], None, null),
        new("two properties of types that do not exist, of one name",
            "[OahuContract] public interface IScreen\n{\n    IOahuStat<int> Count { get; }\n    IOahuStat<int> count { get; }\n}", null,
            ["CS0246"], None, null),
        new("a stream beside a property of a type that does not exist, of its name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    IOahuStat<int> count { get; }\n}", null,
            ["CS0246"], None, null),
        new("a property of a type that does not exist, not generic, beside a method of its name",
            "[OahuContract] public interface IScreen\n{\n    Missing Count { get; }\n    void count();\n}", null,
            ["CS0246"], None, null),
        new("a stream beside a method that returns a type that does not exist, of its name",
            "[OahuContract] public interface IScreen\n{\n    IOahuState<int> Count { get; }\n    Missing count();\n}", null,
            ["CS0246"], None, null),
        new("an editable of a value that does not exist, beside a method of its name",
            "[OahuContract] public interface IScreen\n{\n    IOahuEditable<Missing> Count { get; }\n    void count();\n}", null,
            ["CS0246"], None, null),
        new("a stream of a type that does not exist, with a body",
            "[OahuContract] public interface IScreen { Missing<int> Value { get => default!; } }", null,
            ["CS0246"], None, null),
    ];

    // A type that cannot be found where a rule reads it makes its contract unknown as a whole: no other problem of the
    // contract is reported, whatever else is wrong with it, until the type can be read. Each is a place a review found.
    // An interface of a type that cannot be found is still that interface, which no rule reads further: a row that
    // implements one and not IOahuKeyed is no row, as the compiler's CS0311 says too.
    private static readonly Row[] WholeContract =
    [
        new("a row that implements a known interface of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }",
            "public interface ITag<T> { }\npublic sealed record Row(string Key) : ITag<Missing>;",
            ["CS0246", "CS0311"], ["OAHU037 Rows"], null),
        new("a case's array of a type that does not exist, where its union's is of int",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int[] X)\n{\n    public sealed record One(Missing[] X) : Shape(X);\n}",
            ["CS0246", "CS1503", "CS8866"], None, null),
    ];

    // A rule that asks only which declaration a type is reads no further. A known declaration with a type argument that
    // cannot be found is still that declaration, and what is wrong with it is wrong whatever the argument is: it is
    // reported beside the compiler's error.
    private static readonly Row[] Declarations =
    [
        new("a property of a known type of a type that does not exist, which is no stream",
            "[OahuContract] public interface IScreen { System.Collections.Generic.List<Missing> Items { get; } }", null,
            ["CS0246"], ["OAHU008 Items"], null),
        new("a method that returns a known type of a type that does not exist",
            "[OahuContract] public interface IScreen { System.Collections.Generic.List<Missing> Make(); }", null,
            ["CS0246"], ["OAHU012 Make"], null),
        new("a contract that extends a known interface of a type that does not exist",
            "public interface IFace<T> { }\n[OahuContract] public interface IScreen : IFace<Missing> { IOahuState<int> Value { get; } }", null,
            ["CS0246"], ["OAHU007 IScreen"], null),
        new("a record that derives from a known record of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public record Base<T>(int N);\npublic sealed record R(int N) : Base<Missing>(N);",
            ["CS0246"], ["OAHU027 R"], null),
    ];

    private static readonly Row[] Rows =
        [.. Unknown, .. DeclaredTwice, .. TypeParameters, .. Annotations, .. Keys, .. NativeNames, .. Refused, .. TwoCauses, .. ByDesign, .. Narrowed, .. Filed, .. Reviewed, .. WholeContract, .. Declarations];

    // A type whose assembly the compilation does not reference is no error of the compiler's where only a referenced
    // assembly has it, so the analyzer reports it, OAHU045, at the use in source: the model is never withheld with
    // nothing to say why. Each row is the types of an assembly built against Detail's, which the contract's compilation
    // does not reference, and what the contract gives.
    private static readonly (string What, string Contract, string Types, string[] Diagnostics)[] Unreferenced =
    [
        ("a field", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(Detail Item);", ["OAHU045 Value"]),
        ("a list's item", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(OahuList<Detail> Items);", ["OAHU045 Value"]),
        ("a nullable field", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(Detail? Item);", ["OAHU045 Value"]),
        ("a row's key", "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(Detail Key, int Count) : IOahuKeyed { string IOahuKeyed.Key => \"\"; }", ["OAHU045 Tags"]),
        ("a case's parameter", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(string Label) { public sealed record Circle(string Label, Detail Center) : Shape(Label); }", ["OAHU045 Shape"]),
        ("an interface a record implements", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) : IDetail;", ["OAHU045 Value"]),
        ("a base of a case used alone", "[OahuContract] public interface IScreen { IOahuState<Shape.Circle> Value { get; } }",
            "public abstract record Shape() : DetailRecord(0) { public sealed record Circle(int X) : Shape; }", ["OAHU045 Value"]),
        ("a union's own field", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(Detail Center) { public sealed record Circle(Detail Center, int Size) : Shape(Center); }", ["OAHU045 Shape"]),
        ("an array's element", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(Detail[] Items);", ["OAHU045 Value"]),
        ("a constructor's parameter", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }", ["OAHU045 Value"]),
        ("a constructor's parameter, beside one that is optional", "[OahuContract] public interface IScreen { void Save(Holder value); }",
            "public sealed record Holder(int N) { public Holder(Detail item, string label = \"\") : this(item.N) { } }", ["OAHU045 value"]),
        ("a parameter of a constructor of another arity, which the call that builds the record does not bind",
            "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) { public Holder(Detail item, string label) : this(item.N) { } }", ["OAHU045 Value"]),
        ("a union's own field, in a union with no case", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(Detail Center);", ["OAHU045 Shape"]),
        ("a union's own field, in a union whose only case is generic", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(Detail Center) { public sealed record Round<T>(Detail Center) : Shape(Center); }", ["OAHU045 Shape"]),
        ("an interface that an interface a record implements extends", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public interface IFace : IDetail { }\npublic sealed record Holder(int N) : IFace;", ["OAHU045 Value"]),
        ("an interface a record's base implements", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public abstract record Base(int N) : IDetail;\npublic sealed record Holder(int N) : Base(N);", ["OAHU045 Value"]),
        ("an interface a union implements, which its cases inherit", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape : IDetail { public sealed record A(int N) : Shape; public sealed record B(int N) : Shape; }", ["OAHU045 Shape"]),
        ("a type nested in a type of an assembly the compilation does not reference", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(Outer.Detail Item);", ["OAHU045 Value"]),
        ("an interface of a keyed union's case, which may decide the case's key", "[OahuContract] public interface IScreen { IOahuKeyedList<Shape> Shapes { get; } }",
            "public abstract record Shape(string Key) : IOahuKeyed\n{\n    public sealed record End(string Key) : Shape(Key), IKeyedDetail { public new string Key => base.Key + base.Key; }\n}",
            ["OAHU045 Shapes"]),
        ("a type used twice, through two streams", "[OahuContract] public interface IScreen\n{\n    IOahuState<Holder> First { get; }\n    IOahuState<Holder> Second { get; }\n}",
            "public sealed record Holder(Detail Item);", ["OAHU045 First"]),
    ];

    // The types of the assembly the contract's compilation does not reference.
    private const string DetailTypes =
        "public sealed record Detail(int N);\npublic interface IDetail { }\npublic static class Outer { public sealed record Detail(int N); }\n" +
        "public class DetailClass { }\npublic interface IKeyedDetail : IOahuKeyed { }\npublic record DetailRecord(int N);";

    // What no rule reads, of a type that cannot be found: the compiler reports the type, and the contract has its model.
    // An interface is the declaration it is, whatever its type arguments are, and no rule reads them. Nor are the interfaces a
    // record or case implements read, unless a keyed list's row does not implement IOahuKeyed, which one might extend,
    // or what a record derives from.
    private static readonly (string What, string Contract, string Types)[] NotRead =
    [
        ("a record deriving from a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int N) : Missing;"),
        ("a union deriving from a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape : Missing\n{\n    public sealed record Circle(int N) : Shape;\n}"),
        ("a record implementing an interface that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int N) : IComparable<R>, IMissing { public int CompareTo(R? other) => 0; }"),
        ("a case implementing an interface that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape\n{\n    public sealed record Circle(int N) : Shape, IMissing;\n}"),
        ("a row implementing an interface that does not exist, beside IOahuKeyed",
            "[OahuContract] public interface IScreen { IOahuKeyedList<Tag> Tags { get; } }",
            "public sealed record Tag(string Key) : IOahuKeyed, IMissing;"),
        ("a record implementing an interface nested in a type whose type argument does not exist",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public static class Outer<T> { public interface IFace { } }\npublic sealed record R(int N) : Outer<Missing>.IFace;"),
        ("a record implementing an interface of an array of a type that does not exist",
            "[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }",
            "public sealed record R(int N) : IComparable<Missing[]> { public int CompareTo(Missing[]? other) => 0; }"),
    ];

    // What no rule reads, of a referenced assembly's types built against Detail's, which the contract's compilation does
    // not reference: the contract gets its exporter, which compiles, as it would if nothing read Detail at all. What
    // generated code calls, the compiler reads: an accessible constructor, what a record derives from.
    // Present asks that the reference a row is given has the declaration the row is about, where a reference assembly
    // might drop it, so that the row reads what it says in both forms. A compilation reads a referenced assembly's
    // public and protected members, and no private or internal one, so a constructor that generated code cannot call
    // is protected here.
    private static readonly (string What, string Contract, string Types, Func<Compilation, bool>? Present)[] NotReadReferenced =
    [
        ("a union's nested class, which is no record and so no case, that derives from a class of Detail's assembly",
            "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int N) { public sealed record Round(int N) : Shape(N); private sealed class Helper : DetailClass { } }",
            compilation => compilation.GetTypeByMetadataName("Shape+Helper") is not null),
        ("a union's nested record that derives from a record of Detail's assembly, which cannot be the union",
            "[OahuContract] public interface IScreen { void Save(Shape value); }",
            "public abstract record Shape(int N) { public sealed record End(int N) : Shape(N); public sealed record Helper(int N) : DetailRecord(N); }",
            compilation => compilation.GetTypeByMetadataName("Shape+Helper") is not null),
        ("a union's nested type that derives from a list of Detail", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public abstract record Shape(int N) { public sealed record Round(int N) : Shape(N); public sealed class Helper : System.Collections.Generic.List<Detail> { } }", null),
        ("a protected constructor that takes Detail, which generated code cannot call",
            "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) { protected Holder(Detail item) : this(item.N) { } }",
            compilation => compilation.GetTypeByMetadataName("Holder")!.InstanceConstructors.Any(constructor => constructor.Parameters is [{ Name: "item" }])),
        ("a field of the record a value is nested in", "[OahuContract] public interface IScreen { IOahuState<Outer.Holder> Value { get; } }",
            "public sealed record Outer(Detail Item) { public sealed record Holder(int N); }", null),
        ("a property with a body", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) { public Detail? Extra => null; }", null),
        ("an interface of Detail a record implements", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int N) : IComparable<Detail> { public int CompareTo(Detail? other) => 0; }", null),
        ("an interface that extends an interface of Detail", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public interface IFace : IComparable<Detail> { }\npublic sealed record Holder(int N) : IFace { public int CompareTo(Detail? other) => 0; }", null),
        ("an interface of Detail a union implements, which its cases inherit", "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }",
            "public interface ITag<T> { }\npublic abstract record Shape : ITag<Detail> { public sealed record A(int N) : Shape; public sealed record B(int N) : Shape; }", null),
    ];

    public static TheoryData<string> NotReadInSource => new(NotRead.Select(row => row.What));

    public static TheoryData<string, bool> NotReadThroughAReference =>
        new(NotReadReferenced.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    public static TheoryData<string> InSource => new(Rows.Select(row => row.What));

    public static TheoryData<string> OverCompiledTypes => new(Rows.Where(row => row.Compiled is not null).Select(row => row.What));

    public static TheoryData<string> OverAnUnreferencedAssembly =>
        new(Unreferenced.Select(row => row.What).Where(what => !NotReadInReferences.Any(row => row.What == what)));

    public static TheoryData<string> OverAnUnreferencedProject =>
        new(Unreferenced.Select(row => row.What).Where(what => !NotReadInReferences.Any(row => row.What == what)));

    // What a referenced declaration names beyond a value's fields is not read where no rule and no call of the exporter
    // depends on it: a constructor of a record the exporter only writes, or of another arity, and the interfaces a record
    // or case implements, unless a keyed list's row does not implement IOahuKeyed. A compiled assembly lists every
    // interface a type implements, inherited ones too, so whether it is a row is read without them. The contract is read
    // as without them: the exporter is written, or a problem of its own refuses the contract. What the exporter's call
    // to build a record can bind, and an unreadable base, are read: see OneProblemPerCauseTests.Eligibility. Output is
    // the exporter's errors, null for none. A compiled assembly may show a problem a project's compilation does not:
    // Compiled is that one's diagnostics, where they differ.
    private static readonly (string What, string[] Diagnostics, string[]? Output, string[]? Compiled)[] NotReadInReferences =
    [
        ("a constructor's parameter", [], [], null),
        ("a parameter of a constructor of another arity, which the call that builds the record does not bind", [], [], null),
        ("an interface a record implements", [], [], null),
        ("an interface that an interface a record implements extends", [], [], null),
        ("an interface a union implements, which its cases inherit", [], [], null),
        ("an interface a record's base implements", ["OAHU027 Value"], null, null),
        ("an interface of a keyed union's case, which may decide the case's key", ["OAHU025 Shapes"], null, ["OAHU025 Shapes", "OAHU037 Shapes"]),
        ("a base of a case used alone", ["OAHU020 Value"], null, null),
    ];

    public static TheoryData<string, bool> OverNotReadInReferences =>
        new(NotReadInReferences.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    // A linked module's union whose own fields hold the type is left out: the reading takes a record of the
    // compilation's assembly for one its source declares, so it finds none of the union's fields and reports the union
    // before it meets the type. Linked modules are not supported, as the contract model's page says under Diagnostics,
    // so that reading stays as it is. Nor are the interfaces a linked module's record implements or what it derives
    // from read: the record is refused for its own declaration first, as it was before.
    public static TheoryData<string> OverALinkedModule => new(Unreferenced.Select(row => row.What).Except(
    [
        "a union's own field, in a union with no case",
        "a union's own field, in a union whose only case is generic",
        "an interface a record implements",
        "an interface that an interface a record implements extends",
        "an interface a union implements, which its cases inherit",
        "an interface a record's base implements",
        "an interface of a keyed union's case, which may decide the case's key",
        "a base of a case used alone",
    ]));

    public static TheoryData<string> OverAProjectThatDoesNotCompile => new(Rows.Where(row => row.Types is not null).Select(row => row.What));

    // Names a contract may not have are compared with none across contracts either: two contracts whose native names
    // start with an underscore, or that use two records whose names do, are each one problem, the name's, in the
    // analyzer and in the generator's count.
    [Theory]
    [InlineData("namespace A { [OahuContract] public interface _Screen { IOahuState<int> Value { get; } } }\nnamespace B { [OahuContract] public interface _Screen { IOahuState<int> Value { get; } } }",
        "OAHU040 _Screen", "OAHU040 _Screen")]
    [InlineData("namespace A { [OahuContract] public interface IFirst { IOahuState<_Item> Value { get; } } public sealed record _Item(int N); }\n" +
        "namespace B { [OahuContract] public interface ISecond { IOahuState<_Item> Value { get; } } public sealed record _Item(int N); }",
        "OAHU040 _Item", "OAHU040 _Item")]
    public async Task Names_contracts_may_not_have_are_compared_across_contracts_with_none(string source, string first, string second)
    {
        var compilation = Compile(Head + source);

        Assert.Empty(Errors(compilation));
        Assert.Equal([first, second], await Diagnostics(compilation));
        var generated = Generated.Run(compilation).Diagnostics;
        Assert.Equal(2, generated.Count);
        Assert.All(generated, diagnostic =>
            Assert.Contains(" The contract has 1 problem.", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    // What a project that does not compile declares, as an editor shows it through a project reference: the compiler
    // reports nothing of it in the contract's compilation, so the analyzer does, at the use.
    private static readonly (string What, string Contract, string Types, string[] Diagnostics)[] NotCompiled =
    [
        ("a case with its union's name", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape { public sealed record Shape(int N) : global::Shape; public sealed record Square(double Side) : global::Shape; }",
            ["OAHU042 Value"]),
        ("two enum members of one name", "[OahuContract] public interface IScreen { IOahuState<Mode> Value { get; } }",
            "public enum Mode { A, A }", ["OAHU032 Value"]),
        ("a field with no name", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int );", ["OAHU040 Value"]),
        ("a record's two fields with no name", "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            "public sealed record Holder(int, int);", ["OAHU040 Value"]),
        ("a union's field with no name, which its case takes by another", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record A(int V) : Shape(V); }", ["OAHU040 Value"]),
        ("a union's field with no name, and its case's", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record A(int) : Shape(0); }", ["OAHU040 Value", "OAHU040 Value"]),
        ("a case named with an underscore beside a union's field with no name", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape(int) { public sealed record _(int V) : Shape(V); }", ["OAHU040 Value", "OAHU040 Value"]),
        ("a union whose only type that derives from it is a class", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape { public sealed class End : Shape { } }", ["OAHU030 Value"]),
        ("a union whose only case that ends it is a class", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape { public sealed record Next(Shape Child) : Shape; public sealed class End : Shape { } }",
            ["OAHU030 Value"]),
        ("a union with a case beside a class that derives from it", "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }",
            "public abstract record Shape { public sealed record Good : Shape; public sealed class End(int N) : Shape { } }",
            ["OAHU030 Value"]),
    ];

    public static TheoryData<string> DeclaredInAProjectThatDoesNotCompile => new(NotCompiled.Select(row => row.What));

    [Theory]
    [MemberData(nameof(InSource))]
    public async Task Each_cause_is_one_problem_with_its_types_in_source(string what)
    {
        var row = Rows.Single(each => each.What == what);
        var compilation = Compile(Head + row.Contract + (row.Types is null ? "" : "\n" + row.Types));
        var errors = Errors(compilation);
        var diagnostics = await Diagnostics(compilation);

        Assert.Equal(row.Errors, errors);
        Assert.Equal(row.Source, diagnostics);
        await NoModelWithoutADiagnostic(compilation);

        // Each row is a cause of a contract's, which has no model. A clash across contracts is no contract's own
        // problem, so another contract of the row may have one.
        var values = ContractValues.Create(compilation)!;
        Assert.Contains(values.Contracts(TestContext.Current.CancellationToken),
            contract => ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Model is null);
    }

    [Theory]
    [MemberData(nameof(OverCompiledTypes))]
    public async Task Each_cause_is_one_problem_with_its_types_compiled(string what)
    {
        var row = Rows.Single(each => each.What == what);
        var compilation = Compile(Head + row.Contract, Library("Values", row.Types!));
        var errors = Errors(compilation);
        var diagnostics = await Diagnostics(compilation);

        Assert.Empty(errors);
        Assert.Equal(row.Compiled!, diagnostics);
        await NoModelWithoutADiagnostic(compilation);
    }

    [Theory]
    [MemberData(nameof(OverAnUnreferencedAssembly))]
    public async Task A_type_in_an_assembly_the_compilation_does_not_reference_is_one_problem_at_its_use(string what)
    {
        var detail = Library("Detail", DetailTypes);
        await OneProblemAtItsUse(what, types => Library("Holder", types, detail));
    }

    // A module linked into the contract's assembly, as /addmodule links one: its declarations are the assembly's own,
    // but the compiler compiled them on their own and does not check them here, so it reports nothing of them either.
    [Theory]
    [MemberData(nameof(OverALinkedModule))]
    public async Task A_type_in_an_assembly_a_linked_module_uses_and_the_compilation_does_not_reference_is_one_problem_at_its_use(string what)
    {
        var detail = Library("Detail", DetailTypes);
        await OneProblemAtItsUse(what, types => Module("Holder", types, detail), user: "Holder.netmodule");
    }

    // A project reference in an editor is the project's compilation, whose types have source, in that compilation: the
    // compiler reports nothing of them here either.
    [Theory]
    [MemberData(nameof(OverAnUnreferencedProject))]
    public async Task A_type_in_a_project_the_compilation_does_not_reference_is_one_problem_at_its_use(string what)
    {
        var detail = Project("Detail", DetailTypes);
        await OneProblemAtItsUse(what, types => Project("Holder", types, detail));
    }

    [Theory]
    [MemberData(nameof(NotReadInSource))]
    public async Task A_type_that_cannot_be_found_where_no_rule_reads_is_the_compilers_alone_and_leaves_the_model(string what)
    {
        var (_, contract, types) = NotRead.Single(row => row.What == what);
        var compilation = Compile(Head + contract + "\n" + types);

        Assert.Equal(["CS0246"], Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var values = ContractValues.Create(compilation)!;
        Assert.All(values.Contracts(TestContext.Current.CancellationToken),
            each => Assert.NotNull(ContractModelBuilder.Build(each, values, TestContext.Current.CancellationToken).Model));
    }

    // The generator's error quotes the type the analyzer cannot read and names the one the compiler cannot find.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_generators_error_quotes_a_type_that_cannot_be_read_beside_one_the_compiler_cannot_find(bool compiled)
    {
        var detail = compiled ? Library("Detail", DetailTypes) : Project("Detail", DetailTypes);
        const string Types = "public sealed record Holder(Detail Item);";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen\n{\n    IOahuState<Holder> Value { get; }\n" +
            "    IOahuState<Missing> Lost { get; }\n}", compiled ? Library("Holder", Types, detail) : Project("Holder", Types, detail));

        Assert.Equal(["CS0246"], Errors(compilation));
        var text = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);

        Assert.Contains(" The contract has 1 problem. Problem: OAHU045 on property IScreen.Value at ", text, StringComparison.Ordinal);
        Assert.Contains(" The contract uses Missing, which could not be read ", text, StringComparison.Ordinal);
    }

    // A union's nested record whose base cannot be found is no case, and what it derives from is not read: with a case
    // that ends it, the union is read from its cases and gets its exporter, beside the compiler's error, which the
    // exporter adds none to.
    [Theory]
    [InlineData("Round(int N) : Shape(N)", "Square(int N) : Shap(N)", "CS0246,CS1729")]
    [InlineData("Round(int N) : Shape(N)", "round(int N) : Shap(N)", "CS0246,CS1729")]
    [InlineData("End(int N) : Shape(N)", "Circle(int N) : Ap.Shape(N)", "CS0246,CS1729")]
    [InlineData("End(int N) : Shape(N)", "Circle(int N) : Shape<int>(N)", "CS0308")]
    [InlineData("End(int N) : Shape(N)", "Circle(int N) : System.Shap(N)", "CS0234,CS1729")]
    public async Task A_union_with_a_case_beside_a_nested_record_whose_base_cannot_be_found_gets_its_exporter(
        string @case, string nested, string errors)
    {
        var compilation = Compile(Head + "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
            "public abstract record Shape(int N)\n{\n    public sealed record " + @case + ";\n    public sealed record " + nested + ";\n}");

        Assert.Equal(errors.Split(','), Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Equal(errors.Split(','), Errors(run.Output));
        Assert.Empty(await Diagnostics(run.Output));
    }

    private const string MadeACase = " A nested record is a case once its base names the union in source or in a generator's " +
        "post-initialization output, which Oahu's generator sees.";

    // With no case, or none that ends the union, beside a nested type whose base cannot be found, the union may have the
    // case that type was meant to be. Oahu's generator cannot tell a base that is mistyped from one another generator
    // writes, so it writes no exporter, and says why, naming the type and its base, and what makes a nested record a
    // case, which holds whatever the base is.
    // The analyzer sees the build with every generator's output, where the base is the compiler's error, and that is the
    // one cause: it reports nothing, in the contract's compilation or in the generator's output.
    [Theory]
    [InlineData("public abstract record Shape { public sealed record Circle(int R) : System.Shap; }", "CS0234", "OAHU030", "Shape.Circle, which derives from System.Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Ap.Shape(N); }", "CS0246,CS1729", "OAHU030", "Shape.Circle, which derives from Ap.Shape, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Shape<int>(N); }", "CS0308", "OAHU030", "Shape.Circle, which derives from Shape<int>, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Shap<int>(N); }", "CS0246,CS1729", "OAHU030", "Shape.Circle, which derives from Shap<int>, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Other.Hidden(N); }\npublic class Other { private record Hidden(int N); }", "CS0122", "OAHU030", "Shape.Circle, which derives from Other.Hidden, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Shap(N); }", "CS0246,CS1729", "OAHU030", "Shape.Circle, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed class Circle : Shap { } }", "CS0246", "OAHU030", "Shape.Circle, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle<T>(int N) : Shap(N); }", "CS0246,CS1729", "OAHU030", "Shape.Circle<T>, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Shap(N); public sealed record Circle<T>(int N) : Shap(N); }", "CS0246,CS1729", "OAHU030",
        "Shape.Circle, which derives from Shap, and Shape.Circle<T>, which derives from Shap, are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed record Circle(int R) : Shap; public sealed record Square(int S) : Ap.Shape; }", "CS0246", "OAHU030",
        "Shape.Circle, which derives from Shap, and Shape.Square, which derives from Ap.Shape, are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed record A(int N) : Shap; public sealed record B(int N) : Shap; public sealed record C(int N) : Shap; }", "CS0246", "OAHU030",
        "Shape.A, which derives from Shap, Shape.B, which derives from Shap, and Shape.C, which derives from Shap, are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed record A(int N) : Shap; public sealed record B(int N) : Shap; public sealed record C(int N) : Shap; public sealed record D(int N) : Shap; }", "CS0246", "OAHU030",
        "Shape.A, which derives from Shap, Shape.B, which derives from Shap, Shape.C, which derives from Shap, and 1 more nested type are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed record A(int N) : Shap; public sealed record B(int N) : Shap; public sealed record C(int N) : Shap; public sealed record D(int N) : Shap; public sealed record E(int N) : Shap; }", "CS0246", "OAHU030",
        "Shape.A, which derives from Shap, Shape.B, which derives from Shap, Shape.C, which derives from Shap, and 2 more nested types are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed partial record Circle(int R); public sealed partial record Circle : Shape<int>; }", "CS0308", "OAHU030",
        "Shape.Circle, which derives from Shape<int>, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed partial record End : System.IDisposable { public void Dispose() { } } public sealed partial record End : Missing; }", "CS0246", "OAHU030",
        "Shape.End, which derives from Missing, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed partial record End : IMissing { } public sealed partial record End : Shap; }", "CS0246", "OAHU030",
        "Shape.End, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed partial record End : Shap; public sealed partial record End : IMissing { } }", "CS0246", "OAHU030",
        "Shape.End, which derives from IMissing, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public record A : B; public record B : A; }", "CS0146", "OAHU030",
        "Shape.A, which derives from B, and Shape.B, which derives from A, are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape { public partial record End : System.IDisposable { public void Dispose() { } public record Inner; } public partial record End : Shape.End.Inner; }", "CS0146", "OAHU030",
        "Shape.End, which derives from Shape.End.Inner, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public partial record End : Other.Shap { } public partial record End : Shap; }\npublic class Other { public interface Shap { } }", "CS0246", "OAHU030",
        "Shape.End, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public record End : Shape.End.Inner, IMissing { public record Inner; } }", "CS0146,CS0246", "OAHU030",
        "Shape.End, which derives from Shape.End.Inner, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public partial record End : IMissing { public record Inner; } public partial record End : Shape.End.Inner; }", "CS0146,CS0246", "OAHU030",
        "Shape.End, which derives from Shape.End.Inner, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Circle(int N) : Shape<int>(N); public sealed record Square(int N) : Shap(N); }", "CS0246,CS0308,CS1729", "OAHU030",
        "Shape.Circle, which derives from Shape<int>, and Shape.Square, which derives from Shap, are not read as cases: Oahu's generator cannot resolve their bases." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Loop(int N, Shape Inner) : Shape(N); public sealed record Square(int N) : Shap(N); }",
        "CS0246,CS1729", "OAHU034", "Shape.Square, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape { public sealed record Loop(Holder Inner) : Shape; public sealed record Square(int N) : Shap; }\n" +
        "public sealed record Holder(Shape Inner) { public sealed record Junk(int N) : Shap; }",
        "CS0246", "OAHU034", "Shape.Square, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    [InlineData("public abstract record Shape(int N) { public sealed record Loop(int N, Shape Inner) : Shape(N); public sealed record Square(Shape In) : Shap(0); }",
        "CS0246,CS1729", "OAHU034", "Shape.Square, which derives from Shap, is not read as a case: Oahu's generator cannot resolve its base." + MadeACase)]
    public async Task A_union_with_no_case_that_ends_it_beside_a_nested_type_whose_base_cannot_be_found_is_the_compiler_s_error_and_the_generator_names_it(
        string types, string errors, string rule, string named)
    {
        var compilation = Compile(Head + "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" + types);

        Assert.Equal(errors.Split(','), Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        Assert.Empty(await Diagnostics(run.Output));
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains($" Problem: {rule} on record App.Shape at ", text, StringComparison.Ordinal);
        Assert.EndsWith(" " + named, text, StringComparison.Ordinal);
    }

    // The generator names a nested type only in the problem of its own union: a union that holds that one is quoted as
    // any other that cannot be built.
    [Fact]
    public void A_union_that_holds_one_with_a_nested_type_whose_base_cannot_be_found_names_no_nested_type()
    {
        var compilation = Compile(Head + "namespace App;\n[OahuContract] public interface IScreen { void Save(A value); }\n" +
            "public abstract record A { public sealed record A1(B Held) : A; }\n" +
            "public abstract record B { public sealed record B1(A Held) : B; public sealed record Square(int N) : Shap; }");

        var text = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(" The contract has 2 problems.", text, StringComparison.Ordinal);
        Assert.Contains("Union A has no case that can be built: each holds a value that cannot be built, through A1.Held. No value of it could " +
            "ever be sent. Add a case that ends it, or make a field on the way nullable or a list. Problem 2 of 2: OAHU034 on record App.B at ", text,
            StringComparison.Ordinal);
        Assert.EndsWith(" or make a field on the way nullable or a list. B.Square, which derives from Shap, is not read as a case: Oahu's " +
            "generator cannot resolve its base." + MadeACase, text, StringComparison.Ordinal);
    }

    // Only a union's own nested types leave its verdict to the compiler. Another union that cannot be built, one that
    // holds a union with such a type, each other or one way, or holds one that can be built, and a union with such a
    // type nested in a record it holds, which is no case, each keep their own verdict, and the analyzer reports it
    // beside the compiler's error: fixing the base may end them, and if it does, the verdict goes with it.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { void Save(Shape value); void Take(Other value); }\n" +
        "public abstract record Shape { public sealed record Loop(Shape Inner) : Shape; public sealed record Square(int N) : Shap; }\n" +
        "public abstract record Other { public sealed record Again(Other Inner) : Other; }", "OAHU034 Other")]
    [InlineData("[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
        "public abstract record Shape { public sealed record Loop(Holder Inner) : Shape; }\n" +
        "public sealed record Holder(Shape Inner) { public sealed record Junk(int N) : Shap; }", "OAHU034 Shape")]
    [InlineData("[OahuContract] public interface IScreen { void Save(A value); }\n" +
        "public abstract record A { public sealed record Both(A Inner, X Held) : A; }\n" +
        "public abstract record X { public sealed record End(int N) : X; public sealed record Typo(int N) : Shap; }", "OAHU034 A")]
    [InlineData("[OahuContract] public interface IScreen { void Save(A value); }\n" +
        "public abstract record A { public sealed record Loop(A Inner, B Held) : A; }\n" +
        "public abstract record B { public sealed record Again(B Inner) : B; public sealed record End(int N) : Missing; }", "OAHU034 A")]
    [InlineData("[OahuContract] public interface IScreen { void Save(A value); }\n" +
        "public abstract record A { public sealed record A1(B Held) : A; }\n" +
        "public abstract record B { public sealed record B1(A Held) : B; public sealed record Square(int N) : Shap; }", "OAHU034 A")]
    [InlineData("[OahuContract] public interface IScreen { void Save(A value); }\n" +
        "public abstract record A { public sealed record Loop(A Inner) : A; public sealed record HoldsC(C Held) : A; }\n" +
        "public abstract record C { public sealed record Again(C Inner) : C; public sealed record End(int N) : Shap; }", "OAHU034 A")]
    public async Task A_union_is_still_reported_where_the_nested_type_whose_base_cannot_be_found_is_not_its_own(string source, string diagnostic)
    {
        var compilation = Compile(Head + "namespace App;\n" + source);

        Assert.Equal(["CS0246"], Errors(compilation));
        Assert.Equal([diagnostic], await Diagnostics(compilation));
    }

    private const string ContractWithUnboundAlias = "using RootAlias = App.Shap;\n" + Head +
        "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n";

    // The alias target is where the compiler reports the error, whether the alias names the whole base or qualifies it.
    [Theory]
    [InlineData(ContractWithUnboundAlias + "public abstract record Shape { public sealed record End : RootAlias; }", "RootAlias")]
    [InlineData(ContractWithUnboundAlias + "public abstract record Shape { public sealed record End : RootAlias.Inner; }", "RootAlias.Inner")]
    [InlineData(ContractWithUnboundAlias + "public abstract record Shape { public sealed record End : RootAlias::Inner; }", "RootAlias::Inner")]
    [InlineData(ContractWithUnboundAlias + "public abstract record Shape { public sealed partial record End : IDisposable { public void Dispose() { } } public sealed partial record End : RootAlias; }", "RootAlias")]
    public async Task A_nested_type_whose_base_uses_an_unbound_alias_is_the_compiler_s_error_at_the_alias(string source, string baseName)
    {
        var compilation = Compile(source);

        var error = Assert.Single(compilation.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("CS0234", error.Id);
        Assert.Equal("Shap", source.Substring(error.Location.SourceSpan.Start, error.Location.SourceSpan.Length));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        Assert.Empty(await Diagnostics(run.Output));
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(" Problem: OAHU030 on record App.Shape at ", text, StringComparison.Ordinal);
        Assert.Contains($" Shape.End, which derives from {baseName}, is not read as a case: Oahu's generator cannot resolve its base.", text, StringComparison.Ordinal);
    }

    private const string ContractWithACircularBase = Head +
        "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
        "public abstract record Shape { public record A : B; public record B : A; }";

    private const string ContractWithAPartialCircularBase = Head +
        "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
        "public abstract record Shape { public partial record End { public record Inner; } public partial record End : Shape.End.Inner; }";

    // Nested types that derive from each other, or one that derives from its own nested type, have bases the compiler
    // binds, and its error is at each type's name, not in a base list: for a partial type, at the name in its first
    // part, which may have no base list. The union is left to it all the same. Each source is one constant, so the
    // sweeps read it.
    [Theory]
    [InlineData(ContractWithACircularBase, "A,B")]
    [InlineData(ContractWithAPartialCircularBase, "End")]
    public async Task A_nested_type_that_derives_from_itself_is_the_compiler_s_error_at_its_name(string source, string names)
    {
        var compilation = Compile(source);

        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.All(errors, error => Assert.Equal("CS0146", error.Id));
        Assert.Equal(names.Split(','), errors.Select(error => source.Substring(error.Location.SourceSpan.Start, error.Location.SourceSpan.Length)));
        Assert.Equal(source.IndexOf(" record " + names.Split(',')[0], StringComparison.Ordinal) + " record ".Length, errors[0].Location.SourceSpan.Start);
        Assert.Empty(await Diagnostics(compilation));
        var text = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(" Problem: OAHU030 on record App.Shape at ", text, StringComparison.Ordinal);
    }

    // A union with no case beside a nested type whose base binds is reported as main reports it, with no type named:
    // the analyzer sees the same as the generator.
    [Fact]
    public async Task A_union_with_no_case_and_no_nested_type_whose_base_cannot_be_found_is_reported_as_it_was()
    {
        var compilation = Compile(Head + "namespace App;\n[OahuContract] public interface IScreen { void Save(Shape value); }\n" +
            "public abstract record Shape { public sealed record Helper(int N); }");

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU030 Shape"], await Diagnostics(compilation));
        Assert.EndsWith("Union Shape has no case. A union is an abstract record with at least one case: a sealed record declared directly inside it that derives from it.",
            await Message(compilation), StringComparison.Ordinal);
    }

    // A referenced union's nested record that derives from a record of an assembly the project does not reference cannot
    // derive from the union, which is the referenced assembly's own: it is no case, and is not taken for one. With no
    // case, the union has none; with one that holds the union, the union never ends.
    [Theory]
    [InlineData(true, "", "OAHU030 Shape")]
    [InlineData(false, "", "OAHU030 Shape")]
    [InlineData(true, "public sealed record Loop(int N, Shape Inner) : Shape(N); ", "OAHU034 Shape")]
    [InlineData(false, "public sealed record Loop(int N, Shape Inner) : Shape(N); ", "OAHU034 Shape")]
    public async Task A_referenced_union_s_nested_record_whose_base_is_another_assembly_s_is_no_case(bool compiled, string @case, string diagnostic)
    {
        var types = "public abstract record Shape(int N) { " + @case + "public sealed record Helper(int N) : DetailRecord(N); }";
        var holder = compiled
            ? Library("Holder", types, Library("Detail", DetailTypes))
            : Project("Holder", types, Project("Detail", DetailTypes));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }", holder);

        Assert.Empty(Errors(compilation));
        Assert.Equal([diagnostic], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A union of a linked module whose nested record derives from a type of an assembly the project does not reference
    // has no case. The module was compiled with that base, so the project's compilation has no error for it, and
    // another generator cannot change it: the analyzer reports the union, and the generator's error suggests no alias.
    [Fact]
    public async Task A_linked_union_keeps_its_missing_case_diagnostic_when_a_nested_records_base_is_unavailable()
    {
        var holder = Module("Holder", "public abstract record Shape { public sealed record Helper(int N) : DetailRecord(N); }",
            Library("Detail", DetailTypes));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }", holder);

        Assert.Empty(Errors(compilation));
        Assert.Contains("OAHU030 Value", await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        var message = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Union Shape has no case.", message, StringComparison.Ordinal);
        Assert.DoesNotContain("is not read as a case", message, StringComparison.Ordinal);
    }

    // A constructor the project declares is not read: a type its parameter names that cannot be found is the compiler's
    // error there, and the call generated code makes binds as if the constructor were not there. The exporter the
    // generator writes is found once it is written, at any arity and whichever way it is named, so the build has no
    // error; a type nothing declares, whatever its name, keeps the compiler's error alone, beside the exporter.
    [Theory]
    [InlineData("", "ScreenExporter exporter, int n", false, "CS0246", "")]
    [InlineData("", "ScreenExporter exporter", false, "CS0246", "")]
    [InlineData("", "ScreenExporter[] exporters, long n", false, "CS0246", "")]
    [InlineData("", "ScreenExporter? exporter, string n", false, "CS0246", "")]
    [InlineData("namespace App;\n", "App.ScreenExporter exporter, int n", false, "CS0234", "")]
    [InlineData("namespace App;\n", "ScreenExporter exporter, int n", false, "CS0246", "")]
    [InlineData("namespace App;\n", "global::App.ScreenExporter exporter", true, "CS0234", "")]
    [InlineData("namespace App;\n", "global::ScreenExporter exporter", false, "CS0400", "CS0400")]
    [InlineData("", "OtherExporter exporter, int n", false, "CS0246", "CS0246")]
    [InlineData("namespace Other { public static class Marker { } }\nnamespace App {\n", "Other.ScreenExporter exporter, int n", false, "CS0234", "CS0234")]
    public async Task A_constructor_the_project_declares_is_not_read_and_leaves_an_exporter(
        string space, string parameters, bool shared, string before, string after)
    {
        var compilation = Compile(Head + space + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }\n" +
                "public sealed record Holder(int N)\n{\n    public Holder(" + parameters + ") : this(0) { }\n}" +
                (space.EndsWith("{\n", StringComparison.Ordinal) ? "\n}" : ""),
            shared ? [Library("Shared", "namespace App { public static class SharedMarker { } }")] : []);

        Assert.Equal([before], Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Equal(after.Length == 0 ? [] : [after], Errors(run.Output));
        Assert.Empty(await Diagnostics(run.Output));
    }

    // With another problem, the contract gets no exporter, and the constructor that takes it has the compiler's error,
    // beside the problem, which the analyzer and the generator's error both give.
    [Fact]
    public async Task A_constructor_that_takes_the_exporter_beside_another_problem_has_the_compilers_error_and_the_problem()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen\n{\n    IOahuState<Holder> Value { get; }\n" +
            "    IOahuState<float> Rate { get; }\n}\npublic sealed record Holder(int N)\n{\n" +
            "    public Holder(ScreenExporter exporter, int n) : this(n) { }\n}");
        var run = Generated.Run(compilation);

        Assert.Empty(run.Files);
        Assert.Contains(" The contract has 1 problem. Problem: OAHU019 on property IScreen.Rate at ",
            Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(["CS0246"], Errors(run.Output));
        Assert.Equal(["OAHU019 Rate"], await Diagnostics(run.Output));
    }

    // An omitted type argument is the compiler's CS7003, wherever a rule reads it. What the compiler puts in its place
    // is named as the type parameter, T here, but it is no type: a project type of that name is not it, and it is not
    // named as a type that could not be read. The contract has no exporter, and the compiler's error alone says why.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<> Data { get; } }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<> Data { get; } }\npublic sealed record T(int N);")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<OahuList<>> Data { get; } }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<R> Data { get; } }\npublic sealed record R(OahuList<> Items);")]
    [InlineData("[OahuContract] public interface IScreen { void Pick(OahuList<> items); }")]
    public async Task An_omitted_type_argument_is_the_compilers_error_alone(string source)
    {
        var compilation = Compile(Head + "namespace App;\n" + source);

        Assert.Equal(["CS7003"], Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    // Beside a type that cannot be found, the generator's error names that type alone.
    [Fact]
    public void An_omitted_type_argument_beside_a_type_that_cannot_be_found_leaves_that_type_alone_named()
    {
        var compilation = Compile(Head + "namespace App;\n[OahuContract] public interface IScreen\n{\n" +
            "    IOahuState<> Data { get; }\n    IOahuState<Missing> Other { get; }\n}\npublic sealed record T(int N);");

        Assert.Equal(["CS0246", "CS7003"], Errors(compilation));
        var text = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(" The contract uses Missing, which could not be read ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" T,", text, StringComparison.Ordinal);
    }

    // A referenced project that omits a type argument does not compile, and its error is its own: here, OAHU045 at the
    // contract's use says that it omits one, and to fix the project's errors, not to reference an assembly for the type
    // parameter's name. A reference assembly cannot omit one: a project that does is not built.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { void Save(Holder value); }", "value")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }", "Value")]
    public async Task A_type_argument_a_referenced_project_omits_is_OAHU045_to_supply_it(string contract, string use)
    {
        var compilation = Compile(Head + contract,
            Project("Values", "public sealed record Holder(OahuList<> Items);", allowErrors: true));

        Assert.Empty(Errors(compilation));
        Assert.Equal([$"OAHU045 {use}"], await Diagnostics(compilation));
        var reported = Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        Assert.EndsWith(
            ": Values leaves out a type argument here, for the type parameter T, so the type cannot be read, and Values " +
            "does not compile." + OwnErrors,
            reported.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [MemberData(nameof(OverNotReadInReferences))]
    public async Task What_a_referenced_declaration_names_beyond_its_fields_is_not_read(string what, bool compiled)
    {
        var (_, contract, types, _) = Unreferenced.Single(row => row.What == what);
        var holder = compiled
            ? Library("Holder", types, Library("Detail", DetailTypes))
            : Project("Holder", types, Project("Detail", DetailTypes));
        var compilation = Compile(Head + contract, holder);

        var (_, diagnostics, output, fromCompiled) = NotReadInReferences.Single(row => row.What == what);
        Assert.Empty(Errors(compilation));
        Assert.Equal(compiled ? fromCompiled ?? diagnostics : diagnostics, await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        if (output is null)
        {
            Assert.DoesNotContain(run.Files, file => file.HintName == "ScreenExporter.g.cs");
            return;
        }

        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Equal(output, Errors(run.Output));
    }

    // A constructor of a referenced project that takes a type the project cannot find, though its name is the contract's
    // exporter's, is not read: the call that builds the record does not bind it, and the exporter compiles.
    [Fact]
    public async Task A_constructor_of_a_referenced_project_that_takes_a_type_it_cannot_find_leaves_the_exporter()
    {
        var referenced = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            Project("Holder", "public sealed record Holder(int N)\n{\n    public Holder(ScreenExporter exporter, int n) : this(n) { }\n}",
                allowErrors: true));

        Assert.Empty(Errors(referenced));
        Assert.Empty(await Diagnostics(referenced));
        var run = Generated.Run(referenced);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Empty(Errors(run.Output));
    }

    // Through a reference assembly, which has no private member, and through a project's compilation, which has them all.
    [Theory]
    [MemberData(nameof(NotReadThroughAReference))]
    public async Task A_type_that_cannot_be_found_where_no_rule_reads_leaves_an_exporter_that_compiles(string what, bool compiled)
    {
        var (_, contract, types, present) = NotReadReferenced.Single(row => row.What == what);
        var holder = compiled
            ? Library("Holder", types, Library("Detail", DetailTypes))
            : Project("Holder", types, Project("Detail", DetailTypes));
        var compilation = Compile(Head + contract, holder);

        Assert.True(present?.Invoke(compilation) ?? true, "The reference does not have the declaration the row is about.");
        Assert.Empty(Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Diagnostics);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Empty(Errors(run.Output));
    }

    // A generic record whose field holds it with a type argument that wraps its own: each reading of it is another
    // construction. It is refused as generic before its fields are read, so the reading ends.
    [Theory(Timeout = 30_000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_generic_record_that_holds_itself_with_a_wrapped_type_argument_is_refused_without_end(bool compiled)
    {
        const string Types = "public sealed record Node<T>(Node<OahuList<T>>? Next);";
        const string Contract = "[OahuContract] public interface IScreen { IOahuState<Node<int>> Value { get; } }";
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var compilation = compiled ? Compile(Head + Contract, Library("Nodes", Types)) : Compile(Head + Contract + "\n" + Types);

        Assert.Empty(Errors(compilation));
        Assert.Equal([compiled ? "OAHU023 Value" : "OAHU023 Node"], await Diagnostics(compilation));
    }

    // A local record that implements a referenced generic interface with a type argument that cannot be found: the
    // record's own source names the type, so the compiler reports it there, wherever the interface substitutes it, and
    // the analyzer reports nothing of it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_type_argument_this_source_names_is_the_compilers_where_a_referenced_interface_substitutes_it(bool compiled)
    {
        const string Tags = "public interface ITag<T> : IBase<T> { }\npublic interface IBase<T> { }";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }\n" +
            "public sealed record Holder(int N) : ITag<Missing>;", compiled ? Library("Tags", Tags) : Project("Tags", Tags));

        Assert.Equal(["CS0246"], Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
    }

    // Every row's types, in a project of their own that keeps whatever errors they have: a contract with no model has a
    // diagnostic to say why, though the compiler checks none of the types here.
    [Theory]
    [MemberData(nameof(OverAProjectThatDoesNotCompile))]
    public async Task Each_cause_in_a_project_that_does_not_compile_leaves_no_contract_without_a_diagnostic(string what)
    {
        var row = Rows.Single(each => each.What == what);
        var compilation = Compile(Head + row.Contract, Project("Values", row.Types!, allowErrors: true));
        var errors = Errors(compilation);
        await NoModelWithoutADiagnostic(compilation);
    }

    [Theory]
    [MemberData(nameof(DeclaredInAProjectThatDoesNotCompile))]
    public async Task What_the_compiler_refuses_in_a_project_that_does_not_compile_is_reported_at_its_use(string what)
    {
        var (_, contract, types, expected) = NotCompiled.Single(row => row.What == what);
        var compilation = Compile(Head + contract, Project("Values", types, allowErrors: true));
        var errors = Errors(compilation);
        var diagnostics = await Diagnostics(compilation);

        Assert.Empty(errors);
        Assert.Equal(expected, diagnostics);
        await NoModelWithoutADiagnostic(compilation);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A file linked into a project and into the contract's, each binding its types to an assembly of its own: the
    // project's record is in a syntax tree the contract's compilation has, but the compiler checks only its own copy.
    [Fact]
    public async Task A_type_through_a_file_linked_into_a_referenced_project_is_one_problem_at_its_use()
    {
        var linked = CSharpSyntaxTree.ParseText(Head + "namespace Lib { public sealed record Holder(Detail Item); }",
            ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken);
        var detail = Library("DetailOne", "public sealed record Detail(int N);");
        var library = CSharpCompilation.Create("Lib", [linked], [.. ValueDeclarationTests.References, detail],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var contract = CSharpSyntaxTree.ParseText(
            "extern alias lib;\n" + Head + "[OahuContract] public interface IScreen { IOahuState<lib::Lib.Holder> Value { get; } }",
            ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Contracts", [contract, linked],
            [.. ValueDeclarationTests.References, Library("DetailTwo", "public sealed record Detail(int N);"),
                library.ToMetadataReference(aliases: ["lib"])],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = Errors(compilation);
        var diagnostics = await Diagnostics(compilation);

        Assert.Empty(errors);
        Assert.Equal(["OAHU045 Value"], diagnostics);
        await NoModelWithoutADiagnostic(compilation);
    }

    // An assembly the compilation references, in a version that does not declare the type a referenced assembly was
    // built against. The message names the assembly to update.
    [Fact]
    public async Task A_type_missing_from_a_referenced_version_of_its_assembly_names_that_assembly()
    {
        var holder = Library("Holder", "public sealed record Holder(Detail Item);", Library("Details", "public sealed record Detail(int N);"));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            holder, Library("Details", "public sealed record Other(int N);"));
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(": Detail, which Holder uses here, cannot be read: the compiler looked for it in the assembly Details. Reference that assembly from " +
            "the contract's project, in a version that declares the type.", message, StringComparison.Ordinal);
    }

    // A type missing from a lower version of a strong-named assembly, or from one of another key: the message names the
    // assembly the compiler looked in, whichever the compilation has.
    [Theory]
    [InlineData("1.0.0.0", true)]
    [InlineData("2.0.0.0", false)]
    public async Task A_type_missing_from_a_strong_named_assembly_names_the_assembly_the_compiler_looked_in(string version, bool signed)
    {
        var holder = Library("Holder", "public sealed record Holder(Detail Item);",
            Signed("Details", "2.0.0.0", signed: true, "public sealed record Detail(int N);"));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            holder, Signed("Details", version, signed, "public sealed record Other(int N);"));
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(": Detail, which Holder uses here, cannot be read: the compiler looked for it in the assembly Details.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_type_missing_from_a_referenced_project_that_does_not_compile_names_that_project()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            Project("Values", "public sealed record Holder(Missing Item);", allowErrors: true));
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.EndsWith(": Missing, which Values uses here, cannot be found in Values, so the type cannot be read, and Values does not compile." + OwnErrors,
            message, StringComparison.Ordinal);
    }

    // A record a local record derives from, whose base cannot be found: what it derives from is not read, and the local
    // record is refused for deriving from a record, OAHU027, which it does whatever that record's base is.
    [Theory]
    [InlineData(true, "public abstract record Base(int N) : Detail(N);", "public sealed record Shape(int X) : Base(X);")]
    [InlineData(false, "public abstract record Base : MissingBase;", "public sealed record Shape(int X) : Base;")]
    public async Task What_a_referenced_record_derives_from_is_not_read_and_a_record_deriving_from_it_is_refused_for_that(
        bool compiled, string tags, string shape)
    {
        var reference = compiled
            ? Library("Tags", tags, Library("Detail", DetailTypes.Replace("sealed record Detail(int N)", "record Detail(int N)", StringComparison.Ordinal)))
            : Project("Tags", tags, allowErrors: true);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }\n" + shape, reference);

        Assert.Equal(["OAHU027 Shape"], await Diagnostics(compilation));
        Assert.DoesNotContain(Generated.Run(compilation).Files, file => file.HintName == "ScreenExporter.g.cs");
        await NoModelWithoutADiagnostic(compilation);
    }

    // An interface a local record implements, which extends one that cannot be found: no rule reads it, and the exporter
    // is written. The compiler reports one of an assembly the project does not reference at the record, CS0012, and
    // nothing of one a referenced project that does not compile cannot find.
    [Theory]
    [InlineData(true, "public interface ITag : IDetail { }", new[] { "CS0012" })]
    [InlineData(false, "public interface ITag : IMissing { }", new string[0])]
    public async Task What_a_referenced_interface_extends_is_not_read_and_leaves_the_exporter(bool compiled, string tags, string[] errors)
    {
        var reference = compiled
            ? Library("Tags", tags, Library("Detail", DetailTypes))
            : Project("Tags", tags, allowErrors: true);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }\n" +
            "public sealed record Shape(int X) : ITag;", reference);

        Assert.Equal(errors, Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Equal(errors, Errors(run.Output));
    }

    // A type behind an extern alias that nothing defines, in a referenced project: the compiler puts it in an assembly of
    // its own, with a new name each time, and the project does not compile. The message names the project, and fixing
    // its errors restores the missing binding.
    [Fact]
    public async Task A_type_behind_an_extern_alias_nothing_defines_in_a_referenced_project_names_that_project()
    {
        var project = CSharpCompilation.Create("Values", [CSharpSyntaxTree.ParseText(
            "extern alias ghost;\n" + Head + "public sealed record Holder(ghost::Gone Item);", ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Contains(project.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Id == "CS0430");
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            project.ToMetadataReference());
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(": Gone, which Values uses here, cannot be found in Values", message, StringComparison.Ordinal);
        Assert.EndsWith("Values does not compile." + OwnErrors, message, StringComparison.Ordinal);
    }

    // A type that a later version of the assembly it was built against forwards to one the compilation does not
    // reference, through a reference assembly and through a project: the message names the assembly it is forwarded to.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_forwarded_to_an_assembly_not_referenced_names_that_assembly(bool compiled)
    {
        var holder = compiled
            ? Library("Holder", "public sealed record Holder(Moved Item);", Library("Fwd", "public sealed record Moved(int N);"))
            : Project("Holder", "public sealed record Holder(Moved Item);", Library("Fwd", "public sealed record Moved(int N);"));
        var real = Library("Real", "public sealed record Moved(int N);");
        var forwarding = Library("Fwd", "[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Moved))]", real);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }", holder, forwarding);
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(": Moved, which Holder uses here, cannot be read: the compiler looked for it in the assembly Real.", message, StringComparison.Ordinal);
    }

    // A type the compiler found in a referenced project, but ambiguous or inaccessible there: the project does not
    // compile, the message says what the compiler found, and the fix is the project's own errors.
    [Theory]
    [InlineData("using A;\nusing B;\npublic sealed record Holder(Item Value);", "A.Item, which Values uses here, is ambiguous in Values, so the type cannot be read, and Values does not compile.")]
    [InlineData("public sealed record Holder(A.Hidden Value);", "A.Hidden, which Values uses here, is inaccessible in Values, so the type cannot be read, and Values does not compile.")]
    public async Task A_type_ambiguous_or_inaccessible_in_a_referenced_project_says_so(string types, string wording)
    {
        var a = Library("A", "namespace A { public sealed record Item(int N); internal sealed record Hidden(int N); }");
        var b = Library("B", "namespace B { public sealed record Item(int N); }");
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            Project("Values", types, allowErrors: true, a, b), a, b);
        var diagnostics = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

        Assert.Empty(Errors(compilation));
        var message = Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(": " + wording + OwnErrors, message, StringComparison.Ordinal);
    }

    // A type behind an extern alias that nothing defines: Roslyn puts it in an assembly of its own, but the compilation's
    // own source writes it, and the compiler reports it there, wherever a rule reads it: a stream's type, a method's
    // return type, a record's base, an interface it implements, a union's nested type's
    // base, and a field.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { ghost::Gone Value { get; } }")]
    [InlineData("[OahuContract] public interface IScreen { ghost::Gone Make(); }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : ghost::Gone;")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(int N) : ghost::IGone;")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }\n" +
        "public abstract record Shape { public sealed record A(int N) : Shape; public sealed class Helper : ghost::Gone { } }")]
    [InlineData("[OahuContract] public interface IScreen { IOahuState<R> Value { get; } }\npublic sealed record R(ghost::Gone Item);")]
    public async Task A_type_behind_an_extern_alias_nothing_defines_is_the_compilers_where_it_is_written(string source)
    {
        var compilation = Compile("extern alias ghost;\n" + Head + source);

        Assert.Contains("CS0430", Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
    }

    [Fact]
    public async Task A_contract_extending_an_interface_behind_an_undefined_alias_still_breaks_the_base_interface_rule()
    {
        var compilation = Compile("extern alias ghost;\n" + Head +
            "[OahuContract] public interface IScreen : ghost::IGone { IOahuState<int> Value { get; } }");

        Assert.Contains("CS0430", Errors(compilation));
        Assert.Equal(["OAHU007 IScreen"], await Diagnostics(compilation));
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("0", false)]
    public async Task Forwarding_checks_only_read_named_union_parameters(string first, bool forwardsA)
    {
        var compilation = Compile(Head + $$"""
            [OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }
            public abstract record Shape(int A, int, int)
            {
                public sealed record Round(int A) : Shape({{first}}, 0, 0);
            }
            """);

        Assert.Contains("CS1001", Errors(compilation));
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        if (forwardsA)
            Assert.Empty(diagnostics);
        else
            Assert.Equal("Case Shape.Round does not pass each of its own parameters to Shape's of the same name, unchanged: (A).",
                Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture));
    }

    // A case that does not take one of its union's fields is told so once, and is asked to pass only the fields it takes.
    [Fact]
    public async Task A_case_is_asked_to_pass_only_the_fields_it_takes()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Shape> Shape { get; } }\n" +
            "public abstract record Shape(int Size, int Circle = 0)\n{\n    public sealed record Round(int Size) : Shape(0);\n}");
        var messages = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray();

        Assert.Empty(Errors(compilation));
        Assert.Equal(
            ["Case Shape.Round does not pass each of its own parameters to Shape's of the same name, unchanged: (Size).",
                "Case Shape.Round has no parameter Circle of type int. A case takes each of its union's parameters, with its name and type."],
            messages);
    }

    [Theory]
    [InlineData("int A, int B", "A, 0", "passes the extra argument '0' to Shape")]
    [InlineData("int A, int B", "A, new int[]\n{\n 1\n}.Length", "passes the extra argument 'new int[]...' to Shape")]
    [InlineData("int A, int B", "A, 0 // note\n + 1", "passes the extra argument '0...' to Shape")]
    [InlineData("int A, int B", "A, 0 /* note */ +\n 1", "passes the extra argument '0 /* note */ +...' to Shape")]
    [InlineData("int A, string B", "A, @\"x\ny\"", "passes the extra argument '@\"x...' to Shape")]
    [InlineData("int A, int B", "B: 0, A: A", "passes the extra argument 'B: 0' to Shape")]
    [InlineData("int B, long A", "A, A: A", "passes 'A: A', which would supply parameter A of Shape's primary constructor a second time")]
    public async Task A_case_that_calls_an_overload_is_told_which_argument_does_not_forward_a_union_parameter(
        string overload, string arguments, string reason)
    {
        var compilation = Compile(Head + $$"""
            [OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }
            public abstract record Shape(int A)
            {
                protected Shape({{overload}}) : this(0) { }
                public sealed record Round(int A) : Shape({{arguments}});
            }
            """);

        Assert.Empty(Errors(compilation));
        var diagnostic = Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("OAHU027", diagnostic.Id);
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(reason, message, StringComparison.Ordinal);
        Assert.EndsWith("Pass each of its own parameters to Shape's of the same name, unchanged: (A).", message, StringComparison.Ordinal);
    }

    // The advice names only the parameters the case takes: what it would pass for one it does not take is not known, and
    // that one is reported on its own.
    [Fact]
    public async Task A_case_that_calls_an_overload_is_asked_to_pass_only_the_fields_it_takes()
    {
        var compilation = Compile(Head + """
            [OahuContract] public interface IScreen { IOahuState<Shape> Value { get; } }
            public abstract record Shape(int A, int B)
            {
                protected Shape(int A, int B, int C) : this(A, B) { }
                public sealed record Round(int A) : Shape(A, 0, 1);
            }
            """);
        var messages = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal).ToArray();

        Assert.Empty(Errors(compilation));
        Assert.Equal(
            ["Case Shape.Round has no parameter B of type int. A case takes each of its union's parameters, with its name and type.",
                "Case Shape.Round passes the extra argument '1' to Shape, whose primary constructor has no corresponding parameter. " +
                "Pass each of its own parameters to Shape's of the same name, unchanged: (A)."],
            messages);
    }

    private static async Task OneProblemAtItsUse(string what, Func<string, MetadataReference> holder, string user = "Holder")
    {
        var (_, contract, types, expected) = Unreferenced.Single(row => row.What == what);
        var compilation = Compile(Head + contract, holder(types));
        var errors = Errors(compilation);
        var diagnostics = await Diagnostics(compilation);

        Assert.Empty(errors);
        Assert.Equal(expected, diagnostics);
        await NoModelWithoutADiagnostic(compilation);
        var message = (await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).Single().GetMessage(CultureInfo.InvariantCulture);
        // A linked module's record shows its fields only as its constructors' parameters, which are where it uses the type.
        // A referenced record's constructor that the exporter's call reads is named in the compiler's own words.
        Assert.Matches(
            $"(, which {user} uses here, cannot be read: the compiler looked for it in the assembly Detail\\.|: The generated call that constructs " +
            $"Holder does not compile here: CS0012: The type 'Detail' is defined in an assembly that is not referenced\\.)",
            message);
        if (user.EndsWith(".netmodule", StringComparison.Ordinal))
            Assert.EndsWith("Reference that assembly from the contract's project, in a version that declares the type.", message, StringComparison.Ordinal);
    }

    // A contract with no model has a diagnostic of its own to say why: each of its problems, as the analyzer reports it,
    // or, with none, the compiler's error in the declaration of something the reading leaves to the compiler. Another
    // contract's diagnostic, or an error elsewhere, does not stand for it.
    private static async Task NoModelWithoutADiagnostic(Compilation compilation)
    {
        var analyzed = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        var values = ContractValues.Create(compilation)!;
        foreach (var contract in values.Contracts(TestContext.Current.CancellationToken))
        {
            var (model, problems, _, left, _) = ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken);
            if (model is not null)
                continue;

            foreach (var problem in problems)
            {
                var (_, location, message) = problem.Shown(contract, compilation);
                Assert.True(analyzed.Any(diagnostic => diagnostic.Id == problem.Rule && diagnostic.Location == location &&
                        diagnostic.GetMessage(CultureInfo.InvariantCulture) == message),
                    $"{contract.Name} has no model, and the analyzer does not report its problem {problem.Rule}: {message}");
            }

            Assert.True(problems.Length > 0 || left.Any(symbol => symbol.DeclaringSyntaxReferences.Any(declared =>
                    errors.Any(error => error.Location.SourceTree == declared.SyntaxTree &&
                        error.Location.SourceSpan.Start <= declared.Span.End && declared.Span.Start <= error.Location.SourceSpan.End))),
                $"{contract.Name} has no model, and nothing of its own says why.");
        }
    }

    // A reference assembly, as a project reference gives it, of the types, built against the assemblies given.
    private static MetadataReference Library(string name, string types, params MetadataReference[] more)
    {
        var library = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Head + types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], [.. ValueDeclarationTests.References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = library.Emit(image, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // A reference assembly of the version given, of the types, signed with a public key that is not a framework's,
    // which the compiler would take for another version of the framework.
    private static MetadataReference Signed(string name, string version, bool signed, string types)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        if (signed)
            options = options.WithPublicSign(true).WithCryptoPublicKey([.. typeof(Assert).Assembly.GetName().GetPublicKey()!]);

        var library = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(
            Head + $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]\n" + types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], ValueDeclarationTests.References, options);
        using var image = new MemoryStream();
        var emitted = library.Emit(image, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    // A module of the types, built against the assemblies given, to link into the compilation's assembly.
    private static MetadataReference Module(string name, string types, params MetadataReference[] more)
    {
        var module = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Head + types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], [.. ValueDeclarationTests.References, .. more],
            new CSharpCompilationOptions(OutputKind.NetModule, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = module.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return ModuleMetadata.CreateFromImage(image.ToArray()).GetReference();
    }

    // A linked module of the types whose fields of the names given have empty names in metadata, which C# cannot write.
    private static MetadataReference ModuleWithNamelessField(string name, string types, params string[] fields) =>
        WithNamelessField(name, types, module: true, fields);

    // A compiled assembly, or a linked module, of the types whose fields of the names given have empty names in metadata.
    private static MetadataReference WithNamelessField(string name, string types, bool module, params string[] fields)
    {
        var compiled = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Head + types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], ValueDeclarationTests.References,
            new CSharpCompilationOptions(module ? OutputKind.NetModule : OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        Assert.True(compiled.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        var image = stream.ToArray();
        using (var pe = new System.Reflection.PortableExecutable.PEReader(new MemoryStream(image)))
        {
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            var width = System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetHeapSize(reader, System.Reflection.Metadata.Ecma335.HeapIndex.String) > ushort.MaxValue ? 4 : 2;
            foreach (var field in fields)
            {
                var handle = reader.FieldDefinitions.Single(each => reader.GetString(reader.GetFieldDefinition(each).Name) == field);
                var row = System.Reflection.Metadata.Ecma335.MetadataTokens.GetRowNumber(handle);
                var at = pe.PEHeaders.MetadataStartOffset + System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetTableMetadataOffset(reader, System.Reflection.Metadata.Ecma335.TableIndex.Field) +
                    (row - 1) * System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetTableRowSize(reader, System.Reflection.Metadata.Ecma335.TableIndex.Field) + sizeof(ushort);
                Array.Clear(image, at, width);
            }
        }

        return module ? ModuleMetadata.CreateFromImage(image).GetReference() : AssemblyMetadata.CreateFromImage(image).GetReference();
    }

    // The fix the message gives for a referenced project that does not compile.
    private const string OwnErrors = " Fix the errors that Values's own build reports, each where it reports it: the types Values declares may be values once they can be read.";

    // A project's compilation, as an editor gives a project reference, of the types, built against the references given.
    private static MetadataReference Project(string name, string types, params MetadataReference[] more) =>
        Project(name, types, allowErrors: false, more);

    private static MetadataReference Project(string name, string types, bool allowErrors, params MetadataReference[] more)
    {
        var project = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(Head + types, ValueDeclarationTests.Parse,
            cancellationToken: TestContext.Current.CancellationToken)], [.. ValueDeclarationTests.References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        if (!allowErrors)
            Assert.Empty(project.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        return project.ToMetadataReference();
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

    // Each referenced project that omits a type argument has its own error to fix, so each is reported, though every
    // omitted argument stands for its type parameter by the same name and has no assembly.
    [Fact]
    public async Task A_type_argument_two_referenced_projects_omit_is_OAHU045_for_each()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            Project("Values", "public sealed record Holder(OahuList<> Items);", allowErrors: true),
            Project("Others", "public sealed record Keeper(OahuList<> Items);", allowErrors: true));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
        Assert.Contains(" The contract has 2 problems.", Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // A name a linked module leaves empty is no compiler's to report: the module was compiled on its own, and its
    // metadata may have been written by other tools. It is reported at the use, as in a referenced project, so that the
    // contract is never left with no exporter and nothing said.
    [Fact]
    public async Task An_enum_member_a_linked_module_leaves_without_a_name_is_reported_at_the_use()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Color> Value { get; } }",
            ModuleWithNamelessField("Colors", "public enum Color { Red, Green }", "Green"));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU040 Value"], await Diagnostics(compilation));
        Assert.Contains(" Problem: OAHU040 ", Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // Two members a linked module leaves without a name are each no name, which is said once at the use, and they are not
    // compared with each other.
    [Fact]
    public async Task Two_enum_members_a_linked_module_leaves_without_a_name_are_not_said_to_share_one()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Color> Value { get; } }",
            ModuleWithNamelessField("Colors", "public enum Color { Red, Green, Blue }", "Green", "Blue"));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU040 Value"], await Diagnostics(compilation));
    }

    // An enum member named with an underscore has no key, as one with no name has none, so neither is compared with the
    // other: each is OAHU040, and neither is said to have the other's name.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_enum_member_named_with_an_underscore_beside_one_with_no_name_is_not_said_to_share_its_name(bool module)
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Color> Value { get; } }",
            WithNamelessField("Colors", "public enum Color { _ = 1, Green = 2 }", module, "Green"));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU040 Value", "OAHU040 Value"], await Diagnostics(compilation));
        Assert.Contains(" The contract has 2 problems.", Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // A referenced project that does not compile is one problem, however many of its errors the contract meets and
    // however they are written: its own build names each error where it is, as dotnet build and editors report such a
    // project, and what the contract's compilation would make of each is that project's compiler's to say.
    [Theory]
    [InlineData("an omitted type argument in two declarations",
        "public sealed record Holder(OahuList<> Items);\npublic sealed record Keeper(OahuList<> Items);", null)]
    [InlineData("an omitted type argument in one alias two declarations use",
        "public sealed record Holder(ItemsType Items);\npublic sealed record Keeper(ItemsType Data);", "using ItemsType = AdamE.Oahu.OahuList<>;\n")]
    [InlineData("an ambiguous name in two declarations",
        "namespace A { public sealed record Item(int N); }\nnamespace B { public sealed record Item(int N); }\nnamespace V { using A; using B; public sealed record Holder(Item Items); public sealed record Keeper(Item Data); }",
        "using V;\n")]
    [InlineData("an ambiguous name in one alias two declarations use",
        "using A;\nusing B;\nnamespace A { public sealed record Item(int N); }\nnamespace B { public sealed record Item(int N); }\nnamespace V { using It = Item; public sealed record Holder(It Items); public sealed record Keeper(It Data); }",
        "using V;\n")]
    [InlineData("an inaccessible name written as a member, beside an alias of that name",
        "public class Outer { private sealed record It(int N); }\npublic sealed record Holder(Outer.It Items);\npublic sealed record Keeper(It Data);",
        "using It = Outer.It;\n")]
    [InlineData("a type that does not exist in two declarations",
        "public sealed record Holder(Missing Items);\npublic sealed record Keeper(Missing Data);", null)]
    [InlineData("an alias of an ambiguous name beside a type argument the same declaration omits",
        "using A;\nusing B;\nnamespace A { public sealed record Item(int N); }\nnamespace B { public sealed record Item(int N); }\n" +
        "namespace V { using It = Item; public sealed record Holder(System.Collections.Generic.Dictionary<It, OahuList<>> Items); public sealed record Keeper(It Data); }",
        "using V;\n")]
    [InlineData("two ambiguous names in one alias, and an omitted argument beside it",
        "using A;\nusing B;\nnamespace A { public sealed record Item(int N); public sealed record Other(int N); }\nnamespace B { public sealed record Item(int N); public sealed record Other(int N); }\n" +
        "namespace V { using Pair = System.Collections.Generic.Dictionary<Item, Other>; using It = AdamE.Oahu.OahuList<>; public sealed record Holder(Pair Items); public sealed record Keeper(System.Collections.Generic.Dictionary<It, OahuList<>> Data); }",
        "using V;\n")]
    public async Task A_project_that_does_not_compile_is_one_problem_however_many_errors_the_contract_meets(string what, string types, string? usings)
    {
        _ = what;
        var head = usings is not null && usings.StartsWith("using V", StringComparison.Ordinal) ? Head + usings : Head;
        var project = usings is not null && !usings.StartsWith("using V", StringComparison.Ordinal) ? usings + types : types;
        var compilation = Compile(head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            Project("Values", project, allowErrors: true));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.Contains(" The contract has 1 problem.",
            Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_retargeted_project_reports_its_own_unresolved_fields_once()
    {
        var values = Project("Values", "public sealed record Holder(Missing A, Another B);", allowErrors: true,
            Library("OnlyInValues", "public class Marker { }"));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("The contract has 1 problem.", message, StringComparison.Ordinal);
        Assert.Contains("Values does not compile.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_name_in_a_merged_namespace_is_reported_for_each_broken_project()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            Project("Values", "public sealed record Holder(System.NoSuch A);", allowErrors: true),
            Project("Others", "public sealed record Keeper(System.NoSuch B);", allowErrors: true));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("The contract has 2 problems.", message, StringComparison.Ordinal);
        Assert.Contains("Values does not compile.", message, StringComparison.Ordinal);
        Assert.Contains("Others does not compile.", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UniqueLib", "CS0234")]
    [InlineData("UniqueLib.Owner", "CS0426")]
    public async Task Each_project_reports_its_own_errors_in_a_shared_dependency(string container, string error)
    {
        var common = Library("Common", "namespace UniqueLib { public class Owner { } }");
        var first = (CompilationReference)Project("Values", $"public sealed record Holder({container}.Missing A, {container}.Another B);", allowErrors: true, common);
        var second = (CompilationReference)Project("Others", $"public sealed record Keeper({container}.Missing C);", allowErrors: true, common);
        Assert.Equal([error], Errors(first.Compilation));
        Assert.Equal([error], Errors(second.Compilation));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            first, second, common);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Values does not compile.", message, StringComparison.Ordinal);
        Assert.Contains("Others does not compile.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_error_and_a_missing_dependency_in_one_field_have_separate_fixes()
    {
        var common = Library("Common", "namespace UniqueLib { public class Owner { } }");
        var details = Library("Details", "public sealed record Detail(int N);");
        var values = (CompilationReference)Project("Values",
            "public sealed record Holder(System.Collections.Generic.Dictionary<UniqueLib.Owner.Missing, Detail> Items);",
            allowErrors: true, common, details);
        var others = Project("Others", "public sealed record Keeper(Detail Item);", details);
        Assert.Equal(["CS0426"], Errors(values.Compilation));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            values, others, common);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 first"], await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Values does not compile.", message, StringComparison.Ordinal);
        Assert.Contains("the compiler looked for it in the assembly Details.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_row_interface_can_inherit_a_missing_dependency_and_an_error_of_its_own_project()
    {
        var common = Library("Common", "namespace UniqueLib { public interface IMarker { } }");
        var details = Library("Details", "public interface IDetail { }");
        var values = (CompilationReference)Project("Values",
            "public interface IRow : IDetail, UniqueLib.IMissing { } public sealed record Row(string Key) : IRow;",
            allowErrors: true, common, details);
        Assert.Equal(["CS0234"], Errors(values.Compilation));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }", values, common);

        Assert.Equal(["OAHU045 Rows", "OAHU045 Rows"], await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Values does not compile.", message, StringComparison.Ordinal);
        Assert.Contains("the compiler looked for it in the assembly Details.", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_forwarder_to_the_assembly_using_the_type_requires_matching_references(bool project)
    {
        const string Contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        const string Holder = "public sealed record Holder(Detail Field);";
        const string Detail = "public sealed record Detail(int N);";
        var oldDetails = Library("Details", Detail);
        var oldValues = project ? Project("Values", Holder, oldDetails) : Library("Values", Holder, oldDetails);
        var newValues = Library("Values", Holder + Detail);
        var forwarder = Library("Details", "[assembly:System.Runtime.CompilerServices.TypeForwardedTo(typeof(Detail))]", newValues);
        var compilation = Compile(Head + Contract, oldValues, forwarder);

        Assert.Empty(Errors(compilation));
        var diagnostic = Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        Assert.Equal("OAHU045", diagnostic.Id);
        const string Fix = "the compiler looked for it in the assembly Values. Reference that assembly from the contract's project, in a version that declares the type.";
        Assert.EndsWith(Fix, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains(Fix, Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var repaired = Compile(Head + Contract, newValues, forwarder);
        Assert.Empty(await Diagnostics(repaired));
        var run = Generated.Run(repaired);
        Assert.Equal("ScreenExporter.g.cs", Assert.Single(run.Files).HintName);
        Assert.Empty(Errors(run.Output));
    }

    // Type arguments do not change the missing definition, including those of its containing type. Two distinct
    // nested definitions with the same simple name must still be reported separately.
    [Theory]
    [InlineData("Missing<int>", "Missing<string>", 1)]
    [InlineData("Outer<int>.Item", "Outer<string>.Item", 1)]
    [InlineData("Outer<int>.Item", "Other<int>.Item", 2)]
    public async Task A_missing_reference_is_reported_once_per_type_definition(string first, string second, int count)
    {
        var gone = Library("Gone", "public sealed record Missing<T>(T Value); " +
            "public class Outer<T> { public sealed record Item(int N); } public class Other<T> { public sealed record Item(int N); }");
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }",
            Library("Values", $"public sealed record Holder({first} Count, {second} Name);", gone));

        Assert.Empty(Errors(compilation));
        Assert.Equal(Enumerable.Repeat("OAHU045 Value", count), await Diagnostics(compilation));
        var message = Assert.Single(Generated.Run(compilation).Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(count == 1 ? "The contract has 1 problem." : "The contract has 2 problems.", message, StringComparison.Ordinal);
    }

    // Two projects that do not compile are two problems, one for each project, though their names are ambiguous between
    // the same two types, of a library both reference, and Roslyn takes the same first candidate for both.
    [Fact]
    public async Task A_name_two_referenced_projects_find_ambiguous_is_OAHU045_for_each()
    {
        var shared = Library("Shared", "namespace A { public sealed record Item(int N); }\nnamespace B { public sealed record Item(int N); }");
        var compilation = Compile(Head + "using V;\nusing W;\n[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            shared,
            Project("Values", "namespace V { using A; using B; public sealed record Holder(Item Items); }", allowErrors: true, shared),
            Project("Others", "namespace W { using A; using B; public sealed record Keeper(Item Items); }", allowErrors: true, shared));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
    }

    // A name a referenced project gives the wrong number of type arguments, or that is no type, is that project's error,
    // and no assembly the contract's project could reference holds a type for it.
    [Theory]
    [InlineData("OahuList<int, string>", "AdamE.Oahu.OahuList<int, string>, which Values uses here, is given a number of type arguments it does not take, so the type cannot be read, and Values does not compile.")]
    [InlineData("System", "System, which Values uses here, is not a type, so the type cannot be read, and Values does not compile.")]
    public async Task A_name_a_referenced_project_cannot_use_as_a_type_is_its_error_to_fix(string written, string said)
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }",
            Project("Values", $"public sealed record Holder({written} Items);", allowErrors: true));
        var diagnostic = Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);

        Assert.Equal("OAHU045", diagnostic.Id);
        Assert.EndsWith(said + OwnErrors, message, StringComparison.Ordinal);
        Assert.DoesNotContain("Reference", message, StringComparison.Ordinal);
    }

    // Roslyn may give the type a record's property has and the one its Deconstruct gives as two symbols that are not
    // equal, when the first analyses in a process that bind an omitted type argument run at once. Every analysis reports
    // the omitted type argument all the same: the record's fields are read by the type as it is written, and none says
    // that the record cannot be read. The race is in the first such analyses of a process, so each run loads Roslyn, the
    // analyzer and these tests again, into a context of their own, and runs its analyses there, where none has run yet.
    [Collection(nameof(Alone))]
    public sealed class Racing
    {
        private const int Analyses = 100;

        [Fact]
        public void A_type_argument_a_referenced_project_omits_is_OAHU045_in_every_analysis()
        {
            var context = new Cold();
            try
            {
                var outcomes = (string[])context.LoadFromAssemblyName(typeof(Racing).Assembly.GetName())
                    .GetType(typeof(Racing).FullName!, throwOnError: true)!.GetMethod(nameof(Outcomes))!.Invoke(null, [Analyses])!;
                Assert.Equal(["OAHU045"], outcomes);
            }
            finally
            {
                context.Unload();
            }
        }

        // The diagnostics of each analysis, each set once, run in the context the method's assembly is loaded in.
        public static string[] Outcomes(int analyses)
        {
            var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
            var parse = new CSharpParseOptions(LanguageVersion.Preview);
            MetadataReference[] references =
            [
                MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
                MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
                MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
            ];
            var outcomes = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            Parallel.For(0, analyses, _ =>
            {
                var project = CSharpCompilation.Create("Values",
                    [CSharpSyntaxTree.ParseText(Head + "public sealed record Holder(OahuList<> Items);", parse)], references, options);
                var contract = CSharpCompilation.Create("Contracts",
                    [CSharpSyntaxTree.ParseText(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", parse)],
                    [.. references, project.ToMetadataReference()], options);
                var found = contract.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
                outcomes[string.Join(", ", found.Select(diagnostic => diagnostic.Id))] = true;
            });
            return [.. outcomes.Keys.Order(StringComparer.Ordinal)];
        }

        // Roslyn, the analyzer and these tests, loaded again; anything else is the process's.
        private sealed class Cold() : System.Runtime.Loader.AssemblyLoadContext(isCollectible: true)
        {
            protected override System.Reflection.Assembly? Load(System.Reflection.AssemblyName name) =>
                name.Name is "Microsoft.CodeAnalysis" or "Microsoft.CodeAnalysis.CSharp" or "AdamE.Oahu.Analyzers" or "AdamE.Oahu.Analyzers.Tests"
                    ? LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll"))
                    : null;
        }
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

/// <summary>Tests that run with no other test beside them.</summary>
[CollectionDefinition(nameof(Alone), DisableParallelization = true)]
public sealed class Alone;
