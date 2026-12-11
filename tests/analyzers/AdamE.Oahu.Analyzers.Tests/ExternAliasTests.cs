using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A contract value of an assembly the project references only by an extern alias: nothing names it from
/// <c>global::</c>, so generated C# names it from the alias and declares the alias, and the file compiles.
/// </summary>
public sealed class ExternAliasTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    private const string Values = """
        namespace Lib;

        public sealed record Point(int X, int Y);

        public abstract record Shape
        {
            public sealed record Circle(int Radius) : Shape;

            public sealed record Square(Point Corner) : Shape;
        }

        public enum Mood { Calm, Busy }

        public static class Outer
        {
            public sealed record Inner(Mood Mood);
        }

        public sealed record Row(string Key, string Text) : AdamE.Oahu.IOahuKeyed;
        """;

    private const string TypeOfExporterName = "namespace App;\npublic class ScreenExporter { public sealed record Point(int X, int Y); }";

    private const string NamespaceOfExporterName = "namespace App.ScreenExporter;\npublic sealed record Point(int X, int Y);";

    private const string TypeOfOtherExporterName = "namespace App;\npublic class OtherExporter { public sealed record Point(int X, int Y); }";

    // Every kind of value from the aliased assembly: a record, a union and its cases, an enum, a nested record and a
    // keyed list's row, sent and taken. The alias is declared once, inside the exporter's namespace and before its
    // class, where a global using alias of the same name does not hide it.
    [Fact]
    public void Each_value_of_an_assembly_referenced_only_by_an_alias_is_named_from_the_alias()
    {
        var (run, model) = Generate(
            """
            extern alias Models;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen
            {
                IOahuState<Models::Lib.Point> At { get; }
                IOahuState<Models::Lib.Shape> Shape { get; }
                IOahuEvents<Models::Lib.Mood> Mood { get; }
                IOahuState<Models::Lib.Outer.Inner> Inner { get; }
                IOahuKeyedList<Models::Lib.Row> Rows { get; }
                void Move(Models::Lib.Point to);
                void Pick(Models::Lib.Shape shape);
            }
            """,
            Library("Lib", Values, "Models"));

        Assert.Equal(["@Models"], model.ExternAliases);
        Assert.Equal(
            [
                ("Point", "@Models::Lib.Point"), ("Shape", "@Models::Lib.Shape"), ("Mood", "@Models::Lib.Mood"),
                ("Inner", "@Models::Lib.Outer.Inner"), ("Row", "@Models::Lib.Row"),
            ],
            model.Types.Select(type => (type.Name, type.QualifiedName)));
        Assert.Equal(
            ["@Models::Lib.Shape.Circle", "@Models::Lib.Shape.Square"],
            model.Types.Single(type => type.Name == "Shape").Cases.Select(@case => @case.QualifiedName));
        Assert.Equal("global::App.IScreen", model.QualifiedName);

        var text = Assert.Single(run.Files).Text;
        Assert.Equal(1, Count(text, "extern alias @Models;"));
        Assert.Contains("    extern alias @Models;\n\n    /// <summary>", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(text.IndexOf("namespace App", StringComparison.Ordinal) < text.IndexOf("extern alias @Models;", StringComparison.Ordinal));
        Assert.True(text.IndexOf("extern alias @Models;", StringComparison.Ordinal) < text.IndexOf("class ScreenExporter", StringComparison.Ordinal));
        Assert.DoesNotContain("global::Lib.", text, StringComparison.Ordinal);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A reference whose aliases include global is named from global::, as one without aliases is, and the file declares
    // no alias. One with several aliases and not global is named from the first of them in ordinal order.
    [Theory]
    [InlineData("", "Lib.Point", "global::Lib.Point", "")]
    [InlineData("global,Models", "Models::Lib.Point", "global::Lib.Point", "")]
    [InlineData("Models,global", "Lib.Point", "global::Lib.Point", "")]
    [InlineData("Zeta,Alpha", "Zeta::Lib.Point", "@Alpha::Lib.Point", "@Alpha")]
    public void The_reference_decides_how_its_values_are_named(string aliases, string used, string named, string declared)
    {
        string[] split = aliases.Length == 0 ? [] : aliases.Split(',');
        var externs = string.Concat(split.Where(alias => alias != "global").Select(alias => $"extern alias {alias};\n"));
        var (run, model) = Generate(
            externs + "USINGS\nnamespace App;\n[OahuContract] public interface IScreen { IOahuState<" + used + "> At { get; } }",
            Library("Lib", Values, split));

        Assert.Equal(named, Assert.Single(model.Types).QualifiedName);
        Assert.Equal(declared.Length == 0 ? [] : [declared], model.ExternAliases);
        Assert.Equal(declared.Length == 0 ? 0 : 1, Count(Assert.Single(run.Files).Text, "extern alias "));
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // Two assemblies that declare one full name, each referenced only by its own alias: global:: names neither, and
    // adding global to one reference's aliases would make the name ambiguous wherever both are global. The value is
    // named from the alias of the assembly it is of, whichever of the two the contract uses, and the project's own code
    // uses the other.
    [Theory]
    [InlineData("First", "Second")]
    [InlineData("Second", "First")]
    public void A_full_name_two_assemblies_declare_is_named_from_the_alias_of_the_one_used(string used, string other)
    {
        var (run, model) = Generate(
            $$"""
            extern alias First;
            extern alias Second;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<{{used}}::Lib.Item> At { get; } }
            public static class Elsewhere { public static {{other}}::Lib.Item? None() => null; }
            """,
            Library("First", "namespace Lib;\npublic sealed record Item(int Count);", "First"),
            Library("Second", "namespace Lib;\npublic sealed record Item(bool On);", "Second"));

        Assert.Equal($"@{used}::Lib.Item", Assert.Single(model.Types).QualifiedName);
        Assert.Equal(["@" + used], model.ExternAliases);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A contract that uses two aliased assemblies declares both, each once, in ordinal order.
    [Fact]
    public void Two_aliased_assemblies_are_declared_each_once_in_ordinal_order()
    {
        var (run, model) = Generate(
            """
            extern alias Beta;
            extern alias Alpha;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen
            {
                IOahuState<Beta::B.Second> Second { get; }
                IOahuState<Alpha::A.First> First { get; }
                void Take(Beta::B.Second second);
            }
            """,
            Library("B", "namespace B;\npublic sealed record Second(int N);", "Beta"),
            Library("A", "namespace A;\npublic sealed record First(int N);", "Alpha"));

        Assert.Equal(["@Alpha", "@Beta"], model.ExternAliases);
        var text = Assert.Single(run.Files).Text;
        Assert.Contains("extern alias @Alpha;\n    extern alias @Beta;\n", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A compiled assembly, as a build references another project's, with the aliases given.
    // Two assemblies declare Lib.Point, and one qualifier reaches both, so it names neither. The first assembly has
    // another alias, which the contract uses, and which reaches it alone.
    [Theory]
    [InlineData("Alpha,Zeta", "Alpha")]
    [InlineData("global,Zeta", "")]
    public void A_qualifier_that_reaches_two_types_of_the_full_name_is_passed_over(string first, string second)
    {
        var (run, model) = Generate(
            """
            extern alias Zeta;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Zeta::Lib.Point> At { get; } }
            """,
            Library("First", "namespace Lib;\npublic sealed record Point(int X);", Split(first)),
            Library("Second", "namespace Lib;\npublic sealed record Point(bool On);", Split(second)));

        Assert.Equal("@Zeta::Lib.Point", Assert.Single(model.Types).QualifiedName);
        Assert.Equal(["@Zeta"], model.ExternAliases);
        run.AssertCompilesClean();
    }

    // Two default references declare Lib.Point, and the contract reaches one through a field of a record, never naming
    // it. No qualifier names it, so the contract has a problem and no exporter, in either order of the references.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_type_no_qualifier_names_alone_is_a_problem(bool reversed)
    {
        var first = Image("First", "namespace Lib;\npublic sealed record Point(int X);");
        MetadataReference[] references =
        [
            Reference(first),
            Library("Second", "namespace Lib;\npublic sealed record Point(bool On);"),
            Library("Hold", "namespace Hold;\npublic sealed record Holder(Lib.Point P);", [Reference(first)]),
        ];
        var compilation = Compilation(
            """
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Hold.Holder> Held { get; } }
            """,
            reversed ? [.. references.Reverse()] : references);

        var (model, problems, _) = Build(compilation);

        Assert.Null(model);
        Assert.Equal([(ContractRules.QualifiedNames, "Lib.Point")], problems.Select(problem => (problem.Rule, problem.Symbol.ToDisplayString())));
        Assert.Empty(Generated.Run(compilation).Files);
    }

    // An alias is written verbatim, with @, where the file declares it and wherever it names a type: in a switch label
    // of a union's cases and in a parameter's declaration, where a contextual keyword such as not or scoped would
    // change how C# reads it. A plain alias binds the same with @.
    [Theory]
    [InlineData("class")]
    [InlineData("not")]
    [InlineData("_")]
    [InlineData("scoped")]
    [InlineData("partial")]
    [InlineData("var")]
    [InlineData("Models")]
    public void An_alias_is_written_verbatim(string alias)
    {
        var (run, model) = Generate(
            $$"""
            extern alias @{{alias}};
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<@{{alias}}::Lib.Shape> Shape { get; } void Pick(@{{alias}}::Lib.Shape shape); }
            """,
            Library("Lib", Values, alias));

        Assert.Equal($"@{alias}::Lib.Shape", model.Types.Single(type => type.Name == "Shape").QualifiedName);
        Assert.Equal([$"@{alias}"], model.ExternAliases);
        var text = Assert.Single(run.Files).Text;
        Assert.Contains($"extern alias @{alias};", text, StringComparison.Ordinal);
        Assert.Contains($"case @{alias}::Lib.Shape.Circle ", text, StringComparison.Ordinal);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A reference that lists global as an alias beside one with no alias, both declaring Lib.Point: global:: reaches
    // both, and @global, an alias of the references that list global alone, reaches the first. It is tried after
    // global:: and the other aliases, and the file declares it, in the namespace or at file scope.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reference_that_lists_global_is_named_from_at_global_when_global_reaches_two(bool inNamespace)
    {
        var compilation = Compilation(
            "extern alias @global;\nUSINGS\n" + (inNamespace ? "namespace App;\n" : "") +
            "[OahuContract] public interface IScreen { IOahuState<@global::Lib.Point> At { get; } }",
            [Library("First", Values, "global"), Library("Second", "namespace Lib;\npublic sealed record Point(bool On);")]);

        var (run, model) = Generate(compilation, inNamespace ? "App.IScreen" : "IScreen");

        Assert.Equal("@global::Lib.Point", Assert.Single(model.Types).QualifiedName);
        Assert.Equal(["@global"], model.ExternAliases);
        Assert.Contains("extern alias @global;", Assert.Single(run.Files).Text, StringComparison.Ordinal);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // @global is tried after the other aliases, even one that comes after global in ordinal order: the reference that
    // lists global and zeta is named from zeta.
    [Fact]
    public void At_global_is_tried_after_the_other_aliases()
    {
        var compilation = GeneratorCompilations.Create(["namespace App;\npublic sealed class Unused;"])
            .AddReferences(Library("First", Values, "global", "zeta"), Library("Second", "namespace Lib;\npublic sealed record Point(bool On);"));
        var point = compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
            .Single(assembly => assembly.Name == "First").GetTypeByMetadataName("Lib.Point")!;

        Assert.Equal("@zeta::Lib.Point", ContractValues.Create(compilation)!.QualifiedName(point, atFileScope: false, TestContext.Current.CancellationToken));
    }

    // A global using alias named like an extern alias does not hide the extern alias the file declares in its namespace.
    [Fact]
    public void An_alias_a_global_using_has_is_declared_in_the_namespace()
    {
        var (run, model) = Generate(
            Compilation(
                """
                USINGS
                namespace App;
                extern alias Models;
                [OahuContract] public interface IScreen { IOahuState<Models::Lib.Point> At { get; } }
                """,
                [Library("Lib", Values, "Models")],
                "global using Models = System.String;"));

        Assert.Equal("@Models::Lib.Point", Assert.Single(model.Types).QualifiedName);
        run.AssertCompilesClean();
    }

    // A contract in the global namespace has its exporter there, so the file declares the alias at file scope. There a
    // global using alias of that name would collide with it, and the type has no name: a problem, not a file that fails.
    [Theory]
    [InlineData("Models", false)]
    [InlineData("Models", true)]
    [InlineData("OahuProbe0", false)]
    public void In_the_global_namespace_the_alias_is_declared_at_file_scope(string alias, bool globalUsing)
    {
        var lib = Image("Lib", Values);
        var compilation = Compilation(
            """
            USINGS
            [OahuContract] public interface IScreen { IOahuState<Hold.Holder> Held { get; } }
            """,
            [Reference(lib, alias), Library("Hold", "namespace Hold;\npublic sealed record Holder(Lib.Point P);", [Reference(lib)])],
            globalUsing ? [$"global using {alias} = System.String;"] : []);

        var (model, problems, _) = Build(compilation, "IScreen");

        if (globalUsing)
        {
            Assert.Null(model);
            var problem = Assert.Single(problems);
            Assert.Equal((ContractRules.QualifiedNames, "Lib.Point"), (problem.Rule, problem.Symbol.ToDisplayString()));
            Assert.Contains("declare the contract in a namespace", problem.Message, StringComparison.Ordinal);
            return;
        }

        Assert.Empty(problems);
        Assert.Equal($"@{alias}::Lib.Point", model!.Types.Single(type => type.Name == "Point").QualifiedName);
        var run = Generated.Run(compilation);
        Assert.Contains($"\nextern alias @{alias};", Assert.Single(run.Files).Text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        run.AssertCompilesClean();
    }

    // Two references to one image, which the compiler takes as one assembly with the aliases of both. Which comes
    // first changes nothing.
    [Theory]
    [InlineData("Alpha", "Zeta", "@Alpha::Lib.Point")]
    [InlineData("Zeta", "Alpha", "@Alpha::Lib.Point")]
    [InlineData("", "Zeta", "global::Lib.Point")]
    [InlineData("Zeta", "", "global::Lib.Point")]
    [InlineData("global", "Zeta", "global::Lib.Point")]
    [InlineData("Zeta", "global", "global::Lib.Point")]
    public void References_to_one_image_give_it_the_aliases_of_both(string first, string second, string named)
    {
        var lib = Image("Lib", Values);
        var (run, model) = Generate(
            """
            extern alias Zeta;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Zeta::Lib.Point> At { get; } }
            """,
            Reference(lib, Split(first)), Reference(lib, Split(second)));

        Assert.Equal(named, Assert.Single(model.Types).QualifiedName);
        run.AssertCompilesClean();
    }

    // A type of the project with the full name of a referenced assembly's type is the project's, as the compiler takes
    // it in the project's own code, with CS0436. The file names it from global:: and turns that warning off, as it does
    // every warning.
    [Fact]
    public void A_type_of_the_project_is_named_from_global_beside_a_referenced_type_of_its_full_name()
    {
        var compilation = GeneratorCompilations.Create(
                Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<Lib.Point> At { get; } }",
                "namespace Lib;\npublic sealed record Point(string Label);")
            .AddReferences(Library("Other", "namespace Lib;\npublic sealed record Point(int X);"));
        Assert.Contains(compilation.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Id == "CS0436");

        var (run, model) = Generate(compilation);

        Assert.Equal("global::Lib.Point", Assert.Single(model.Types).QualifiedName);
        run.AssertCompilesClean(alsoWithWarningsOn: false);
        Assert.Contains(run.InGenerated(warningsOn: true), diagnostic => diagnostic.Id == "CS0436");
    }

    // Two assemblies declare Lib.Outer, and only the first declares Lib.Outer.Point. global:: reaches both, so the
    // name of Point's containing type is two types, CS0433, though Point's own full name is one.
    [Fact]
    public void A_qualifier_that_reaches_two_types_of_a_containing_name_is_passed_over()
    {
        var (run, model) = Generate(
            """
            extern alias Models;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Models::Lib.Outer.Point> At { get; } }
            """,
            Library("First", "namespace Lib;\npublic static class Outer { public sealed record Point(int X); }", "global", "Models"),
            Library("Second", "namespace Lib;\npublic static class Outer { }"));

        Assert.Equal("@Models::Lib.Outer.Point", Assert.Single(model.Types).QualifiedName);
        run.AssertCompilesClean();
    }

    // The probe's own declarations take a name no namespace or type of the compilation has. A project and a reference
    // that both declare a namespace with the name the probe would take keep it to themselves: the project's type is
    // named from global::, as the project's own code names it, with CS0436.
    [Theory]
    [InlineData("OahuProbe")]
    [InlineData("OahuProbe0")]
    public void The_probe_takes_names_the_compilation_does_not_have(string space)
    {
        var (run, model) = Generate(
            GeneratorCompilations.Create(
                    Usings + "namespace App;\n[OahuContract] public interface IScreen { IOahuState<" + space + ".Point> At { get; } }",
                    $"namespace {space};\npublic sealed record Point(string Label);")
                .AddReferences(Library("Other", $"namespace {space};\npublic sealed record Point(int X);")));

        Assert.Equal($"global::{space}.Point", Assert.Single(model.Types).QualifiedName);
        run.AssertCompilesClean(alsoWithWarningsOn: false);
    }

    // A type nested in a private type, which the probe cannot access, is named all the same: the rule of access reports
    // it, and OAHU046 does not.
    [Fact]
    public void A_type_the_probe_cannot_access_is_named_and_left_to_the_rule_of_access()
    {
        var compilation = Compilation(
            """
            USINGS
            namespace App;
            public static class Holder
            {
                private sealed record Secret(int X);
                [OahuContract] private interface IScreen { IOahuState<Secret> Kept { get; } }
            }
            """,
            [Library("Other", "namespace App;\npublic static class Holder { public sealed record Secret(int X); }")]);

        var (_, problems, _) = Build(compilation, "App.Holder+IScreen");

        Assert.Contains(problems, problem => problem.Rule == ContractRules.AccessibleValues && problem.Symbol.Name == "Secret");
        Assert.DoesNotContain(problems, problem => problem.Rule == ContractRules.QualifiedNames);
    }

    // A compilation with no source of its own binds a name with the default parse options. It has no type to read for
    // contracts, and a cancelled build of the probe is still stopped, and leaves nothing.
    [Fact]
    public void A_compilation_with_no_source_binds_a_name()
    {
        var compilation = GeneratorCompilations.Create([]).AddReferences(Library("Lib", Values, "Models"));
        var values = ContractValues.Create(compilation)!;
        var point = Assert.Single(compilation.GetTypesByMetadataName("Lib.Point"));

        Assert.ThrowsAny<OperationCanceledException>(() => values.QualifiedName(point, atFileScope: false, new CancellationToken(canceled: true)));
        Assert.Equal("@Models::Lib.Point", values.QualifiedName(Assert.Single(compilation.GetTypesByMetadataName("Lib.Point")), atFileScope: false, TestContext.Current.CancellationToken));
    }

    // A library built against an earlier build of the project's own assembly: the compiler binds the library's
    // reference to that assembly to the project, and does so again in the probe's copy, so the copy's library and its
    // types are not the compilation's. The type is looked for in the copy's library all the same, and named global::.
    [Fact]
    public void A_type_of_a_library_that_references_the_project_is_named_from_the_copy_of_the_library()
    {
        var earlier = Image("Contracts", "namespace App;\npublic sealed class Anchor;");
        var library = Library(
            "Lib", "namespace Lib;\npublic sealed record Point(int X);\npublic static class Uses { public static App.Anchor? Anchor() => null; }",
            [Reference(earlier)]);
        var compilation = GeneratorCompilations.Create(
            [
                Usings + "namespace App;\npublic sealed class Anchor;\n[OahuContract] public interface IScreen { IOahuState<Lib.Point> At { get; } }",
            ])
            .WithAssemblyName("Contracts").AddReferences(library);

        var (model, problems, _) = Build(compilation);

        Assert.Empty(problems);
        Assert.Equal("global::Lib.Point", Assert.Single(model!.Types).QualifiedName);
        Generated.Run(compilation).AssertCompilesClean();
    }

    // A type of an assembly the project does not reference, such as a field's of a referenced record whose own
    // reference is missing, is of no assembly the probe has, and has no name.
    [Fact]
    public void A_type_of_an_assembly_the_project_does_not_reference_has_no_name()
    {
        var missing = Reference(Image("Missing", "namespace Gone;\npublic sealed record Point(int X);"));
        var compilation = GeneratorCompilations.Create([])
            .AddReferences(Library("Lib", "namespace Lib;\npublic sealed record Line(Gone.Point A);", [missing]));
        var line = compilation.GetTypeByMetadataName("Lib.Line")!;
        var point = (INamedTypeSymbol)line.GetMembers("A").OfType<IPropertySymbol>().Single().Type;

        Assert.Equal("Missing", point.ContainingAssembly.Name);
        Assert.Null(ContractValues.Create(compilation)!.QualifiedName(point, atFileScope: false, TestContext.Current.CancellationToken));
    }

    // Two assemblies referenced by one alias, each with a value the contract uses: the probe declares the alias once,
    // as the generated file does, and each value is named from it.
    [Fact]
    public void An_alias_two_references_have_names_the_values_of_both()
    {
        var (run, model) = Generate(
            "extern alias Models;\nUSINGS\nnamespace App;\n[OahuContract] public interface IScreen { IOahuState<Models::A.First> First { get; } IOahuState<Models::B.Second> Second { get; } }",
            Library("First", "namespace A;\npublic sealed record First(int X);", "Models"),
            Library("Second", "namespace B;\npublic sealed record Second(int Y);", "Models"));

        Assert.Equal(["@Models::A.First", "@Models::B.Second"], model.Types.Select(type => type.QualifiedName));
        Assert.Equal(1, Count(Assert.Single(run.Files).Text, "extern alias @Models;"));
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // Another reference's alias beside the one a value is named from, declared before it: one that is no identifier,
    // which a reference may have though no code can declare it; global; the probe's own name, which no namespace or
    // type of the compilation has; and one C# reads as the value's alias, as it drops the soft hyphen, though no
    // declaration reaches it. None of them changes the value's name, in a namespace or at file scope.
    [Theory]
    [InlineData("1bad", "zeta")]
    [InlineData("a b", "zeta")]
    [InlineData("global", "zeta")]
    [InlineData("Unrelated", "OahuProbe0")]
    [InlineData("Mod\u00ADels", "Models")]
    public void An_alias_declared_before_another_leaves_it_binding(string other, string alias)
    {
        var compilation = GeneratorCompilations.Create(["namespace App;\npublic sealed class Unused;"])
            .AddReferences(
                Library("Other", "namespace Other;\npublic sealed record Thing(int X);", other),
                Library("Lib", Values, alias));
        var point = compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
            .Single(assembly => assembly.Name == "Lib").GetTypeByMetadataName("Lib.Point")!;
        var values = ContractValues.Create(compilation)!;

        Assert.Equal("@" + alias + "::Lib.Point", values.QualifiedName(point, atFileScope: false, TestContext.Current.CancellationToken));
        Assert.Equal("@" + alias + "::Lib.Point", values.QualifiedName(point, atFileScope: true, TestContext.Current.CancellationToken));
    }

    // A file-local type of one file with the name in source of a type the contract uses, from another file, in either
    // order: the value is the public type, and it is named from global::.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_local_type_of_a_value_s_name_is_not_the_value(bool fileLocalFirst)
    {
        string[] sources = ["namespace Lib;\nfile class Point { }", "namespace Lib;\npublic sealed record Point(int X);"];
        var (run, model) = Generate(Compilation(
            "USINGS\nnamespace App;\n[OahuContract] public interface IScreen { IOahuState<Lib.Point> At { get; } }",
            [], fileLocalFirst ? sources : [.. sources.Reverse()]));

        Assert.Equal("global::Lib.Point", Assert.Single(model.Types).QualifiedName);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A contract or a value of a file-local type, or of one nested in a file-local type, in a named source file: the
    // generated file cannot name it, which the rule of access reports. An alias would not help, so it is not OAHU046.
    [Theory]
    [InlineData("namespace App;\n[OahuContract] file interface IScreen { IOahuState<int> Count { get; } }", "OAHU005 App.IScreen")]
    [InlineData(
        "namespace App;\nfile static class Holder { [OahuContract] internal interface IScreen { IOahuState<int> Count { get; } } }",
        "OAHU005 App.Holder.IScreen")]
    [InlineData(
        "namespace App;\nfile sealed record Point(int X);\n[OahuContract] file interface IScreen { IOahuState<Point> At { get; } }",
        "OAHU005 App.IScreen,OAHU024 App.Point")]
    public void A_file_local_type_is_the_rule_of_access_alone(string source, string expected)
    {
        var compilation = GeneratorCompilations.Create(Usings + source);
        var tree = Assert.Single(compilation.SyntaxTrees);
        Assert.Equal("Source0.cs", tree.FilePath);
        var contract = compilation.GetSemanticModel(tree).GetDeclaredSymbol(
            tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InterfaceDeclarationSyntax>().Single(),
            TestContext.Current.CancellationToken)!;
        var values = ContractValues.Create(compilation)!;

        var built = ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Split(','), built.Problems.Select(problem => problem.Rule + " " + problem.Symbol.ToDisplayString()).Order(StringComparer.Ordinal));
    }

    // An internal Lib.Point of each of two assemblies: global::Lib.Point reaches both, and the probe can access
    // neither. A qualifier that reaches two such types is passed over as one that reaches two it can access is.
    [Theory]
    [InlineData("", "")]
    [InlineData("global", "@global::Lib.Point")]
    [InlineData("global,Models", "@Models::Lib.Point")]
    public void A_qualifier_that_reaches_two_types_the_probe_cannot_access_is_passed_over(string aliases, string named)
    {
        var compilation = GeneratorCompilations.Create([])
            .AddReferences(
                Library("First", "namespace Lib;\ninternal sealed record Point(int X);", Split(aliases)),
                Library("Second", "namespace Lib;\ninternal sealed record Point(int X);"));
        var first = compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
            .Single(assembly => assembly.Name == "First");
        var values = ContractValues.Create(compilation)!;

        Assert.Equal(named, values.QualifiedName(first.GetTypeByMetadataName("Lib.Point")!, atFileScope: false, TestContext.Current.CancellationToken) ?? "");
    }

    // A type Lib of one assembly beside the namespace Lib of another: global::Lib reaches both, which the compiler
    // does not resolve, CS0434. Without an alias no qualifier names a type of that namespace, so it is a problem. With
    // an alias of its own, it is named from that.
    [Theory]
    [InlineData("Lib", "", "")]
    [InlineData("Lib.Deep", "", "")]
    [InlineData("Lib", "Spaces", "@Spaces::Lib.Point")]
    public void A_namespace_a_type_has_the_name_of_is_bound(string space, string alias, string named)
    {
        var spaces = Image("Spaces", $"namespace {space};\npublic sealed record Point(int X);");
        var compilation = Compilation(
            """
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Hold.Holder> Held { get; } }
            """,
            [Reference(spaces, Split(alias)), Library("Types", "public sealed class Lib { }"),
                Library("Hold", $"namespace Hold;\npublic sealed record Holder({space}.Point P);", [Reference(spaces)])]);

        var (model, problems, _) = Build(compilation);

        if (named.Length == 0)
        {
            Assert.Null(model);
            Assert.Equal([(ContractRules.QualifiedNames, $"{space}.Point")], problems.Select(problem => (problem.Rule, problem.Symbol.ToDisplayString())));
            return;
        }

        Assert.Empty(problems);
        Assert.Equal(named, model!.Types.Single(type => type.Name == "Point").QualifiedName);
        Generated.Run(compilation).AssertCompilesClean();
    }

    // An exporter's class hides a type or namespace of its full name in the generated files, and so the types in it:
    // there global::App.ScreenExporter.Point is the exporter's, which has no Point. A library's type there is named from
    // another alias of its reference, @global last, and with none it has no name: a problem, not a file that fails. A
    // library's namespace of that name is hidden as well, as the compiler takes the project's class over it (CS0437).
    [Theory]
    [InlineData(TypeOfExporterName, "global,Models", "@Models::App.ScreenExporter.Point")]
    [InlineData(TypeOfExporterName, "global", "@global::App.ScreenExporter.Point")]
    [InlineData(TypeOfExporterName, "", "")]
    [InlineData(NamespaceOfExporterName, "global,Models", "@Models::App.ScreenExporter.Point")]
    [InlineData(NamespaceOfExporterName, "", "")]
    public async Task A_type_in_an_exporter_s_name_is_named_from_another_alias(string library, string aliases, string named)
    {
        var alias = named.Length == 0 ? "" : named.Substring(0, named.IndexOf("::", StringComparison.Ordinal));
        var compilation = Compilation(
            (alias.Length == 0 ? "" : $"extern alias {alias};\n") +
            $"USINGS\nnamespace App;\n[OahuContract] public interface IScreen {{ IOahuState<{(alias.Length == 0 ? "" : alias + "::App.")}ScreenExporter.Point> At {{ get; }} }}",
            [Library("Lib", library, Split(aliases))]);

        var (model, problems, _) = Build(compilation);
        var run = Generated.Run(compilation);
        var analyzed = await run.Output.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        if (named.Length == 0)
        {
            Assert.Null(model);
            Assert.Equal([(ContractRules.QualifiedNames, "App.ScreenExporter.Point")], problems.Select(problem => (problem.Rule, problem.Symbol.ToDisplayString())));
            Assert.Contains("a generated exporter's included", problems[0].Message, StringComparison.Ordinal);
            Assert.Empty(run.Files);
            Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Id == "CS0426");
            Assert.Equal([ContractRules.QualifiedNames], analyzed.Select(diagnostic => diagnostic.Id));

            // The project that follows the message: the reference has the alias, and the contract's source names the
            // type from it. The exporter is generated, and both compile.
            const string edit = "extern alias Models; and Models::App.ScreenExporter.Point";
            Assert.Contains(edit, problems[0].Message, StringComparison.Ordinal);
            var guided = Compilation(
                "extern alias Models;\nUSINGS\nnamespace App;\n[OahuContract] public interface IScreen { IOahuState<Models::App.ScreenExporter.Point> At { get; } }",
                [Library("Lib", library, "global", "Models")]);
            var (guidedRun, guidedModel) = Generate(guided);
            Assert.Equal("@Models::App.ScreenExporter.Point", Assert.Single(guidedModel.Types).QualifiedName);
            AssertRegistrationBindsToLocalExporter(guidedRun);
            return;
        }

        Assert.Empty(problems);
        Assert.Equal(named, Assert.Single(model!.Types).QualifiedName);
        Assert.Equal([alias], model.ExternAliases);
        AssertRegistrationBindsToLocalExporter(run);

        // The analyzer reads the compilation with the exporter the generator wrote, and names the type alike.
        Assert.Empty(analyzed);
    }

    // Every contract has its exporter's class in the probe, one with a problem too: whether it has an exporter depends
    // on the names the probe gives, and so the analyzer and the generator name a type alike.
    [Theory]
    [InlineData("IOahuState<int> A { get; }")]
    [InlineData("void Pick<T>();")]
    public void Another_contract_s_exporter_hides_a_type_of_its_name(string otherMember)
    {
        var compilation = Compilation(
            $$"""
            extern alias Models;
            USINGS
            namespace App;
            [OahuContract] public interface IScreen { IOahuState<Models::App.OtherExporter.Point> At { get; } }
            [OahuContract] public interface IOther { {{otherMember}} }
            """,
            [Library("Lib", TypeOfOtherExporterName, "global", "Models")]);

        var (run, model) = Generate(compilation);

        Assert.Equal("@Models::App.OtherExporter.Point", Assert.Single(model.Types).QualifiedName);
        AssertRegistrationBindsToLocalExporter(run);
    }

    // An exporter is in its contract's namespace, a nested contract's too, and hides a name there alone. An interface
    // that is no contract has no exporter, and hides nothing. A generic type or a file-local type of the project's with
    // the exporter's name is not what the generated file sees by that name, and leaves the exporter to hide it.
    [Theory]
    [InlineData("namespace Other { [OahuContract] public interface IOther { IOahuState<int> A { get; } } }", "global::App.OtherExporter.Point")]
    [InlineData("namespace App { public interface IOther { } }", "global::App.OtherExporter.Point")]
    [InlineData("namespace App { public static class Outer { [OahuContract] public interface IOther { IOahuState<int> A { get; } } } }", "@Models::App.OtherExporter.Point")]
    [InlineData("namespace App { public class OtherExporter<T> { } [OahuContract] public interface IOther { IOahuState<int> A { get; } } }", "@Models::App.OtherExporter.Point")]
    [InlineData("namespace App { file class OtherExporter { } [OahuContract] public interface IOther { IOahuState<int> A { get; } } }", "@Models::App.OtherExporter.Point")]
    public void An_exporter_hides_a_name_in_its_contract_s_namespace_alone(string other, string named)
    {
        var compilation = Compilation(
            """
            extern alias Models;
            USINGS
            namespace App { [OahuContract] public interface IScreen { IOahuState<Models::App.OtherExporter.Point> At { get; } } }
            """,
            [Library("Lib", TypeOfOtherExporterName, "global", "Models")],
            Usings + other);

        var (run, model) = Generate(compilation);

        Assert.Equal(named, Assert.Single(model.Types).QualifiedName);
        AssertRegistrationBindsToLocalExporter(run);
    }

    // A contract in the global namespace has its exporter there, and hides a name there. A value that has an exporter's
    // full name itself is hidden as one in an exporter is.
    [Theory]
    [InlineData("public class ScreenExporter { public sealed record Point(int X, int Y); }", "", "@Models::ScreenExporter.Point")]
    [InlineData("namespace App;\npublic sealed record ScreenExporter(int X);", "App", "@Models::App.ScreenExporter")]
    public void A_value_of_an_exporter_s_full_name_is_named_from_another_alias(string library, string space, string named)
    {
        var used = named.Replace("@Models::", "Models::", StringComparison.Ordinal);
        var compilation = Compilation(
            $"extern alias Models;\nUSINGS\n{(space.Length == 0 ? "" : $"namespace {space};\n")}" +
            $"[OahuContract] public interface IScreen {{ IOahuState<{used}> At {{ get; }} }}",
            [Library("Lib", library, "global", "Models")]);

        var (run, model) = Generate(compilation, space.Length == 0 ? "IScreen" : "App.IScreen");

        Assert.Equal(named, Assert.Single(model.Types).QualifiedName);
        AssertRegistrationBindsToLocalExporter(run);
    }

    // Registration names the local exporter in the assembly attribute, its signature and the factory. With warnings
    // forced on, Roslyn reports that this local type wins over the imported type or namespace of exactly the same name.
    // In the attribute's argument, an expression, it reports the whole qualified name.
    private static void AssertRegistrationBindsToLocalExporter(Generated run)
    {
        run.AssertCompilesClean(alsoWithWarningsOn: false);
        foreach (var diagnostic in run.InGenerated(warningsOn: true))
        {
            Assert.True(diagnostic.Id is "CS0436" or "CS0437", diagnostic.ToString());
            var location = diagnostic.Location;
            var tree = location.SourceTree!;
            var source = tree.GetText(TestContext.Current.CancellationToken);
            var exporter = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(tree.FilePath));
            var named = source.ToString(location.SourceSpan);
            var line = source.Lines.GetLineFromPosition(location.SourceSpan.Start).ToString().TrimStart();
            Assert.True(
                named == exporter || (line.Contains($"(Signature = {named}.OahuSignature)]", StringComparison.Ordinal) &&
                    named.StartsWith("global::", StringComparison.Ordinal) && (named.EndsWith("." + exporter, StringComparison.Ordinal) || named == "global::" + exporter)),
                $"{named} in {line}");
            Assert.True(line.StartsWith("[assembly: ", StringComparison.Ordinal) ||
                line.StartsWith("public override global::AdamE.Oahu.Hosting.OahuExporter CreateExporter(", StringComparison.Ordinal), line);
        }
    }

    // A type has a name for each scope a contract's file declares the aliases in, and one contract's does not answer for
    // another's: in the namespace the alias binds, and at file scope a global using alias of its name hides it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_type_is_named_for_the_scope_of_each_contract_that_uses_it(bool namespacedFirst)
    {
        var lib = Image("Lib", Values);
        var compilation = Compilation(
            """
            USINGS
            [OahuContract] public interface IScreen { IOahuState<Hold.Holder> Held { get; } }
            namespace App { [OahuContract] public interface IOther { IOahuState<Hold.Holder> Held { get; } } }
            """,
            [Reference(lib, "Models"), Library("Hold", "namespace Hold;\npublic sealed record Holder(Lib.Point P);", [Reference(lib)])],
            "global using Models = System.String;");
        var values = ContractValues.Create(compilation)!;

        string[] order = namespacedFirst ? ["App.IOther", "IScreen"] : ["IScreen", "App.IOther"];
        var built = order.ToDictionary(name => name, name => ContractModelBuilder.BuildWithTypes(
            compilation.GetTypeByMetadataName(name)!, values, recordCaseCandidates: true, TestContext.Current.CancellationToken));

        Assert.Equal("@Models::Lib.Point", built["App.IOther"].Model!.Types.Single(type => type.Name == "Point").QualifiedName);
        Assert.Null(built["IScreen"].Model);
        Assert.Equal([(ContractRules.QualifiedNames, "Lib.Point")], built["IScreen"].Problems.Select(problem => (problem.Rule, problem.Symbol.ToDisplayString())));
    }

    // A contract whose name the project gives a namespace as well as a type, which the compiler reports, has no name
    // generated C# can use, and the rule is broken on the contract itself. No alias reaches the project's own source, so
    // the remedy is to rename one of the two; renamed, the exporter is generated and compiles. A value of the project's
    // could have no name only where the contract's own source could not name it either.
    [Fact]
    public void A_contract_no_qualifier_names_is_a_problem_to_rename()
    {
        const string source = "namespace App { public class Outer { [OahuContract] public interface IScreen { IOahuState<int> A { get; } } } }";
        const string contract = "App.Outer+IScreen";
        var compilation = GeneratorCompilations.Create([ExporterGeneratorTests.Usings + source, "namespace App.Outer { public class Other { } }"]);

        var (model, problems, _) = Build(compilation, contract);

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal((ContractRules.QualifiedNames, "App.Outer.IScreen"), (problem.Rule, problem.Symbol.ToDisplayString()));
        Assert.Contains("rename the one or the other", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("extern alias Models", problem.Message, StringComparison.Ordinal);

        var renamed = GeneratorCompilations.Create([ExporterGeneratorTests.Usings + source, "namespace App.Elsewhere { public class Other { } }"]);
        Generate(renamed, contract).Run.AssertCompilesClean();
    }

    // The probe reads every contract of the project, which a cancelled reading stops; the next reading makes it anew,
    // with every exporter.
    [Fact]
    public void A_cancelled_probe_is_made_again()
    {
        var compilation = Compilation(
            "extern alias Models;\nUSINGS\nnamespace App;\n[OahuContract] public interface IScreen { IOahuState<Models::App.ScreenExporter.Point> At { get; } }",
            [Library("Lib", TypeOfExporterName, "global", "Models")]);
        var point = compilation.References.Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>()
            .Single(assembly => assembly.Name == "Lib").GetTypeByMetadataName("App.ScreenExporter+Point")!;
        var values = ContractValues.Create(compilation)!;

        Assert.ThrowsAny<OperationCanceledException>(() => values.QualifiedName(point, atFileScope: false, new CancellationToken(canceled: true)));
        Assert.Equal("@Models::App.ScreenExporter.Point", values.QualifiedName(point, atFileScope: false, TestContext.Current.CancellationToken));
    }

    // Each type's attributes are bound to tell a contract, so a cancellation while the contracts are read stops the
    // reading at the next type, and not only before the first.
    [Fact]
    public void A_cancellation_between_contracts_stops_the_reading()
    {
        var compilation = GeneratorCompilations.Create(
            ExporterGeneratorTests.Usings + "namespace App;\n" +
            "[OahuContract] public interface IFirst { IOahuState<int> A { get; } }\n" +
            "[OahuContract] public interface ISecond { IOahuState<int> B { get; } }");
        var values = ContractValues.Create(compilation)!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var contracts = values.Contracts(cancellation.Token).GetEnumerator();

        Assert.True(contracts.MoveNext());
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => contracts.MoveNext());
    }

    private static string[] Split(string aliases) => aliases.Length == 0 ? [] : aliases.Split(',');

    private static MetadataReference Library(string name, string source, params string[] aliases) => Reference(Image(name, source), aliases);

    private static MetadataReference Library(string name, string source, MetadataReference[] references, params string[] aliases) =>
        Reference(Image(name, source, references), aliases);

    private static byte[] Image(string name, string source, params MetadataReference[] references)
    {
        using var image = new MemoryStream();
        var compilation = GeneratorCompilations.Create(source).WithAssemblyName(name).AddReferences(references);
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, Generated.Lines(emitted.Diagnostics));
        return image.ToArray();
    }

    private static MetadataReference Reference(byte[] image, params string[] aliases) =>
        MetadataReference.CreateFromImage(image, new MetadataReferenceProperties(aliases: [.. aliases]));

    private static CSharpCompilation Compilation(string contract, MetadataReference[] references, params string[] sources)
    {
        var compilation = GeneratorCompilations.Create([contract.Replace("USINGS", Usings.TrimEnd('\n'), StringComparison.Ordinal), .. sources])
            .AddReferences(references);
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error);
        Assert.True(!errors.Any(), Generated.Lines(errors));
        return compilation;
    }

    private static (ContractModel? Model, ImmutableArray<ModelProblem> Problems, ContractValues Values) Build(
        CSharpCompilation compilation, string contract = "App.IScreen")
    {
        var values = ContractValues.Create(compilation)!;
        var built = ContractModelBuilder.BuildWithTypes(
            compilation.GetTypeByMetadataName(contract)!, values, recordCaseCandidates: true, TestContext.Current.CancellationToken);
        return (built.Model, built.Problems, values);
    }

    private static (Generated Run, ContractModel Model) Generate(string contract, params MetadataReference[] references) =>
        Generate(Compilation(contract, references));

    private static (Generated Run, ContractModel Model) Generate(CSharpCompilation compilation, string contract = "App.IScreen")
    {
        var (model, problems, _) = Build(compilation, contract);
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Select(problem => problem.Message)));
        return (Generated.Run(compilation), model!);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
