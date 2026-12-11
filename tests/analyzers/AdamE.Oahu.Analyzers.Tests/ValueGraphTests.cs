using System.Collections.Immutable;
using System.Globalization;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules across the values a contract uses, as the analyzer reports them: each value can be built, no record holds
/// itself through records alone, no list's item is no bytes, a keyed list's rows are keyed by their positional Key, and
/// no reference type of a contract or a value it uses lacks a nullable annotation.
/// </summary>
public sealed class ValueGraphTests
{
    internal const string Valid = """
        using AdamE.Oahu;

        namespace Values;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Tree> Tree { get; }
            IOahuState<Node> Node { get; }
            IOahuState<Tagged> Tagged { get; }
            IOahuState<OahuList<Empty?>> Marks { get; }
            IOahuState<OahuList<Tagged>> Tags { get; }
            IOahuKeyedList<TaskRow> Tasks { get; }
            IOahuKeyedList<BoardRow> Board { get; }
        }

        public abstract record Tree
        {
            public sealed record Leaf(int Value) : Tree;

            public sealed record Branch(Tree Left, Tree Right) : Tree;
        }

        public sealed record Node(int Value, Node? Next, OahuList<Node> Children);

        public sealed record Empty;

        public sealed record Tagged(Empty Mark, int Count);

        public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;

        public abstract record BoardRow(string Key) : IOahuKeyed
        {
            public sealed record Header(string Key, string Title) : BoardRow(Key);

            public sealed record Card(string Key, string Text) : BoardRow(Key);
        }
        """;

    [Fact]
    public async Task Values_that_keep_the_rules_have_no_diagnostic()
    {
        Assert.Empty(await ValueDeclarationTests.Diagnostics(Valid));
    }

