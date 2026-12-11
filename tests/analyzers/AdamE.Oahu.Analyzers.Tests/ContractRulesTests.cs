using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of a contract's shape, as the model finds them when it reads a contract: one problem for each rule the
/// contract breaks, on what breaks it. The broken contracts here are the ones every other test of the rules reads.
/// </summary>
public sealed class ContractRulesTests
{
    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    internal const string Valid = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Shapes;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<string> Title { get; }
            IOahuEditable<int> Count { get; }
            IOahuEvents<OahuUnit> Pinged { get; }
            IOahuKeyedList<Row> Rows { get; }
            void Save();
            Task Find(Query query, CancellationToken cancellation);
        }

        public sealed record Row(string Key, string Text) : IOahuKeyed;

        public sealed record Query(string Text);

        public abstract record Pet
        {
            public sealed record Cat(string Name) : Pet;
        }

        public sealed record Pair(Query Left, Query Right);
        """;

    [Fact]
    public void A_contract_that_keeps_the_rules_has_a_model_and_no_problem()
    {
        var compilation = Compile(Valid);
        var values = ContractValues.Create(compilation)!;

        var (model, problems) = ContractModelBuilder.Build(
            Assert.Single(values.Contracts(TestContext.Current.CancellationToken)), values, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.NotNull(model);
    }

    // A union's case is named within its union, in native code as in C#, so it may have the contract's native name.
    [Fact]
    public void A_union_case_may_have_the_contracts_native_name()
    {
        var compilation = Compile(Valid
            .Replace("IOahuState<string> Title { get; }", "IOahuState<Pet> Title { get; }", StringComparison.Ordinal)
            .Replace("public sealed record Cat(string Name) : Pet;", "public sealed record Screen(string Name) : Pet;", StringComparison.Ordinal));
        var values = ContractValues.Create(compilation)!;

        var (model, problems) = ContractModelBuilder.Build(
            Assert.Single(values.Contracts(TestContext.Current.CancellationToken)), values, TestContext.Current.CancellationToken);

        Assert.Empty(problems);
        Assert.Equal("Screen", Assert.Single(Assert.Single(model!.Types, type => type.Name == "Pet").Cases).Name);
    }

    // What breaks a rule, the text of the valid contract that it replaces and the text that replaces it, and each
    // problem that follows: the rule and the text the problem is on.
    public static TheoryData<string, string, string, string[]> Broken => new()
    {
        { "a generic contract", "public interface IScreen", "public interface IScreen<T>", ["OAHU004 IScreen"] },
        { "a contract nested in a generic type", "namespace Shapes;", "namespace Shapes;\npublic static class Outer<T> { [OahuContract] public interface IInner { IOahuState<int> Count { get; } } }", ["OAHU004 IInner"] },
        { "a contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Holder { [OahuContract] private interface IHidden { IOahuState<int> Count { get; } } }", ["OAHU005 IHidden"] },
        { "a file-local contract", "public interface IScreen", "file interface IScreen", ["OAHU005 IScreen"] },
        { "a contract nested in a file-local type", "namespace Shapes;", "namespace Shapes;\nfile static class Holder { [OahuContract] internal interface IInner { IOahuState<int> Count { get; } } }", ["OAHU005 IInner"] },
        { "a method with a variable argument list", "void Save();", "void Save(__arglist);", ["OAHU015 Save"] },
        { "two values, neither of them a value", "void Save();", "void Save(float left, decimal right);", ["OAHU013 Save", "OAHU019 left", "OAHU019 right"] },
        { "a public contract nested in a private type", "namespace Shapes;", "namespace Shapes;\npublic static class Outer { private static class Inner { [OahuContract] public interface IDeep { IOahuState<int> Count { get; } } } }", ["OAHU005 IDeep"] },
        { "a nested type", "void Save();", "void Save();\n    public enum Inner { A }", ["OAHU006 Inner"] },
        { "a partial contract", "public interface IScreen", "public partial interface IScreen", ["OAHU007 IScreen"] },
        { "a contract that extends an interface", "public interface IScreen", "public interface IScreen : IDisposable", ["OAHU007 IScreen"] },
        { "a property that is not a stream", "void Save();", "int Total { get; }\n    void Save();", ["OAHU008 Total"] },
        { "an indexer", "void Save();", "int this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "an indexer of a stream's type", "void Save();", "IOahuState<int> this[int index] { get; }\n    void Save();", ["OAHU008 this"] },
        { "a C# event", "void Save();", "event Action Changed;\n    void Save();", ["OAHU008 Changed"] },
        { "an event with accessors", "void Save();", "event Action Changed { add { } remove { } }\n    void Save();", ["OAHU008 Changed"] },
        { "an abstract operator", "void Save();", "static abstract IScreen operator +(IScreen left, IScreen right);\n    void Save();", ["OAHU008 +"] },
        { "a virtual operator", "void Save();", "static virtual IScreen operator -(IScreen left, IScreen right) => left;\n    void Save();", ["OAHU008 -"] },
        { "an operator with a body", "void Save();", "static bool operator !(IScreen screen) => false;\n    void Save();", ["OAHU008 !"] },
        { "a static constructor", "void Save();", "static IScreen() { }\n    void Save();", ["OAHU008 IScreen"] },
        { "a static property that is not a stream", "void Save();", "static abstract string Shown { get; }\n    void Save();", ["OAHU008 Shown"] },
        { "a static field with an initializer", "void Save();", "static int Most = 3;\n    void Save();", ["OAHU008 Most"] },
        { "a constant", "void Save();", "const int Most = 3;\n    void Save();", ["OAHU008 Most"] },
        { "a static method", "void Save();", "static void Make() { }\n    void Save();", ["OAHU008 Make"] },
        { "a stream with a setter", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; set; }", ["OAHU009 Title"] },
        { "a stream with an init accessor", "IOahuState<string> Title { get; }", "IOahuState<string> Title { get; init; }", ["OAHU009 Title"] },
        { "a maybe-null stream", "IOahuState<string> Title", "[System.Diagnostics.CodeAnalysis.MaybeNull] IOahuState<string> Title", ["OAHU009 Title"] },
        { "a maybe-null getter", "IOahuState<string> Title { get; }", "IOahuState<string> Title { [return: System.Diagnostics.CodeAnalysis.MaybeNull] get; }", ["OAHU009 Title"] },
        { "a maybe-null Task", "void Save();", "[return: System.Diagnostics.CodeAnalysis.MaybeNull] Task Save();", ["OAHU012 Save"] },
        { "a nullable stream", "IOahuState<string> Title { get; }", "IOahuState<string>? Title { get; }", ["OAHU009 Title"] },
        { "a nullable editable", "IOahuEditable<int> Count { get; }", "IOahuEditable<int>? Count { get; }", ["OAHU009 Count"] },
        { "a nullable events stream", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuUnit>? Pinged { get; }", ["OAHU009 Pinged"] },
        { "a nullable keyed list", "IOahuKeyedList<Row> Rows { get; }", "IOahuKeyedList<Row>? Rows { get; }", ["OAHU009 Rows"] },
        { "a state that returns by reference", "IOahuState<string> Title { get; }", "ref IOahuState<string> Title { get; }", ["OAHU009 Title"] },
        { "a state that returns by readonly reference", "IOahuState<string> Title { get; }", "ref readonly IOahuState<string> Title { get; }", ["OAHU009 Title"] },
        { "an editable that returns by reference", "IOahuEditable<int> Count { get; }", "ref IOahuEditable<int> Count { get; }", ["OAHU009 Count"] },
        { "an editable that returns by readonly reference", "IOahuEditable<int> Count { get; }", "ref readonly IOahuEditable<int> Count { get; }", ["OAHU009 Count"] },
        { "an events stream that returns by reference", "IOahuEvents<OahuUnit> Pinged { get; }", "ref IOahuEvents<OahuUnit> Pinged { get; }", ["OAHU009 Pinged"] },
        { "an events stream that returns by readonly reference", "IOahuEvents<OahuUnit> Pinged { get; }", "ref readonly IOahuEvents<OahuUnit> Pinged { get; }", ["OAHU009 Pinged"] },
        { "a keyed list that returns by reference", "IOahuKeyedList<Row> Rows { get; }", "ref IOahuKeyedList<Row> Rows { get; }", ["OAHU009 Rows"] },
        { "a keyed list that returns by readonly reference", "IOahuKeyedList<Row> Rows { get; }", "ref readonly IOahuKeyedList<Row> Rows { get; }", ["OAHU009 Rows"] },
        { "a default implementation", "void Save();", "void Save() { }", ["OAHU010 Save"] },
        { "a protected member", "void Save();", "protected void Save();", ["OAHU011 Save"] },
        { "a private member with a body", "void Save();", "void Save();\nprivate void Step() { }", ["OAHU010 Step", "OAHU011 Step"] },
        { "a private static member", "void Save();", "void Save();\nprivate static void Step() { }", ["OAHU008 Step", "OAHU011 Step"] },
        { "a method that returns a value", "void Save();", "int Save();", ["OAHU012 Save"] },
        { "a method that returns a Task of a value", "void Save();", "Task<int> Save();", ["OAHU012 Save"] },
        { "a method that returns a ValueTask", "void Save();", "ValueTask Save();", ["OAHU012 Save"] },
        { "a method that returns a nullable Task", "void Save();", "Task? Save();", ["OAHU012 Save"] },
        { "a method that returns by reference", "void Save();", "ref Task Save();", ["OAHU012 Save"] },
        { "a method that returns by readonly reference", "void Save();", "ref readonly Task Save();", ["OAHU012 Save"] },
        { "a method that takes two values", "void Save();", "void Save(Query left, Query right);", ["OAHU013 Save"] },
        { "a token on a void method", "void Save();", "void Save(CancellationToken cancellation);", ["OAHU014 cancellation"] },
        { "a token before the value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken cancellation, Query query);", ["OAHU014 cancellation"] },
        { "two tokens", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, CancellationToken cancellation);", ["OAHU014 Find"] },
        { "two tokens on a void method", "void Save();", "void Save(CancellationToken first, CancellationToken second);", ["OAHU014 Save", "OAHU014 Save"] },
        { "three tokens", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, CancellationToken second, CancellationToken third);", ["OAHU014 Find"] },
        { "a token with a default value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(Query query, CancellationToken cancellation = default);", ["OAHU014 cancellation"] },
        { "a token on a void method, with a default value", "void Save();", "void Save(CancellationToken cancellation = default);", ["OAHU014 cancellation", "OAHU014 cancellation"] },
        { "a token on a void method, before the value", "void Save();", "void Save(CancellationToken cancellation, Query query);", ["OAHU014 cancellation", "OAHU014 cancellation"] },
        { "a token with a default value, before the value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken cancellation = default, Query? query = null);", ["OAHU014 cancellation", "OAHU014 cancellation", "OAHU016 query"] },
        { "two tokens, one with a default value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, CancellationToken cancellation = default);", ["OAHU014 Find", "OAHU014 cancellation"] },
        { "two tokens, one before the value", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken first, Query query, CancellationToken cancellation);", ["OAHU014 Find", "OAHU014 first"] },
        { "two tokens on a void method, one with a default value", "void Save();", "void Save(CancellationToken first, CancellationToken second = default);", ["OAHU014 Save", "OAHU014 Save", "OAHU014 second"] },
        { "two tokens on a void method, each with a default value", "void Save();", "void Save(CancellationToken first = default, CancellationToken second = default);", ["OAHU014 Save", "OAHU014 Save", "OAHU014 first", "OAHU014 second"] },
        { "every cause of a token", "void Save();", "void Save(CancellationToken first = default, Query? query = null, CancellationToken second = default);", ["OAHU014 Save", "OAHU014 Save", "OAHU014 first", "OAHU014 first", "OAHU014 second", "OAHU016 query"] },
        { "a ref parameter", "void Save();", "void Save(ref int count);", ["OAHU015 count"] },
        { "an in parameter", "void Save();", "void Save(in int count);", ["OAHU015 count"] },
        { "an optional parameter", "void Save();", "void Save(int count = 0);", ["OAHU016 count"] },
        { "a generic method", "void Save();", "void Save<T>();", ["OAHU017 Save"] },
        { "an overload", "void Save();", "void Save();\n    void Save(int count);", ["OAHU018 Save"] },
        { "a method named as a stream ignoring case", "void Save();", "void title();", ["OAHU018 title"] },
        { "a method named as another ignoring underscores", "void Save();", "void Save();\n    void Sa_ve();", ["OAHU018 Sa_ve"] },
        { "a type that is not a value", "IOahuState<string> Title { get; }", "IOahuState<float> Title { get; }", ["OAHU019 Title"] },
        { "a nullable token", "Task Find(Query query, CancellationToken cancellation);", "Task Find(CancellationToken? cancellation);", ["OAHU019 cancellation"] },
        { "a union's case on its own", "IOahuState<string> Title { get; }", "IOahuState<Pet.Cat> Title { get; }", ["OAHU020 Title"] },
        { "a case that is abstract, on its own", "public sealed record Query(string Text);", "public sealed record Query(string Text, Root.Branch Other);\npublic abstract record Root { public abstract record Branch : Root { public sealed record Leaf : Branch; } }", ["OAHU020 Other"] },
        { "a case that is abstract, used by itself, beside a type of its name", "public sealed record Query(string Text);", "public sealed record Query(string Text, Root Tree);\npublic abstract record Root { public abstract record Branch(Branch? Next, Holder.Branch Twin) : Root { public sealed record Leaf(Branch? Next, Holder.Branch Twin) : Branch(Next, Twin); } }\npublic static class Holder { public sealed record Branch(int X); }", ["OAHU020 Next", "OAHU030 Branch"] },
        { "an enum first reached in a case that is abstract, the case on its own, and an enum of its name", "public sealed record Query(string Text);", "public sealed record Query(string Text, U One, U.C Two, MODE Three);\npublic abstract record U { public abstract record C(Mode Item) : U; }\npublic enum Mode { A }\npublic enum MODE { B }", ["OAHU020 Two", "OAHU022 query", "OAHU030 C"] },
        { "a field of a stream's record that is not a value", "public sealed record Row(string Key, string Text) : IOahuKeyed;", "public sealed record Row(string Key, float Text) : IOahuKeyed;", ["OAHU019 Text"] },
        { "a field of a parameter's record that is not a value", "public sealed record Query(string Text);", "public sealed record Query(float Text);", ["OAHU019 Text"] },
        { "a field that is not a value, two records in", "public sealed record Query(string Text);", "public sealed record Query(Inner Text);\npublic sealed record Inner(float Ratio);", ["OAHU019 Ratio"] },
        { "OahuUnit as a state", "IOahuState<string> Title { get; }", "IOahuState<OahuUnit> Title { get; }", ["OAHU021 Title"] },
        { "OahuUnit as a parameter", "void Save();", "void Save(OahuUnit nothing);", ["OAHU021 nothing"] },
        { "OahuUnit inside an events stream's value", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuList<OahuUnit>> Pinged { get; }", ["OAHU021 Pinged"] },
        { "a nullable OahuUnit as an events stream's value", "IOahuEvents<OahuUnit> Pinged { get; }", "IOahuEvents<OahuUnit?> Pinged { get; }", ["OAHU021 Pinged"] },
        { "a contract nested in a record it uses", "namespace Shapes;", "namespace Shapes;\npublic sealed record Outer(float Ratio) { [OahuContract] public interface IInner { IOahuState<Outer> Value { get; } } }", ["OAHU019 Ratio"] },
        { "two types whose names differ in case", "public sealed record Query(string Text);", "public sealed record Query(string Text, QUERY Other);\npublic enum QUERY { One }", ["OAHU022 query"] },
        { "two types with one name, in a record the contract is nested in", "namespace Shapes;", "namespace Shapes;\npublic sealed record Outer(Kind A, KIND B) { [OahuContract] public interface IInner { IOahuState<Outer> Value { get; } } }\npublic enum Kind { One }\npublic enum KIND { Two }", ["OAHU022 Value"] },
        { "two types with one name, reached through two members", "public sealed record Query(string Text);", "public sealed record Query(string Text, ROW Other);\npublic enum ROW { One }", ["OAHU022 query"] },
        { "a record with the contract's native name", "public sealed record Query(string Text);", "public sealed record Query(string Text, Screen Shown);\npublic sealed record Screen(int Count);", ["OAHU022 query"] },
        { "an enum with the contract's native name in other letters and an underscore", "public sealed record Query(string Text);", "public sealed record Query(string Text, S_CREEN Mode);\npublic enum S_CREEN { One }", ["OAHU022 query"] },
        { "a type with the contract's native name, reached through a stream", "public sealed record Row(string Key, string Text) : IOahuKeyed;", "public sealed record Row(string Key, Screen Text) : IOahuKeyed;\npublic enum Screen { One }", ["OAHU022 Rows"] },
        { "a generic record", "public sealed record Query(string Text);", "public sealed record Query(string Text, Box<int> Boxed);\npublic sealed record Box<T>(T Item);", ["OAHU023 Box"] },
        { "a record declared in a generic type", "public sealed record Query(string Text);", "public sealed record Query(string Text, Outer<int>.Inner Item);\npublic static class Outer<T> { public sealed record Inner(int Count); }", ["OAHU023 Inner"] },
        { "a union declared in a generic type", "public sealed record Query(string Text);", "public sealed record Query(string Text, Holder<int>.Choice Item);\npublic static class Holder<T> { public abstract record Choice { public sealed record One(int Count) : Choice; } }", ["OAHU023 Choice"] },
        { "an enum declared in a generic type", "public sealed record Query(string Text);", "public sealed record Query(string Text, Outer<int>.Mode Mode);\npublic static class Outer<T> { public enum Mode { One } }", ["OAHU023 Mode"] },
        { "an enum declared in a generic type, over two type arguments", "public sealed record Query(string Text);", "public sealed record Query(string Text, Outer<int>.Mode One, Outer<string>.Mode Two);\npublic static class Outer<T> { public enum Mode { A } }", ["OAHU023 Mode"] },
        { "a record declared in a generic type, over two type arguments", "public sealed record Query(string Text);", "public sealed record Query(string Text, Outer<int>.Inner One, Outer<string>.Inner Two);\npublic static class Outer<T> { public sealed record Inner(int Count); }", ["OAHU023 Inner"] },
        { "a generic case", "public sealed record Query(string Text);", "public sealed record Query(string Text, Result Outcome);\npublic abstract record Result { public sealed record Done<T>(int Count) : Result; }", ["OAHU023 Done"] },
        { "a framework struct with a Deconstruct", "IOahuState<string> Title { get; }", "IOahuState<DateOnly> Title { get; }", ["OAHU019 Title"] },
        { "a type with the contract's native name, and a second type of that name", "public sealed record Query(string Text);", "public sealed record Query(string Text, Screen One, SCREEN Two);\npublic sealed record Screen(int Count);\npublic enum SCREEN { One }", ["OAHU022 query", "OAHU022 query"] },
        { "a ninth list, one inside another", "public sealed record Query(string Text);", "public sealed record Query(string Text, OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<OahuList<int>>>>>>>>> Deep);", ["OAHU044 Deep"] },
    };

    // Each broken contract, by what it breaks, for the tests that read it another way.
    internal static IEnumerable<(string What, string Source)> BrokenSources =>
        Broken.Select(row => ((string)row.Data.Item1, Source(row.Data.Item1, row.Data.Item2, row.Data.Item3)));

    // Every contract of the source has the problems, and a problem of a type that two of them use is counted once, at
    // the one place it has.
    [Theory]
    [MemberData(nameof(Broken))]
    public void Each_rule_a_contract_breaks_is_one_problem_on_what_breaks_it(string what, string from, string to, string[] expected)
    {
        var compilation = Compile(Source(what, from, to));

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            PlacementTests.Placed(compilation)
                .Select(placed =>
                    $"{placed.Rule} {placed.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(placed.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
    }

    // The valid contract with one piece of it replaced.
    internal static string Source(string what, string from, string to)
    {
        Assert.True(Valid.Contains(Indented(from), StringComparison.Ordinal), $"{what}: '{from}' is not in the contract.");
        return Valid.Replace(Indented(from), Indented(to), StringComparison.Ordinal);
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static string Indented(string text) => text.Replace("\n", "\n    ", StringComparison.Ordinal);
}
