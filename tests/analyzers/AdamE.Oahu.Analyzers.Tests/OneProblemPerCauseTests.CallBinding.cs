using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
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

    [Theory]
    [InlineData("public sealed record Holder(Entry N);")]
    [InlineData("public readonly record struct Holder(Entry N);")]
    [InlineData("public sealed record Holder(Entry N) { private Holder(System.IDisposable value) : this(new Entry(0)) { } }")]
    [InlineData("public sealed record Holder(Entry N) { internal Holder(System.IDisposable value) : this(new Entry(0)) { } }")]
    [InlineData("public sealed record Holder(Entry N) { public Holder(object value) : this(new Entry(0)) { } }")]
    [InlineData("public readonly record struct Holder(Entry N) { public Holder() : this(new Entry(0)) { } }")]
    public async Task A_constructor_that_does_not_need_an_interface_leaves_the_exporter(string holder)
    {
        var detail = Library("Detail", DetailTypes);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Library("Values", "public sealed record Entry(int N) : IDetail; " + holder, detail));

        await TheCallDecides(compilation, detail, reads: false, "value");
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

    // A record a rule refuses a member of has that problem alone: the generated call that would build it gives an error
    // for the same declaration, here CS9035 for the required member it does not set, and that error is the problem seen
    // again, not a cause of its own.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_record_a_rule_refuses_a_member_of_has_that_problem_and_not_the_call_s(bool compiled, bool declared)
    {
        const string types = "public sealed record Holder(int N) { public required int X { get; init; } public Holder(object value) : this(0) { } }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var compilation = declared ? Compile(Head + types + "\n" + contract)
            : Compile(Head + contract, compiled ? Library("Values", types) : Project("Values", types));

        Assert.Empty(Errors(compilation));
        Assert.Equal(declared ? ["OAHU002 X", "OAHU025 X", "OAHU029 X"] : ["OAHU002 value", "OAHU025 value", "OAHU029 value"],
            await Diagnostics(compilation));
        Assert.Equal((declared ? "" : "Holder.X, in Values: ") + "X of Holder is required. Generated code builds a value through " +
            "its primary constructor, with no object initializer, so nothing would set it.", (await Messages(compilation))[2]);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record with no parameter list and no constructor without parameters is refused for that, and the generated
    // call that would build it gives CS7036 for the parameter it does not pass: the record's refusal alone is reported.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_record_no_constructor_of_which_takes_its_fields_has_that_problem_and_not_the_call_s(bool compiled, bool declared)
    {
        const string types = "public sealed record Holder { public Holder(int code) { } }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var compilation = declared ? Compile(Head + types + "\n" + contract)
            : Compile(Head + contract, compiled ? Library("Values", types) : Project("Values", types));

        Assert.Empty(Errors(compilation));
        Assert.Equal([declared ? "OAHU028 Holder" : "OAHU028 value"], await Diagnostics(compilation));
        Assert.Equal((declared ? "" : "Holder, in Values: ") + "Holder has no parameter list and no accessible constructor " +
            "without parameters. A record with no fields is built by the constructor without parameters.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record with no parameter list whose constructors take only optional parameters is refused for having none
    // without parameters, and the generated call that would build it is ambiguous between them (CS0121): the record's
    // refusal alone is reported.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_record_whose_optional_constructors_make_the_call_ambiguous_has_its_own_problem(bool compiled, bool declared)
    {
        const string types = "public sealed record Holder { public Holder(int n = 0) { } public Holder(string n = \"\") { } }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var compilation = declared ? Compile(Head + types + "\n" + contract)
            : Compile(Head + contract, compiled ? Library("Values", types) : Project("Values", types));

        Assert.Empty(Errors(compilation));
        Assert.Equal([declared ? "OAHU028 Holder" : "OAHU028 value"], await Diagnostics(compilation));
        Assert.Equal((declared ? "" : "Holder, in Values: ") + "Holder has no parameter list and no accessible constructor " +
            "without parameters. A record with no fields is built by the constructor without parameters.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record the contract's source declares with a compiler error in its own declaration, here a constructor declared
    // twice (CS0111), makes the generated call ambiguous (CS0121). The call's error is reported all the same, and no
    // exporter is written. The message is redundant beside the compiler's error here, and that is chosen over withholding
    // it: a compiler error in the record need not be the call's cause, and an exporter written without the call's error
    // would not compile.
    [Fact]
    public async Task A_declared_record_with_its_own_compiler_error_still_has_the_call_s_error()
    {
        const string types = "public sealed record Holder(int N) { public Holder(int N) : this(0) { } public Holder(string s) : this(0) { } }";
        var compilation = Compile(Head + types + "\n[OahuContract] public interface IScreen { void Save(Holder value); }");

        Assert.Equal(["CS0111", "CS0121"], Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("The generated call that constructs Holder does not compile here: CS0121: The call is ambiguous between the " +
            "following methods or properties: 'Holder.Holder(int)' and 'Holder.Holder(int)'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A compiler error in another member of a record the contract's source declares does not hide the call's own error:
    // the call's CS7068 is still the contract's cause, and no exporter is written, which would not compile.
    [Fact]
    public async Task An_unrelated_compiler_error_in_a_declared_record_leaves_the_call_s_error()
    {
        const string contract = "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } " +
            "public static int Compute() => MissingHelper.Number; }\n[OahuContract] public interface IScreen { void Save(Holder value); }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = Library("Values", "public sealed record Entry(int N) : IDetail;", built);
        var compilation = Compile(Head + contract, values, Project("Detail", "public interface IOther { }"));

        Assert.Equal(["CS0103"], Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "The generated call that constructs Holder does not compile here: CS7068: Reference to type 'IDetail' claims it is " +
            "defined in this assembly, but it is not defined in source or any added modules." + Undeclared,
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The same record in a referenced project whose build fails on it: the contract's project has no error of its own,
    // so the call's error is the contract's cause, in the compiler's words, and there is no exporter.
    [Fact]
    public async Task A_project_record_with_its_own_compiler_error_is_the_call_s_cause()
    {
        const string types = "public sealed record Holder(int N) { public Holder(int N) : this(0) { } public Holder(string s) : this(0) { } }";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", Project("Values", types, true));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: CS0121: The call is ambiguous " +
            "between the following methods or properties: 'Holder.Holder(int)' and 'Holder.Holder(int)'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A constructor above the one that takes the fields by [OverloadResolutionPriority] is refused, and the generated call
    // that would take it reads a type it takes that the contract's project does not reference: the refusal alone is
    // reported, and removing the attribute removes the read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_refused_for_a_constructor_s_priority_has_that_problem_and_not_the_call_s(bool compiled)
    {
        var detail = Library("Detail", DetailTypes);
        const string types = "public sealed record Holder(int N) { [System.Runtime.CompilerServices.OverloadResolutionPriority(1)] " +
            "public Holder(long n, Detail? d = null) : this(N: (int)n) { } }";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", types, detail) : Project("Values", types, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU028 value"], await Diagnostics(compilation));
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

    // Errors of the call that say a type cannot be read, besides CS0012: a version of the assembly the record was built
    // against that no longer declares the type, CS7069. The compiler names the assembly, and the fix is a version that
    // declares the type, whether the record is in an assembly or a project, which compiles.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_version_without_the_type_is_named_in_the_compiler_s_words(bool compiled)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        const string types = "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = compiled ? Library("Values", types, built) : Project("Values", types, built);
        var compilation = Compile(Head + contract, values, Library("Detail", "public interface IOther { }"));
        var complete = Generated.Run(Compile(Head + contract, values, built));

        Assert.Contains("CS7069", Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS7069: Reference to type " +
            "'IDetail' claims it is defined in 'Detail', but it could not be found. Reference the assembly the compiler names " +
            "from the contract's project, in a version that declares the type.",
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The same where the version without the type is a project the contract's project references: the compiler's error
    // is then CS7068, for a constructor's parameter type and for an argument's interface alike.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_project_without_the_type_is_named_in_the_compiler_s_words(bool compiled, bool parameter)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var types = parameter
            ? "public sealed record Holder(int N) { public Holder(int n, IDetail? d = null) : this(n) { } }"
            : "public sealed record Entry(int N) : IDetail; " +
                "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = compiled ? Library("Values", types, built) : Project("Values", types, built);
        var compilation = Compile(Head + contract, values, Project("Detail", "public interface IOther { }"));
        var complete = Generated.Run(Compile(Head + contract, values, built));

        Assert.Equal(["CS7068"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS7068: Reference to type " +
            "'IDetail' claims it is defined in this assembly, but it is not defined in source or any added modules." + Undeclared,
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The fix the message gives for CS7068. The compiler's "this assembly" is the one the type was built in, which it
    // does not name, and the assembly whose reference claims it can be the record's or one of a type the call reads:
    // the advice names none.
    private const string Undeclared = " An assembly the call reads was built against something that declared the type, and " +
        "what the contract's project has in its place does not. Rebuild that assembly against what the contract's project uses, " +
        "or use a version of it that was built so or that does not need the type, or, where the type comes from a reference, use " +
        "a version of that reference that declares it.";

    // The issue's shape: Holders was built against Values alone, and Values against the Detail that declared IDetail. The
    // call converts Values' Entry, so the reference that claims IDetail is Values', not Holders'; the message names
    // Holders only as where the record is, and the advice names no assembly.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_an_argument_s_assembly_was_built_against_is_not_said_to_be_the_record_s(bool compiled)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = Declared(compiled, "Values", "public sealed record Entry(int N) : IDetail;", built);
        var holders = Declared(compiled, "Holders",
            "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }", values);
        var compilation = Compile(Head + contract, holders, values, Project("Detail", "public interface IOther { }"));
        var complete = Generated.Run(Compile(Head + contract, holders, values, built));

        Assert.Equal(["CS7068"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "Holder, in Holders: The generated call that constructs Holder does not compile here: CS7068: Reference to type " +
            "'IDetail' claims it is defined in this assembly, but it is not defined in source or any added modules." + Undeclared,
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The compiler's words for CS7068 name the type by its short name and no assembly. Two records of two assemblies,
    // each built against a project that has lost a type of that name, give the same words, and each is its own
    // cause: fixing one project leaves the other.
    [Fact]
    public async Task A_type_two_projects_have_lost_is_a_cause_for_each_record_s_assembly()
    {
        var builtA = Library("DetailA", "namespace N { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace N { public interface IDetail { } }");
        var a = Library("ValuesA", "public sealed record Holder(int N) { public Holder(int n, N.IDetail? d = null) : this(n) { } }", builtA);
        var b = Library("ValuesB", "public sealed record Keeper(int N) { public Keeper(int n, N.IDetail? d = null) : this(n) { } }", builtB);
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var lostA = Project("DetailA", "public interface IOther { }");
        var lostB = Project("DetailB", "public interface IOther { }");
        var complete = Generated.Run(Compile(Head + contract, a, b, builtA, builtB));
        var both = Compile(Head + contract, a, b, lostA, lostB);
        var one = Compile(Head + contract, a, b, builtA, lostB);

        Assert.Equal(["CS7068"], Errors(both.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(both));
        Assert.Equal(["OAHU045 second"], await Diagnostics(one));
        Assert.Empty(Generated.Run(both).Files);
    }

    // Two records of one assembly whose calls read types of two dependencies, each lost a type of one short name: the
    // compiler's words are the same for both calls and name neither dependency, and each record is its own cause, at
    // its own use. Fixing one dependency leaves the other record's.
    [Fact]
    public async Task Types_of_one_name_two_dependencies_have_lost_are_a_cause_for_each_record_of_one_assembly()
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        const string words = "The generated call that constructs {0} does not compile here: CS7068: Reference to type 'IDetail' claims " +
            "it is defined in this assembly, but it is not defined in source or any added modules." + Undeclared;
        var builtA = Library("DetailA", "namespace N { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace N { public interface IDetail { } }");
        var a = Library("ValuesA", "public sealed record EntryA(int N) : N.IDetail;", builtA);
        var b = Library("ValuesB", "public sealed record EntryB(int N) : N.IDetail;", builtB);
        var holders = Library("Holders",
            "public sealed record Holder(EntryA E) { public Holder(System.IDisposable x) : this(E: new EntryA(0)) { } }\n" +
            "public sealed record Keeper(EntryB E) { public Keeper(System.IDisposable x) : this(E: new EntryB(0)) { } }", a, b);
        var complete = Generated.Run(Compile(Head + contract, holders, a, b, builtA, builtB));
        var both = Compile(Head + contract, holders, a, b, Project("DetailA", "public interface IOther { }"),
            Project("DetailB", "public interface IOther { }"));
        var one = Compile(Head + contract, holders, a, b, builtA, Project("DetailB", "public interface IOther { }"));

        Assert.Equal(["CS7068"], Errors(both.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))).Distinct());
        Assert.Empty(Errors(both));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(both));
        Assert.Equal(
            ["Holder, in Holders: " + string.Format(words, "Holder"), "Keeper, in Holders: " + string.Format(words, "Keeper")],
            await Messages(both));
        Assert.Equal(["OAHU045 second"], await Diagnostics(one));
        Assert.Empty(Generated.Run(both).Files);
    }

    // One lost type behind two records of one assembly is a cause for each record: the compiler's words do not say
    // which type a call could not find, and one fix clears both.
    [Fact]
    public async Task A_type_one_dependency_has_lost_is_a_cause_for_each_record_of_one_assembly()
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = Library("Values", "public sealed record Entry(int N) : IDetail;", built);
        var holders = Library("Holders",
            "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
            "public sealed record Keeper(Entry E) { public Keeper(System.IDisposable x) : this(E: new Entry(0)) { } }", values);
        var lost = Compile(Head + contract, holders, values, Project("Detail", "public interface IOther { }"));

        Assert.Empty(Errors(Generated.Run(Compile(Head + contract, holders, values, built)).Output));
        Assert.Empty(Errors(lost));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(lost));
        Assert.Empty(Generated.Run(lost).Files);
    }

    // An error whose words name the assembly to reference is one cause for records of two assemblies: referencing it
    // fixes both calls.
    [Fact]
    public async Task An_assembly_two_assemblies_records_need_is_one_cause()
    {
        var detail = Library("Detail", DetailTypes);
        var a = Library("ValuesA", "public sealed record Holder(int N) { public Holder(int n, Detail? d = null) : this(n) { } }", detail);
        var b = Library("ValuesB", "public sealed record Keeper(int N) { public Keeper(int n, Detail? d = null) : this(n) { } }", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }", a, b);

        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The assembly that lost the type can be the contract's own, where a record was built against an assembly of the
    // contract's assembly's name. The advice then still holds: it claims no reference of the contract's project, and its
    // remedy through a reference is one that does not apply.
    [Fact]
    public async Task A_type_the_contract_s_own_assembly_is_said_to_declare_is_not_a_referenced_project_s()
    {
        var built = Library("Contracts", "public interface IDetail { }");
        var values = Library("Values", "public sealed record Holder(int N) { public Holder(int n, IDetail? d = null) : this(n) { } }", built);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.EndsWith("CS7068: Reference to type 'IDetail' claims it is defined in this assembly, but it is not defined in source or any added modules." + Undeclared,
            await Message(compilation), StringComparison.Ordinal);
        Assert.DoesNotContain("the contract's project references", await Message(compilation), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The fix the message gives for a call's CS0246, which only a referenced project that does not compile gives.
    private const string ProjectErrors = " A referenced project does not compile, and the call reads a type it could not find. " +
        "Fix the errors that project's own build reports, each where it reports it.";

    // What the message says of a call's CS0246 that only other projects' builds give in the same words: that they do,
    // and no more.
    private static string SaidBy(string projects) => $" The same error is reported by the build of {projects}; fix it there.";

    // A call's CS0246 is an error of a referenced project that does not compile, whatever declaration of it the call
    // read. With another cause of the record's project it is that one cause, once. Alone, it is the call's, with the
    // project's errors to fix: the compiler's own hint, of a using directive, is about the contract's project.
    [Fact]
    public async Task A_call_s_error_of_a_broken_project_is_that_project_s_one_cause()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var withBase = Compile(Head + contract, Project("Values", "public sealed record Entry(int N) : IMissing; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable a) : this(new Entry(0)) { } }" + marker, true, detail));
        var alone = Compile(Head + contract, Project("Values", "public interface IOut<out T> { } public sealed class Item : IMissing { } " +
            "public sealed record Entry(int N) : IOut<Item>; " +
            "public sealed record Holder(Entry E) { public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker, true, detail));

        Assert.Equal(["OAHU045 value"], await Diagnostics(withBase));
        Assert.EndsWith("and Values does not compile." + OwnErrors, await Message(withBase), StringComparison.Ordinal);
        Assert.Equal(["OAHU045 value"], await Diagnostics(alone));
        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or namespace name " +
            "'IMissing' could not be found (are you missing a using directive or an assembly reference?)" + ProjectErrors,
            await Message(alone));
        Assert.Empty(Generated.Run(withBase).Files);
        Assert.Empty(Generated.Run(alone).Files);
    }

    // A call's CS0246 can come of a project other than the record's: here Item, of Others, implements an interface
    // Others cannot find, and the call converts Entry, which implements IOut<Item>, to IOut<IDisposable>. Values' own
    // build does not give those words and Others' does: the error is a cause of its own, beside Values' own cause, and
    // the message says that Others' build gives the same error. That holds for a generic type and for a type nested in
    // one, which the compiler names by the generic type.
    [Theory]
    [InlineData("IMissing", "IMissing")]
    [InlineData("IMissing<int>", "IMissing<>")]
    [InlineData("Absent<int>.INested", "Absent<>")]
    public async Task A_call_s_error_only_another_project_s_build_gives_is_its_own_cause(string missing, string said)
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var others = Project("Others", $"public interface IOut<out T> {{ }} public class Item : {missing} {{ }}" + marker, true, detail);
        const string types = "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } public Holder(Missing m) : this(new Entry(0)) { } }" + marker;
        var both = Compile(Head + contract, Project("Values", types, true, others, detail), others);
        var one = Compile(Head + contract,
            Project("Values", types.Replace(" public Holder(Missing m) : this(new Entry(0)) { }", "", StringComparison.Ordinal), true, others, detail), others);
        var call = "Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or namespace name " +
            $"'{said}' could not be found (are you missing a using directive or an assembly reference?)" + SaidBy("Others");

        Assert.Equal(["OAHU045 value", "OAHU045 value"], await Diagnostics(both));
        var messages = await Messages(both);
        Assert.EndsWith("and Values does not compile." + OwnErrors, messages[0], StringComparison.Ordinal);
        Assert.Equal(call, messages[1]);
        Assert.Equal(["OAHU045 value"], await Diagnostics(one));
        Assert.Equal(call, await Message(one));
        Assert.Empty(Generated.Run(both).Files);
        Assert.Empty(Generated.Run(one).Files);
    }

    // Where the record's own project's build gives the call's CS0246 in the same words, the error is that project's
    // cause, said as any of its errors is, though the call reads Others' type: the words do not tell which. Once Values
    // is fixed, the error is the call's own, and the message says that Others' build gives it.
    [Fact]
    public async Task A_call_s_error_the_record_s_project_also_gives_is_that_project_s_cause()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var others = Project("Others", "public interface IOut<out T> { } public class Item : IMissing { }" + marker, true, detail);
        const string types = "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker;
        var broken = Compile(Head + contract, others, Project("Values", types + " public class Mine : IMissing { }", true, others, detail));
        var fixedValues = Compile(Head + contract, others, Project("Values", types, true, others, detail));
        const string call = "Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or " +
            "namespace name 'IMissing' could not be found (are you missing a using directive or an assembly reference?)";

        Assert.Equal(["OAHU045 value"], await Diagnostics(broken));
        Assert.Equal(call + ProjectErrors, await Message(broken));
        Assert.Equal(["OAHU045 value"], await Diagnostics(fixedValues));
        Assert.Equal(call + SaidBy("Others"), await Message(fixedValues));
        Assert.Empty(Generated.Run(broken).Files);
    }

    // The other errors that say a name could not be found are said as CS0246 is: a type of a namespace that is there
    // (CS0234), and a type of the global namespace (CS0400). Only Others' build gives them, and the exporter, which
    // would not compile, is not written.
    [Theory]
    [InlineData("Lost.IMissing", "CS0234: The type or namespace name 'IMissing' does not exist in the namespace 'Lost' (are you missing an assembly reference?)")]
    [InlineData("global::IMissing", "CS0400: The type or namespace name 'IMissing' could not be found in the global namespace (are you missing an assembly reference?)")]
    public async Task A_call_s_name_another_project_could_not_find_is_said_as_a_type_s(string missing, string said)
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var others = Project("Others", "namespace Lost { public interface IOther { } } public interface IOut<out T> { } " +
            $"public class Item : {missing} {{ }}" + marker, true, detail);
        const string types = "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker;
        var compilation = Compile(Head + contract, others, Project("Values", types, true, others, detail));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: " + said + SaidBy("Others"),
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // Where the record's own project's build gives the same CS0234, the error is that project's cause, as a CS0246 is.
    [Fact]
    public async Task A_call_s_name_the_record_s_project_also_could_not_find_is_that_project_s_cause()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var others = Project("Others", "namespace Lost { public interface IOther { } } public interface IOut<out T> { } " +
            "public class Item : Lost.IMissing { }" + marker, true, detail);
        const string types = "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } } public class Mine : Lost.IMissing { }" + marker;
        var broken = Compile(Head + contract, others, Project("Values", types, true, others, detail));

        Assert.Equal(["OAHU045 value"], await Diagnostics(broken));
        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS0234: The type or namespace " +
            "name 'IMissing' does not exist in the namespace 'Lost' (are you missing an assembly reference?)" + ProjectErrors,
            await Message(broken));
        Assert.Empty(Generated.Run(broken).Files);
    }

    // An error of the call no rule knows is the call's cause too, in the compiler's words and with no advice: the
    // exporter would not compile. Here a type Others' build cannot find in a type (CS0426).
    [Fact]
    public async Task A_call_s_error_no_rule_knows_is_its_cause_in_the_compiler_s_words()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var others = Project("Others", "public class Outer { } public interface IOut<out T> { } public class Item : Outer.IMissing { }" + marker,
            true, detail);
        const string types = "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker;
        var compilation = Compile(Head + contract, others, Project("Values", types, true, others, detail));

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "Holder, in Values: The generated call that constructs Holder does not compile here: CS0426: The type name 'IMissing' " +
            "does not exist in the type 'Outer'.",
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // Two other projects whose builds give the call's CS0246 in the same words, one of them for an unrelated
    // declaration, and with a cause of its own that an earlier use reports: the call's error borrows no project's cause,
    // so both are reported, whatever the order of the references, and the message names each in that order.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_call_s_error_other_projects_also_give_is_its_own_cause(bool decoyFirst)
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        var others = Project("Others", "public interface IOut<out T> { } public class Item : IMissing { }" + marker, true, detail);
        var decoy = Project("Decoy", "public sealed record Bad(Gone G); public class Lure : IMissing { }" + marker, true, detail);
        var values = Project("Values", "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker, true, others, detail);
        const string contract = "[OahuContract] public interface IScreen { void Load(Bad first); void Save(Holder value); }";
        var compilation = decoyFirst ? Compile(Head + contract, decoy, others, values) : Compile(Head + contract, others, decoy, values);

        Assert.Equal(["OAHU045 first", "OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or namespace " +
            "name 'IMissing' could not be found (are you missing a using directive or an assembly reference?)" +
            SaidBy(decoyFirst ? "each of Decoy and Others" : "each of Others and Decoy"), (await Messages(compilation))[1]);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // Two records of two projects whose calls each reach a type of their own dependency, each of which lost a type of
    // one name: the same words, and two fixes. Each call's error is a cause of its record's assembly, at its use, as
    // main has them; the hint names both dependencies, whose builds both give those words.
    [Fact]
    public async Task Calls_of_two_assemblies_records_with_the_same_words_are_a_cause_each()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        var othersA = Project("OthersA", "public interface IOutA<out T> { } public class ItemA : IMissing { }" + marker, true, detail);
        var othersB = Project("OthersB", "public interface IOutB<out T> { } public class ItemB : IMissing { }" + marker, true, detail);
        var valuesA = Project("ValuesA", "public sealed record EntryA(int N) : IOutA<ItemA>; public sealed record Holder(EntryA E) { " +
            "public Holder(IOutA<System.IDisposable> e) : this(new EntryA(0)) { } }" + marker, true, othersA, detail);
        var valuesB = Project("ValuesB", "public sealed record EntryB(int N) : IOutB<ItemB>; public sealed record Keeper(EntryB E) { " +
            "public Keeper(IOutB<System.IDisposable> e) : this(new EntryB(0)) { } }" + marker, true, othersB, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            othersA, othersB, valuesA, valuesB);
        const string words = " does not compile here: CS0246: The type or namespace name 'IMissing' could not be found (are you missing a " +
            "using directive or an assembly reference?)";

        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
        Assert.Equal(
            [
                "Holder, in ValuesA: The generated call that constructs Holder" + words + SaidBy("each of OthersA and OthersB"),
                "Keeper, in ValuesB: The generated call that constructs Keeper" + words + SaidBy("each of OthersA and OthersB"),
            ],
            await Messages(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A project referenced twice, once globally and once through an extern alias, is one project: its build is named
    // once.
    [Fact]
    public async Task A_project_two_references_name_is_named_once()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        var others = Project("Others", "public interface IOut<out T> { } public class Item : IMissing { }" + marker, true, detail);
        var values = Project("Values", "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker, true, others, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            others, others.WithAliases(["Aliased"]), values);

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or namespace " +
            "name 'IMissing' could not be found (are you missing a using directive or an assembly reference?)" + SaidBy("Others"),
            await Message(compilation));
    }

    // A broken project the contract's project does not reference gives the call no CS0246: the call cannot read its
    // types at all, and says which assembly to reference.
    [Fact]
    public async Task A_broken_project_the_contract_s_project_does_not_reference_is_named_by_the_compiler()
    {
        var detail = Library("Detail", DetailTypes);
        const string marker = " public class Marker { public Detail? Item => null; }";
        var others = Project("Others", "public interface IOut<out T> { } public class Item : IMissing { }" + marker, true, detail);
        var values = Project("Values", "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { " +
            "public Holder(IOut<System.IDisposable> e) : this(new Entry(0)) { } }" + marker, true, others, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: CS0012: The type 'IOut<>' is " +
            "defined in an assembly that is not referenced. You must add a reference to assembly 'Others, Version=0.0.0.0, Culture=neutral, " +
            "PublicKeyToken=null'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    private static async Task<string[]> Messages(Compilation compilation) =>
        [.. (await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken))
            .Select(diagnostic => (diagnostic.Location.SourceSpan.Start, Message: diagnostic.GetMessage(CultureInfo.InvariantCulture)))
            .OrderBy(diagnostic => diagnostic.Start).ThenBy(diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .Select(diagnostic => diagnostic.Message)];

    // A type the version referenced forwards to an assembly the compilation does not reference: through an argument's
    // interface the call gives CS0012, which names the assembly forwarded to. Through a field, the call gives CS1068, or
    // CS1069 in a namespace, for a type it names, which the field's rule reads: that is the one cause, at its use.
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "")]
    [InlineData(true, "N")]
    [InlineData(false, "N")]
    public async Task A_type_forwarded_to_an_assembly_not_referenced_is_one_cause(bool compiled, string space)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var (declared, name) = space.Length == 0
            ? ("public interface IDetail { } public sealed record Moved(int N);", "")
            : ("namespace N { public interface IDetail { } public sealed record Moved(int N); }", "N.");
        var built = Library("Detail", declared);
        var moved = Library("Core", declared);
        var forwarder = Library("Detail", $"[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof({name}IDetail))] " +
            $"[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof({name}Moved))]", moved);
        foreach (var (types, call, wording) in new[]
        {
            ($"public sealed record Entry(int N) : {name}IDetail; " +
                "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }",
                "CS0012", "The generated call that constructs Holder does not compile here: CS0012: The type 'IDetail' is defined in an assembly that is not referenced. You must add a reference to assembly 'Core, "),
            ($"public sealed record Holder({name}Moved M) {{ public Holder(object value) : this(new {name}Moved(0)) {{ }} }}",
                space.Length == 0 ? "CS1068" : "CS1069", $"{name}Moved, which Values uses here, cannot be read: the compiler looked for it in the assembly Core."),
        })
        {
            var values = compiled ? Library("Values", types, built) : Project("Values", types, built);
            var compilation = Compile(Head + contract, values, forwarder);
            var complete = Generated.Run(compilation.AddReferences(moved));

            Assert.Contains(call, Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
            Assert.Empty(Errors(compilation));
            Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
            Assert.Contains(wording, await Message(compilation), StringComparison.Ordinal);
            Assert.Empty(Generated.Run(compilation).Files);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cycle_of_type_forwarders_in_an_overload_is_reported_at_the_decoding_use(bool compiled)
    {
        const string types = "public sealed record Holder(int N) { public Holder(Data.Detail d) : this(0) { } } public sealed record Keeper(Data.Detail D);";
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        const string forward = "[assembly: System.Runtime.CompilerServices.TypeForwardedTo(typeof(Data.Detail))]";
        const string declaration = "namespace Data { public sealed record Detail(int N); }";
        var detail = Library("Detail", declaration);
        var core = Library("Core", declaration);
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        var repaired = Generated.Run(Compile(Head + contract, values, Library("Detail", forward, core), core));
        Assert.Empty(Errors(repaired.Output));
        var fromDetail = Library("Detail", forward, core);
        var fromCore = Library("Core", forward, detail);
        var compilation = Compile(Head + contract, values, fromDetail, fromCore);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["CS0731"], Errors(compilation.AddSyntaxTrees(Assert.Single(repaired.GeneratedTrees))));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Contains("CS0731", await Message(compilation), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);

        var shared = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper next); }",
            values, fromDetail, fromCore);
        // The call's error names no declaration, so a field that needs the type is its own cause.
        Assert.Equal(["OAHU045 first", "OAHU045 next"], await Diagnostics(shared));
    }

    // A record obsolete as an error that the contract reaches only as another record's field: the call that builds it
    // gives CS0619, and so its cause is reported at the use, as any error of the call is, and no exporter is written.
    // Where the outer record is the contract's own, the compiler also reports CS0619 at its field, and the message is
    // redundant beside it; where it is referenced, the contract's source has no error, and the message is the only one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_obsolete_as_an_error_reached_as_a_field_is_the_call_s_cause(bool outerInSource)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Outer value); }";
        const string inner = "[System.Obsolete(\"Use another.\", true)] public sealed record Inner(int N);";
        var compilation = outerInSource
            ? Compile(Head + "public sealed record Outer(Inner I);\n" + contract, Library("Values", inner))
            : Compile(Head + contract, Library("Values", inner + " [System.Obsolete(\"Old.\")] public sealed record Outer(Inner I);"));

        Assert.Equal(outerInSource ? ["CS0619"] : [], Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Inner, in Values: The generated call that constructs Inner does not compile here: CS0619: 'Inner' is " +
            "obsolete: 'Use another.'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A union obsolete as an error that the contract reaches only as another record's field: the call that builds a case
    // names the union as the case's qualifier, where the compiler puts CS0619, and that is the call's cause.
    [Fact]
    public async Task A_union_obsolete_as_an_error_reached_as_a_field_is_its_case_s_call_s_cause()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Outer value); }", Library("Values",
            "[System.Obsolete(\"Use another.\", true)] public abstract record Shape { public sealed record Dot(int N) : Shape; } " +
            "[System.Obsolete(\"Old.\")] public sealed record Outer(Shape S);"));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Shape.Dot, in Values: The generated call that constructs Shape.Dot does not compile here: CS0619: 'Shape' " +
            "is obsolete: 'Use another.'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record whose constructor that takes its fields is obsolete as an error, its type's use legal: the contract's
    // source has no error, and the call that builds the record gives CS0619 on the whole creation, which is its cause.
    // The call is bound for a record with no other constructor too, as the attribute is one the rules do not read, a
    // linked module's included. That one has no parameter list: the rules read a positional record's fields from the
    // declaration's syntax when the compilation's assembly declares it, and a linked module's has none.
    [Theory]
    [InlineData("only that constructor, compiled")]
    [InlineData("another constructor, a project")]
    [InlineData("only that constructor, declared")]
    [InlineData("only that constructor, a linked module")]
    public async Task A_record_whose_field_constructor_is_obsolete_as_an_error_is_the_call_s_cause(string shape)
    {
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder value); }";
        const string positional = "[method: System.Obsolete(\"Use another.\", true)] public sealed record Holder(int N);";
        const string other = "[method: System.Obsolete(\"Use another.\", true)] public sealed record Holder(int N) " +
            "{ [System.Obsolete] public Holder(object o) : this(0) { } }";
        const string empty = "public sealed record Holder { [System.Obsolete(\"Use another.\", true)] public Holder() { } }";
        var linked = shape.EndsWith("a linked module", StringComparison.Ordinal);
        var compilation = shape switch
        {
            "only that constructor, compiled" => Compile(Head + contract, Library("Values", positional)),
            "another constructor, a project" => Compile(Head + contract, Project("Values", other)),
            "only that constructor, a linked module" => Compile(Head + contract, Module("Values", empty)),
            _ => Compile(Head + positional + "\n" + contract),
        };

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        var prefix = shape.EndsWith("declared", StringComparison.Ordinal) ? "" : linked ? "Holder, in Contracts: " : "Holder, in Values: ";
        Assert.Equal(prefix + "The generated call that constructs Holder does not compile here: CS0619: " +
            (linked ? "'Holder.Holder()'" : "'Holder.Holder(int)'") + " is obsolete: 'Use another.'.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A linked module's record whose constructors' parameters name a type the contract's project cannot read has that
    // lost type reported by the rules, once for each parameter. Its call, bound here for the [Obsolete] on the other
    // constructor, meets the same type in the optional parameter overload resolution weighs, CS0012: that is the cause
    // already reported, not another one.
    [Fact]
    public async Task A_linked_module_record_s_lost_parameter_type_is_not_reported_again_as_its_call_s_error()
    {
        const string holder = "public sealed record Holder { [System.Obsolete(\"Old.\")] public Holder() { } " +
            "public Holder(Detail d = default) : this() { } }";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Module("Values", holder, Library("Detail", DetailTypes)));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal("Holder.d, in Contracts: Detail, which Values.netmodule uses here, cannot be read: the compiler looked for " +
            "it in the assembly Detail. Reference that assembly from the contract's project, in a version that declares the type.",
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record obsolete as an error that the contract names is the compiler's error in the contract's own source, and the
    // call that builds it gives the same error: it is reported as any error of the call is, redundant beside the
    // compiler's, and no exporter is written. An experimental record the contract's source allows is allowed in the
    // generated file, which turns warnings off, and the exporter compiles.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_obsolete_as_an_error_is_the_call_s_cause_beside_the_compiler_s(bool compiled)
    {
        const string obsolete = "[System.Obsolete(\"Use another.\", true)] public sealed record Holder(int N) { public Holder(object value) : this(0) { } }";
        var stale = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", obsolete) : Project("Values", obsolete));

        Assert.Equal(["CS0619"], Errors(stale));
        Assert.Equal(["OAHU045 value"], await Diagnostics(stale));
        Assert.Equal("Holder, in Values: The generated call that constructs Holder does not compile here: CS0619: 'Holder' is " +
            "obsolete: 'Use another.'.", await Message(stale));
        Assert.Empty(Generated.Run(stale).Files);

        const string experimental = "[System.Diagnostics.CodeAnalysis.Experimental(\"OAHUTEST1\")] public sealed record Holder(int N) " +
            "{ public Holder(object value) : this(0) { } }";
        var allowed = Compile(Head + "#pragma warning disable OAHUTEST1\n[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", experimental) : Project("Values", experimental));
        var run = Generated.Run(allowed);

        Assert.Empty(Errors(allowed));
        Assert.Empty(await Diagnostics(allowed));
        Assert.Equal("ScreenExporter.g.cs", Assert.Single(run.Files).HintName);
        Assert.Empty(Errors(run.Output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_runtime_int_cannot_convert_to_a_byte_in_a_constructor_call(bool storage)
    {
        var detail = Library("Detail", DetailTypes);
        // An inline record struct makes the exporter pass storage slots. A class makes it pass reader calls.
        var entry = storage ? "readonly record struct" : "sealed record";
        var values = Library("Values", $"public {entry} Entry(int N) : IDetail; " +
            "public sealed record Holder(int N, Entry E) { public Holder(byte n, IDisposable e) : this(0, new Entry(0)) { } }", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        await TheCallDecides(compilation, detail, reads: false, "value");
    }

    [Theory]
    [InlineData("OahuCalls")]
    [InlineData("OahuCalls0")]
    public async Task A_probe_cannot_hide_a_referenced_type(string name)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", $"public sealed record {name}(int N) {{ public {name}(int n, Detail? d = null) : this(n) {{ }} }}", detail);
        var compilation = Compile(Head + $"[OahuContract] public interface IScreen {{ void Save({name} value); }}", values);

        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    [Theory]
    [InlineData(false, "Missing", null)]
    [InlineData(true, "Missing", null)]
    [InlineData(true, "Absent<int>.Nested", null)]
    [InlineData(true, "Absent<int>.First", "Absent<int>.Second")]
    public async Task One_broken_project_is_one_constructor_cause_with_either_symbol_representation(
        bool retarget, string missing, string? other)
    {
        var overload = other is null ? "" : $"public Holder({other} x, int n = 0) : this(0) {{ }}";
        var types = $"public sealed record Holder(int N) {{ public Holder({missing} m) : this(0) {{ }} {overload} }} " +
            "public sealed record Keeper(int N) { public Keeper(Absent m) : this(0) { } }";
        var project = retarget
            ? Project("Values", types + " public class Marker { public Detail? Item => null; }", true, Library("Detail", DetailTypes))
            : Project("Values", types, true);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper next); }", project);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.EndsWith(OwnErrors, await Message(compilation), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unrelated_project_error_does_not_own_a_version_mismatch(bool broken)
    {
        var before = Library("Detail", "public class Missing { }");
        var after = Library("Detail", "public class Other { }");
        var project = Project("Values", "public sealed record Holder(int N) { public Holder(Missing item) : this(0) { } }" +
            (broken ? " public class Marker { public Unrelated? M => null; }" : ""), broken, before);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", project, after);

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Contains("in a version that declares the type", await Message(compilation), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Fact]
    public async Task An_unrelated_name_clash_preserves_the_constructor_dependency()
    {
        var values = Library("Values", "public sealed record Holder(int N) { public Holder(int n, Detail? d = null) : this(n) { } }",
            Library("Detail", DetailTypes));
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); void First(A.Order a); void Second(B.Order b); } " +
            "namespace A { public sealed record Order(int N); } namespace B { public sealed record Order(int N); }", values);

        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // The call's error is the compiler's own, and names no declaration. A field that needs the type the error is about
    // is the field's cause, at its own use: the two are not matched, so each is reported.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_type_a_call_and_a_field_need_is_a_cause_at_each(bool throughInterface)
    {
        var detail = Library("Detail", "namespace Data { public interface IToken { } }");
        var types = "public sealed record Keeper(Data.IToken T); public sealed record Entry(int N) : Data.IToken; " +
            (throughInterface
                ? "public sealed record Holder(Entry E) { public Holder(IDisposable d) : this(new Entry(0)) { } }"
                : "public sealed record Holder(int N) { public Holder(int n, Data.IToken? d = null) : this(n) { } }");
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Second(Keeper next); }", Library("Values", types, detail));

        Assert.Equal(["OAHU045 first", "OAHU045 next"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [InlineData("IOut<Item>", "IOut<IDisposable>")]
    [InlineData("IOut<IOut<Item>>", "IOut<IOut<IDisposable>>")]
    [InlineData("IOut<Item>", "params IOut<IDisposable>[]")]
    [InlineData("IIn<IDisposable>", "IIn<Item>")]
    [InlineData("IOut<Item[]>", "IOut<IDisposable[]>")]
    [InlineData("IOut<Derived>", "IOut<IDisposable>")]
    public async Task A_variant_constructor_conversion_reads_the_missing_interface(string source, string target)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", "public interface IOut<out T> { } public interface IIn<in T> { } " +
            "public class Item : IDetail { } public class Derived : Item { } " +
            $"public sealed record Entry(int N) : {source}; public sealed record Holder(Entry E) " +
            $"{{ public Holder({target} value) : this(E: new Entry(0)) {{ }} }}", detail);

        await TheCallDecides(Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }", values), detail, reads: true, "first");
    }

    [Fact]
    public async Task An_ambiguous_short_name_in_one_compiler_error_does_not_create_two_causes()
    {
        var detail = Library("Detail", "namespace A { public interface ITag { } } namespace B { public interface ITag { } }");
        var values = Library("Values", "public sealed record First(int N) : A.ITag; public sealed record Second(int N) : B.ITag; " +
            "public sealed record Holder(First A, Second B) { public Holder(IDisposable a, Exception b) : this(new First(0), new Second(0)) { } }", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    // The helper may share its name with an extern alias: an alias is only ever followed by ::, and the helper never is.
    [Theory]
    [InlineData("")]
    [InlineData("namespace App { ")]
    public async Task An_extern_alias_of_the_helper_s_name_leaves_the_call_as_it_is(string space)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { public Holder(System.IDisposable value) : this(new Entry(0)) { } }", detail).WithAliases(["OahuCalls0"]);
        var compilation = Compile("extern alias OahuCalls0;\n" + Head + space +
            "[OahuContract] public interface IScreen { void Save(OahuCalls0::Holder value); }" + (space.Length > 0 ? " }" : ""), values);

        await TheCallDecides(compilation, detail, reads: true, "value");
    }

    // One error the compiler gives two calls in the same words, and which names no one declaration, is one cause.
    // Where a field needs one of the declarations it might name, the field's is its own cause: the call may need the
    // other one.
    [Fact]
    public async Task An_ambiguous_error_two_calls_share_is_one_cause_and_not_a_field_s()
    {
        var detail = Library("Detail", "namespace A { public interface ITag { } } namespace B { public interface ITag { } }");
        var values = Library("Values", "public sealed record First(int N) : A.ITag; public sealed record Second(int N) : B.ITag; " +
            "public sealed record Holder(First A, Second B) { public Holder(IDisposable a, Exception b) : this(new First(0), new Second(0)) { } } " +
            "public sealed record Other(First A, Second B) { public Other(IDisposable a, Exception b) : this(new First(0), new Second(0)) { } } " +
            "public sealed record Keeper(A.ITag T);", detail);
        var calls = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); void Keep(Other other); }", values);
        var field = Compile(Head + "[OahuContract] public interface IScreen { void Keep(Keeper next); void Save(Holder value); }", values);

        Assert.Equal(["OAHU045 value"], await Diagnostics(calls));
        Assert.Equal(["OAHU045 next", "OAHU045 value"], await Diagnostics(field));
        Assert.Empty(Generated.Run(calls).Files);
        Assert.Empty(Generated.Run(field).Files);
    }

    // A referenced project's compilation can give the call its own symbols, and the call then shows no error. Where the
    // compiler retargets the project, the call's error is CS0246. Either way the constructor the call could take is
    // named, with the project's errors to fix, in the same words. A constructor the generated code
    // cannot call is not one it could take, however the project's symbols reach the call.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_broken_project_s_constructor_is_one_the_call_could_take(bool retarget)
    {
        var detail = Library("Detail", DetailTypes);
        var marker = retarget ? " public class Marker { public Detail? Item => null; }" : "";
        var open = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }",
            retarget ? Project("Values", "public sealed record Holder(int N) { public Holder(Missing m) : this(0) { } }" + marker, true, detail)
                : Project("Values", "public sealed record Holder(int N) { public Holder(Missing m) : this(0) { } }", true));
        var closed = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }",
            retarget ? Project("Values", "public sealed record Holder(int N) { public Holder(object o) : this(0) { } private Holder(Missing m) : this(0) { } }" + marker, true, detail)
                : Project("Values", "public sealed record Holder(int N) { public Holder(object o) : this(0) { } private Holder(Missing m) : this(0) { } }", true));

        Assert.Equal(["OAHU045 first"], await Diagnostics(open));
        Assert.Equal(
            "Holder, in Values: Missing, which the constructor Holder.Holder(Missing) in Values takes, cannot be found in Values, so the type cannot be read, and Values does not compile." + OwnErrors,
            await Message(open));
        Assert.Empty(await Diagnostics(closed));
        Assert.Empty(Errors(Generated.Run(closed).Output));
        Assert.Single(Generated.Run(closed).Files);
    }

    // A constructor that takes __arglist after its parameters is one the call could take with one more argument than
    // it has parameters, so the call reads a type it takes. The constructor is refused, and the call of a record a rule
    // refuses reports nothing: the field that needs the type is its own cause, and while it is, the contract's other
    // problems are not read. Once the field is fixed, the record's own refusal is what is reported, and removing the
    // constructor removes the call's read too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_an_arglist_constructor_takes_is_read_by_the_call(bool callFirst)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", "public sealed record Holder(int N, int M) { public Holder(Detail d, __arglist) : this(0, 0) { } } " +
            "public sealed record Keeper(Detail D);", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " +
            (callFirst ? "void Save(Holder value); void Keep(Keeper next);" : "void Keep(Keeper next); void Save(Holder value);") + " }", values);
        var keeperFixed = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.Equal(["OAHU045 next"], await Diagnostics(compilation));
        Assert.Equal(["OAHU028 value"], await Diagnostics(keeperFixed));
        Assert.Empty(Generated.Run(compilation).Files);
        Assert.Empty(Generated.Run(keeperFixed).Files);
    }

    // A broken project's parameter type nested in a type the project cannot find: the call's error names the outer type,
    // which is the same broken declaration, so the project is one cause, once.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_nested_type_of_a_missing_type_is_its_broken_project_s_one_cause(bool retarget)
    {
        var detail = Library("Detail", DetailTypes);
        var types = "public sealed record Holder(int N) { public Holder(Absent<int>.Nested m) : this(0) { } }";
        var project = retarget
            ? Project("Values", types + " public class Marker { public Detail? Item => null; }", true, detail)
            : Project("Values", types, true);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }", project);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.EndsWith(OwnErrors, await Message(compilation), StringComparison.Ordinal);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A project's constructor that takes __arglist after as many parameters as the record has fields is one the call
    // could take with one more argument, so the call would read its signature in the project, where a type the project
    // itself cannot find is the project's cause. But the constructor is refused for its __arglist, and a project's
    // signature that the call of a refused record reads is that problem seen again: the refusal alone is reported, and
    // removing the constructor removes the read. With another count of parameters the call cannot reach it at all, and
    // the constructor is refused the same.
    [Theory]
    [InlineData("public sealed record Holder(int N, int M) { public Holder(Absent d, __arglist) : this(0, 0) { } }", "OAHU028 first")]
    [InlineData("public sealed record Holder(int N) { public Holder(Absent d, __arglist) : this(0) { } }", "OAHU028 first")]
    public async Task A_broken_project_s_vararg_constructor_is_read_only_where_the_call_could_reach_it(string types, string expected)
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); }", Project("Values", types, true));

        Assert.Empty(Errors(compilation));
        Assert.Equal([expected], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A project record refused for a constructor that takes __arglist and a type the project cannot find: the call of
    // a refused record reads nothing, its signature in the project included, so the refusal alone is reported.
    [Fact]
    public async Task A_refused_vararg_constructor_s_unresolved_project_signature_is_not_read()
    {
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            Project("Values", "public sealed record Holder(int N, int M) { public Holder(Missing item, __arglist) : this(0, 0) { } }", true));

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU028 value"], await Diagnostics(compilation));
        Assert.Equal("Holder.Holder(Missing, __arglist), in Values: Holder has the constructor Holder.Holder(Missing, __arglist), " +
            "which takes a variable argument list. No constructor of a contract record takes __arglist: generated code builds " +
            "the record through its constructors, and not every .NET runtime can call one that does.", await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    private static readonly Dictionary<string, string> ConversionPaths = new(StringComparer.Ordinal)
    {
        ["a contravariant type argument"] = "public interface IIn<in T> { } public sealed record Item(int N) : IDetail; " +
            "public sealed record Entry(int N) : IIn<IDisposable>; public sealed record Holder(Entry E) { public Holder(IIn<Item> e) : this(new Entry(0)) { } }",
        ["an array's element"] = "public interface IOut<out T> { } public sealed record Item(int N) : IDetail; " +
            "public sealed record Entry(int N) : IOut<Item[]>; public sealed record Holder(Entry E) { public Holder(IOut<IDisposable[]> e) : this(new Entry(0)) { } }",
        ["a base class's interface"] = "public interface IOut<out T> { } public abstract record Base(int N) : IDetail; public sealed record Item(int N) : Base(N); " +
            "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { public Holder(IOut<IDisposable> e) : this(new Entry(0)) { } }",
        ["a missing base class"] = "public interface IOut<out T> { } public sealed record Item(int N) : DetailRecord(N); " +
            "public sealed record Entry(int N) : IOut<Item>; public sealed record Holder(Entry E) { public Holder(IOut<IDisposable> e) : this(new Entry(0)) { } } " +
            "public sealed record Keeper(DetailRecord D);",
    };

    // A conversion the call checks can read the interfaces of a type an argument's type or a constructor's parameter
    // type reaches: through a contravariant type argument, an array's element, or a base class's interface. The call's
    // error is its cause, and a later field that needs the same type is the field's.
    [Theory]
    [InlineData("a contravariant type argument", true)]
    [InlineData("a contravariant type argument", false)]
    [InlineData("an array's element", true)]
    [InlineData("an array's element", false)]
    [InlineData("a base class's interface", true)]
    [InlineData("a base class's interface", false)]
    [InlineData("a missing base class", true)]
    [InlineData("a missing base class", false)]
    public async Task An_interface_a_conversion_reaches_is_read_by_the_call(string through, bool compiled)
    {
        var types = ConversionPaths[through];
        var detail = Library("Detail", DetailTypes);
        types += types.Contains("record Keeper(", StringComparison.Ordinal) ? "" : " public sealed record Keeper(IDetail D);";
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper next); }";
        var compilation = Compile(Head + contract, values);
        const string alone = "[OahuContract] public interface IScreen { void Save(Holder first); }";
        var complete = Generated.Run(Compile(Head + alone, values, detail));

        Assert.Contains("CS0012", Errors(Compile(Head + alone, values).AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 next"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_recursive_generic_constructor_parameter_does_not_prevent_reporting_a_missing_type(bool compiled)
    {
        var detail = Library("Detail", DetailTypes);
        const string types = """
            public interface ILink<T> { }
            public sealed class Link<T> : ILink<Link<Link<T>>> { }
            public sealed record Holder(int N)
            {
                public Holder(Detail value) : this(0) { }
                public Holder(Link<int> value) : this(0) { }
            }
            """;
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }", values);
        var complete = Generated.Run(compilation.AddReferences(detail));

        Assert.Empty(Errors(complete.Output));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["CS0012"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));

        // The analyzer reads no inheritance of its own to report the call's error, so a type whose interfaces never
        // stop expanding cannot hold it up.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(timeout.Token);
        Assert.Equal("OAHU045", Assert.Single(diagnostics).Id);
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [InlineData("DetailRecord", "IDisposable", true)]
    [InlineData("DetailRecord", "IDisposable", false)]
    [InlineData("DetailRecord[]", "IDisposable[]", true)]
    [InlineData("DetailRecord[]", "IDisposable[]", false)]
    [InlineData("IOut<DetailRecord>", "IOut<IDisposable>", true)]
    [InlineData("IOut<DetailRecord>", "IOut<IDisposable>", false)]
    public async Task A_missing_variant_type_argument_is_read_by_the_call(string source, string target, bool compiled)
    {
        var detail = Library("Detail", DetailTypes);
        var types = "public interface IOut<out T> { } " +
            $"public sealed record Entry(int N) : IOut<{source}>; public sealed record Holder(Entry E) " +
            $"{{ public Holder(IOut<{target}> item) : this(E: new Entry(0)) {{ }} }}";
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        const string alone = "[OahuContract] public interface IScreen { void Save(Holder first); }";
        await TheCallDecides(Compile(Head + alone, values), detail, reads: true, "first");
    }

    // A record the project declares is built by the same call, and its argument can come of a reference: the call reads
    // the argument's interfaces as it does a referenced record's. The named argument in the project's own constructor
    // initializer takes the primary constructor, so the project compiles; the generated call passes its argument by
    // position. With no other constructor, the call reads only the field, and the exporter is as it is.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_record_the_project_declares_is_called_as_a_referenced_one_is(bool compiled, bool overload)
    {
        var detail = Library("Detail", DetailTypes);
        const string entry = "public sealed record Entry(int N) : IDetail;";
        var values = compiled ? Library("Values", entry, detail) : Project("Values", entry, detail);
        var holder = overload
            ? "public sealed record Holder(Entry E)\n{\n    public Holder(System.IDisposable x) : this(E: new Entry(0)) { }\n}\n"
            : "public sealed record Holder(Entry E);\n";
        var compilation = Compile(Head + holder + "[OahuContract]\npublic interface IScreen\n{\n    void Save(Holder value);\n}", values);

        await TheCallDecides(compilation, detail, reads: overload, "value");
        if (overload)
        {
            Assert.Equal("The generated call that constructs Holder does not compile here: CS0012: The type 'IDetail' is defined in an " +
                "assembly that is not referenced. You must add a reference to assembly 'Detail, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null'.",
                await Message(compilation));
        }
    }

    // A record built against an assembly of the contract's assembly's name reads a type the project's source can declare.
    // Where it does, the call binds to it, and the exporter compiles: the call is bound with the project's source then.
    [Fact]
    public async Task A_type_the_contract_s_own_assembly_declares_is_read_from_its_source()
    {
        var built = Library("Contracts", "public interface IDetail { }");
        var values = Library("Values", "public sealed record Holder(int N) { public Holder(int n, IDetail? d = null) : this(n) { } }", built);
        var compilation = Compile(Head + "public interface IDetail { }\n[OahuContract] public interface IScreen { void Save(Holder value); }", values);

        Assert.Empty(Errors(compilation));
        Assert.Empty(await Diagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Single(run.Files);
        Assert.Empty(Errors(run.Output));
    }

    // A constructor internal to a referenced assembly is one the call can take where the assembly lets the contract's
    // assembly see it, by its public key too. The key is the project's whether its options or its source give it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_constructor_visible_to_the_contract_s_signed_assembly_is_read(bool keyInSource)
    {
        var key = typeof(Assert).Assembly.GetName().GetPublicKey()!;
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values",
            $"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Contracts, PublicKey={Convert.ToHexString(key)}\")]\n" +
            "public sealed record Entry(int N) : IDetail; " +
            "public sealed record Holder(Entry N) { internal Holder(System.IDisposable value) : this(new Entry(0)) { } }", detail);
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)
            .WithStrongNameProvider(new DesktopStrongNameProvider());
        var source = Head;
        if (keyInSource)
        {
            var file = Path.Combine(Path.GetTempPath(), $"oahu-{Guid.NewGuid():N}.snk");
            await File.WriteAllBytesAsync(file, key, TestContext.Current.CancellationToken);
            source = Head + $"[assembly: System.Reflection.AssemblyKeyFile(@\"{file}\")]\n[assembly: System.Reflection.AssemblyDelaySign(true)]\n";
        }
        else
        {
            options = options.WithPublicSign(true).WithCryptoPublicKey([.. key]);
        }

        var compilation = CSharpCompilation.Create("Contracts",
            [CSharpSyntaxTree.ParseText(source + "[OahuContract] public interface IScreen { void Save(Holder value); }", ValueDeclarationTests.Parse,
                cancellationToken: TestContext.Current.CancellationToken)],
            [.. ValueDeclarationTests.References, values], options);

        try
        {
            Assert.Equal(key, compilation.Assembly.Identity.PublicKey);
            await TheCallDecides(compilation, detail, reads: true, "value");
        }
        finally
        {
            if (keyInSource)
                File.Delete(source.Split('"')[1]);
        }
    }

    // CS7068 for a record the project declares is of an argument's type: what that type's assembly was built against
    // declared the type. The record's own assembly is the contract's, which was built against nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_project_without_an_argument_s_interface_is_named_for_a_record_the_project_declares(bool compiled)
    {
        const string contract = "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var built = Library("Detail", "public interface IDetail { }");
        var values = compiled ? Library("Values", "public sealed record Entry(int N) : IDetail;", built)
            : Project("Values", "public sealed record Entry(int N) : IDetail;", built);
        var compilation = Compile(Head + contract, values, Project("Detail", "public interface IOther { }"));
        var complete = Generated.Run(Compile(Head + contract, values, built));

        Assert.Equal(["CS7068"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
        Assert.Equal(
            "The generated call that constructs Holder does not compile here: CS7068: Reference to type 'IDetail' claims it is " +
            "defined in this assembly, but it is not defined in source or any added modules." + Undeclared,
            await Message(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // A record the project declares was built against nothing, and the compiler's words for CS7068 do not say which type
    // its call could not find: each record whose call cannot bind is a cause. Two records whose calls lost types of two
    // dependencies are two, and fixing one dependency leaves the other.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_two_projects_have_lost_is_a_cause_for_each_declared_record(bool compiled)
    {
        const string contract = "public sealed record Holder(EntryA E) { public Holder(System.IDisposable x) : this(E: new EntryA(0)) { } }\n" +
            "public sealed record Keeper(EntryB E) { public Keeper(System.IDisposable x) : this(E: new EntryB(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var builtA = Library("DetailA", "namespace N { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace N { public interface IDetail { } }");
        var a = Declared(compiled, "ValuesA", "public sealed record EntryA(int N) : N.IDetail;", builtA);
        var b = Declared(compiled, "ValuesB", "public sealed record EntryB(int N) : N.IDetail;", builtB);
        var complete = Generated.Run(Compile(Head + contract, a, b, builtA, builtB));
        var both = Compile(Head + contract, a, b, Project("DetailA", "public interface IOther { }"), Project("DetailB", "public interface IOther { }"));
        var one = Compile(Head + contract, a, b, builtA, Project("DetailB", "public interface IOther { }"));

        Assert.Equal(["CS7068"], Errors(both.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Empty(Errors(both));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(both));
        Assert.Equal(["OAHU045 second"], await Diagnostics(one));
        Assert.Empty(Generated.Run(both).Files);
    }

    // Two declared records whose calls fail for one lost type are a cause each: each names a call that fails, and one
    // version of the dependency fixes both. Whatever the records reach the lost type through, and whatever else their
    // calls pass, the record is the cause.
    [Theory]
    [InlineData("one assembly's two types", true)]
    [InlineData("one assembly's two types", false)]
    [InlineData("one base of the project's two types", true)]
    [InlineData("one base of the project's two types", false)]
    [InlineData("one interface of a third assembly", true)]
    [InlineData("one interface of a third assembly", false)]
    [InlineData("one type, and a healthy enum of another assembly", true)]
    [InlineData("one type, and a healthy enum of another assembly", false)]
    [InlineData("one type, and a type of a lost interface passed as itself", true)]
    [InlineData("one type, and a type of a lost interface passed as itself", false)]
    public async Task A_type_one_dependency_lost_is_a_cause_for_each_declared_record(string what, bool compiled)
    {
        var built = Library("Detail", "public interface IDetail { } public interface IExtra { }");
        var lost = Project("Detail", "public interface IOther { }");
        var (contract, references) = what switch
        {
            "one assembly's two types" => (
                "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
                "public enum Note { A }\n" +
                "public sealed record Keeper(Other E, int N, Note M) { public Keeper(System.IDisposable x, int n, Note m) : this(E: new Other(0), N: n, M: m) { } }",
                new[] { Declared(compiled, "Values", "public sealed record Entry(int N) : IDetail; public sealed record Other(int N) : IDetail;", built) }),
            "one base of the project's two types" => (
                "public sealed record InnerA(int N) : BaseS(N); public sealed record InnerB(int N) : BaseS(N);\n" +
                "public sealed record Holder(InnerA E) { public Holder(System.IDisposable x) : this(E: new InnerA(0)) { } }\n" +
                "public sealed record Keeper(InnerB E) { public Keeper(System.IDisposable x) : this(E: new InnerB(0)) { } }",
                new[] { Declared(compiled, "Shared", "public record BaseS(int N) : IDetail;", built) }),
            "one interface of a third assembly" => ThroughSharedInterface(compiled, built),
            "one type, and a healthy enum of another assembly" => (
                "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
                "public sealed record Keeper(Entry E, Flag F) { public Keeper(System.IDisposable x, Flag f) : this(E: new Entry(0), F: f) { } }",
                new[] { Declared(compiled, "Values", "public sealed record Entry(int N) : IDetail;", built), Library("Flags", "public enum Flag { A }") }),
            _ => (
                "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
                "public sealed record Keeper(Entry E, ExtraEntry X) { public Keeper(System.IDisposable x, ExtraEntry e) : this(E: new Entry(0), X: e) { } }",
                new[] { Declared(compiled, "Values", "public sealed record Entry(int N) : IDetail; public sealed record ExtraEntry(int N) : IExtra;", built) }),
        };
        var compilation = Compile(Head + contract + "\n[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }",
            [.. references, lost]);

        Assert.Empty(Errors(compilation));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(compilation));
    }

    private static (string, MetadataReference[]) ThroughSharedInterface(bool compiled, MetadataReference built)
    {
        var shared = Declared(compiled, "Shared", "public interface IShared : IDetail { }", built);
        return (
            "public sealed record Holder(EntryA E) { public Holder(System.IDisposable x) : this(E: new EntryA(0)) { } }\n" +
            "public sealed record Keeper(EntryB E) { public Keeper(System.IDisposable x) : this(E: new EntryB(0)) { } }",
            [Declared(compiled, "ValuesA", "public sealed record EntryA(int N) : IShared;", shared, built),
                Declared(compiled, "ValuesB", "public sealed record EntryB(int N) : IShared;", shared, built), shared]);
    }

    // Two declared records on bases of two dependencies' types, both lost: a cause each, and restoring one dependency
    // leaves the other's. A record that derives from another is refused once its types can be read, but not before.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_lost_through_a_declared_type_s_base_is_a_cause_for_each_record(bool compiled)
    {
        const string contract = "public sealed record InnerA(int N) : BaseA(N); public sealed record InnerB(int N) : BaseB(N);\n" +
            "public sealed record Holder(InnerA E) { public Holder(System.IDisposable x) : this(E: new InnerA(0)) { } }\n" +
            "public sealed record Keeper(InnerB E) { public Keeper(System.IDisposable x) : this(E: new InnerB(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var builtA = Library("DetailA", "namespace N { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace N { public interface IDetail { } }");
        var a = Declared(compiled, "ValuesA", "public record BaseA(int N) : N.IDetail;", builtA);
        var b = Declared(compiled, "ValuesB", "public record BaseB(int N) : N.IDetail;", builtB);
        var lostB = Project("DetailB", "public interface IOther { }");
        var both = Compile(Head + contract, a, b, Project("DetailA", "public interface IOther { }"), lostB);

        Assert.Empty(Errors(both));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(both));
        Assert.Equal(["OAHU045 second"], await Diagnostics(Compile(Head + contract, a, b, builtA, lostB)));
    }

    // A record whose call reaches a lost type of one dependency, and another record whose call reaches that one and a
    // lost type of another: a cause each, one per record, and restoring the second dependency leaves both.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_reaching_another_record_s_lost_type_and_more_is_its_own_cause(bool compiled)
    {
        const string contract = "public sealed record Holder(EntryA E) { public Holder(System.IDisposable x) : this(E: new EntryA(0)) { } }\n" +
            "public sealed record Keeper(EntryA E, EntryB F) { public Keeper(System.IDisposable x, EntryB f) : this(E: new EntryA(0), F: f) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var builtA = Library("DetailA", "namespace A { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace B { public interface IDetail { } }");
        var values = Declared(compiled, "Values",
            "public sealed record EntryA(int N) : A.IDetail; public sealed record EntryB(int N) : B.IDetail;", builtA, builtB);
        var lostA = Project("DetailA", "public interface IOther { }");

        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(Compile(Head + contract, values, lostA, Project("DetailB", "public interface IOther { }"))));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(Compile(Head + contract, values, lostA, builtB)));
    }

    // One assembly's two types, each with an interface of another dependency, both lost: two records, two causes.
    // Restoring one dependency leaves the other's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_types_one_assembly_lost_from_two_dependencies_are_two_causes(bool compiled)
    {
        const string contract = "public sealed record Holder(EntryA E) { public Holder(System.IDisposable x) : this(E: new EntryA(0)) { } }\n" +
            "public sealed record Keeper(EntryB E) { public Keeper(System.IDisposable x) : this(E: new EntryB(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper second); }";
        var builtA = Library("DetailA", "namespace A { public interface IDetail { } }");
        var builtB = Library("DetailB", "namespace B { public interface IDetail { } }");
        var values = Declared(compiled, "Values",
            "public sealed record EntryA(int N) : A.IDetail; public sealed record EntryB(int N) : B.IDetail;", builtA, builtB);
        var lostA = Project("DetailA", "public interface IOther { }");
        var lostB = Project("DetailB", "public interface IOther { }");
        var both = Compile(Head + contract, values, lostA, lostB);

        Assert.Empty(Errors(both));
        Assert.Equal(["OAHU045 first", "OAHU045 second"], await Diagnostics(both));
        Assert.Equal(["OAHU045 second"], await Diagnostics(Compile(Head + contract, values, builtA, lostB)));
        Assert.Equal(["OAHU045 first"], await Diagnostics(Compile(Head + contract, values, lostA, builtB)));
    }

    // One record whose call reaches two lost types is one cause, though the compiler gives the call an error in other
    // words for each: the message has the first of them, by place in the generated file and then by the compiler's
    // words, and restoring that type shows the next. Of two dependencies, or of one.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task A_record_reaching_two_lost_types_is_one_cause(bool compiled, bool twoDependencies)
    {
        const string contract = "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder value); }";
        var builtA = Library("DetailA", "namespace A { public interface IDetail { } }" + (twoDependencies ? "" : " namespace B { public interface IExtra { } }"));
        var builtB = Library("DetailB", "namespace B { public interface IExtra { } }");
        var values = twoDependencies
            ? Declared(compiled, "Values", "public sealed record Entry(int N) : B.IExtra, A.IDetail;", builtA, builtB)
            : Declared(compiled, "Values", "public sealed record Entry(int N) : B.IExtra, A.IDetail;", builtA);
        var both = twoDependencies
            ? Compile(Head + contract, values, Project("DetailA", "public interface IOther { }"), Project("DetailB", "public interface IOther { }"))
            : Compile(Head + contract, values, Project("DetailA", "public interface IOther { }"));
        var complete = twoDependencies ? Generated.Run(Compile(Head + contract, values, builtA, builtB)) : Generated.Run(Compile(Head + contract, values, builtA));
        var said = both.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees)).GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(error => error.Id == "CS7068").Select(error => error.GetMessage(CultureInfo.InvariantCulture)).Distinct().Count();

        Assert.Equal(2, said);
        Assert.Empty(Errors(both));
        Assert.Equal(["OAHU045 value"], await Diagnostics(both));
        Assert.Contains("CS7068: Reference to type 'IDetail' claims", await Message(both), StringComparison.Ordinal);
        var next = twoDependencies
            ? Compile(Head + contract, values, builtA, Project("DetailB", "public interface IOther { }"))
            : Compile(Head + contract, values, Project("DetailA", "namespace A { public interface IDetail { } }"));
        Assert.Equal(["OAHU045 value"], await Diagnostics(next));
        Assert.Contains("CS7068: Reference to type 'IExtra' claims", await Message(next), StringComparison.Ordinal);
    }

    // A type with an interface that expands without end, each base a new constructed type, beside a lost interface:
    // the cause is the record's, read from no walk of the types, and the analysis completes.
    [Theory(Timeout = 30_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expanding_generic_interface_beside_a_lost_one_is_one_cause(bool compiled)
    {
        const string contract = "public sealed record Holder(Entry E) { public Holder(System.IDisposable x) : this(E: new Entry(0)) { } }\n" +
            "[OahuContract] public interface IScreen { void Save(Holder value); }";
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var built = Library("Detail", "public interface IDetail { }");
        var values = Declared(compiled, "Values", "public interface IBridge<T> { } public interface IGrow<T> : IBridge<IGrow<IGrow<T>>> { }\n" +
            "public sealed record Entry(int N) : IDetail, IGrow<int>;", built);
        var compilation = Compile(Head + contract, values, Project("Detail", "public interface IOther { }"));
        var complete = Generated.Run(Compile(Head + contract, values, built));

        Assert.Equal(["CS7068"], Errors(compilation.AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Equal(["OAHU045 value"], await Diagnostics(compilation));
    }

    private static MetadataReference Declared(bool compiled, string name, string types, params MetadataReference[] more) =>
        compiled ? Library(name, types, more) : Project(name, types, more);

    // A global using alias of an extern alias's name: the generated file declares the extern alias in the contract's
    // namespace, where the global alias is not, and the call is bound as the file has it.
    [Theory]
    [InlineData("the issue's shape", true)]
    [InlineData("an object parameter", false)]
    public async Task A_global_alias_of_an_extern_alias_s_name_leaves_the_call_as_it_is(string what, bool reads)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", ThroughInterfaces.Single(row => row.What == what).Types, detail).WithAliases(["Models"]);
        var compilation = CSharpCompilation.Create("Contracts",
            [
                CSharpSyntaxTree.ParseText("global using Models = System.Text;", ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(Head + "namespace App { extern alias Models; [OahuContract] public interface IScreen { void Save(Models::Holder value); } }",
                    ValueDeclarationTests.Parse, cancellationToken: TestContext.Current.CancellationToken),
            ],
            [.. ValueDeclarationTests.References, values],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        await TheCallDecides(compilation, detail, reads, "value");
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
