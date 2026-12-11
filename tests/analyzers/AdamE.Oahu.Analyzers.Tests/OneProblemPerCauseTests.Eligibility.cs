using System.Globalization;
using System.Text.RegularExpressions;
using AdamE.Oahu.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

// Which contracts get an exporter, where a record of a referenced assembly or project is built against an assembly the
// contract's project does not reference. A fact the exporter's wire, its generated code or a wire rule depends on is
// read, and one that cannot be read withholds the exporter with OAHU045, which names it. Anything else is left as it
// was: the exporter is written, and compiles.
public sealed partial class OneProblemPerCauseTests
{
    // The assembly the contract's project does not reference, beside Detail's types: a record to derive from of each
    // kind there is.
    private const string Bases =
        "public record EmptyBase;\npublic abstract record AbstractBase;\npublic abstract record InitBase { public int X { get; init; } }\n" +
        "public record ComputedBase { public int X => 1; }\npublic record MethodBase { public int Twice(int n) => 2 * n; }\n" +
        "public abstract record PrivateBase { private int _x; public int Get() => _x; }\npublic abstract record StaticBase { public static int X = 1; }\n" +
        "public abstract record PositionalBase(int N);\npublic abstract record GenericBase<T>;\npublic abstract record Root;\n" +
        "public abstract record ChainBase : Root;";

    private const string Stream = "[OahuContract] public interface IScreen { IOahuState<Holder> Value { get; } }";

    // A record derives from no record, except a union's case from its union, whatever the base holds: with its assembly
    // referenced, each of these is OAHU027, so one whose base cannot be read would break it too.
    private static readonly (string What, string Types)[] RecordBases =
    [
        ("no state", "public sealed record Holder(int M) : EmptyBase;"),
        ("no state, abstract", "public sealed record Holder(int M) : AbstractBase;"),
        ("a property that is not positional", "public sealed record Holder(int M) : InitBase;"),
        ("a computed property", "public sealed record Holder(int M) : ComputedBase;"),
        ("a method", "public sealed record Holder(int M) : MethodBase;"),
        ("a private field", "public sealed record Holder(int M) : PrivateBase;"),
        ("a static field", "public sealed record Holder(int M) : StaticBase;"),
        ("positional state", "public sealed record Holder(int M) : PositionalBase(0);"),
        ("the record's own field", "public sealed record Holder(int N) : PositionalBase(N);"),
        ("a type argument", "public sealed record Holder(int M) : GenericBase<int>;"),
        ("a base of its own", "public sealed record Holder(int M) : ChainBase;"),
        ("a union's, with no state", "public abstract record Holder(int M) : EmptyBase { public sealed record A(int M) : Holder(M); }"),
        ("a union's, with its field", "public abstract record Holder(int N) : PositionalBase(N) { public sealed record A(int N) : Holder(N); }"),
        ("a union's, with cases of no field", "public abstract record Holder : AbstractBase { public sealed record A(int M) : Holder; }"),
    ];

