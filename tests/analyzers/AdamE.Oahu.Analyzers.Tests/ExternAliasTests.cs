using System.Collections.Immutable;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

    // Every kind of value from the aliased assembly: a record, a union and its cases, an enum, a nested record and a
    // keyed list's row, sent and taken. The alias is declared once, before the namespace.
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

        Assert.Equal(["Models"], model.ExternAliases);
        Assert.Equal(
            [
                ("Point", "Models::Lib.Point"), ("Shape", "Models::Lib.Shape"), ("Mood", "Models::Lib.Mood"),
                ("Inner", "Models::Lib.Outer.Inner"), ("Row", "Models::Lib.Row"),
            ],
            model.Types.Select(type => (type.Name, type.QualifiedName)));
        Assert.Equal(
            ["Models::Lib.Shape.Circle", "Models::Lib.Shape.Square"],
            model.Types.Single(type => type.Name == "Shape").Cases.Select(@case => @case.QualifiedName));
        Assert.Equal("global::App.IScreen", model.QualifiedName);

        var text = Assert.Single(run.Files).Text;
        Assert.Equal(1, Count(text, "extern alias Models;"));
        Assert.True(text.IndexOf("extern alias Models;", StringComparison.Ordinal) < text.IndexOf("namespace App", StringComparison.Ordinal));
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
    [InlineData("Zeta,Alpha", "Zeta::Lib.Point", "Alpha::Lib.Point", "Alpha")]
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

        Assert.Equal($"{used}::Lib.Item", Assert.Single(model.Types).QualifiedName);
        Assert.Equal([used], model.ExternAliases);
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

        Assert.Equal(["Alpha", "Beta"], model.ExternAliases);
        var text = Assert.Single(run.Files).Text;
        Assert.Contains("extern alias Alpha;\nextern alias Beta;\n", text.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Empty(run.Diagnostics);
        run.AssertCompilesClean();
    }

    // A compiled assembly, as a build references another project's, with the aliases given.
    private static MetadataReference Library(string name, string source, params string[] aliases)
    {
        using var image = new MemoryStream();
        Assert.True(GeneratorCompilations.Compile(source).WithAssemblyName(name)
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return MetadataReference.CreateFromImage(image.ToArray(), new MetadataReferenceProperties(aliases: [.. aliases]));
    }

    // The generator's run over the contract, and the contract's model as the builder reads it.
    private static (Generated Run, ContractModel Model) Generate(string contract, params MetadataReference[] references)
    {
        var compilation = GeneratorCompilations.Create(contract.Replace("USINGS", Usings.TrimEnd('\n'), StringComparison.Ordinal))
            .AddReferences(references);
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(error => error.Severity == DiagnosticSeverity.Error));
        var values = ContractValues.Create(compilation)!;
        var built = ContractModelBuilder.BuildWithTypes(
            compilation.GetTypeByMetadataName("App.IScreen")!, values, TestContext.Current.CancellationToken);
        Assert.Empty(built.Problems);
        return (Generated.Run(compilation), built.Model!);
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