    // Each case gives its edits as pairs: a text of the valid contract, then what replaces it.
    public static TheoryData<string, string[], string[]> Broken => new()
    {
        { "a union whose one case holds the union", [Stream, Stream + "\n    IOahuState<Chain> Chain { get; }", Types, Types + "\n\npublic abstract record Chain\n{\n    public sealed record Link(int Value, Chain Next) : Chain;\n}"], ["OAHU034 Chain"] },
        { "two unions that hold each other", [Stream, Stream + "\n    IOahuState<Up> Up { get; }", Types, Types + "\n\npublic abstract record Up\n{\n    public sealed record ToDown(Down Down) : Up;\n}\n\npublic abstract record Down\n{\n    public sealed record ToUp(Up Up) : Down;\n}"], ["OAHU034 Down", "OAHU034 Up"] },
        { "a union and a record that hold each other", [Stream, Stream + "\n    IOahuState<Holder> Holder { get; }", Types, Types + "\n\npublic sealed record Holder(Wrap Wrap);\n\npublic abstract record Wrap\n{\n    public sealed record Of(Holder Holder) : Wrap;\n}"], ["OAHU034 Wrap"] },
        { "a union with a case that ends it in a list only", [Stream, Stream + "\n    IOahuState<Chain> Chain { get; }", Types, Types + "\n\npublic abstract record Chain\n{\n    public sealed record Link(Chain Next) : Chain;\n    public sealed record Many(OahuList<Chain> All) : Chain;\n}"], [] },
        { "a record that holds itself", [Stream, Stream + "\n    IOahuState<Loop> Loop { get; }", Types, Types + "\n\npublic sealed record Loop(int Value, Loop Next);"], ["OAHU035 Loop"] },
        { "two records that hold each other", [Stream, Stream + "\n    IOahuState<Ping> Ping { get; }", Types, Types + "\n\npublic sealed record Ping(Pong Pong);\n\npublic sealed record Pong(Ping Ping);"], ["OAHU035 Ping"] },
        { "a record that holds a record that holds itself", [Stream, Stream + "\n    IOahuState<Outer> Outer { get; }", Types, Types + "\n\npublic sealed record Outer(Loop Loop);\n\npublic sealed record Loop(int Value, Loop Next);"], ["OAHU035 Loop"] },
        { "a union whose cases hold a record that holds itself", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice\n{\n    public sealed record Looped(Loop Loop) : Choice;\n}\n\npublic sealed record Loop(int Value, Loop Next);"], ["OAHU035 Loop"] },
        { "a union whose case that ends it holds a record that holds itself", [Stream, Stream + "\n    IOahuState<Value> Value { get; }", Types, Types + "\n\npublic abstract record Value\n{\n    public sealed record End(Broken Data) : Value;\n    public sealed record Chain(Value Next) : Value;\n}\n\npublic sealed record Broken(int N, Broken Next);"], ["OAHU035 Broken"] },
        { "a union blocked only by another union, with a way back through a union that can be built", [Stream, Stream + "\n    IOahuState<Dependent> Dependent { get; }", Types, Types + "\n\npublic abstract record Dependent\n{\n    public sealed record Only(Terminating Branch, Blocked Required) : Dependent;\n}\n\npublic abstract record Terminating\n{\n    public sealed record End : Terminating;\n    public sealed record Back(Dependent Value) : Terminating;\n}\n\npublic abstract record Blocked\n{\n    public sealed record Loop(Blocked Next) : Blocked;\n}"], ["OAHU034 Blocked"] },
        { "the same union, with the union that blocked it fixed", [Stream, Stream + "\n    IOahuState<Dependent> Dependent { get; }", Types, Types + "\n\npublic abstract record Dependent\n{\n    public sealed record Only(Terminating Branch, Blocked Required) : Dependent;\n}\n\npublic abstract record Terminating\n{\n    public sealed record End : Terminating;\n    public sealed record Back(Dependent Value) : Terminating;\n}\n\npublic abstract record Blocked\n{\n    public sealed record Loop(Blocked? Next) : Blocked;\n}"], [] },
        { "a union whose case that would end it holds a record that needs the union again", [Stream, Stream + "\n    IOahuState<Value> Value { get; }", Types, Types + "\n\npublic abstract record Value\n{\n    public sealed record End(Holder Data) : Value;\n    public sealed record Chain(Value Next) : Value;\n}\n\npublic sealed record Holder(int N, Value Back);"], ["OAHU034 Value"] },
        { "a list of a record with no fields", ["IOahuState<OahuList<Empty?>> Marks { get; }", "IOahuState<OahuList<Empty>> Marks { get; }"], ["OAHU036 Marks"] },
        { "a list of a record whose fields are no bytes", [Stream, Stream + "\n    IOahuState<OahuList<Pair>> Pairs { get; }", Types, Types + "\n\npublic sealed record Pair(Empty First, Empty Second);"], ["OAHU036 Pairs"] },
        { "a list of lists of a record with no fields", ["IOahuState<OahuList<Empty?>> Marks { get; }", "IOahuState<OahuList<OahuList<Empty>>> Marks { get; }"], ["OAHU036 Marks"] },
        { "a field that is a list of a record with no fields", ["public sealed record Tagged(Empty Mark, int Count);", "public sealed record Tagged(Empty Mark, int Count, OahuList<Empty> Marks);"], ["OAHU036 Marks"] },
        { "a method that takes a list of a record with no fields", [Stream, Stream + "\n    void Mark(OahuList<Empty> marks);"], ["OAHU036 marks"] },
        { "a nullable row", ["IOahuKeyedList<TaskRow> Tasks { get; }", "IOahuKeyedList<TaskRow?> Tasks { get; }"], ["OAHU009 Tasks"] },
        { "a nullable row with a field named Id", ["IOahuKeyedList<TaskRow> Tasks { get; }", "IOahuKeyedList<TaskRow?> Tasks { get; }", "public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string Key, string Text, bool Done, int Id) : IOahuKeyed;"], ["OAHU009 Tasks", "OAHU037 Id"] },
        { "a row with no Key parameter", ["public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string Text, bool Done) : IOahuKeyed\n{\n    public string Key => Text;\n}"], ["OAHU037 TaskRow"] },
        { "a row whose Key is nullable", ["public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string? Key, string Text, bool Done) : IOahuKeyed;"], ["OAHU037 Key"] },
        { "a row whose Key parameter accepts null", ["TaskRow(string Key", "TaskRow([System.Diagnostics.CodeAnalysis.AllowNull] string Key"], ["OAHU037 Key"] },
        { "a row whose Key property may return null", ["TaskRow(string Key", "TaskRow([property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key"], ["OAHU037 Key"] },
        { "a row whose Key property accepts null", ["TaskRow(string Key", "TaskRow([property: System.Diagnostics.CodeAnalysis.AllowNull] string Key"], ["OAHU037 Key"] },
        { "a union row whose case accepts a null Key", ["Header(string Key", "Header([System.Diagnostics.CodeAnalysis.AllowNull] string Key"], ["OAHU037 Key"] },
        { "a union row whose shared Key property may return null", ["BoardRow(string Key", "BoardRow([property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key"], ["OAHU037 Key"] },
        { "a union row whose own Key parameter accepts null", ["BoardRow(string Key", "BoardRow([System.Diagnostics.CodeAnalysis.AllowNull] string Key"], ["OAHU037 Key"] },
        { "a keyed case whose union's Key property may return null", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice([property: System.Diagnostics.CodeAnalysis.MaybeNull] string Key)\n{\n    public sealed record One(string Key) : Choice(Key), IOahuKeyed;\n}"], ["OAHU037 Key"] },
        { "a keyed case whose union's Key parameter accepts null", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice([System.Diagnostics.CodeAnalysis.AllowNull] string Key)\n{\n    public sealed record One(string Key) : Choice(Key), IOahuKeyed;\n}"], ["OAHU037 Key"] },
        { "a union whose Key parameter accepts null, with no keyed case", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice([System.Diagnostics.CodeAnalysis.AllowNull] string Key)\n{\n    public sealed record One(string Key) : Choice(Key);\n}"], ["OAHU038 Key"] },
        { "a keyed case with no positional Key whose union's Key parameter accepts null", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice([System.Diagnostics.CodeAnalysis.AllowNull] string Key)\n{\n    public sealed record One(string Name) : Choice(Name), IOahuKeyed;\n}"], ["OAHU027 One", "OAHU037 One", "OAHU038 Key"] },
        { "a record that is no union, with a nested keyed record that derives from it, whose Key parameter accepts null", [Stream, Stream + "\n    IOahuState<Plain> Plain { get; }", Types, Types + "\n\npublic record Plain([System.Diagnostics.CodeAnalysis.AllowNull] string Key)\n{\n    public sealed record Sub(string Key) : Plain(Key), IOahuKeyed;\n}"], ["OAHU027 Plain", "OAHU038 Key"] },
        { "a plain record whose required Key parameter accepts null", [Stream, Stream + "\n    IOahuState<Plain> Plain { get; }", Types, Types + "\n\npublic sealed record Plain([System.Diagnostics.CodeAnalysis.AllowNull] string Key, int N);"], ["OAHU038 Key"] },
        { "a row whose Key is an int", ["public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(int Key, string Text, bool Done) : IOahuKeyed\n{\n    string IOahuKeyed.Key => Text;\n}"], ["OAHU037 Key"] },
        { "a row that implements its key otherwise", ["public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed\n{\n    string IOahuKeyed.Key => Text;\n}"], ["OAHU037 Key"] },
        { "a union row whose case implements its key otherwise", ["public sealed record Card(string Key, string Text) : BoardRow(Key);", "public sealed record Card(string Key, string Text) : BoardRow(Key), IOahuKeyed\n    {\n        string IOahuKeyed.Key => Text;\n    }"], ["OAHU037 Key"] },
        { "a union row whose case implements its key again", ["public sealed record Card(string Key, string Text) : BoardRow(Key);", "public sealed record Card(string Key, string Text) : BoardRow(Key), IOahuKeyed\n    {\n        public new string Key => Text;\n    }"], ["OAHU025 Key", "OAHU037 Key"] },
        { "a union row that implements its key otherwise for its cases", ["public abstract record BoardRow(string Key) : IOahuKeyed\n{", "public abstract record BoardRow(string Key) : IOahuKeyed\n{\n    string IOahuKeyed.Key => Key + \"!\";\n"], ["OAHU037 Key"] },
        { "a union row whose two cases each implement their key otherwise", ["public sealed record Header(string Key, string Title) : BoardRow(Key);", "public sealed record Header(string Key, string Title) : BoardRow(Key), IOahuKeyed\n    {\n        string IOahuKeyed.Key => Title;\n    }", "public sealed record Card(string Key, string Text) : BoardRow(Key);", "public sealed record Card(string Key, string Text) : BoardRow(Key), IOahuKeyed\n    {\n        string IOahuKeyed.Key => Text;\n    }"], ["OAHU037 Key", "OAHU037 Key"] },
        { "a union row with no Key parameter", ["public abstract record BoardRow(string Key) : IOahuKeyed\n{\n    public sealed record Header(string Key, string Title) : BoardRow(Key);\n\n    public sealed record Card(string Key, string Text) : BoardRow(Key);\n}", "public abstract record BoardRow : IOahuKeyed\n{\n    public string Key => Name;\n\n    public abstract string Name { get; }\n\n    public sealed record Card(string Text) : BoardRow\n    {\n        public override string Name => Text;\n    }\n}"], ["OAHU037 BoardRow"] },
        { "a row with a field named ID", ["public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string Key, string Text, bool Done, int ID) : IOahuKeyed;"], ["OAHU037 ID"] },
        { "a union row whose case has a field named i_d", ["public sealed record Card(string Key, string Text) : BoardRow(Key);", "public sealed record Card(string Key, string Text, int i_d) : BoardRow(Key);"], ["OAHU037 i_d"] },
        { "a union row with a field named Id", ["public abstract record BoardRow(string Key) : IOahuKeyed\n{\n    public sealed record Header(string Key, string Title) : BoardRow(Key);\n\n    public sealed record Card(string Key, string Text) : BoardRow(Key);\n}", "public abstract record BoardRow(string Key, int Id) : IOahuKeyed\n{\n    public sealed record Header(string Key, int Id, string Title) : BoardRow(Key, Id);\n\n    public sealed record Card(string Key, int Id, string Text) : BoardRow(Key, Id);\n}"], ["OAHU037 Id"] },
        { "a row that two keyed lists use", ["IOahuKeyedList<TaskRow> Tasks { get; }", "IOahuKeyedList<TaskRow> Tasks { get; }\n    IOahuKeyedList<TaskRow> Done { get; }", "public sealed record TaskRow(string Key, string Text, bool Done) : IOahuKeyed;", "public sealed record TaskRow(string Key, string Text, bool Done, int Id) : IOahuKeyed;"], ["OAHU037 Id"] },
        { "a row with a field named Id that no keyed list uses", [Stream, Stream + "\n    IOahuState<Entry> Entry { get; }", Types, Types + "\n\npublic sealed record Entry(string Key, int Id) : IOahuKeyed;"], ["OAHU037 Id"] },
        { "a row in a field that implements its key otherwise", [Stream, Stream + "\n    IOahuState<Holder> Holder { get; }", Types, Types + "\n\npublic sealed record Holder(Entry Entry);\n\npublic sealed record Entry(string Key, string Text) : IOahuKeyed\n{\n    string IOahuKeyed.Key => Text;\n}"], ["OAHU037 Key"] },
        { "a union row with no Key parameter that a method takes", [Stream, Stream + "\n    void Pick(Choice choice);", Types, Types + "\n\npublic abstract record Choice : IOahuKeyed\n{\n    public string Key => \"k\";\n\n    public sealed record One(int N) : Choice;\n}"], ["OAHU037 Choice"] },
        { "a keyed case of a union that is not keyed, with a field named Id and its key implemented otherwise", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice\n{\n    public sealed record One(string Key, int Id) : Choice, IOahuKeyed\n    {\n        string IOahuKeyed.Key => \"x\";\n    }\n\n    public sealed record Two(int N) : Choice;\n}"], ["OAHU037 Id", "OAHU037 Key"] },
        { "a keyed case of a union that is not keyed, whose Key is its union's, which is allowed", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice(string Key)\n{\n    public sealed record One(string Key) : Choice(Key), IOahuKeyed;\n\n    public sealed record Two(string Key, int N) : Choice(Key);\n}"], [] },
        { "a keyed case of a union that is not keyed, whose Key is its union's computed property", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice\n{\n    public string Key => \"k\";\n\n    public sealed record One(string Key) : Choice, IOahuKeyed;\n}"], ["OAHU027 Key", "OAHU037 Key"] },
        { "a union row with an abstract Key and no Key parameter", ["public abstract record BoardRow(string Key) : IOahuKeyed\n{\n    public sealed record Header(string Key, string Title) : BoardRow(Key);\n\n    public sealed record Card(string Key, string Text) : BoardRow(Key);\n}", "public abstract record BoardRow : IOahuKeyed\n{\n    public abstract string Key { get; init; }\n\n    public sealed record Header(string Key, string Title) : BoardRow;\n\n    public sealed record Card(string Key, string Text) : BoardRow;\n}"], ["OAHU002 Key", "OAHU037 BoardRow"] },
        { "a union row with no Key parameter, whose case implements the key its own way", ["public abstract record BoardRow(string Key) : IOahuKeyed\n{\n    public sealed record Header(string Key, string Title) : BoardRow(Key);\n\n    public sealed record Card(string Key, string Text) : BoardRow(Key);\n}", "public abstract record BoardRow : IOahuKeyed\n{\n    public string Key => \"k\";\n\n    public sealed record Card(string Text) : BoardRow, IOahuKeyed\n    {\n        string IOahuKeyed.Key => Text;\n    }\n}"], ["OAHU037 BoardRow"] },
        { "a keyed case of a union that is not keyed, with no Key parameter", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice\n{\n    public sealed record One(int N) : Choice, IOahuKeyed\n    {\n        public string Key => \"x\";\n    }\n}"], ["OAHU037 One"] },
        { "a row that no keyed list uses and may be null there, which keeps the rules", [Stream, Stream + "\n    IOahuState<Entry?> Entry { get; }", Types, Types + "\n\npublic sealed record Entry(string Key, int Count) : IOahuKeyed;"], [] },
        { "a contract declared without nullable annotations", ["[OahuContract]", "#nullable disable\n[OahuContract]", "\npublic abstract record Tree", "#nullable restore\n\npublic abstract record Tree"], ["OAHU038 IScreen"] },
        { "a record declared without nullable annotations", ["public sealed record TaskRow(", "#nullable disable\npublic sealed record TaskRow(", "\npublic abstract record BoardRow", "#nullable restore\n\npublic abstract record BoardRow"], ["OAHU038 TaskRow"] },
        { "a record of values only declared without nullable annotations", ["public sealed record Tagged(Empty Mark, int Count);", "#nullable disable\npublic sealed record Tagged(Empty Mark, int Count);\n#nullable restore"], ["OAHU038 Tagged"] },
        { "a record whose list holds a reference type, declared without nullable annotations", [Stream, Stream + "\n    IOahuState<Names> Names { get; }", Types, Types + "\n\n#nullable disable\npublic sealed record Names(OahuList<string> All);\n#nullable restore"], ["OAHU038 Names"] },
        { "a record that holds itself, declared without nullable annotations", [Stream, Stream + "\n    IOahuState<Chain> Chain { get; }", Types, Types + "\n\n#nullable disable\npublic sealed record Chain(string Name, Chain Next);\n#nullable restore"], ["OAHU038 Chain"] },
        { "a union whose case holds it, declared without nullable annotations", [Stream, Stream + "\n    IOahuState<Loop> Loop { get; }", Types, Types + "\n\n#nullable disable\npublic abstract record Loop\n{\n    public sealed record Again(Loop Next) : Loop;\n}\n#nullable restore"], ["OAHU038 Again"] },
        { "a list of a record that is no bytes, declared without nullable annotations", [Stream, Stream + "\n    IOahuState<Marked> Marked { get; }", Types, Types + "\n\n#nullable disable\npublic sealed record Marked(OahuList<Empty> All);\n#nullable restore"], ["OAHU038 Marked"] },
        { "two keyed cases of a union that is not keyed, inheriting one Key", [Stream, Stream + "\n    IOahuState<Choice> Choice { get; }", Types, Types + "\n\npublic abstract record Choice\n{\n    public string Key => \"c\";\n\n    public sealed record A(string Key) : Choice, IOahuKeyed;\n\n    public sealed record B(string Key) : Choice, IOahuKeyed;\n}"], ["OAHU027 Key", "OAHU027 Key", "OAHU037 Key"] },
        { "a record of no reference type declared without nullable annotations", [Stream, Stream + "\n    IOahuState<Point> Point { get; }", Types, Types + "\n\n#nullable disable\npublic readonly record struct Point(int X, int Y);\n#nullable restore"], [] },
    };

    // Where a case adds a stream, and where it adds types.
    private const string Stream = "IOahuKeyedList<BoardRow> Board { get; }";
    private const string Types = "    public sealed record Card(string Key, string Text) : BoardRow(Key);\n}";

    // Each broken contract, by what it breaks, for the tests that read it another way.
    internal static IEnumerable<(string What, string Source)> BrokenSources =>
        Broken.Select(row => (row.Data.Item1, Edited(row.Data.Item1, row.Data.Item2)));

    private static string Edited(string what, string[] edits)
    {
        var source = Valid;
        for (var i = 0; i < edits.Length; i += 2)
        {
            Assert.True(source.Contains(edits[i], StringComparison.Ordinal), $"{what}: '{edits[i]}' is not in the contract.");
            source = source.Replace(edits[i], edits[i + 1], StringComparison.Ordinal);
        }

        return source;
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Each_rule_the_values_break_is_one_diagnostic_on_what_breaks_it(string what, string[] edits, string[] expected)
    {
        var diagnostics = await ValueDeclarationTests.Diagnostics(Edited(what, edits));

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
    }

    // A keyed list's row is a row. The keyed list's own constraint says so to the compiler, so source that breaks this
    // does not compile, and the compiler's error is on the constraint. The model is read from such source too, by an
    // editor's analysis and by a generator, and gives no model of a keyed list whose rows have no key.
    [Theory]
    [InlineData("string", "is string, which is not a row")]
    [InlineData("string?", "is string, which is not a row")]
    [InlineData("int", "is int, which is not a row")]
    [InlineData("int?", "is int, which is not a row")]
    [InlineData("System.DateTimeOffset", "is System.DateTimeOffset, which is not a row")]
    [InlineData("Level", "is Level, which is not a row")]
    [InlineData("Plain", "is Plain, which is not a row")]
    [InlineData("Plain?", "is Plain, which is not a row")]
    [InlineData("Pet", "is Pet, which is not a row")]
    [InlineData("OahuList<Plain>", "is AdamE.Oahu.OahuList<Plain>, which is not a row")]
    [InlineData("OahuList<Row>", "is AdamE.Oahu.OahuList<Row>, which is not a row")]
    [InlineData("Row", null)]
    [InlineData("Row?", "")]
    [InlineData("Cell", null)]
    [InlineData("Cell?", "")]
    [InlineData("Line", null)]
    public async Task A_keyed_list_takes_nothing_but_a_row(string row, string? expected)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText($$"""
                using AdamE.Oahu;

                [OahuContract]
                public interface IBoard
                {
                    IOahuKeyedList<{{row}}> Rows { get; }
                }

                public enum Level { Low, High }

                public sealed record Plain(int N);

                public abstract record Pet
                {
                    public sealed record Cat(int Lives) : Pet;
                }

                public sealed record Row(string Key, int N) : IOahuKeyed;

                public readonly record struct Cell(string Key, int N) : IOahuKeyed;

                public abstract record Line(string Key) : IOahuKeyed
                {
                    public sealed record Solid(string Key, int Width) : Line(Key);
                }
                """, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        // What the compiler says of it is only that the constraint is broken: CS0311 and CS0315 of a type that is not
        // keyed, and CS0313 of a nullable struct.
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Id).ToArray();
        Assert.All(errors, error => Assert.Contains(error, new[] { "CS0311", "CS0313", "CS0315" }));
        Assert.Equal(expected is null || row is "Row?", errors.Length == 0);

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IBoard")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        if (expected is null)
        {
            Assert.NotNull(model);
            Assert.Empty(problems);
            Assert.Empty(diagnostics);
            return;
        }

        // A nullable row is the stream's shape, whether or not it is a row; what is not a row is no row as well.
        Assert.Null(model);
        string[] rules =
        [
            .. row.EndsWith('?') ? [$"{ContractRules.StreamShape} Rows"] : Array.Empty<string>(),
            .. expected is "" ? Array.Empty<string>() : [$"{ContractRules.Rows} Rows"],
        ];
        Assert.Equal(rules, problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name}"));
        if (expected is not "")
            Assert.Contains($"Keyed list Rows's row {expected}", problems[^1].Message, StringComparison.Ordinal);
        Assert.Equal(
            rules.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
    }

    // A keyed union with no positional Key is refused for that, once. Its cases' positional Key cannot override an
    // abstract Key without an init accessor, so the source does not compile, but an editor reads it as it is typed, and
    // nothing else is reported of the cases' Key.
    [Fact]
    public async Task A_union_row_with_no_Key_parameter_is_refused_once_while_its_cases_do_not_compile()
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText("""
                using AdamE.Oahu;

                [OahuContract]
                public interface IBoard
                {
                    IOahuKeyedList<BoardRow> Board { get; }
                }

                public abstract record BoardRow : IOahuKeyed
                {
                    public abstract string Key { get; }

                    public sealed record Card(string Key, string Text) : BoardRow;

                    public sealed record Header(string Key) : BoardRow;
                }
                """, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Equal(
            ["CS0546", "CS0546"],
            compilation.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Id));

        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [$"{ContractRules.Rows} BoardRow"],
            diagnostics.Select(diagnostic =>
                $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}"));
    }

    // What is not a value at all is a problem already, of the rule that says so, and is not also reported as no row. A
    // nullable one is the stream's shape as well, as any nullable row is.
    [Theory]
    [InlineData("object", "OAHU019")]
    [InlineData("IOahuKeyed", "OAHU019")]
    [InlineData("Row[]", "OAHU019")]
    [InlineData("OahuUnit", "OAHU021")]
    [InlineData("object?", "OAHU019")]
    [InlineData("Row[]?", "OAHU019")]
    [InlineData("OahuUnit?", "OAHU021")]
    public void A_keyed_list_of_what_is_no_value_is_one_problem(string row, string rule)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText($$"""
                using AdamE.Oahu;

                [OahuContract]
                public interface IBoard
                {
                    IOahuKeyedList<{{row}}> Rows { get; }
                }

                public sealed record Row(string Key, int N) : IOahuKeyed;
                """, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IBoard")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal(
            [.. row.EndsWith('?') ? [$"{ContractRules.StreamShape} Rows"] : Array.Empty<string>(), $"{rule} Rows"],
            problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name}"));
    }

    [Fact]
    public void A_row_that_two_keyed_lists_use_is_one_problem_of_the_model()
    {
        var source = Valid
            .Replace("IOahuKeyedList<TaskRow> Tasks { get; }", "IOahuKeyedList<TaskRow> Tasks { get; }\n    IOahuKeyedList<TaskRow> Done { get; }", StringComparison.Ordinal)
            .Replace("TaskRow(string Key, string Text, bool Done)", "TaskRow(string Key, string Text, bool Done, int Id)", StringComparison.Ordinal);
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("Values.IScreen")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal(ContractRules.Rows, Assert.Single(problems).Rule);
    }

    // Cases that inherit their union's implementation of IOahuKeyed.Key share it, and the model has one problem for it,
    // whether the union is in source or in a compiled assembly. Two cases with their own each have one.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void An_implementation_of_the_key_is_one_problem_however_many_cases_share_it(bool compiled, int implementations)
    {
        var rows = implementations == 1
            ? """
                public abstract record Row(string Key) : IOahuKeyed
                {
                    string IOahuKeyed.Key => Key + "!";

                    public sealed record A(string Key, int N) : Row(Key);
                    public sealed record B(string Key, int M) : Row(Key);
                }
                """
            : """
                public abstract record Row(string Key) : IOahuKeyed
                {
                    public sealed record A(string Key, int N) : Row(Key), IOahuKeyed
                    {
                        string IOahuKeyed.Key => Key + "!";
                    }

                    public sealed record B(string Key, int M) : Row(Key), IOahuKeyed
                    {
                        string IOahuKeyed.Key => Key + "?";
                    }
                }
                """;
        var source = "using AdamE.Oahu;\n\n[OahuContract]\npublic interface IBoard\n{\n    IOahuKeyedList<Row> Rows { get; }\n}\n\n" + rows;
        var compilation = compiled
            ? ContractModelTests.OverCompiledTypes(source, parse: ValueDeclarationTests.Parse)
            : CSharpCompilation.Create(
                "Contracts",
                [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
                ValueDeclarationTests.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IBoard")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal(implementations, problems.Count(problem => problem.Rule == ContractRules.Rows));
        Assert.Equal(implementations, problems.Length);
    }

    // Keyed cases of a union that is not keyed are rows one by one, and when they inherit one implementation of
    // IOahuKeyed.Key from the union, the model has one problem for it, where it is declared, as for a keyed union's cases.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_implementation_of_the_key_that_keyed_cases_inherit_is_one_problem(bool compiled)
    {
        const string source = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IBoard
            {
                IOahuState<Choice> Choice { get; }
            }

            public abstract record Choice
            {
                public string Key => "c";

                public sealed record A(string Key) : Choice, IOahuKeyed;

                public sealed record B(string Key) : Choice, IOahuKeyed;
            }
            """;
        var compilation = compiled
            ? ContractModelTests.OverCompiledTypes(source, parse: ValueDeclarationTests.Parse)
            : CSharpCompilation.Create(
                "Contracts",
                [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
                ValueDeclarationTests.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IBoard")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal("Key", Assert.Single(problems, problem => problem.Rule == ContractRules.Rows).Symbol.Name);
    }

    [Theory]
    [InlineData("public sealed record Value(string Name);", "OAHU038")]
    [InlineData("public sealed record Value(string Name, Value Next);", "OAHU038")]
    [InlineData("public readonly record struct Value(int X, int Y);", null)]
    public async Task A_record_of_a_referenced_assembly_without_nullable_annotations_is_reported_on_the_stream_that_uses_it(
        string declaration, string? expected)
    {
        var values = CSharpCompilation.Create(
            "Values",
            [CSharpSyntaxTree.ParseText("""
                namespace Referenced;

                DECLARATION
                """.Replace("DECLARATION", declaration, StringComparison.Ordinal), ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        using var stream = new MemoryStream();
        Assert.True(values.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);

        var diagnostics = await ValueDeclarationTests.Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Value> Value { get; }
            }
            """, MetadataReference.CreateFromImage(stream.ToArray()));

        if (expected is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expected, diagnostic.Id);
        Assert.StartsWith(
            "Referenced.Value, in Values: Value was declared without nullable reference types: the type of Name has no " +
            "nullable annotation. Enable them where Value is declared, in the project that builds Values,",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
        Assert.Equal(
            "Value",
            diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
    }

    // A long chain of records that leads to a record that holds itself has one cycle, and the way back is looked for
    // from that record alone. A search from each record before it went over the rest of the chain, so the work grew
    // with the square of the chain's length: 3,000 records took many times what the same chain does when it ends. Now
    // the chain is walked once, on a small stack, and reading it allocates about as much as reading the chain that ends.
    [Fact]
    public void A_long_chain_that_leads_to_a_cycle_is_walked_once()
    {
        const int Length = 3_000;
        var (looped, loopedBytes) = Read($"int End, T{Length} Again");
        var (ended, endedBytes) = Read($"int End, T{Length}? Again");

        // The chain before the cycle is too deep however the cycle is fixed, so both chains are refused for their depth.
        Assert.Equal(
            [$"{ContractRules.Cycles} T{Length}", $"{ContractRules.MinimumWireDepth} Top"],
            looped.Select(problem => $"{problem.Rule} {problem.Symbol.Name}").Order(StringComparer.Ordinal));
        Assert.Equal(ContractRules.MinimumWireDepth, Assert.Single(ended).Rule);
        Assert.True(loopedBytes < 3 * endedBytes, $"The chain that loops allocated {loopedBytes} bytes, and the one that ends {endedBytes}.");

        static (ImmutableArray<ModelProblem> Problems, long Allocated) Read(string end)
        {
            var source = new System.Text.StringBuilder(
                "using AdamE.Oahu;\n[OahuContract]\npublic interface IDeep { IOahuState<T0> Top { get; } }\n");
            for (var i = 0; i < Length; i++)
                source.Append(System.Globalization.CultureInfo.InvariantCulture, $"public sealed record T{i}(T{i + 1} Next);\n");
            source.Append(System.Globalization.CultureInfo.InvariantCulture, $"public sealed record T{Length}({end});\n");
            var compilation = CSharpCompilation.Create(
                "Contracts",
                [CSharpSyntaxTree.ParseText(source.ToString(), ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
                ValueDeclarationTests.References,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var contract = compilation.GetTypeByMetadataName("IDeep")!;
            var values = ContractValues.Create(compilation)!;

            return ContractModelTests.OnASmallStack(() =>
            {
                // The first reading binds the compilation's symbols, which is the same work for both chains.
                ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
                var before = GC.GetAllocatedBytesForCurrentThread();
                var (_, problems) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
                return (problems, GC.GetAllocatedBytesForCurrentThread() - before);
            });
        }
    }

    // The records of a ring hold each other, which is one cause, so the ring is one problem, at the record whose name
    // comes first, with the way back from it: every step while there are at most 16, and otherwise the first 8, the
    // number of the rest and the last. A way back from each record of a ring of 3,000 took 3,000 searches and a message
    // of 3,000 steps for each, some 3 GiB; now the ring is searched once, and reading it allocates about as much as
    // reading the same records with no cycle.
    [Fact]
    public void A_ring_of_records_is_one_problem_whatever_its_size()
    {
        const int Length = 3_000;
        var (ring, ringBytes) = ReadRing(Length, nullableBack: false);
        var (chain, chainBytes) = ReadRing(Length, nullableBack: true);

        var problem = Assert.Single(ring);
        Assert.Equal($"{ContractRules.Cycles} T0", $"{problem.Rule} {problem.Symbol.Name}");
        Assert.Equal(
            "Record T0 holds itself through record fields alone: T0.Next holds T1, T1.Next holds T2, T2.Next holds T3, " +
            "T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, T6.Next holds T7, T7.Next holds T8, then 2991 fields " +
            "more, then T2999.Next holds T0. No value of it could ever be built. Make a field on the way nullable or a " +
            "list, or hold a union with a case that ends it.",
            problem.Message);
        Assert.Equal(ContractRules.MinimumWireDepth, Assert.Single(chain).Rule);
        Assert.True(ringBytes < 3 * chainBytes, $"The ring allocated {ringBytes} bytes, and the same records with no cycle {chainBytes}.");
    }

    // A way back of 16 steps is given whole, and one of 17 shortened.
    [Theory]
    [InlineData(16, "T0.Next holds T1, T1.Next holds T2, T2.Next holds T3, T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, " +
        "T6.Next holds T7, T7.Next holds T8, T8.Next holds T9, T9.Next holds T10, T10.Next holds T11, T11.Next holds T12, " +
        "T12.Next holds T13, T13.Next holds T14, T14.Next holds T15, T15.Next holds T0")]
    [InlineData(17, "T0.Next holds T1, T1.Next holds T2, T2.Next holds T3, T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, " +
        "T6.Next holds T7, T7.Next holds T8, then 8 fields more, then T16.Next holds T0")]
    public void A_ring_s_way_back_is_given_whole_while_it_is_short(int length, string way)
    {
        var problem = Assert.Single(ReadRing(length, nullableBack: false).Problems);
        Assert.Equal($"Record T0 holds itself through record fields alone: {way}. No value of it could ever be built. Make a " +
            "field on the way nullable or a list, or hold a union with a case that ends it.", problem.Message);
    }

    // Records that hold each other through more than one way back are one problem, at the record whose name comes first,
    // wherever the contract reaches them, with its shortest way back, and the number of the records the way does not go
    // through.
    [Theory]
    [InlineData("A", "public sealed record A(B B, C C);\npublic sealed record B(A A);\npublic sealed record C(A A);",
        "Record A holds itself through record fields alone: A.B holds B, B.A holds A. No value of it could ever be built. " +
        "It and 1 more record not on this way hold each other through record fields alone: once this way is fixed, a way " +
        "back left among them is reported. Make a field on the way nullable or a list, or hold a union with a case that ends it.")]
    [InlineData("A", "public sealed record A(B B, C C, D D);\npublic sealed record B(A A);\npublic sealed record C(A A);\npublic sealed record D(A A);",
        "Record A holds itself through record fields alone: A.B holds B, B.A holds A. No value of it could ever be built. " +
        "It and 2 more records not on this way hold each other through record fields alone: once this way is fixed, a way " +
        "back left among them is reported. Make a field on the way nullable or a list, or hold a union with a case that ends it.")]
    [InlineData("A", "public sealed record A(B B);\npublic sealed record B(C C, D D);\npublic sealed record C(A A);\npublic sealed record D(B B);",
        "Record A holds itself through record fields alone: A.B holds B, B.C holds C, C.A holds A. No value of it could " +
        "ever be built. It and 1 more record not on this way hold each other through record fields alone: once this way " +
        "is fixed, a way back left among them is reported. Make a field on the way nullable or a list, or hold a union " +
        "with a case that ends it.")]
    [InlineData("F", "public sealed record C(D D);\npublic sealed record D(E E);\npublic sealed record E(C C, F F);\npublic sealed record F(E E);",
        "Record C holds itself through record fields alone: C.D holds D, D.E holds E, E.C holds C. No value of it could " +
        "ever be built. It and 1 more record not on this way hold each other through record fields alone: once this way " +
        "is fixed, a way back left among them is reported. Make a field on the way nullable or a list, or hold a union " +
        "with a case that ends it.")]
    public async Task Records_that_hold_each_other_more_than_one_way_are_one_problem(string top, string types, string message)
    {
        var diagnostics = await ValueDeclarationTests.Diagnostics(
            $"using AdamE.Oahu;\n[OahuContract]\npublic interface IScreen {{ IOahuState<{top}> Value {{ get; }} }}\n{types}");

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU035", diagnostic.Id);
        Assert.Equal(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    // Records the message names that share a name are each named in full, with their namespaces and the types they are
    // nested in, so that the message says which field to change. A record that shares its name with none stays named by
    // its name alone, and names that differ only in letter case are not shared. The contract is refused as well for
    // using two types of one name, which is another problem.
    [Theory]
    [InlineData("A.Node", "namespace A { public sealed record Node(B.Node Next); }\nnamespace B { public sealed record Node(A.Node Next); }",
        "Record A.Node holds itself through record fields alone: A.Node.Next holds B.Node, B.Node.Next holds A.Node. No " +
        "value of it could ever be built. Make a field on the way nullable or a list, or hold a union with a case that ends it.")]
    [InlineData("Shapes.Outer1.Node", "namespace Shapes\n{\n    public static class Outer1 { public sealed record Node(Outer2.Node Next); }\n" +
        "    public static class Outer2 { public sealed record Node(Outer1.Node Back); }\n}",
        "Record Shapes.Outer1.Node holds itself through record fields alone: Shapes.Outer1.Node.Next holds Shapes.Outer2.Node, " +
        "Shapes.Outer2.Node.Back holds Shapes.Outer1.Node. No value of it could ever be built. Make a field on the way " +
        "nullable or a list, or hold a union with a case that ends it.")]
    [InlineData("A.First", "namespace A { public sealed record First(Node Next); public sealed record Node(B.Node Next); }\n" +
        "namespace B { public sealed record Node(A.First Back); }",
        "Record First holds itself through record fields alone: First.Next holds A.Node, A.Node.Next holds B.Node, " +
        "B.Node.Back holds First. No value of it could ever be built. Make a field on the way nullable or a list, or hold " +
        "a union with a case that ends it.")]
    [InlineData("A.NodeId", "namespace A { public sealed record NodeId(B.NodeID Next); }\nnamespace B { public sealed record NodeID(A.NodeId Next); }",
        "Record NodeId holds itself through record fields alone: NodeId.Next holds NodeID, NodeID.Next holds NodeId. No " +
        "value of it could ever be built. Make a field on the way nullable or a list, or hold a union with a case that ends it.")]
    public async Task Records_of_one_name_on_a_way_back_are_named_in_full(string top, string types, string message)
    {
        var diagnostics = await ValueDeclarationTests.Diagnostics(
            $"using AdamE.Oahu;\n[OahuContract]\npublic interface IScreen {{ IOahuState<{top}> Value {{ get; }} }}\n{types}");

        Assert.Equal(["OAHU022", "OAHU035"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(message, Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
    }

    // A way back that is shortened names the records of its first 8 steps and of its last, and only those of them that
    // share a name are named in full. In a ring of 18 records, Ring.T0 to Ring.T17, one is replaced by Twin.T0: at 12 it
    // is in no step that is shown, so every name stays alone; at 8 the eighth step holds it; at 17 the last step is its own.
    [Theory]
    [InlineData(12, "Record T0 holds itself through record fields alone: T0.Next holds T1, T1.Next holds T2, T2.Next holds T3, " +
        "T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, T6.Next holds T7, T7.Next holds T8, then 9 fields more, then " +
        "T17.Next holds T0")]
    [InlineData(8, "Record Ring.T0 holds itself through record fields alone: Ring.T0.Next holds T1, T1.Next holds T2, " +
        "T2.Next holds T3, T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, T6.Next holds T7, T7.Next holds Twin.T0, " +
        "then 9 fields more, then T17.Next holds Ring.T0")]
    [InlineData(17, "Record Ring.T0 holds itself through record fields alone: Ring.T0.Next holds T1, T1.Next holds T2, " +
        "T2.Next holds T3, T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, T6.Next holds T7, T7.Next holds T8, then 9 " +
        "fields more, then Twin.T0.Next holds Ring.T0")]
    public void A_shortened_way_back_names_in_full_only_the_records_of_one_name_that_it_shows(int twin, string way)
    {
        const int Length = 18;
        var source = new System.Text.StringBuilder(
            "using AdamE.Oahu;\n[OahuContract]\npublic interface IRing { IOahuState<Ring.T0> Top { get; } }\n");
        for (var i = 0; i < Length; i++)
        {
            var next = (i + 1) % Length;
            source.Append(CultureInfo.InvariantCulture, $"namespace {(i == twin ? "Twin" : "Ring")} {{ public sealed record T{(i == twin ? 0 : i)}(");
            source.Append(CultureInfo.InvariantCulture, $"{(next == twin ? "Twin.T0" : $"Ring.T{next}")} Next); }}\n");
        }

        var problems = Measure(source.ToString(), "IRing").Problems;

        Assert.Equal([ContractRules.TypeNames, ContractRules.Cycles], problems.Select(problem => problem.Rule).Order(StringComparer.Ordinal));
        Assert.Equal($"{way}. No value of it could ever be built. Make a field on the way nullable or a list, or hold a union " +
            "with a case that ends it.", Assert.Single(problems, problem => problem.Rule == ContractRules.Cycles).Message);
    }

    // Two records of one full name hold each other: one the project declares, and one of an assembly it references by
    // an extern alias, built against the project's assembly. Two contracts reach the set from different ends, and each
    // reports it at the same record, so that it is one problem: the project's own, which comes first by its assembly.
    // The full name does not tell the two apart, so each is named with its assembly.
    [Fact]
    public async Task Two_records_of_one_full_name_on_one_cycle_are_one_problem_whichever_end_a_contract_reaches()
    {
        var project = Emitted("Contracts", "namespace Lib;\npublic sealed record R(int N);");
        var other = Emitted("Other", "extern alias contracts;\nnamespace Lib;\npublic sealed record R(contracts::Lib.R Back);",
            project.WithAliases(["contracts"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(other::Lib.R Other); }\n" +
            "[OahuContract] public interface IOne { IOahuState<global::Lib.R> Mine { get; } }\n" +
            "[OahuContract] public interface ITwo { IOahuState<other::Lib.R> Theirs { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(["OAHU022", "OAHU022", "OAHU035"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(
            [
                "Contract IOne uses the types Lib.R, in Contracts, and Lib.R, in Other, whose names are equal compared " +
                "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
                "Contract ITwo uses the types Lib.R, in Other, and Lib.R, in Contracts, whose names are equal compared " +
                "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU022").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
        var cycle = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035");
        Assert.Equal(new Microsoft.CodeAnalysis.Text.LinePosition(2, 37), cycle.Location.GetLineSpan().StartLinePosition);
        Assert.Equal(
            "Record R, in Contracts, holds itself through record fields alone: R.Other, in Contracts, holds R, in Other; " +
            "R.Back, in Other, holds R, in Contracts. No value of it could ever be built. Make a field on the way nullable " +
            "or a list, or hold a union with a case that ends it.",
            cycle.GetMessage(CultureInfo.InvariantCulture));
        OwnersApart(cycle.GetMessage(CultureInfo.InvariantCulture));
    }

    // Records of one simple name are named in full, and two of them that are still named alike, of one full name in two
    // assemblies, are each named with its assembly as well. The project's A.Node holds B.Node, which holds the A.Node
    // of an assembly referenced by an extern alias, which holds the project's A.Node.
    [Fact]
    public async Task Records_of_one_full_name_beside_one_of_another_are_named_with_their_assemblies()
    {
        var project = Emitted("Contracts", "namespace A;\npublic sealed record Node(int N);");
        var other = Emitted("Other", "extern alias contracts;\nnamespace A;\npublic sealed record Node(contracts::A.Node Next);",
            project.WithAliases(["contracts"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace A { public sealed record Node(B.Node Next); }\n" +
            "namespace B { public sealed record Node(other::A.Node Next); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<A.Node> Value { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(["OAHU022", "OAHU022", "OAHU035"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(
            [
                "Contract IScreen uses the types A.Node, in Contracts, and A.Node, in Other, whose names are equal compared " +
                "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
                "Contract IScreen uses the types A.Node, in Contracts, and B.Node, whose names are equal compared ignoring " +
                "letter case and underscores. Native code names a type by its name alone: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU022").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
        Assert.Equal(
            "Record A.Node, in Contracts, holds itself through record fields alone: A.Node.Next, in Contracts, holds B.Node; " +
            "B.Node.Next holds A.Node, in Other; A.Node.Next, in Other, holds A.Node, in Contracts. No value of it could " +
            "ever be built. Make a field on the way nullable or a list, or hold a union with a case that ends it.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
        OwnersApart(Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
    }

    // A record nested in a type and a record of a namespace, in two assemblies, have one full name in C#, as the compiler
    // displays it, though not in metadata: the project's A.Outer.Node, nested in the class A.Outer, holds the Node of the
    // namespace A.Outer of an assembly referenced by an extern alias, which holds the project's. Each is named with its
    // assembly.
    [Fact]
    public async Task A_nested_record_and_one_of_a_namespace_of_one_full_name_are_named_with_their_assemblies()
    {
        var project = Emitted("Contracts", "namespace A { public static class Outer { public sealed record Node(int N); } }");
        var other = Emitted("Other", "extern alias contracts;\nnamespace A.Outer { public sealed record Node(contracts::A.Outer.Node Next); }",
            project.WithAliases(["contracts"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\n" +
            "namespace A { public static class Outer { public sealed record Node(other::A.Outer.Node Next); } }\n" +
            "[OahuContract] public interface IScreen { IOahuState<A.Outer.Node> Value { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(["OAHU022", "OAHU035"], diagnostics.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        Assert.Equal(
            "Record Node, in Contracts, holds itself through record fields alone: Node.Next, in Contracts, holds Node, in " +
            "Other; Node.Next, in Other, holds Node, in Contracts. No value of it could ever be built. Make a field on the " +
            "way nullable or a list, or hold a union with a case that ends it.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
        OwnersApart(Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
    }

    // Two versions of one signed assembly, each referenced by an extern alias, declare Lib.R, and so does the project.
    // The project's R holds the first version's, which holds the project's Model.Y, which holds the second version's, which
    // holds the project's R. The versions' Rs are of assemblies of one name, so each is named with its assembly's
    // identity; the project's R with its assembly's name. Assemblies of one name that are not signed cannot both be
    // referenced: the compiler reports CS1704.
    [Fact]
    public async Task Records_of_one_full_name_of_two_versions_of_one_assembly_are_named_with_its_identities()
    {
        var project = Emitted("Contracts", "namespace Lib { public sealed record R(int N); }\nnamespace Model { public sealed record Y(int N); }");
        var one = Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(Model.Y Next); }",
            SigningKey, project);
        var two = Emitted("Lib", "extern alias contracts;\n[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\n" +
            "namespace Lib { public sealed record R(contracts::Lib.R Next); }", SigningKey, project.WithAliases(["contracts"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias one;\nextern alias two;\nusing AdamE.Oahu;\n" +
            "namespace Lib { public sealed record R(one::Lib.R Next); }\nnamespace Model { public sealed record Y(two::Lib.R Next); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<Lib.R> Value { get; } }",
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        Assert.Equal(
            "Record R, in Contracts, holds itself through record fields alone: R.Next, in Contracts, holds R, in Lib, " +
            "Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=1.0.0.0, " +
            "Culture=neutral, PublicKeyToken=65b97b136e6cba54, holds Y; Y.Next holds R, in Lib, Version=2.0.0.0, " +
            "Culture=neutral, PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=2.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54, holds R, in Contracts. No value of it could ever be built. Make a field on the " +
            "way nullable or a list, or hold a union with a case that ends it.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
        OwnersApart(Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
    }

    // An assembly's name can read as another's identity: a third assembly is named as the first version of Lib reads.
    // Its name has commas, so it is named in quotes, and its R reads as no other.
    [Fact]
    public async Task An_assembly_named_as_another_s_identity_is_named_in_quotes()
    {
        var project = Emitted("Contracts", "namespace App { public sealed record X(int N); public sealed record Y(int N); " +
            "public sealed record Z(int N); }");
        var one = Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(App.Y Next); }",
            SigningKey, project);
        var two = Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(App.Z Next); }",
            SigningKey, project);
        var three = Emitted("Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54",
            "namespace Lib { public sealed record R(App.X Next); }", project);

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias one;\nextern alias two;\nextern alias three;\nusing AdamE.Oahu;\n" +
            "namespace App { public sealed record X(one::Lib.R Next); public sealed record Y(two::Lib.R Next); " +
            "public sealed record Z(three::Lib.R Next); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<App.X> Value { get; } }",
            one.WithAliases(["one"]), two.WithAliases(["two"]), three.WithAliases(["three"]));

        var message = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture);
        Assert.Equal(
            "Record X holds itself through record fields alone: X.Next holds R, in Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54, holds Y; Y.Next holds R, in Lib, Version=2.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=2.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54, holds Z; Z.Next holds R, in \"Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54\"; R.Next, in \"Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54\", holds X. No value of it could ever be built. Make a field on the way nullable or a list, or " +
            "hold a union with a case that ends it.",
            message);
        OwnersApart(message);
    }

    // Each record of a shortest way back owns one step, so no two steps the message shows name their owners alike. The
    // steps are set apart by semicolons when a record is named with its assembly, and otherwise by commas; neither
    // counts inside a quoted name.
    private static void OwnersApart(string message)
    {
        // The way is after the first colon and before the first full stop that are not in a quoted name.
        var way = message[(Unquoted(message).IndexOf(": ", StringComparison.Ordinal) + 2)..];
        way = way[..Unquoted(way).IndexOf(". No value", StringComparison.Ordinal)];
        var masked = Unquoted(way);
        var separator = masked.Contains("; ", StringComparison.Ordinal) ? "; " : ", ";
        var steps = new List<string>();
        var start = 0;
        for (var at = masked.IndexOf(separator, StringComparison.Ordinal); at >= 0; at = masked.IndexOf(separator, start, StringComparison.Ordinal))
        {
            steps.Add(way[start..at]);
            start = at + separator.Length;
        }

        steps.Add(way[start..]);

        // A step's owner is before the first " holds " that is not in a quoted name; the last step shown after a
        // shortened way's elided fields starts with "then ".
        var owners = steps.Select(step => step.StartsWith("then ", StringComparison.Ordinal) ? step[5..] : step)
            .Where(step => Unquoted(step).Contains(" holds ", StringComparison.Ordinal))
            .Select(step => step[..Unquoted(step).IndexOf(" holds ", StringComparison.Ordinal)])
            .ToArray();
        Assert.True(owners.Length > 1, message);
        Assert.Equal(owners.Length, owners.Distinct(StringComparer.Ordinal).Count());

        // The message with each character of a quoted name, its quotes and backslashes included, as an x.
        static string Unquoted(string text)
        {
            var masked = text.ToCharArray();
            for (var i = 0; i < masked.Length; i++)
            {
                if (masked[i] != '"')
                    continue;

                masked[i] = 'x';
                for (i++; i < masked.Length && masked[i] != '"'; i++)
                {
                    if (masked[i] == '\\')
                        masked[i++] = 'x';
                    masked[i] = 'x';
                }

                masked[i] = 'x';
            }

            return new string(masked);
        }
    }

    // The check of the owners fails on a message whose steps name two owners alike, set apart by commas or semicolons,
    // and not on one whose only semicolon, colon, full stop or " holds " is quoted, or whose quoted name ends with a
    // backslash.
    [Fact]
    public void The_check_of_the_owners_fails_on_owners_named_alike()
    {
        const string End = ". No value of it could ever be built.";
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => OwnersApart($"Record R holds itself through record fields alone: R.Next holds S, R.Next holds R{End}"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            OwnersApart($"Record R, in A, holds itself through record fields alone: R.Next, in A, holds R, in B; R.Next, in A, holds R, in A{End}"));
        OwnersApart($"Record R, in A, holds itself through record fields alone: R.Next, in A, holds R, in \"B; R.Next, in A\"; " +
            $"R.Next, in \"B; R.Next, in A\", holds R, in A{End}");
        OwnersApart($"Record R, in \"A: B. No value\", holds itself through record fields alone: R.Next, in \"A holds B\", holds R, " +
            $"in \"A holds C\"; R.Next, in \"A holds C\", holds R, in \"A holds B\\\\\"{End}");
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            OwnersApart($"Record R, in A, holds itself through record fields alone: R.Next, in \"A holds B\", holds R, in \"A holds C\"; " +
                $"R.Next, in \"A holds B\", holds R, in A{End}"));
    }

    // An assembly whose name has a mark other than a dot, underscore or hyphen, as a comma, a semicolon or a quote, is
    // named in double quotes, with a backslash before each quote in it, so that its name reads as one name and not as
    // more of the message. A line break, tab, other control character or format character, such as a right-to-left
    // override or a tag space past U+FFFF, is escaped, so that the message stays one line and in its order. Every other
    // character is written as it is, quoted when the name is: a no-break space, a combining grapheme joiner, a private
    // use character or one past U+FFFF. A blank letter, as U+3164 HANGUL FILLER, is a letter, so a name with it is not
    // even quoted: names that differ only in characters that show nothing print alike, a limit the docs state. A name
    // cannot have a backslash, nor a lone surrogate: the compiler reports CS8203 for either.
    [Theory]
    [InlineData("Other; R.Missing holds R", "\"Other; R.Missing holds R\"")]
    [InlineData("Other\"B", "\"Other\\\"B\"")]
    [InlineData("Other,B", "\"Other,B\"")]
    [InlineData("Other\nLine", "\"Other\\nLine\"")]
    [InlineData("Other\r\t\u0001\u202EZ", "\"Other\\r\\t\\u0001\\u202EZ\"")]
    [InlineData("Other Lib\U000E0020", "\"Other Lib\\U000E0020\"")]
    [InlineData("Other\u00A0Lib", "\"Other\u00A0Lib\"")]
    [InlineData("Other\u034F\uE000Lib", "\"Other\u034F\uE000Lib\"")]
    [InlineData("Other \U0001F600", "\"Other \U0001F600\"")]
    [InlineData("Lib\u3164", "Lib\u3164")]
    public async Task An_assembly_whose_name_has_the_message_s_marks_is_named_in_quotes(string assembly, string named)
    {
        var project = Emitted("Contracts", "namespace Lib;\npublic sealed record R(int N);");
        var other = Emitted(assembly, "extern alias contracts;\nnamespace Lib;\npublic sealed record R(contracts::Lib.R Back);",
            project.WithAliases(["contracts"]));

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(other::Lib.R Other); }\n" +
            "[OahuContract] public interface IOne { IOahuState<global::Lib.R> Mine { get; } }",
            other.WithAliases(["other"]));

        var message = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture);
        Assert.Equal(
            $"Record R, in Contracts, holds itself through record fields alone: R.Other, in Contracts, holds R, in {named}; " +
            $"R.Back, in {named}, holds R, in Contracts. No value of it could ever be built. Make a field on the way nullable " +
            "or a list, or hold a union with a case that ends it.",
            message);
        OwnersApart(message);
    }


    // An identity's culture is quoted as its name is: two signed versions of Lib, the second of the culture x"y\z, hold
    // each other through records of the project, and the second's culture is quoted, with a backslash before its quote
    // and its backslash.
    [Fact]
    public async Task A_culture_with_a_quote_and_a_backslash_is_quoted_in_an_assembly_s_identity()
    {
        var project = Emitted("Contracts", "namespace App { public sealed record X(int N); public sealed record Y(int N); }");
        var one = Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(App.Y Next); }",
            SigningKey, project);
        var two = Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\n" +
            "[assembly: System.Reflection.AssemblyCulture(@\"x\"\"y\\z\")]\nnamespace Lib { public sealed record R(App.X Next); }",
            SigningKey, project);

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias one;\nextern alias two;\nusing AdamE.Oahu;\n" +
            "namespace App { public sealed record X(one::Lib.R Next); public sealed record Y(two::Lib.R Next); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<App.X> Value { get; } }",
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        var message = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture);
        Assert.Equal(
            "Record X holds itself through record fields alone: X.Next holds R, in Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=1.0.0.0, Culture=neutral, " +
            "PublicKeyToken=65b97b136e6cba54, holds Y; Y.Next holds R, in Lib, Version=2.0.0.0, Culture=\"x\\\"y\\\\z\", " +
            "PublicKeyToken=65b97b136e6cba54; R.Next, in Lib, Version=2.0.0.0, Culture=\"x\\\"y\\\\z\", " +
            "PublicKeyToken=65b97b136e6cba54, holds X. No value of it could ever be built. Make a field on the way nullable " +
            "or a list, or hold a union with a case that ends it.",
            message);
        OwnersApart(message);
    }

    // A way back that is shortened names with their assemblies only the records of the steps it shows. In a ring of 18
    // records of the project, Ring.T0 to Ring.T17, one is replaced by the Ring.T0 of an assembly referenced by an extern
    // alias: at 12 it is in no step that is shown, so no record is named with its assembly; at 8 the eighth step holds
    // it; at 17 the last step is its own. The steps are set apart by semicolons only when a record is named with its
    // assembly.
    [Theory]
    [InlineData(12, "Record T0 holds itself through record fields alone: T0.Next holds T1, T1.Next holds T2, T2.Next holds T3, " +
        "T3.Next holds T4, T4.Next holds T5, T5.Next holds T6, T6.Next holds T7, T7.Next holds T8, then 9 fields more, then " +
        "T17.Next holds T0")]
    [InlineData(8, "Record T0, in Contracts, holds itself through record fields alone: T0.Next, in Contracts, holds T1; " +
        "T1.Next holds T2; T2.Next holds T3; T3.Next holds T4; T4.Next holds T5; T5.Next holds T6; T6.Next holds T7; T7.Next " +
        "holds T0, in Other; then 9 fields more; then T17.Next holds T0, in Contracts")]
    [InlineData(17, "Record T0, in Contracts, holds itself through record fields alone: T0.Next, in Contracts, holds T1; " +
        "T1.Next holds T2; T2.Next holds T3; T3.Next holds T4; T4.Next holds T5; T5.Next holds T6; T6.Next holds T7; T7.Next " +
        "holds T8; then 9 fields more; then T0.Next, in Other, holds T0, in Contracts")]
    public async Task A_shortened_way_back_names_with_their_assemblies_only_the_records_of_one_full_name_that_it_shows(int twin, string way)
    {
        const int Length = 18;
        var after = (twin + 1) % Length;
        var project = Emitted("Contracts", $"namespace Ring;\npublic sealed record T{after}(int N);");
        var other = Emitted("Other", $"extern alias contracts;\nnamespace Ring;\npublic sealed record T0(contracts::Ring.T{after} Next);",
            project.WithAliases(["contracts"]));
        var source = new System.Text.StringBuilder(
            "extern alias other;\nusing AdamE.Oahu;\n[OahuContract]\npublic interface IRing { IOahuState<Ring.T0> Top { get; } }\n");
        for (var i = 0; i < Length; i++)
        {
            var next = (i + 1) % Length;
            if (i != twin)
                source.Append(CultureInfo.InvariantCulture, $"namespace Ring {{ public sealed record T{i}({(next == twin ? "other::" : "")}Ring.T{(next == twin ? 0 : next)} Next); }}\n");
        }

        var diagnostics = await ValueDeclarationTests.Diagnostics(source.ToString(), other.WithAliases(["other"]));

        Assert.Equal(
            $"{way}. No value of it could ever be built. Make a field on the way nullable or a list, or hold a union with a " +
            "case that ends it.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
        OwnersApart(Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU035").GetMessage(CultureInfo.InvariantCulture));
    }

    // An identity's empty culture is written Culture=neutral, and no other culture reads so: the compiler takes the
    // culture neutral, in any case, for the empty one, whether a source declares it or the metadata of a referenced
    // assembly carries it, here written into an assembly built with the culture qqqqqqq of the same length.
    [Theory]
    [InlineData("neutral")]
    [InlineData("Neutral")]
    [InlineData("NEUTRAL")]
    public void A_culture_named_neutral_is_the_empty_culture(string culture)
    {
        var declared = CSharpCompilation.Create("Lib",
            [CSharpSyntaxTree.ParseText($"[assembly: System.Reflection.AssemblyCulture(\"{culture}\")]", ValueDeclarationTests.Parse,
                cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Equal("", declared.Assembly.Identity.CultureName);

        var built = CSharpCompilation.Create("Lib",
            [CSharpSyntaxTree.ParseText("[assembly: System.Reflection.AssemblyCulture(\"qqqqqqq\")]", ValueDeclarationTests.Parse,
                cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        Assert.True(built.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        var image = stream.ToArray();
        var at = image.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes("qqqqqqq\0"));
        Assert.True(at >= 0);

        // The bytes written are the culture the reader reads: another culture of that length is read as written.
        Assert.Equal("abcdefg", Read("abcdefg"));
        Assert.Equal("", Read(culture));

        string Read(string written)
        {
            var patched = image.ToArray();
            System.Text.Encoding.UTF8.GetBytes(written).CopyTo(patched, at);
            var reference = MetadataReference.CreateFromImage(patched);
            var reader = CSharpCompilation.Create("Reader", [], [.. ValueDeclarationTests.References, reference]);
            return Assert.IsAssignableFrom<IAssemblySymbol>(reader.GetAssemblyOrModuleSymbol(reference)).Identity.CultureName;
        }
    }

    // A strong-name public key, as a signed assembly carries it: the signature and hash algorithms, RSA's, and the RSA
    // public key of 1024 bits, with the exponent 65537 and a fixed modulus, so that the key's token is the same each run.
    // An assembly signed publicly with it carries the key and no signature, which the compiler needs nothing else for.
    internal static readonly ImmutableArray<byte> SigningKey =
    [
        0x00, 0x24, 0x00, 0x00, 0x04, 0x80, 0x00, 0x00, 0x94, 0x00, 0x00, 0x00,
        0x06, 0x02, 0x00, 0x00, 0x00, 0x24, 0x00, 0x00, (byte)'R', (byte)'S', (byte)'A', (byte)'1',
        0x00, 0x04, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
        .. Enumerable.Range(0, 128).Select(i => (byte)(i == 127 ? 0xC1 : 0x35 + i)),
    ];

    internal static MetadataReference Emitted(string name, string source, params MetadataReference[] more) =>
        Emitted(name, source, default, more);

    // An assembly of the source, compiled with nullable annotations enabled, and publicly signed with the key given.
    internal static MetadataReference Emitted(string name, string source, ImmutableArray<byte> key, params MetadataReference[] more)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        if (!key.IsDefault)
            options = options.WithPublicSign(true).WithCryptoPublicKey(key);
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
            [.. ValueDeclarationTests.References, .. more],
            options);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    // A chain of many cycles is one problem for each, and reading it allocates about as much as reading the same
    // records with no cycle: the work for each cycle is its own.
    [Fact]
    public void A_chain_of_cycles_is_one_problem_for_each_at_the_cost_of_one_reading()
    {
        const int Pairs = 1_500;
        var (looped, loopedBytes) = Read(back: "P{0} P");
        var (ended, endedBytes) = Read(back: "P{0}? P");

        Assert.Equal(Enumerable.Range(0, Pairs).Select(i => $"{ContractRules.Cycles} P{i}").Order(StringComparer.Ordinal),
            looped.Select(problem => $"{problem.Rule} {problem.Symbol.Name}").Order(StringComparer.Ordinal));
        Assert.Equal(ContractRules.MinimumWireDepth, Assert.Single(ended).Rule);
        Assert.True(loopedBytes < 3 * endedBytes, $"The pairs that loop allocated {loopedBytes} bytes, and those that end {endedBytes}.");

        // P{i} holds Q{i}, which holds P{i} back, and P{i + 1}, which no pair before it is reached from.
        static (ImmutableArray<ModelProblem> Problems, long Allocated) Read(string back)
        {
            var source = new System.Text.StringBuilder(
                "using AdamE.Oahu;\n[OahuContract]\npublic interface IPairs { IOahuState<P0> Top { get; } }\n");
            for (var i = 0; i < Pairs; i++)
            {
                source.Append(CultureInfo.InvariantCulture, $"public sealed record P{i}(Q{i} Q, {(i + 1 < Pairs ? $"P{i + 1}" : "int")} Next);\n");
                source.Append(CultureInfo.InvariantCulture, $"public sealed record Q{i}({string.Format(CultureInfo.InvariantCulture, back, i)});\n");
            }

            return Measure(source.ToString(), "IPairs");
        }
    }

    // The records T0 to T{length - 1}, each holding the next, and the last holding the first, or the first's nullable.
    private static (ImmutableArray<ModelProblem> Problems, long Allocated) ReadRing(int length, bool nullableBack)
    {
        var source = new System.Text.StringBuilder(
            "using AdamE.Oahu;\n[OahuContract]\npublic interface IRing { IOahuState<T0> Top { get; } }\n");
        for (var i = 0; i < length - 1; i++)
            source.Append(CultureInfo.InvariantCulture, $"public sealed record T{i}(T{i + 1} Next);\n");
        source.Append(CultureInfo.InvariantCulture, $"public sealed record T{length - 1}(T0{(nullableBack ? "?" : "")} Next);\n");
        return Measure(source.ToString(), "IRing");
    }

    // The problems of the contract named, read a second time, and what that reading allocated: the first binds the
    // compilation's symbols, which is the same work for every contract of the same records.
    private static (ImmutableArray<ModelProblem> Problems, long Allocated) Measure(string source, string name)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var contract = compilation.GetTypeByMetadataName(name)!;
        var values = ContractValues.Create(compilation)!;

        return ContractModelTests.OnASmallStack(() =>
        {
            ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var (_, problems) = ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken);
            return (problems, GC.GetAllocatedBytesForCurrentThread() - before);
        });
    }
}