    public static TheoryData<string, bool> OverRecordBases => new(RecordBases.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    public static TheoryData<string, string> OverRecordBasesReferenced =>
        new(RecordBases.SelectMany(row => new[] { (row.What, "compiled"), (row.What, "project"), (row.What, "source") }));

    [Theory]
    [MemberData(nameof(OverRecordBasesReferenced))]
    public async Task A_record_that_derives_from_a_record_is_refused_whatever_the_base_holds(string what, string mode)
    {
        var types = RecordBases.Single(row => row.What == what).Types;
        var detail = Library("Detail", Bases);
        var compilation = mode switch
        {
            "compiled" => Compile(Head + Stream, Library("Values", types, detail), detail),
            "project" => Compile(Head + Stream, Project("Values", types, detail), detail),
            _ => Compile(Head + Stream + "\n" + types, detail),
        };

        Assert.Empty(Errors(compilation));
        Assert.Equal([mode == "source" ? "OAHU027 Holder" : "OAHU027 Value"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // So a base that cannot be read is OAHU045, which names it: whether the record breaks OAHU027, and whether its field
    // is its own, is not known until it can be. Generated code reads a field the base declares through the base.
    [Theory]
    [MemberData(nameof(OverRecordBases))]
    public async Task A_record_whose_base_cannot_be_read_is_one_problem_naming_the_base(string what, bool compiled)
    {
        var types = RecordBases.Single(row => row.What == what).Types;
        var detail = Library("Detail", Bases);
        var compilation = Compile(Head + Stream, compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 Value"], await Diagnostics(compilation));
        await NoModelWithoutADiagnostic(compilation);
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        Assert.Contains(" The contract has 1 problem.", Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_base_that_cannot_be_read_is_named_with_its_assembly()
    {
        var detail = Library("Detail", Bases);
        var compilation = Compile(Head + Stream, Library("Values", "public sealed record Holder(int N) : PositionalBase(N);", detail));

        Assert.EndsWith(
            ": PositionalBase, which Holder in Values derives from, cannot be read: the compiler looked for it in the assembly " +
            "Detail. Reference that assembly from the contract's project, in a version that declares the type. A record " +
            "derives from no record, except a union's case from its union, and Holder may hold the base's state.",
            await Message(compilation), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_keyed_list_row_with_a_missing_ancestor_names_the_key_requirement(bool compiled)
    {
        var detail = Library("Detail", "public abstract record KeyedBase(string Key) : IOahuKeyed;");
        const string types = "public abstract record Parent(string Key) : KeyedBase(Key); " +
            "public sealed record Row(string Key) : Parent(Key);";
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuKeyedList<Row> Rows { get; } }", values);

        Assert.Equal(["OAHU045 Rows"], await Diagnostics(compilation));
        Assert.EndsWith(
            ": KeyedBase, which Parent in Values names in its base list, cannot be read: the compiler looked for it in the assembly " +
            "Detail. Reference that assembly from the contract's project, in a version that declares the type. " +
            "The base may provide Row's implementation of IOahuKeyed, which the keyed list requires.",
            await Message(compilation), StringComparison.Ordinal);
    }

    // Generate with the dependency present, then remove it and compile the actual exporter. That establishes
    // independently which overload signatures Roslyn must resolve for the positional call.
    private static readonly (string What, string Contract, string Types, string Use)[] Called =
    [
        ("by reference", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(ref Detail item) : this(0) { } }", "value"),
        ("a signature deeper than a wire value", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(" + string.Concat(Enumerable.Repeat("OahuList<", 9)) +
            "Detail" + new string('>', 9) + " item) : this(0) { } }", "value"),
        ("at the first decoding use", "IOahuState<Holder> First { get; } void Save(OahuList<Box?> values); void Again(Holder another);",
            "public sealed record Box(Holder Inner); public sealed record Holder(int N) { public Holder(Detail item) : this(0) { } }", "values"),
        ("one cause shared by two readers", "IOahuState<Later> First { get; } void Save(Holder value); void Again(Later another);",
            "public sealed record Holder(int N) { public Holder(Detail item) : this(0) { } } " +
            "public sealed record Later(int N) { public Later(Detail item) : this(0) { } }", "value"),
        ("of the same arity", "void Save(Holder value);", "public sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }", "value"),
        ("with an optional parameter", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(int n, Detail? item = null) : this(n) { } }", "value"),
        ("with params", "void Save(Holder value);", "public sealed record Holder(int N) { public Holder(params Detail[] items) : this(0) { } }", "value"),
        ("with params after another parameter", "void Save(Holder value);",
            "public sealed record Holder(int N, int M) { public Holder(int n, params Detail[] items) : this(n, 0) { } }", "value"),
        ("with params collection", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(params System.Collections.Generic.List<Detail> items) : this(0) { } }", "value"),
        ("with two optional parameters", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(int n, int m = 0, Detail? item = null) : this(n) { } }", "value"),
        ("with an optional parameter, of a record with no fields", "void Save(Holder value);",
            "public sealed record Holder() { public Holder(Detail? item = null) : this() { } }", "value"),
        ("of a lower priority", "void Save(Holder value);",
            "public sealed record Holder(int N) { [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)] public Holder(Detail item) : this(item.N) { } }", "value"),
        ("of a union's case", "void Save(Shape value);",
            "public abstract record Shape { public sealed record A(int N) : Shape { public A(Detail item) : this(item.N) { } } }", "value"),
        ("of a record an editable stream's edit holds", "IOahuEditable<Box> Value { get; }",
            "public sealed record Box(Holder Inner);\npublic sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }", "Value"),
        ("of a record in a list a method takes", "void Save(OahuList<Holder> values);",
            "public sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }", "values"),
    ];

    // A constructor the call cannot bind, or a record the exporter only writes, is left as it was: the exporter compiles.
    private static readonly (string What, string Contract, string Types)[] NotCalled =
    [
        ("send-only case sharing a decoded record's name", "IOahuState<Shape> Current { get; } void Save(Entry value);",
            "public sealed record Entry(int N); public abstract record Shape { public sealed record Entry(int N) : Shape " +
            "{ public Entry(Detail item) : this(0) { } } }"),
        ("of another arity", "void Save(Holder value);", "public sealed record Holder(int N) { public Holder(int n, Detail item) : this(n) { } }"),
        ("of fewer parameters than the fields", "void Save(Holder value);",
            "public sealed record Holder(int N, int M) { public Holder(Detail item) : this(item.N, 0) { } }"),
        ("with params, of fewer parameters than the fields", "void Save(Holder value);",
            "public sealed record Holder(int N, int M) { public Holder(params Detail[] items) : this(0, 0) { } }"),
        ("with params after as many parameters as the fields", "void Save(Holder value);",
            "public sealed record Holder(int N) { public Holder(int n, params Detail[] items) : this(n) { } }"),
        ("with params, of a record with no fields", "void Save(Holder value);",
            "public sealed record Holder() { public Holder(params Detail[] items) : this() { } }"),
        ("with params collection, of fewer parameters than the fields", "void Save(Holder value);",
            "public sealed record Holder(int N, int M) { public Holder(params System.Collections.Generic.List<Detail> items) : this(0, 0) { } }"),
        ("with an optional parameter before params", "void Save(Holder value);",
            "public sealed record Holder(int N, int M) { public Holder(int n, Detail? item = null, params int[] more) : this(n, 0) { } }"),
        ("that is internal", "void Save(Holder value);", "public sealed record Holder(int N) { internal Holder(Detail item) : this(item.N) { } }"),
        ("that is private", "void Save(Holder value);", "public sealed record Holder(int N) { private Holder(Detail item) : this(item.N) { } }"),
        ("of a record the exporter only writes", "IOahuState<Holder> Value { get; }",
            "public sealed record Holder(int N) { public Holder(Detail item) : this(item.N) { } }"),
        ("of a union's case the exporter only writes", "IOahuState<Shape> Value { get; }",
            "public abstract record Shape { public sealed record A(int N) : Shape { public A(Detail item) : this(item.N) { } } }"),
    ];

    // A constructor that takes __arglist is refused, and the compiler still reads its signature to bind the call that
    // builds the record where it could take that call with one more argument: with the fields' count of parameters before
    // the __arglist. A type it takes that the contract's project cannot read is then an error of the call, but the call
    // of a record a rule refuses reports nothing: the record's own refusal is reported, and removing the constructor
    // removes the call's read too. With another count the compiler does not read it, and the constructor is refused for
    // its __arglist all the same.
    [Theory]
    [InlineData(true, "public sealed record Holder(int N, int M) { public Holder(Detail item, __arglist) : this(0, 0) { } }", "OAHU028 value")]
    [InlineData(false, "public sealed record Holder(int N, int M) { public Holder(Detail item, __arglist) : this(0, 0) { } }", "OAHU028 value")]
    [InlineData(true, "public sealed record Holder(int N) { public Holder(Detail item, __arglist) : this(0) { } }", "OAHU028 value")]
    [InlineData(false, "public sealed record Holder(int N) { public Holder(Detail item, __arglist) : this(0) { } }", "OAHU028 value")]
    public async Task A_vararg_constructor_s_missing_type_is_read_only_where_the_call_could_reach_it(bool compiled, string types, string expected)
    {
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal([expected], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    public static TheoryData<string, bool> OverCalled => new(Called.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    public static TheoryData<string, bool> OverNotCalled => new(NotCalled.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    [Theory]
    [MemberData(nameof(OverCalled))]
    public async Task A_constructor_the_exporter_s_call_can_bind_is_read(string what, bool compiled)
    {
        var (_, contract, types, use) = Called.Single(row => row.What == what);
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " + contract + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        var complete = Generated.Run(compilation.AddReferences(detail));
        Assert.Empty(Errors(complete.Output));
        Assert.Equal(["CS0012"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal([$"OAHU045 {use}"], await Diagnostics(compilation));
        await NoModelWithoutADiagnostic(compilation);
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        Assert.Contains(" The contract has 1 problem.", Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(OverNotCalled))]
    public async Task A_constructor_the_exporter_does_not_call_is_not_read(string what, bool compiled)
    {
        var (_, contract, types) = NotCalled.Single(row => row.What == what);
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " + contract + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Diagnostics);
        var complete = Generated.Run(compilation.AddReferences(detail));
        Assert.Equal(Assert.Single(complete.Files), Assert.Single(run.Files));
        Assert.Contains(run.Files, file => file.HintName == "ScreenExporter.g.cs");
        Assert.Empty(Errors(run.Output));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task A_dependency_of_a_constructor_and_of_a_field_is_reported_at_each_use(
        bool compiled, bool constructorFirst)
    {
        const string types = "public sealed record Holder(int N) { public Holder(Detail item) : this(0) { } } " +
            "public sealed record Later(Detail D);";
        const string reader = "void Save(Holder readerUse);";
        const string field = "void Show(Later fieldUse);";
        var detail = Library("Detail", DetailTypes);
        var members = constructorFirst ? reader + field : field + reader;
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { IOahuState<Holder> Current { get; } " + members + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        // The call's error is the compiler's, which names no declaration, so the field's type is its own cause.
        Assert.Equal(constructorFirst ? ["OAHU045 readerUse", "OAHU045 fieldUse"] : ["OAHU045 fieldUse", "OAHU045 readerUse"],
            await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A member refused for another reason still has values the exporter would build once it is fixed, so a constructor's
    // type that cannot be read is the contract's one problem, as a field's type is: the other reason waits for it.
    private static readonly (string What, string Contract, string Use)[] RefusedMembers =
    [
        ("a method that takes two values", "void Save(Holder value, int other);", "value"),
        ("a method with an optional value", "void Save(Holder? value = null);", "value"),
        ("an editable that returns by reference", "ref IOahuEditable<Holder> Value { get; }", "Value"),
    ];

    public static TheoryData<string, bool> OverRefusedMembers => new(RefusedMembers.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    [Theory]
    [MemberData(nameof(OverRefusedMembers))]
    public async Task A_constructor_of_a_refused_member_s_value_is_read_before_the_other_problem(string what, bool compiled)
    {
        var (_, contract, use) = RefusedMembers.Single(row => row.What == what);
        const string types = "public sealed record Holder(int N) { public Holder(Detail item) : this(0) { } }";
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " + contract + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));
        var complete = Compile(Head + "[OahuContract] public interface IScreen { " + contract + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail), detail);

        Assert.Empty(Errors(compilation));
        Assert.Equal([$"OAHU045 {use}"], await Diagnostics(compilation));
        Assert.DoesNotContain("OAHU045", string.Join(" ", await Diagnostics(complete)), StringComparison.Ordinal);
        Assert.NotEmpty(await Diagnostics(complete));
        await NoModelWithoutADiagnostic(compilation);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Fact]
    public async Task A_constructor_the_call_can_bind_is_named_with_its_assembly()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Library("Values", "public sealed record Holder(int N) { public Holder(int n, Detail? item = null) : this(n) { } }",
                Library("Detail", DetailTypes)));

        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS0012: " +
            "The type 'Detail' is defined in an assembly that is not referenced. You must add a reference to assembly " +
            "'Detail, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null'.",
            await Message(compilation));
    }

    // A constructor's own error in a referenced project that does not compile is that project's to fix, as a field's is,
    // where the project also uses an assembly the contract's project does not reference, so that Roslyn retargets it.
    [Fact]
    public async Task A_constructor_the_call_can_bind_with_an_error_of_its_project_is_that_project_s_to_fix()
    {
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Project("Values", "public sealed record Holder(int N) { public Holder(Missing N) : this(0) { } public Detail? Other => null; }",
                allowErrors: true, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.EndsWith(
            ": Missing, which the constructor Holder.Holder(Missing) in Values takes, cannot be found in Values, so the type " +
            "cannot be read, and Values does not compile." + OwnErrors,
            await Message(compilation), StringComparison.Ordinal);
    }

    // A compiled assembly lists every interface a type implements, inherited ones too, so a record that implements an
    // interface of an assembly the contract's project does not reference is a row exactly when it would be with that
    // assembly: its exporter has the hash it would have. A project's compilation, as an editor gives one, lists only the
    // interfaces the record names, so there the record is read as no row until the assembly is referenced, as before:
    // the build, which reads the project's reference assembly, has the row's hash.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_through_an_interface_of_an_unreferenced_assembly_is_read_as_its_compiled_assembly_shows_it(bool compiled)
    {
        var detail = Library("Detail", DetailTypes);
        var types = "public sealed record Holder(string Key) : IKeyedDetail;";
        var compilation = Compile(Head + Stream, compiled ? Library("Values", types, detail) : Project("Values", types, detail));
        var keyed = Compile(Head + Stream + "\npublic interface IKeyedHere : IOahuKeyed { }\npublic sealed record Holder(string Key) : IKeyedHere;");
        var plain = Compile(Head + Stream + "\npublic sealed record Holder(string Key);");

        Assert.Empty(Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        Assert.Empty(Errors(Generated.Run(compilation).Output));
        Assert.Equal(Hash(compiled ? keyed : plain), Hash(compilation));
        Assert.NotEqual(Hash(keyed), Hash(plain));
    }

    private static string Hash(Compilation compilation) =>
        Regex.Match(Assert.Single(Generated.Run((Microsoft.CodeAnalysis.CSharp.CSharpCompilation)compilation).Files, file => file.HintName == "ScreenExporter.g.cs").Text,
            "0x[0-9a-f]{16}UL").Value;

    private static async Task<string> Message(Compilation compilation) =>
        Assert.Single(await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).GetMessage(CultureInfo.InvariantCulture);
}
