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
        Assert.Equal(["OAHU045 first"], await Diagnostics(shared));
    }

    // An error of the call that does not say a type cannot be read is not the call's to report. A record obsolete as an
    // error is the compiler's error in the contract's own source, as on main, where the exporter it writes has it too.
    // An experimental record the contract's source allows is allowed in the generated file, which turns warnings off,
    // and the exporter compiles.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_error_of_the_call_that_reads_every_type_is_not_the_call_s(bool compiled)
    {
        const string obsolete = "[System.Obsolete(\"Use another.\", true)] public sealed record Holder(int N) { public Holder(object value) : this(0) { } }";
        var stale = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder value); }",
            compiled ? Library("Values", obsolete) : Project("Values", obsolete));

        Assert.Equal(["CS0619"], Errors(stale));
        Assert.Empty(await Diagnostics(stale));
        Assert.Equal(["CS0619"], Errors(Generated.Run(stale).Output));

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_namespaced_type_needed_by_a_call_and_a_field_is_one_definition(bool throughInterface)
    {
        var detail = Library("Detail", "namespace Data { public interface IToken { } }");
        var types = "public sealed record Keeper(Data.IToken T); public sealed record Entry(int N) : Data.IToken; " +
            (throughInterface
                ? "public sealed record Holder(Entry E) { public Holder(IDisposable d) : this(new Entry(0)) { } }"
                : "public sealed record Holder(int N) { public Holder(int n, Data.IToken? d = null) : this(n) { } }");
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Second(Keeper next); }", Library("Values", types, detail));

        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    [Theory]
    [InlineData("namespace Data { public class Token<T> { } }", "Data.Token")]
    [InlineData("public class Outer { public class Token<T> { } }", "Outer.Token")]
    public async Task Different_arguments_of_one_missing_generic_definition_are_one_cause(string declaration, string token)
    {
        var detail = Library("Detail", declaration);
        var values = Library("Values", $"public sealed record Holder(int N) {{ public Holder({token}<int> item) : this(0) {{ }} }} " +
            $"public sealed record Keeper({token}<string> Item);", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Next(Keeper next); }", values);

        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
    }

    [Theory]
    [InlineData("IOut<Item>", "IOut<IDisposable>")]
    [InlineData("IOut<IOut<Item>>", "IOut<IOut<IDisposable>>")]
    [InlineData("IOut<Item>", "params IOut<IDisposable>[]")]
    [InlineData("IIn<IDisposable>", "IIn<Item>")]
    [InlineData("IOut<Item[]>", "IOut<IDisposable[]>")]
    [InlineData("IOut<Derived>", "IOut<IDisposable>")]
    public async Task A_variant_constructor_conversion_and_a_field_share_the_missing_interface(string source, string target)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", "public interface IOut<out T> { } public interface IIn<in T> { } " +
            "public class Item : IDetail { } public class Derived : Item { } " +
            $"public sealed record Entry(int N) : {source}; public sealed record Holder(Entry E) " +
            $"{{ public Holder({target} value) : this(E: new Entry(0)) {{ }} }} public sealed record Keeper(IDetail D);", detail);
        const string contract = "[OahuContract] public interface IScreen { void Save(Holder first);";
        var call = Compile(Head + contract + " }", values);
        await TheCallDecides(call, detail, reads: true, "first");

        var both = Compile(Head + contract + " void Keep(Keeper next); }", values);
        Assert.Equal(["OAHU045 first"], await Diagnostics(both));
        Assert.Empty(Generated.Run(both).Files);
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

    // A referenced project's compilation can give the call its own symbols, and the call then shows no error: the
    // constructor the call could take is named, with the project's errors to fix. A constructor the generated code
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
        Assert.Equal(retarget
            ? "Holder, in Values: The generated call that constructs Holder does not compile here: CS0246: The type or namespace name 'Missing' could not be found (are you missing a using directive or an assembly reference?)" + OwnErrors
            : "Holder, in Values: Missing, which the constructor Holder.Holder(Missing) in Values takes, cannot be found in Values, so the type cannot be read, and Values does not compile." + OwnErrors,
            await Message(open));
        Assert.Empty(await Diagnostics(closed));
        Assert.Empty(Errors(Generated.Run(closed).Output));
        Assert.Single(Generated.Run(closed).Files);
    }

    // A constructor that takes __arglist after its parameters is one the call could take with one more argument than
    // it has parameters: a type it takes is the one a field also needs, one cause, at the first use of either.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_type_an_arglist_constructor_and_a_field_need_is_one_cause(bool callFirst)
    {
        var detail = Library("Detail", DetailTypes);
        var values = Library("Values", "public sealed record Holder(int N, int M) { public Holder(Detail d, __arglist) : this(0, 0) { } } " +
            "public sealed record Keeper(Detail D);", detail);
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { " +
            (callFirst ? "void Save(Holder value); void Keep(Keeper next);" : "void Keep(Keeper next); void Save(Holder value);") + " }", values);

        Assert.Equal([callFirst ? "OAHU045 value" : "OAHU045 next"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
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
    // type reaches: through a contravariant type argument, an array's element, or a base class's interface. The
    // interface the call needs is the one a later field needs: one cause, at the call's use.
    [Theory]
    [InlineData("a contravariant type argument", true)]
    [InlineData("a contravariant type argument", false)]
    [InlineData("an array's element", true)]
    [InlineData("an array's element", false)]
    [InlineData("a base class's interface", true)]
    [InlineData("a base class's interface", false)]
    [InlineData("a missing base class", true)]
    [InlineData("a missing base class", false)]
    public async Task An_interface_a_conversion_reaches_is_the_cause_a_field_shares(string through, bool compiled)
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
        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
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

        // Before the diagnostic can be reported, the walk must finish expanding Link's interface declaration.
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
    public async Task A_missing_variant_type_argument_is_the_cause_a_field_shares(string source, string target, bool compiled)
    {
        var detail = Library("Detail", DetailTypes);
        var types = "public interface IOut<out T> { } " +
            $"public sealed record Entry(int N) : IOut<{source}>; public sealed record Holder(Entry E) " +
            $"{{ public Holder(IOut<{target}> item) : this(E: new Entry(0)) {{ }} }} public sealed record Keeper(DetailRecord D);";
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        const string alone = "[OahuContract] public interface IScreen { void Save(Holder first); }";
        await TheCallDecides(Compile(Head + alone, values), detail, reads: true, "first");

        var both = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper next); }", values);
        Assert.Equal(["OAHU045 first"], await Diagnostics(both));
        Assert.Empty(Generated.Run(both).Files);
    }

    // Only a constructor generated code may call is one the call converts its arguments for: a private one's parameter
    // types lead to no candidate, so an interface of the same short name they reach makes no ambiguity. A project's
    // compilation shows its private constructors, where metadata leaves them out.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_private_constructor_s_types_are_not_candidates_of_the_call(bool compiled)
    {
        var detail = Library("Detail", "namespace A { public interface ITag { } } namespace B { public interface ITag { } }");
        const string types = "public interface IOut<out T> { } public sealed record Item(int N) : A.ITag; " +
            "public sealed record Other(int N) : B.ITag; public sealed record Entry(int N) : IOut<Item>; " +
            "public sealed record Holder(Entry E) { public Holder(IOut<IDisposable> e) : this(new Entry(0)) { } private Holder(Other o) : this(new Entry(0)) { } } " +
            "public sealed record Keeper(A.ITag T);";
        var values = compiled ? Library("Values", types, detail) : Project("Values", types, detail);
        const string alone = "[OahuContract] public interface IScreen { void Save(Holder first); }";
        var compilation = Compile(Head + "[OahuContract] public interface IScreen { void Save(Holder first); void Keep(Keeper next); }", values);
        var complete = Generated.Run(Compile(Head + alone, values, detail));

        Assert.Equal(["CS0012"], Errors(Compile(Head + alone, values).AddSyntaxTrees(Assert.Single(complete.GeneratedTrees))));
        Assert.Equal(["OAHU045 first"], await Diagnostics(compilation));
        Assert.Empty(Generated.Run(compilation).Files);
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
