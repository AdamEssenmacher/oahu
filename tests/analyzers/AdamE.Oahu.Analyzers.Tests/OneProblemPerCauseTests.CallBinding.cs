using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

// The call that builds a referenced record the exporter decodes is bound as the generated file writes it. To bind it, the
// compiler reads what each constructor the call could take needs: a parameter's type, and, to convert an argument to a
// parameter of an interface type, every interface of the argument's type. A type it cannot read there is the contract's
// one problem, at the first use that decodes the record. Each row compiles the generated exporter's actual call without
// the dependency, which says independently whether the call reads it.
public sealed partial class OneProblemPerCauseTests
{
    // Detail's interface, through a field the call passes, where another constructor could take that field.
    private static readonly (string What, string Types, bool Reads)[] ThroughInterfaces =
    [
        ("the issue's shape", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", true),
        ("an interface the interface extends", "public interface IMid : IDetail { } public sealed record Entry(int N) : IMid; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", true),
        ("a struct's interface", "public readonly record struct Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", true),
        ("a nullable struct's interface", "public readonly record struct Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry? E) { public Holder(System.IDisposable a) : this((Entry?)null) { } }", true),
        ("a nullable field", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry? N) { public Holder(System.IDisposable value) : this((Entry?)null) { } }", true),
        ("a union's case", "public sealed record Entry(int N) : IDetail; " +
            "public abstract record Shape { public sealed record A(Entry E) : Shape { public A(System.IDisposable d) : this(new Entry(0)) { } } }", true),
        ("a union in a field", "public abstract record Shape : IDetail { public sealed record A(int N) : Shape; } " +
            "public sealed record Holder(Shape S) { public Holder(System.IDisposable a) : this(new Shape.A(0)) { } }", true),
        ("a params array's element", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry E) { public Holder(params System.IDisposable[] items) : this(new Entry(0)) { } }", true),
        ("a parameter before an optional one", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry E) { public Holder(System.IDisposable a, int b = 0) : this(new Entry(0)) { } }", true),
        ("a constructor of a lower priority", "public sealed record Entry(int N) : IDetail; public sealed record Holder(Entry N) " +
            "{ [System.Runtime.CompilerServices.OverloadResolutionPriority(-1)] public Holder(System.IDisposable value) : this(new Entry(0)) { } }", true),
        ("a variant generic interface", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.IEquatable<string> value) : this(new Entry(0)) { } }", true),
        ("a type that implements the parameter's interface", "public sealed record Entry(int N) : System.IDisposable, IDetail " +
            "{ public void Dispose() { } } public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", true),
        ("a second argument, after one that converts", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(int N, Entry E) { public Holder(long a, System.IDisposable b) : this(0, new Entry(0)) { } }", true),
        ("a first argument, before one that does not convert", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry E, int N) { public Holder(System.IDisposable a, System.Exception b) : this(new Entry(0), 0) { } }", true),
        ("a first argument, before one of another type", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry E, int N) { public Holder(System.IDisposable a, string b) : this(new Entry(0), 0) { } }", true),
        ("the interface itself as the parameter", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(IDetail value) : this(new Entry(0)) { } }", true),
        ("an object parameter", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(object value) : this(new Entry(0)) { } }", false),
        ("a class parameter", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.Exception value) : this(new Entry(0)) { } }", false),
        ("no other constructor", "public sealed record Entry(int N) : IDetail; public sealed record Holder(Entry N);", false),
        ("an internal constructor", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { internal Holder(System.IDisposable value) : this(new Entry(0)) { } }", false),
        ("a parameter by reference", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(ref System.IDisposable value) : this(new Entry(0)) { } }", false),
        ("a type argument of an interface", "public sealed record Entry(int N) : System.IEquatable<Detail> { public bool Equals(Detail? d) => false; } " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", false),
        ("a parameter whose interface extends it", "public interface IMid : IDetail { } public sealed record Entry(int N); " +
            "public sealed record Holder(Entry N) { public Holder(IMid value) : this(new Entry(0)) { } }", false),
        ("an operator on the argument's type", "public sealed record Entry(int N) { public static implicit operator Detail(Entry e) => new(0); } " +
            "public sealed class Other { } public sealed record Holder(Entry N) { public Holder(Other value) : this(new Entry(0)) { } }", false),
        ("an operator on the parameter's type", "public sealed record Entry(int N); " +
            "public sealed class Other { public static implicit operator Other(Detail d) => new(); } " +
            "public sealed record Holder(Entry N) { public Holder(Other value) : this(new Entry(0)) { } }", false),
        ("an int field", "public sealed record Holder(int N) { public Holder(System.IDisposable value) : this(0) { } public static void Use(IDetail d) { } }", false),
        ("a string field", "public sealed record Holder(string N) { public Holder(System.IDisposable value) : this(\"\") { } }", false),
        ("an enum field", "public enum Mode { A } public sealed record Holder(Mode M) { public Holder(System.IDisposable a) : this(Mode.A) { } }", false),
        ("a list field", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(OahuList<Entry> N) { public Holder(System.IDisposable value) : this(new OahuList<Entry>()) { } }", false),
        ("another record's interface", "public record Mid(int N) : IDetail; " +
            "public sealed record Holder(int N) { public Holder(System.IDisposable value) : this(0) { } }", false),
        ("a first argument that does not convert", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(int N, Entry E) { public Holder(System.Exception a, System.IDisposable b) : this(0, new Entry(0)) { } }", false),
    ];

    public static TheoryData<string, bool> OverThroughInterfaces =>
        new(ThroughInterfaces.SelectMany(row => new[] { (row.What, true), (row.What, false) }));

    [Theory]
    [MemberData(nameof(OverThroughInterfaces))]
    public async Task An_interface_the_call_reads_to_convert_an_argument_is_read(string what, bool compiled)
    {
        var (_, types, reads) = ThroughInterfaces.Single(row => row.What == what);
        var contract = types.Contains("record Shape {", StringComparison.Ordinal) ? "void Save(Shape value);" : "void Save(Holder value);";
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " + contract + " }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        await TheCallDecides(compilation, detail, reads, "value");
    }

    // An internal constructor the contract's assembly may call is one the call could take.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_internal_constructor_visible_to_the_contract_s_assembly_is_read(bool compiled)
    {
        const string types = "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Contracts\")]\n" +
            "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { internal Holder(System.IDisposable value) : this(new Entry(0)) { } }";
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    // A project an editor references is its compilation, not metadata: the call reads its declarations as they are.
    [Fact]
    public async Task A_project_an_editor_references_is_read_as_its_compilation()
    {
        var detail = Library("Detail", DetailTypes);
        var values = Project("Values", ThroughInterfaces.Single(row => row.What == "the issue's shape").Types, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.IsAssignableFrom<CompilationReference>(values);
        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    // A record the project names by an extern alias is named by it in the call, as in the generated file.
    [Theory]
    [InlineData("the issue's shape", true)]
    [InlineData("an object parameter", false)]
    public async Task A_record_of_an_aliased_reference_is_called_by_its_alias(string what, bool reads)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", ThroughInterfaces.Single(row => row.What == what).Types, detail).WithAliases(["Models"]);
        var compilation = Compile("extern alias Models;\n" + Head +
            "namespace App { [OahuContract] public interface IScreen { void Save(Models::Holder value); } }", values);

        await TheCallDecides(compilation, detail, reads, "value");
    }

    // The call is bound only for a record with a constructor it could take besides the one that takes its fields: with
    // none, the call reads only the fields, which the rules read. The parameterless constructor of a struct, a sealed
    // record's copy constructor and a constructor generated code cannot see are none.
    [Theory]
    [InlineData("public sealed record Holder(Entry N);", false)]
    [InlineData("public readonly record struct Holder(Entry N);", false)]
    [InlineData("public sealed record Holder(Entry N) { private Holder(System.IDisposable value) : this(new Entry(0)) { } }", false)]
    [InlineData("public sealed record Holder(Entry N) { internal Holder(System.IDisposable value) : this(new Entry(0)) { } }", false)]
    [InlineData("public sealed record Holder(Entry N) { public Holder(object value) : this(new Entry(0)) { } }", true)]
    [InlineData("public readonly record struct Holder(Entry N) { public Holder() : this(new Entry(0)) { } }", true)]
    public void The_call_is_bound_only_where_another_constructor_could_take_it(string holder, bool bound)
    {
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Library("Values", "public sealed record Entry(int N) : IDetail; " + holder, detail));
        var values = ContractValues.Create(compilation)!;

        Assert.NotNull(ContractModelBuilder.Build(Assert.Single(values.Contracts(TestContext.Current.CancellationToken)), values,
            TestContext.Current.CancellationToken).Model);
        Assert.Equal(bound, typeof(ContractValues).GetField("_calls", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(values) is not null);
    }

    // A record a rule refuses a field of has that problem, not the call's: without the field, the call would pass fewer
    // arguments than the record has, and bind a constructor the generated file's call does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_with_a_refused_field_has_that_problem_and_not_a_call_s(bool compiled)
    {
        const string types = "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N, System.Uri B) { public Holder(System.IDisposable value) : this(new Entry(0), null!) { } }";
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU019 value"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // Each call is the record's own: of two records, or two cases of one union, the one whose call reads the dependency
    // is the cause, at the use that decodes it.
    [Theory]
    [InlineData("[OahuContract] public interface IScreen { void Keep(Plain first); void Save(Holder value); }",
        "public sealed record Entry(int N) : IDetail; public sealed record Plain(Entry N) { public Plain(object value) : this(new Entry(0)) { } } " +
        "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }")]
    [InlineData("[OahuContract] public interface IScreen { void Save(Shape value); }",
        "public sealed record Entry(int N) : IDetail; public abstract record Shape { " +
        "public sealed record A(Entry E) : Shape { public A(object value) : this(new Entry(0)) { } } " +
        "public sealed record B(Entry E) : Shape { public B(System.IDisposable value) : this(new Entry(0)) { } } }")]
    public async Task Each_record_s_call_is_its_own(string contract, string types)
    {
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + contract, Library("Values", types, detail));

        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    // The call is bound in the contract's language version: C# 12 does not read a params collection, so there the call
    // takes no other constructor, and the exporter compiles.
    [Fact]
    public async Task The_call_is_bound_in_the_contract_s_language_version()
    {
        const string types = "public sealed record Entry(int N) : IDetail; public sealed record Holder(Entry N) " +
            "{ public Holder(params System.Collections.Generic.List<System.IDisposable> items) : this(new Entry(0)) { } }";
        var detail = Library("Detail", DetailTypes);
        var latest = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", Library("Values", types, detail));
        var tree = latest.SyntaxTrees[0];
        var compilation = latest.ReplaceSyntaxTree(tree,
            tree.WithRootAndOptions(tree.GetRoot(TestContext.Current.CancellationToken), ((CSharpParseOptions)tree.Options).WithLanguageVersion(LanguageVersion.CSharp12)));

        await TheCallDecides(latest, detail, reads: true, "value");
        await TheCallDecides(compilation, detail, reads: false, "value");
    }

    // Two types of one name are the clash's problem alone: generated code names neither, so no call is bound.
    [Fact]
    public async Task Two_decoded_records_of_one_name_are_the_clash_s_problem()
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Order value); void Again(Other.Order other); }";
        const string types = "public sealed record Order(int N) { public Order(object value) : this(0) { } } " +
            "public static class Other { public sealed record Order(int N) { public Order(object value) : this(0) { } } }";
        var compilation = Compile(Head + contract, Library("Values", types));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU022 other"], await Diagnostics(compilation));
    }

    // Whether the generated call reads the dependency decides it: generated with the dependency, the exporter compiles;
    // without it, its call gives CS0012 exactly where the contract gets OAHU045 and no exporter, and otherwise the
    // exporter is written as it is with the dependency, and compiles.
    private static async Task TheCallDecides(CSharpCompilation compilation, MetadataReference detail, bool reads, string use)
    {
        var complete = Generated.Run(compilation.AddReferences(detail));
        Assert.Empty(Errors(complete.Output));
        var call = Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees)));
        Assert.Empty(Errors(compilation));
        var run = Generated.Run(compilation);
        if (reads)
        {
            Assert.Equal(["CS0012"], call);
            Assert.Equal([$"OAHU045 {use}"], await Diagnostics(compilation));
            await NoModelWithoutADiagnostic(compilation);
            Assert.Empty(run.Files);
            Assert.Contains(" The contract has 1 problem.", Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(call);
            Assert.Empty(await Diagnostics(compilation));
            Assert.Empty(run.Diagnostics);
            Assert.Equal(Assert.Single(complete.Files), Assert.Single(run.Files));
            Assert.Empty(Errors(run.Output));
        }
    }
}
