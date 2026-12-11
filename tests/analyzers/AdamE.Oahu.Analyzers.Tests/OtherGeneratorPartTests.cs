// The generators here stand for another package's, beside Oahu's in a build: a test assembly is not shipped to a
// compiler, so the rules for one that is do not apply.
#pragma warning disable RS1036, RS1041

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// A part of a partial record or union that another source generator writes. No generator sees what another writes,
/// except in its post-initialization output, so Oahu's generator reads the type without that part, and the exporter is
/// written without what it declares. The exporter carries what the generator read of each partial type, and the
/// analyzer, which runs on the project as built, compares the type there with it: OAHU047.
/// </summary>
public sealed class OtherGeneratorPartTests
{
    private const string Usings = ExporterGeneratorTests.Usings;

    // The contract hash of IScreen with Shape(string Key), as a row and as a plain record.
    private const string KeyedHash = "0x1a6199051e6788b9UL";
    private const string UnkeyedHash = "0xd8aa24237752a29aUL";

    private static string Contract(string members = "IOahuState<Shape> Value { get; }") =>
        Usings + $"namespace App;\n[OahuContract] public interface IScreen {{ {members} }}";

    [Theory]
    [InlineData("namespace App; public sealed record Shape(string Key) : IGeneratedRow;",
        "namespace App; public interface IGeneratedRow : AdamE.Oahu.IOahuKeyed { }", true)]
    [InlineData("namespace App; public partial interface IRow : IGeneratedRow { } public sealed record Shape(string Key) : IRow;",
        "namespace App; public interface IGeneratedRow : AdamE.Oahu.IOahuKeyed { }", true)]
    [InlineData("using Original; namespace App { public sealed record Shape(string Key) : IRow; } namespace Original { public interface IRow : AdamE.Oahu.IOahuKeyed { } public interface IPlain { } }",
        "global using IRow = Original.IPlain;", false)]
    [InlineData("using Original; namespace App { public sealed record Shape(string Key) : IRow; } namespace Original { public interface IRow : AdamE.Oahu.IOahuKeyed { } }",
        "namespace App; public interface IRow { }", false)]
    [InlineData("namespace App; public interface IRow { } public partial class Outer { public sealed record Shape(string Key) : IRow; }",
        "namespace App; public partial class Outer { public interface IRow : AdamE.Oahu.IOahuKeyed { } }", true)]
    public async Task A_generated_interface_or_alias_that_changes_row_identity_is_reported(string source, string generated, bool finalRow)
    {
        var contract = source.Contains("class Outer", StringComparison.Ordinal) ? Contract("IOahuState<Outer.Shape> Value { get; }") : Contract();
        var before = await Run([contract, source], new Writes(generated));
        Assert.Empty(before.Compiler);
        Assert.Empty(before.Generator);
        var error = Assert.Single(before.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains(finalRow ? "as unkeyed, but the built contract treats it as keyed" : "as keyed, but the built contract treats it as unkeyed", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Shape", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var inSource = await Run([contract, source, generated]);
        var atInitialization = await Run([contract, source], new Writes(generated, Output.Initialization));
        Assert.Empty(inSource.Compiler);
        Assert.Empty(atInitialization.Compiler);
        Assert.Empty(inSource.Analyzer);
        Assert.Empty(atInitialization.Analyzer);
        Assert.Contains(finalRow ? KeyedHash : UnkeyedHash, inSource.Exporter, StringComparison.Ordinal);
        Assert.Contains(finalRow ? KeyedHash : UnkeyedHash, atInitialization.Exporter, StringComparison.Ordinal);
        Assert.Contains(finalRow ? UnkeyedHash : KeyedHash, before.Exporter, StringComparison.Ordinal);
    }

    // The contract hash of IScreen with the union Shape(string Key) { A(string Key) }, as a row and as a plain union.
    private const string KeyedUnionHash = "0x0b2501497c69b995UL";
    private const string UnkeyedUnionHash = "0x9e9cc3a87f4f7bf6UL";

    // A union is a row as a record is, so an interface or alias another generator supplies changes its row identity too.
    [Theory]
    [InlineData("namespace App; public abstract record Shape(string Key) : IGeneratedRow { public sealed record A(string Key) : Shape(Key); }",
        "namespace App; public interface IGeneratedRow : AdamE.Oahu.IOahuKeyed { }", true)]
    [InlineData("using Original; namespace App { public abstract record Shape(string Key) : IRow { public sealed record A(string Key) : Shape(Key); } } namespace Original { public interface IRow : AdamE.Oahu.IOahuKeyed { } public interface IPlain { } }",
        "global using IRow = Original.IPlain;", false)]
    public async Task A_generated_interface_or_alias_that_changes_a_unions_row_identity_is_reported(string source, string generated, bool finalRow)
    {
        var before = await Run([Contract(), source], new Writes(generated));
        Assert.Empty(before.Compiler);
        Assert.Empty(before.Generator);
        var error = Assert.Single(before.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains(finalRow ? "as unkeyed, but the built contract treats it as keyed" : "as keyed, but the built contract treats it as unkeyed", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Shape", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var inSource = await Run([Contract(), source, generated]);
        Assert.Empty(inSource.Compiler);
        Assert.Empty(inSource.Analyzer);
        Assert.Contains(finalRow ? KeyedUnionHash : UnkeyedUnionHash, inSource.Exporter, StringComparison.Ordinal);
        Assert.Contains(finalRow ? UnkeyedUnionHash : KeyedUnionHash, before.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Editing_row_identity_in_project_source_with_an_unrelated_generated_interface_regenerates_cleanly()
    {
        const string source = "namespace App; public sealed record Shape(string Key) : ITag;";
        var before = await Run([Contract(), source], new Writes("namespace App; public interface ITag { }"));
        Assert.Empty(before.Analyzer);
        var tree = before.ProjectSources.Single(file => file.FilePath == "Source1.cs");
        var edit = CSharpSyntaxTree.ParseText(source.Replace(" : ITag;", " : ITag, AdamE.Oahu.IOahuKeyed;", StringComparison.Ordinal),
            (CSharpParseOptions)tree.Options, tree.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var edited = before.Output.ReplaceSyntaxTree(tree, edit);
        Assert.Empty(await Analyze(edited, before.ProjectSources));
    }

    [Fact]
    public async Task A_source_edit_to_use_a_visible_generated_row_interface_is_not_an_unseen_binding()
    {
        const string source = "namespace App; public sealed record Shape(string Key);";
        var before = await Run([Contract(), source],
            new Writes("namespace App; public interface IRow : AdamE.Oahu.IOahuKeyed { }", Output.Initialization));
        Assert.Empty(before.Analyzer);
        var tree = before.ProjectSources.Single(file => file.FilePath == "Source1.cs");
        var edit = CSharpSyntaxTree.ParseText(source.Replace("Key);", "Key) : IRow;", StringComparison.Ordinal),
            (CSharpParseOptions)tree.Options, tree.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(before.Output.ReplaceSyntaxTree(tree, edit), before.ProjectSources));
    }

    // A generated part of the record is credited with IOahuKeyed only when it lists it. Here the part lists nothing and a
    // generated interface makes the record a row, so the row-identity diagnostic names the cause, and the part adds
    // nothing else to report.
    [Fact]
    public async Task A_generated_part_that_lists_no_row_interface_leaves_the_row_identity_diagnostic()
    {
        var run = await Run([Contract(), "namespace App; public sealed partial record Shape(string Key) : IRow;"],
            new Writes("namespace App; public interface IRow : AdamE.Oahu.IOahuKeyed { } public sealed partial record Shape;"));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains(UnkeyedHash, run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.StartsWith("The exporter treats App.Shape as unkeyed, but the built contract treats it as keyed. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // When the part also adds a field, the part's diagnostic names only the field, and the row-identity diagnostic
    // still names the row. Detail gives the contract a field that the generator read; the next test has none.
    [Fact]
    public async Task A_generated_part_with_a_field_and_a_generated_row_interface_are_reported_apart()
    {
        var run = await Run(
            [Contract("IOahuState<Shape> Value { get; } IOahuState<Detail> Other { get; }"),
                "namespace App; public sealed partial record Shape : IRow; public sealed record Detail(int N);"],
            new Writes("namespace App; public interface IRow : AdamE.Oahu.IOahuKeyed { } public sealed partial record Shape(string Key);"));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        var messages = run.Analyzer.Select(error => error.GetMessage(CultureInfo.InvariantCulture)).OrderBy(text => text, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Contains("its exporter was written without its field Key. ", messages[0], StringComparison.Ordinal);
        Assert.DoesNotContain("IOahuKeyed", messages[0], StringComparison.Ordinal);
        Assert.StartsWith("The exporter treats App.Shape as unkeyed, but the built contract treats it as keyed. ", messages[1], StringComparison.Ordinal);
    }

    // The same when the part's field is the only one in the contract: the exporter carries the signature compared
    // whether or not a type the generator read has a field.
    [Fact]
    public async Task A_generated_part_with_the_only_field_and_a_generated_row_interface_are_reported_apart()
    {
        var run = await Run([Contract(), "namespace App; public sealed partial record Shape : IRow;"],
            new Writes("namespace App; public interface IRow : AdamE.Oahu.IOahuKeyed { } public sealed partial record Shape(string Key);"));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("OahuSignature = \"oahu 1 contract Screen\\nstream 0 state Value: Shape\\ntype Shape = record {}\";", run.Exporter, StringComparison.Ordinal);
        var messages = run.Analyzer.Select(error => error.GetMessage(CultureInfo.InvariantCulture)).OrderBy(text => text, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Contains("its exporter was written without its field Key. ", messages[0], StringComparison.Ordinal);
        Assert.DoesNotContain("IOahuKeyed", messages[0], StringComparison.Ordinal);
        Assert.StartsWith("The exporter treats App.Shape as unkeyed, but the built contract treats it as keyed. ", messages[1], StringComparison.Ordinal);
        AssertLocations(run, ["Shape", "Shape"]);
        Assert.All(run.Analyzer, error => Assert.Contains(error.Location.SourceTree, run.ProjectSources));
    }

    [Fact]
    public async Task A_rebound_record_keeps_its_wire_name_but_changes_its_nested_codec()
    {
        const string source = """
            using Old;
            namespace Old
            {
                public sealed record Detail(Price Price);
                public sealed record Price(double Amount);
            }
            namespace New
            {
                public sealed record Price(int Amount);
                public sealed record Detail(Price Price)
                {
                    public static implicit operator Old.Detail(Detail value) => new(new Old.Price(value.Price.Amount));
                }
            }
            namespace App { public sealed record Shape(Detail Value); }
            """;
        const string alias = "global using Detail = New.Detail;";
        var withAlias = await Run([Contract(), source, alias]);
        Assert.Empty(withAlias.Compiler);
        Assert.Empty(withAlias.Analyzer);
        Assert.Contains("writer.WriteInt(value.Amount)", withAlias.Exporter, StringComparison.Ordinal);
        var run = await Run([Contract(), source], new Writes(alias));
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("writer.WriteDouble(value.Amount)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains("type Price = record {Amount: double} for App.Shape.Value, but the built contract uses type Price = record {Amount: int}", error.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // A field of a record the contract only writes is still compared with the exporter when the record it holds has an
    // input that disallows null on a nullable field: that input matters only where a record is decoded, and the field's
    // codec is read for its wire definition alone.
    [Fact]
    public async Task A_rebound_field_of_a_written_record_whose_type_disallows_null_on_an_input_is_still_reported()
    {
        const string source = """
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using Old;
            namespace Old
            {
                public sealed record Detail(Price Price);
                public sealed record Price(double Amount, [DisallowNull] string? Note);
            }
            namespace New
            {
                public sealed record Price(int Amount, [DisallowNull] string? Note);
                public sealed record Detail(Price Price)
                {
                    public static implicit operator Old.Detail(Detail value) => new(new Old.Price(value.Price.Amount, value.Price.Note ?? ""));
                }
            }
            namespace App { public sealed record Shape(Detail Value); }
            """;
        const string alias = "global using Detail = New.Detail;";
        var withAlias = await Run([Contract(), source, alias]);
        Assert.Empty(withAlias.Compiler);
        Assert.Empty(withAlias.Analyzer);
        var run = await Run([Contract(), source], new Writes(alias));
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains("for App.Shape.Value, but the built contract uses type Price = record {Amount: int, Note: string?}",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new(0)", 0x00)]
    [InlineData("new(value.Amount)", 0x0E)]
    public async Task An_unseen_alias_warns_on_the_conversion_even_when_it_preserves_the_field_value(string expression, byte convertedByte)
    {
        var source = ConvertingShape(expression);
        const string alias = "global using Detail = New.Detail;";
        var late = await Run([Contract(), source], new Writes(alias));
        Assert.Empty(late.Generator);
        Assert.Empty(late.Compiler);
        Assert.Equal([convertedByte], WriteConvertedShape(late));
        var warning = ConvertedBesideGeneral(late.Analyzer);
        Assert.Equal(ContractRules.ConvertedField, warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("Item", warning.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(warning.Location.SourceSpan));
        Assert.Contains("App.Shape.Item converts New.Detail to Old.Detail", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var inSource = await Run([Contract(), source, alias]);
        var atInitialization = await Run([Contract(), source], new Writes(alias, Output.Initialization));
        foreach (var visible in new[] { inSource, atInitialization })
        {
            Assert.Empty(visible.Generator);
            Assert.Empty(visible.Compiler);
            Assert.Empty(visible.Analyzer);
            Assert.Equal([0x0E], WriteConvertedShape(visible));
        }
    }

    [Theory]
    [InlineData("public sealed partial record Detail { static Detail() => throw new System.InvalidOperationException(); }")]
    [InlineData("public record Parent { protected Parent() => throw new System.InvalidOperationException(); } public sealed partial record Detail : Parent;")]
    [InlineData("public sealed partial record Detail { private int Validated { get; } = Amount < 10 ? throw new System.InvalidOperationException() : Amount; }")]
    public async Task A_conversion_that_copies_the_field_can_throw_during_target_construction(string declaration)
    {
        var source = ConvertingShape("new(value.Amount)");
        var generated = "global using Detail = New.Detail; namespace Old { " + declaration + " }";
        var late = await Run([Contract(), source], new Writes(generated));
        Assert.Empty(late.Generator);
        Assert.Empty(late.Compiler);
        Assert.Equal(ContractRules.ConvertedField, ConvertedBesideGeneral(late.Analyzer).Id);
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => WriteConvertedShape(late));
        Assert.IsType<InvalidOperationException>(error.GetBaseException());

        var visible = await Run([Contract(), source, generated]);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Analyzer);
        Assert.Equal([0x0E], WriteConvertedShape(visible));
    }

    private static string ConvertingShape(string expression) => $$"""
        using Old;
        namespace Old { public sealed partial record Detail(int Amount); }
        namespace New
        {
            public sealed record Detail(int Amount)
            {
                public static implicit operator Old.Detail(Detail value) => {{expression}};
            }
        }
        namespace App { public sealed record Shape(Detail Item); }
        """;

    private static byte[] WriteConvertedShape(Ran run) =>
        OtherGeneratorTests.Written(run.Output, "App.ScreenExporter", "WriteShape", assembly =>
        {
            var item = Activator.CreateInstance(assembly.GetType("New.Detail", throwOnError: true)!, 7);
            return Activator.CreateInstance(assembly.GetType("App.Shape", throwOnError: true)!, item)!;
        });

    [Fact]
    public async Task An_unseen_alias_warns_on_a_conversion_that_always_selects_one_fieldless_union_case()
    {
        const string source = """
            using Old;
            namespace Old
            {
                public abstract record Detail
                {
                    public sealed record One : Detail;
                    public sealed record Two : Detail;
                }
            }
            namespace New
            {
                public abstract record Detail
                {
                    public sealed record One : Detail;
                    public sealed record Two : Detail;
                    public static implicit operator Old.Detail(Detail value) => new Old.Detail.One();
                }
            }
            namespace App { public sealed record Shape(Detail Item); }
            """;
        var run = await Run([Contract(), source], new Writes("global using Detail = New.Detail;"));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Equal(ContractRules.ConvertedField, ConvertedBesideGeneral(run.Analyzer).Id);
    }

    [Fact]
    public async Task A_writer_on_another_stream_does_not_make_a_reader_only_parent_apply_a_field_writer_conversion()
    {
        const string source = """
            using Old;
            namespace Old { public sealed record Detail(int Amount); }
            namespace New
            {
                public sealed record Detail(int Amount)
                {
                    public static implicit operator Old.Detail(Detail value) => new(0);
                    public static implicit operator Detail(Old.Detail value) => new(value.Amount);
                }
            }
            namespace App { public sealed record Shape(Detail Item); public sealed record Sent(Detail Other); }
            """;
        var contract = Contract("IOahuState<Sent> Stream { get; } void Apply(Shape item);");
        var run = await Run([contract, source], new Writes("global using Detail = New.Detail;"));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var warning = ConvertedBesideGeneral(run.Analyzer);
        Assert.Equal(ContractRules.ConvertedField, warning.Id);
        Assert.Contains("App.Sent.Other", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_late_generator_can_hide_the_original_writer_target_when_its_alias_is_removed()
    {
        const string source = """
            using Old;
            namespace Old
            {
                public class Parent { public sealed record Detail(int Amount); }
                public partial class Selected : Parent { }
            }
            namespace New
            {
                public class Selected
                {
                    public sealed record Detail(int Amount)
                    {
                        public static implicit operator Old.Parent.Detail(Detail value) => new(0);
                    }
                }
            }
            namespace App { public sealed record Shape(Selected.Detail Item); }
            """;
        const string generated = """
            global using Selected = New.Selected;
            namespace Old { public partial class Selected { public new sealed record Detail(int Amount); } }
            """;
        var late = await Run([Contract(), source], new Writes(generated));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal([0x00], Written(late));
        var warning = ConvertedBesideGeneral(late.Analyzer);
        Assert.Equal(ContractRules.ConvertedField, warning.Id);
        Assert.Contains("App.Shape.Item converts New.Selected.Detail to Old.Parent.Detail", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var visible = await Run([Contract(), source, generated]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Equal([0x0E], Written(visible));

        static byte[] Written(Ran run) => OtherGeneratorTests.Written(run.Output, "App.ScreenExporter", "WriteShape", assembly =>
        {
            var item = Activator.CreateInstance(assembly.GetType("New.Selected+Detail", throwOnError: true)!, 7);
            return Activator.CreateInstance(assembly.GetType("App.Shape", throwOnError: true)!, item)!;
        });
    }

    [Fact]
    public async Task A_converted_parent_writer_only_reads_the_fields_of_its_own_parameter_type()
    {
        const string source = """
            using Old;
            namespace Old { public sealed record Parent(Old.Detail Item); public sealed record Detail(int Amount); }
            namespace New
            {
                public sealed record Detail(int Amount)
                {
                    public static implicit operator Old.Detail(Detail value) => throw new System.InvalidOperationException();
                }
            }
            namespace Replacement
            {
                public sealed record Parent(Detail Item)
                {
                    public static implicit operator Old.Parent(Parent value) => new(new Old.Detail(7));
                }
            }
            namespace App { public sealed record Shape(Parent Value); }
            """;
        var run = await Run([Contract(), source], new Writes("global using Detail = New.Detail; global using Parent = Replacement.Parent;"));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var bytes = OtherGeneratorTests.Written(run.Output, "App.ScreenExporter", "WriteShape", assembly =>
        {
            var value = Activator.CreateInstance(assembly.GetType("New.Detail", throwOnError: true)!, 9);
            var parent = Activator.CreateInstance(assembly.GetType("Replacement.Parent", throwOnError: true)!, value);
            return Activator.CreateInstance(assembly.GetType("App.Shape", throwOnError: true)!, parent)!;
        });
        Assert.Equal([0x0E], bytes);
        var warning = ConvertedBesideGeneral(run.Analyzer);
        Assert.Equal(ContractRules.ConvertedField, warning.Id);
        Assert.Contains("App.Shape.Value converts Replacement.Parent to Old.Parent", warning.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_conversion_into_a_referenced_record_warns_for_both_project_and_metadata_references(bool asProject)
    {
        var library = Library("namespace Old; public readonly record struct Detail(int Amount);", asProject).WithAliases(["global"]);
        const string source = """
            using Old;
            namespace New
            {
                public sealed record Detail(int Amount)
                {
                    public static implicit operator Old.Detail(Detail value) => new(value.Amount);
                }
            }
            namespace App { public sealed record Shape(Detail Item); }
            """;
        var run = await Run([Contract(), source], new Writes("global using Detail = New.Detail;"), library);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Equal(ContractRules.ConvertedField, ConvertedBesideGeneral(run.Analyzer).Id);
    }

    private const string EquivalentRecords = """
        using Old;
        namespace Old { public sealed record Detail(int Amount); }
        namespace New
        {
            public sealed record Detail(int Amount)
            {
                public static implicit operator Detail(Old.Detail value) => new(value.Amount);
            }
        }
        namespace App { public sealed record Shape(Detail Count); }
        """;

    [Fact]
    public async Task A_wire_equivalent_alias_does_not_report_an_edit_to_field_nullability() =>
        await AssertEditToFieldNullability(CountRecord, "Double", "global using Double = System.Double;", []);

    // An alias that selects another record makes the reader's constructor call convert, which the exporter written for
    // the build would not: OAHU047 on the contract, though this conversion keeps the value. The edit is pending, and
    // adds nothing.
    [Fact]
    public async Task A_wire_equivalent_alias_that_makes_a_reader_convert_is_reported_and_an_edit_to_field_nullability_adds_nothing() =>
        await AssertEditToFieldNullability(EquivalentRecords, "Detail", "global using Detail = New.Detail;", [ContractRules.UnseenParts]);

    private static async Task AssertEditToFieldNullability(string shape, string type, string alias, string[] reported)
    {
        var before = await Run([Contract("void Move(Shape value);"), shape], new Writes(alias));
        Assert.Empty(before.Generator);
        Assert.Empty(before.Compiler);
        Assert.Equal(reported, before.Analyzer.Select(diagnostic => diagnostic.Id));
        var source = before.ProjectSources.Last();
        var edited = CSharpSyntaxTree.ParseText(shape.Replace($"{type} Count", $"{type}? Count", StringComparison.Ordinal),
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var afterEdit = before.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(afterEdit.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(afterEdit, before.ProjectSources));
    }

    [Fact]
    public async Task A_generated_alias_can_change_a_field_through_a_static_import()
    {
        const string source = """
            using System;
            using Old;
            namespace Old { public static class Statics { } }
            namespace New
            {
                public static class Provider
                {
                    public readonly record struct Double(int Amount)
                    {
                        public static implicit operator double(Double value) => value.Amount;
                    }
                }
            }
            namespace App { using static Statics; public sealed record Shape(Double Count); }
            """;
        const string alias = "global using Statics = New.Provider;";
        var withAlias = await Run([Contract(), source, alias]);
        Assert.Empty(withAlias.Compiler);
        Assert.Empty(withAlias.Analyzer);
        Assert.Contains("writer.WriteInt(value.Amount)", withAlias.Exporter, StringComparison.Ordinal);
        var run = await Run([Contract(), source], new Writes(alias));
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("writer.WriteDouble(value.Count)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Count", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains("double for App.Shape.Count, but the built contract uses Double", error.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unseen_alias_resolves_an_ambiguity_introduced_by_the_same_generator()
    {
        const string shape = "using System; using Other; namespace Other { public class Anchor {} } " +
            "namespace App { public sealed record Shape(Double Count); }";
        const string generated = CountAlias + " namespace Other { public class Double {} }";
        var run = await Run([Contract(), shape], new Writes(generated));
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("writer.WriteDouble(value.Count)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("double for App.Shape.Count, but the built contract uses int", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Count", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var visible = await Run([Contract(), shape, generated]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Count)", visible.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_omission_on_one_contract_cannot_excuse_a_silent_exporter_on_another()
    {
        const string contracts = """
            using AdamE.Oahu;
            namespace App;
            [OahuContract] public interface IOne { IOahuState<First> Value { get; } }
            [OahuContract] public interface ITwo { IOahuState<Second> Value { get; } }
            public sealed partial record First;
            public sealed partial record Second;
            """;
        const string fields = "namespace App; public sealed partial record First(int X); public sealed partial record Second(int Y);";
        var run = await Run([contracts], new Writes(fields));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        AssertLocations(run, ["First", "Second"]);

        // Keep the real diagnostic on First and simulate losing the one on Second.
        var first = Assert.Single(run.Analyzer, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("field X", StringComparison.Ordinal));
        var exporters = run.Output.SyntaxTrees.Where(tree => tree.FilePath.EndsWith("Exporter.g.cs", StringComparison.Ordinal))
            .ToDictionary(tree => Path.GetFileName(tree.FilePath));
        var error = await Assert.ThrowsAsync<Xunit.Sdk.EqualException>(() =>
            AssertFreshSignatures(run.Output, exporters, run.ProjectSources, false, [first]));
        Assert.Contains("Second", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_stale_exporter_is_compared_with_its_own_inputs_and_aliases(bool aliasWasVisible)
    {
        const string contracts = """
            using AdamE.Oahu;
            namespace App;
            [OahuContract] public interface IOne { IOahuState<First> Value { get; } }
            [OahuContract] public interface ITwo { IOahuState<Second> Value { get; } }
            [OahuContract] public interface IThree { IOahuState<Third> Value { get; } }
            """;
        const string shapes = """
            using System;
            using Other;
            namespace Other { public class Anchor {} }
            namespace App
            {
                public sealed record First(Double Count);
                public sealed record Second(Double Count);
                public sealed record Third(Double Count);
            }
            """;

        // Only One's exporter was refreshed. It saw either this alias name, or this input path before the alias
        // was added to it. In both cases the stale double for First is an editor edit.
        var before = await Run(aliasWasVisible ? [contracts, shapes, ""] : [contracts, shapes], markInputs: false);
        var refreshed = await Run([contracts, shapes, aliasWasVisible ? "global using Double = System.Double;" : ""], markInputs: false);
        var original = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("OneExporter.g.cs", StringComparison.Ordinal));
        var replacement = refreshed.Output.SyntaxTrees.Single(tree => tree.FilePath == original.FilePath);
        var token = TestContext.Current.CancellationToken;
        var alias = CSharpSyntaxTree.ParseText(CountAlias + " namespace Other { public class Double {} }",
            (CSharpParseOptions)original.Options, aliasWasVisible ? "Generated.cs" : refreshed.ProjectSources.Last().FilePath, cancellationToken: token);
        var output = before.Output.ReplaceSyntaxTree(original, replacement).AddSyntaxTrees(alias);
        Assert.Empty(output.GetDiagnostics(token).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        // The other two exporters saw neither. Removing the alias leaves Double ambiguous for both, requiring
        // the fallback to each exporter's generator inputs.
        var errors = await Analyze(output, []);
        Assert.Equal(2, errors.Count);
        Assert.All(errors, diagnostic => Assert.Equal(ContractRules.UnseenParts, diagnostic.Id));
        Assert.Contains(errors, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("App.Second.Count", StringComparison.Ordinal));
        Assert.Contains(errors, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("App.Third.Count", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Adding_an_alias_to_an_existing_unmarked_input_is_an_editor_edit()
    {
        var before = await Run([Contract(), CountRecord], markInputs: false);
        var source = before.ProjectSources.Last();
        var edited = CSharpSyntaxTree.ParseText(CountAlias + CountRecord, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var output = before.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, []));

        var generated = await Run([Contract(), CountRecord], markInputs: false, new Writes(CountAlias));
        var error = Assert.Single(generated.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(Location.None, error.Location);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_generated_alias_changes_a_contract_member_codec(bool method)
    {
        var member = method ? "void Apply(Double item);" : "IOahuState<Double> Count { get; }";
        var contract = "using System; " + Contract(member);
        const string support = """
            namespace New.Models { public sealed record Double(int X); }
            namespace App { public static class Extensions { public static void Apply(this IScreen screen, double item) { } } }
            """;
        var alias = method ? "global using Double = New.Models.Double;" : CountAlias;
        var ordinary = await Run([contract, support], new Writes(alias));
        Assert.Empty(ordinary.Generator);
        if (method)
            Assert.Empty(ordinary.Compiler); // The stale double binds the extension method instead.
        else
            Assert.Contains("CS1503", ordinary.Compiler); // Forward<double> cannot take IOahuState<int>.
        var diagnostic = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, diagnostic.Id);
        Assert.Equal(method ? "item" : "Count", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        var visible = await Run([contract, support, alias]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Analyzer);
        if (method)
        {
            Assert.NotNull(Dispatch(ordinary.Output).ReducedFrom);
            Assert.Equal(TypeKind.Interface, Dispatch(visible.Output).ContainingType.TypeKind);
        }
    }

    [Theory]
    [InlineData("", "(int X)", "(int X = 0)", "record {}", "record {X: int}")]
    [InlineData("(string Key)", "(string Key) : IOahuKeyed", " : IOahuKeyed", "record {Key: string}", "keyed record {Key: string}")]
    public async Task A_generated_part_of_the_original_record_cannot_hide_an_aliased_parameter_codec(
        string oldDeclaration, string newDeclaration, string generatedPart, string oldDefinition, string newDefinition)
    {
        var contract = "using Old; " + Contract("void Apply(Detail item);");
        var source = $$"""
            using AdamE.Oahu;
            namespace Old { public sealed partial record Detail{{oldDeclaration}}; }
            namespace New { public sealed record Detail{{newDeclaration}}; }
            namespace App { public static class Extensions { public static void Apply(this IScreen screen, Old.Detail item) { } } }
            """;
        var generated = $$"""
            global using Detail = New.Detail;
            using AdamE.Oahu;
            namespace Old { public sealed partial record Detail{{generatedPart}}; }
            """;

        var late = await Run([contract, source], new Writes(generated));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.NotNull(Dispatch(late.Output).ReducedFrom);
        Assert.Contains($"type Detail = {oldDefinition}", late.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(late.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("item", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains($"type Detail = {oldDefinition} for App.IScreen.Apply parameter item, but the built contract uses type Detail = {newDefinition}",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var visible = await Run([contract, source, generated]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Equal(TypeKind.Interface, Dispatch(visible.Output).ContainingType.TypeKind);
        Assert.Contains($"type Detail = {newDefinition}", visible.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generated_nested_type_is_reported_once_per_rebound_use_with_or_without_an_alias()
    {
        const string contract = """
            using System;
            using AdamE.Oahu;
            using Old;
            namespace App;
            public partial class Holder
            {
                [OahuContract] public interface IScreen { void Apply(Double item); void Save(Detail other); }
            }
            public static class Extensions
            {
                public static void Apply(this Holder.IScreen screen, double item) { }
                public static void Save(this Holder.IScreen screen, Old.Detail other) { }
            }
            """;
        const string original = "namespace Old; public sealed record Detail(string Text);";
        const string generated = """
            global using Double = App.Holder.Detail;
            namespace App;
            public partial class Holder { public sealed record Detail(int X); }
            """;
        await AssertReboundParameters(contract, original, generated);
    }

    [Fact]
    public async Task A_recursive_field_does_not_claim_the_diagnostic_for_a_second_rebound_parameter()
    {
        const string contract = """
            using AdamE.Oahu;
            using Old;
            using static Old.Types;
            namespace App;
            public partial class Holder
            {
                [OahuContract] public interface IScreen { void Apply(Types.Detail item); void Save(Detail other); }
            }
            public static class Extensions
            {
                public static void Apply(this Holder.IScreen screen, Old.Types.Detail item) { }
                public static void Save(this Holder.IScreen screen, Old.Types.Detail other) { }
            }
            """;
        const string original = """
            using AdamE.Oahu;
            namespace Old;
            public static class Types { public sealed record Detail(int Value, OahuList<Detail> Children); }
            """;
        const string generated = """
            global using Types = App.Holder;
            using AdamE.Oahu;
            namespace App;
            public partial class Holder { public sealed record Detail(string Value, OahuList<Detail> Children); }
            """;
        await AssertReboundParameters(contract, original, generated);
    }

    [Fact]
    public async Task A_shared_child_codec_is_reported_on_each_independently_rebound_parameter()
    {
        const string contract = """
            using AdamE.Oahu;
            using Old;
            using static Old.Types;
            namespace App;
            public partial class Holder
            {
                public sealed record Detail(Child Part);
                [OahuContract] public interface IScreen
                {
            #if SUPPRESS_APPLY
            #pragma warning disable OAHU047
            #endif
                    void Apply(Types.Detail item);
            #pragma warning restore OAHU047
                    void Save(Child other);
                }
            }
            public static class Extensions
            {
                public static void Apply(this Holder.IScreen screen, Old.Types.Detail item) { }
                public static void Save(this Holder.IScreen screen, Old.Types.Child other) { }
            }
            """;
        const string original = """
            namespace Old;
            public static class Types { public sealed record Detail(Child Part); public sealed record Child(int Value); }
            """;
        const string generated = """
            global using Types = App.Holder;
            namespace App;
            public partial class Holder { public sealed record Child(string Value); }
            """;
        await AssertReboundParameters(contract, original, generated);

        var onlyApply = contract.Replace("void Save(Child other);", "", StringComparison.Ordinal);
        var singleUse = await Run([onlyApply, original], new Writes(generated));
        Assert.Empty(singleUse.Compiler);
        var alias = Assert.Single(singleUse.Analyzer);
        Assert.Contains("type Child = record {Value: int} for App.Holder.IScreen.Apply parameter item",
            alias.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var suppressed = await Run(["#define SUPPRESS_APPLY\n" + contract, original], new Writes(generated));
        Assert.Empty(suppressed.Compiler);
        Assert.Empty(suppressed.Generator);
        Assert.NotNull(Dispatch(suppressed.Output, "Save").ReducedFrom);
        var error = Assert.Single(suppressed.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("other", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    private static async Task AssertReboundParameters(string contract, string original, string generated)
    {
        var late = await Run([contract, original], new Writes(generated));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.NotNull(Dispatch(late.Output).ReducedFrom);
        Assert.NotNull(Dispatch(late.Output, "Save").ReducedFrom);
        Assert.All(late.Analyzer, diagnostic => Assert.Equal(ContractRules.UnseenParts, diagnostic.Id));
        var token = TestContext.Current.CancellationToken;
        var locations = late.Analyzer.Select(diagnostic => diagnostic.Location)
            .Select(location => location.SourceTree!.GetText(token).ToString(location.SourceSpan));
        Assert.Equal(["item", "other"], locations.Order(StringComparer.Ordinal));

        var visible = await Run([contract, original, generated]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Equal(TypeKind.Interface, Dispatch(visible.Output).ContainingType.TypeKind);
        Assert.Equal(TypeKind.Interface, Dispatch(visible.Output, "Save").ContainingType.TypeKind);
    }

    [Theory]
    [InlineData("CancellationToken", "System.Int32", "System.Threading.CancellationToken", "the screen's cancellation token", "int")]
    [InlineData("Int32", "System.Threading.CancellationToken", "int", "int", "the screen's cancellation token")]
    public async Task A_generated_alias_switches_a_method_parameter_between_a_value_and_the_screen_token(
        string name, string target, string extensionType, string oldRole, string newRole)
    {
        var contract = Contract($"Task Apply({name} item);");
        var support = $$"""
            using System.Threading.Tasks;
            namespace App;
            public static class Extensions
            {
                public static Task Apply(this IScreen screen, {{extensionType}} item) => Task.CompletedTask;
            }
            """;
        var alias = $"global using {name} = {target};";

        var ordinary = await Run([contract, support], new Writes(alias));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.NotNull(Dispatch(ordinary.Output).ReducedFrom);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("item", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains($"uses {oldRole} for App.IScreen.Apply parameter item, but the built contract uses {newRole}", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var visible = await Run([contract, support, alias]);
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Equal(TypeKind.Interface, Dispatch(visible.Output).ContainingType.TypeKind);
    }

    private static IMethodSymbol Dispatch(Compilation compilation, string method = "Apply")
    {
        var token = TestContext.Current.CancellationToken;
        var tree = compilation.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("ScreenExporter.g.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var group = tree.GetRoot(token).DescendantNodes().OfType<MemberAccessExpressionSyntax>().Single(access => access.Name.Identifier.ValueText == method);
        return Assert.IsAssignableFrom<IMethodSymbol>(model.GetSymbolInfo(group, token).Symbol);
    }

    private const string CountAlias = "global using Double = System.Int32;";
    private const string CountRecord = "using System; namespace App; public sealed record Shape(Double Count);";

    [Theory]
    [InlineData("namespace App; public sealed record Shape(string Key) : IRow;",
        "namespace App; public interface IRow : AdamE.Oahu.IOahuKeyed { }", true)]
    [InlineData("using Original; namespace App { public sealed record Shape(string Key) : IRow; } namespace Original { public interface IRow : AdamE.Oahu.IOahuKeyed { } public interface IPlain { } }",
        "global using IRow = Original.IPlain;", false)]
    public async Task A_new_unmarked_file_can_change_row_identity_until_the_exporter_regenerates(string shape, string added, bool finalRow)
    {
        var before = await Run([Contract(), shape], markInputs: false);
        var regenerated = await Run([Contract(), shape, added], markInputs: false);
        var edited = before.Output.AddSyntaxTrees(regenerated.ProjectSources.Last());
        Assert.Empty(edited.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));

        var error = Assert.Single(await Analyze(edited, []));
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(Location.None, error.Location);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(finalRow ? "as unkeyed, but the built contract treats it as keyed" : "as keyed, but the built contract treats it as unkeyed", message, StringComparison.Ordinal);
        Assert.Contains("Regenerate the exporter after a source edit.", message, StringComparison.Ordinal);

        Assert.Empty(regenerated.Generator);
        Assert.Empty(regenerated.Compiler);
        Assert.Empty(regenerated.Analyzer);
        Assert.Contains(finalRow ? UnkeyedHash : KeyedHash, before.Exporter, StringComparison.Ordinal);
        Assert.Contains(finalRow ? KeyedHash : UnkeyedHash, regenerated.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_unmarked_alias_file_can_be_project_source_awaiting_regeneration()
    {
        var before = await Run([Contract(), CountRecord], markInputs: false);
        var regenerated = await Run([Contract(), CountRecord, CountAlias], markInputs: false);
        var edited = before.Output.AddSyntaxTrees(regenerated.ProjectSources.Last());
        Assert.Empty(edited.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Contains("writer.WriteDouble(value.Count)", before.Exporter, StringComparison.Ordinal);

        var error = Assert.Single(await Analyze(edited, []));
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(Location.None, error.Location);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("double for App.Shape.Count, but the built contract uses int", message, StringComparison.Ordinal);
        Assert.Contains("Regenerate the exporter after a source edit.", message, StringComparison.Ordinal);
        Assert.Contains("If another generator supplies the global using alias Double", message, StringComparison.Ordinal);

        Assert.Empty(regenerated.Generator);
        Assert.Empty(regenerated.Compiler);
        Assert.Empty(regenerated.Analyzer);
        Assert.Contains("writer.WriteInt(value.Count)", regenerated.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_field_diagnostic_lists_all_unseen_aliases_as_candidates()
    {
        var run = await Run([Contract(), CountRecord, "global using Visible = System.Boolean;"],
            new Writes("global using Text = System.String; " + CountAlias));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("double for App.Shape.Count, but the built contract uses int", message, StringComparison.Ordinal);
        Assert.Contains("any of these global using aliases (Double, Text)", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CountRecord)]
    [InlineData("using System; namespace App; public sealed partial record Shape(Double Count);")]
    public async Task An_unseen_global_alias_changes_a_field_codec(string shape)
    {
        var run = await Run([Contract(), shape], new Writes(CountAlias));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("writer.WriteDouble(value.Count)", run.Exporter, StringComparison.Ordinal);
        Assert.Contains("0x596a68aa6733cfd3UL", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Count", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Contains("Shape.Count", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("double", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("int", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(error.Location, Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree)).Location);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Output.Initialization)]
    [InlineData(Output.PreCompilation)]
    public async Task A_visible_alias_gives_the_exporter_the_built_field_codec(Output? output)
    {
        var run = output is null ? await Run([Contract(), CountRecord, CountAlias]) :
            await Run([Contract(), CountRecord], new Writes(CountAlias, output.Value));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Contains("writer.WriteInt(value.Count)", run.Exporter, StringComparison.Ordinal);
        Assert.Contains("0xbcf51f8bbe6805e4UL", run.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Adding_a_global_alias_in_project_source_before_regeneration_is_an_editor_edit()
    {
        var before = await Run([Contract(), CountRecord]);
        var added = CSharpSyntaxTree.ParseText(CountAlias, (CSharpParseOptions)before.ProjectSources.First().Options, "Aliases.cs",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await Analyze(before.Output.AddSyntaxTrees(added), before.ProjectSources.Append(added)));
    }

    [Fact]
    public async Task A_rebound_field_is_reported_once_when_the_generator_also_writes_an_empty_part()
    {
        var run = await Run([Contract(), "using System; namespace App; public sealed partial record Shape(Double Count);"],
            new Writes(CountAlias + " namespace App; public sealed partial record Shape;"));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("double for App.Shape.Count", Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reader_of_a_union_case_reports_the_alias_through_a_local_using()
    {
        const string source = "using System; namespace App { using Measure = Int32; public abstract record Shape " +
            "{ public sealed record Circle(Measure Count) : Shape; } }";
        var run = await Run([Contract("void Move(Shape value);"), source], new Writes("global using Int32 = System.Double;"));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("reader.ReadInt()", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("int for App.Shape.Circle.Count, but the built contract uses double", error.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_global_alias_with_the_same_wire_type_is_clean()
    {
        var run = await Run([Contract(), CountRecord], new Writes("global using Double = System.Double;"));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
    }

    [Theory]
    [InlineData(Output.Initialization)]
    [InlineData(Output.PreCompilation)]
    public async Task An_edit_using_an_alias_visible_to_the_generator_is_clean_before_regeneration(Output output)
    {
        var before = await Run([Contract(), CountRecord.Replace("Double Count", "double Count", StringComparison.Ordinal)],
            new Writes(CountAlias, output));
        var source = before.ProjectSources.Last();
        var edited = CSharpSyntaxTree.ParseText(CountRecord, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await Analyze(before.Output.ReplaceSyntaxTree(source, edited), before.ProjectSources));
    }

    private const string Declared = "namespace App;\npublic sealed partial record Shape;";

    private const string Fields = "namespace App;\npublic sealed partial record Shape(int Count);";

    // The issue's case: the record's fields are in the part the other generator writes. The exporter compiles, and
    // writes no field of the record, so before OAHU047 nothing at all was reported.
    [Fact]
    public async Task A_record_s_fields_in_another_generator_s_part_are_OAHU047_on_the_record()
    {
        var run = await Run([Contract(), Declared], new Writes(Fields));

        Assert.Equal(["Added.g.cs", "ScreenExporter.g.cs"], run.Files);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.DoesNotContain("value.Count", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source1.cs", error.Location.SourceTree!.FilePath);
        Assert.Equal("Shape", error.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal(
            "Record Shape has a part another source generator writes. No generator sees what another writes in its ordinary output, so Oahu's " +
            "generator read Shape without it, and its exporter was written without its field Count. Declare that part in " +
            "source, or have that generator write it in its post-initialization output, which every generator sees.",
            error.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_declared_only_by_a_generator_is_reported_at_the_contract_use(bool disableGeneratedWarnings)
    {
        var run = await Run([Contract()], new WritesShape(disableGeneratedWarnings));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("value.Count", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("its field Count", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Source0.cs", error.Location.SourceTree!.FilePath);
        Assert.Equal("Value", error.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
        Assert.Equal(error.Id, documentError.Id);
        Assert.Equal(error.Location, documentError.Location);
    }

    // Where nothing is marked, as where the analyzer runs without the package's props, no file is taken for the
    // project's: the error is the project's, with no location, which a generator's pragma cannot hide.
    [Fact]
    public async Task Without_the_package_source_metadata_the_error_is_the_project_s()
    {
        var run = await Run([Contract(), Declared], new Writes(Fields));
        var bare = run.Output.WithAnalyzers([new ContractAnalyzer()]);
        var error = Assert.Single(await bare.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(Location.None, error.Location);
    }

    // When another generator writes the contract as well as the record, there is no file of the project's to put the
    // error in, and a pragma in a generated file would hide it there: it is the project's, with no location.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_record_and_contract_written_only_by_a_generator_are_reported_for_the_project(bool disableGeneratedWarnings)
    {
        var run = await Run(["namespace App;\ninternal static class Handwritten { }"], new WritesContract(disableGeneratedWarnings));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.NotEqual("", run.Exporter);
        Assert.DoesNotContain("value.Count", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("its field Count", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(Location.None, error.Location);
    }

    private const string SuppressedUse = "\n#pragma warning disable OAHU047\nIOahuState<Shape> Value { get; }\n#pragma warning restore OAHU047\n";

    [Fact]
    public async Task A_pragma_on_the_contract_use_suppresses_the_error_on_a_wholly_generated_record()
    {
        var run = await Run([Contract(SuppressedUse)], new WritesShape(disableWarnings: false));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
    }

    [Fact]
    public async Task A_record_with_a_handwritten_part_is_reported_and_can_be_suppressed_there()
    {
        var run = await Run([Contract(SuppressedUse), Declared], new WritesShape(disableWarnings: true));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source1.cs", error.Location.SourceTree!.FilePath);
        Assert.Equal("Shape", error.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
        Assert.Equal(error.Id, documentError.Id);
        Assert.Equal(error.Location, documentError.Location);

        var suppressed = await Run([Contract(), "#pragma warning disable OAHU047\n" + Declared], new WritesShape(disableWarnings: false));
        Assert.Empty(suppressed.Compiler);
        Assert.Empty(suppressed.Generator);
        Assert.Empty(suppressed.Analyzer);
    }

    // A file the project marks as not its own, as a tool's output it compiles can be, is not where the error goes.
    [Fact]
    public async Task A_declaration_in_a_file_marked_as_not_project_source_is_not_where_the_error_goes()
    {
        var run = await Run([Contract(), Declared], new Writes(Fields));
        var declared = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var error = Assert.Single(await Analyze(run.Output, run.ProjectSources.Where(tree => tree != declared), notProjectSources: [declared]));

        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source0.cs", error.Location.SourceTree!.FilePath);
    }

    // Of two handwritten declarations, the error is on the first in the compilation's order, the order of the project's files.
    [Fact]
    public async Task Of_two_handwritten_declarations_the_error_is_on_the_first()
    {
        var run = await Run([Contract(), Declared, "namespace App;\npublic sealed partial record Shape { }"], new Writes(Fields));

        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source1.cs", error.Location.SourceTree!.FilePath);
    }

    // What the part adds is named, whatever it is: a row's interface, and each field.
    [Theory]
    [InlineData("namespace App;\npublic sealed partial record Shape(string Key);", "namespace App;\npublic sealed partial record Shape : IOahuKeyed;",
        "IOahuKeyed, which makes it a row")]
    [InlineData(Declared, "namespace App;\npublic sealed partial record Shape(string Key, int Count) : IOahuKeyed;",
        "IOahuKeyed, which makes it a row, and its fields Key and Count")]
    [InlineData(Declared, "namespace App;\npublic sealed partial record Shape(int Count, int Total, int Left);",
        "its fields Count, Total and Left")]
    [InlineData(Declared, "namespace App;\npublic sealed partial record Shape(Detail Item);\npublic sealed record Detail(int N);",
        "its field Item")]
    [InlineData(
        "namespace App;\npublic abstract partial record Shape(string Key) { public sealed record Circle(string Key, int R) : Shape(Key); }",
        "namespace App;\npublic abstract partial record Shape : IOahuKeyed;",
        "IOahuKeyed, which makes it a row")]
    public async Task What_another_generator_s_part_adds_is_named(string declared, string added, string unseen)
    {
        var run = await Run([Contract(), declared], new Writes(Usings + added));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.StartsWith(
            $"{(declared.Contains("abstract", StringComparison.Ordinal) ? "Union" : "Record")} Shape has a part another source generator writes.",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains($"its exporter was written without {unseen}. ", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // The exporter carries a line for each partial type, and each is compared on its own: the one another generator
    // wrote a part of is reported, and the other is not.
    [Fact]
    public async Task Each_partial_type_is_compared_on_its_own()
    {
        var run = await Run(
            [Contract("IOahuState<Shape> Value { get; } IOahuState<Other> Second { get; }"), Declared,
                "namespace App;\npublic sealed partial record Other(int N);"],
            new Writes(Fields));

        Assert.Empty(run.Compiler);
        Assert.Contains("\"1 global::App.Shape type Shape = record {}\\n1 global::App.Other type Other = record {N: int}\"", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith("Record Shape ", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Every generator sees what another writes at its initialization, or before the compilation, so Oahu's generator
    // reads the fields there. Output before the compilation is experimental in Roslyn.
    [Theory]
    [InlineData(Output.Initialization)]
    [InlineData(Output.PreCompilation)]
    public async Task A_part_another_generator_writes_at_its_initialization_is_read(Output output)
    {
        var run = await Run([Contract(), Declared], new Writes(Fields, output));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Contains("writer.WriteInt(value.Count)", run.Exporter, StringComparison.Ordinal);
    }

    private const string OuterShape = """
        namespace App;
        public sealed record Detail(int X);
        public partial class Outer
        {
            public sealed partial record Shape(Detail Item);
        }
        """;

    private const string NestedDetail = """
        namespace App;
        public partial class Outer
        {
            public sealed partial record Shape { public int Twice => Item.X * 2; }
            public sealed record Detail(int X, int Y)
            {
                public static implicit operator global::App.Detail(Detail d) => new global::App.Detail(d.X);
            }
        }
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_generated_nested_record_that_changes_a_field_s_wire_definition_is_reported(bool generated)
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var run = generated
            ? await Run([contract, OuterShape], new Writes(NestedDetail))
            : await Run([contract, OuterShape, NestedDetail]);

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(run.Output.GetTypeByMetadataName("App.Outer+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Outer.Detail", item.Type.ToDisplayString());
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        if (generated)
        {
            Assert.Contains("0x69a4cf7e7ead8a6bUL", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("NotNull<global::App.Detail>", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Equal(DiagnosticSeverity.Error, error.Severity);
            Assert.Contains("App.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("App.Outer.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        }
        else
        {
            Assert.Contains("0xcf1779915e541b4fUL", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("NotNull<global::App.Outer.Detail>", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
        }
    }

    [Theory]
    [InlineData(Output.Ordinary, true, true)]
    [InlineData(Output.Ordinary, true, false)]
    [InlineData(Output.Ordinary, false, true)]
    [InlineData(Output.Ordinary, false, false)]
    [InlineData(Output.Initialization, true, true)]
    [InlineData(Output.Initialization, true, false)]
    public async Task A_generated_record_can_rebind_the_exporter_parameter_itself(Output output, bool addField, bool nested)
    {
        const string record = "public sealed record Detail(int X);";
        var libraryType = nested ? $"namespace Lib; public class Outer {{ {record} }}" : $"namespace Lib; {record}";
        var typeName = nested ? "Lib.Outer.Detail" : "Lib.Detail";
        var reference = Library(libraryType, asProject: false).WithAliases([]);
        var replacement = addField ? libraryType.Replace("int X", "int X, int Y", StringComparison.Ordinal) : libraryType;
        var contract = Contract("IOahuState<Shape> Value { get; }");
        var shape = $"namespace App; public sealed record Shape({typeName} Item);";
        var run = await Run([contract, shape], new Writes(replacement, output), reference);

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var local = run.Output.Assembly.GetTypeByMetadataName(nested ? "Lib.Outer+Detail" : "Lib.Detail")!;
        var codec = Assert.Single(run.Output.GetTypeByMetadataName("App.ScreenExporter")!.GetTypeMembers("Codec"));
        var writer = Assert.IsAssignableFrom<IMethodSymbol>(Assert.Single(codec.GetMembers("WriteDetail")));
        Assert.True(SymbolEqualityComparer.Default.Equals(local, writer.Parameters[1].Type));

        var sawExtraField = addField && output == Output.Initialization;
        Assert.Equal(sawExtraField, run.Exporter.Contains("writer.WriteInt(value.Y)", StringComparison.Ordinal));
        Assert.Contains(sawExtraField ? "0xcf1779915e541b4fUL" : "0x69a4cf7e7ead8a6bUL", run.Exporter, StringComparison.Ordinal);
        if (addField && output == Output.Ordinary)
        {
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
            Assert.Contains(typeName, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("referenced assembly", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(run.Analyzer);
        }

        if (output == Output.Initialization)
        {
            // The generator saw the local type. An unrelated edit changes the contract hash while the editor
            // still has the old exporter, and must not make this binding look stale.
            var source = run.ProjectSources.First();
            var edited = CSharpSyntaxTree.ParseText(Contract("IOahuState<Shape> Value { get; } void Refresh();"),
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), run.ProjectSources));
        }
    }

    [Theory]
    [InlineData(Output.Ordinary)]
    [InlineData(Output.Initialization)]
    public async Task A_generated_record_can_shadow_a_type_in_an_enclosing_namespace(Output output)
    {
        const string shape = "namespace App.Screens; public sealed record Shape(Detail Item);";
        const string original = "namespace App; public sealed record Detail(int X);";
        const string replacement = """
            namespace App.Screens;
            public sealed record Detail(int X, int Y)
            {
                public static implicit operator global::App.Detail(Detail d) => new(d.X);
            }
            """;
        var run = await Run([Contract("IOahuState<Screens.Shape> Value { get; }"), shape, original], new Writes(replacement, output));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(run.Output.GetTypeByMetadataName("App.Screens.Shape")!.GetMembers("Item")));
        Assert.Equal("App.Screens.Detail", item.Type.ToDisplayString());
        if (output == Output.Ordinary)
        {
            Assert.Contains("NotNull<global::App.Detail>", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
            Assert.Contains("App.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("App.Screens.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(run.Analyzer);
            Assert.Contains("NotNull<global::App.Screens.Detail>", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Two_generated_bases_can_supply_the_same_inherited_field_type()
    {
        var source = InheritedDetail.Replace("public sealed record Shape(Detail Item);",
            "public partial class Inner { public sealed record Shape(Detail Item); }", StringComparison.Ordinal);
        source += "\npublic partial class Unrelated { public sealed record Marker; }";
        var sources = new[] { Contract("IOahuState<Outer.Inner.Shape> Value { get; } IOahuState<Unrelated.Marker> Marker { get; }"), source };
        const string addition = "namespace App; public partial class Outer : Parent { public partial class Inner : Parent { } } public partial class Unrelated : Parent { }";
        var visible = await Run(sources, new Writes(addition, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        var ordinary = await Run(sources, new Writes(addition));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.Contains("writer.WriteInt(value.X)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Outer : Parent", message, StringComparison.Ordinal);
        Assert.Contains("Inner : Parent", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Unrelated", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generated_base_can_rebind_a_contract_method_parameter()
    {
        const string source = """
            using AdamE.Oahu;
            namespace App;
            public sealed record Detail(int X);
            public partial class Outer
            {
                [OahuContract] public interface IScreen { void Apply(Detail item); }
            }
            public class Parent
            {
                public sealed record Detail(int X, int Y);
            }
            public static class Extensions
            {
                public static void Apply(this Outer.IScreen screen, Detail item) => screen.Apply(new Parent.Detail(item.X, 0));
            }
            """;
        var run = await Run([source], new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var message = Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("App.Parent.Detail", message, StringComparison.Ordinal);
        Assert.Contains("Outer : Parent", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Losing_an_inherited_record_can_rebind_a_field_to_a_builtin_duration()
    {
        const string source = """
            using System;
            namespace App;
            public class Group
            {
                public sealed record TimeSpan(int X)
                {
                    public static implicit operator TimeSpan(global::System.TimeSpan value) => new(value.Seconds);
                }
            }
            public partial class Outer { public class Middle : Group { } }
            public class Parent { public class Group { } }
            public class Leaf : Outer.Middle { public sealed record Shape(TimeSpan Item); }
            """;
        var sources = new[] { Contract("IOahuState<Leaf.Shape> Value { get; }"), source };
        var visible = await Run(sources, new Writes(OuterBase, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteDuration(value.Item)", visible.Exporter, StringComparison.Ordinal);
        var ordinary = await Run(sources, new Writes(OuterBase));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.Contains("writer.WriteInt(value.X)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteDuration(value.Item)", ordinary.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("Outer : Parent", message, StringComparison.Ordinal);
        Assert.Contains("System.TimeSpan", message, StringComparison.Ordinal);
        Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task A_base_edit_in_an_existing_unmarked_input_is_recognized_as_source()
    {
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), InheritedDetail], markInputs: false);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Contains("OahuInputFiles", run.Exporter, StringComparison.Ordinal);
        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var edited = CSharpSyntaxTree.ParseText(InheritedDetail.Replace("partial class Outer {", "partial class Outer : Parent {", StringComparison.Ordinal),
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var output = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, []));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_static_import_can_start_supplying_a_field_type_after_generation(bool originallyDuration)
    {
        const string declarations = """
            namespace Fallback { public sealed record TimeSpan(int X); }
            namespace App
            {
                public class Group { public class Box { } }
                public partial class Outer { public class Middle : Group { } }
                public class Parent
                {
                    public class Group
                    {
                        public class Box
                        {
                            public sealed record TimeSpan(int X, int Y)
                            {
                                public static implicit operator global::Fallback.TimeSpan(TimeSpan d) => new(d.X);
                                public static implicit operator global::System.TimeSpan(TimeSpan d) => global::System.TimeSpan.FromSeconds(d.X);
                            }
                        }
                    }
                }
            }
            """;
        const string shape = """
            namespace App
            {
                using static App.Outer.Middle.Box;
                public sealed record Shape(TimeSpan Item);
            }
            """;
        var fallback = originallyDuration ? "using System;" : "using Fallback;";
        string[] sources = [Contract(), declarations, fallback + "\n" + shape];
        var visible = await Run(sources, new Writes(OuterBase, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Empty(visible.Analyzer);
        var run = await Run(sources, new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains(originallyDuration ? "writer.WriteDuration(value.Item)" : "writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        Assert.Equal("App.Parent.Group.Box.TimeSpan", Assert.IsAssignableFrom<IPropertySymbol>(
            Assert.Single(run.Output.GetTypeByMetadataName("App.Shape")!.GetMembers("Item"))).Type.ToDisplayString());
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generated_base_can_turn_a_screen_token_into_a_wire_parameter()
    {
        const string source = """
            using AdamE.Oahu;
            using System.Threading;
            using System.Threading.Tasks;
            namespace App;
            public partial class Outer { [OahuContract] public interface IScreen { Task Apply(CancellationToken item); } }
            public class Parent { public sealed record CancellationToken(int X); }
            public static class Extensions
            {
                public static Task Apply(this Outer.IScreen screen, System.Threading.CancellationToken item) => Task.CompletedTask;
            }
            """;
        var seen = await Run([source], new Writes(OuterBase, Output.Initialization));
        Assert.Empty(seen.Compiler);
        Assert.Empty(seen.Generator);
        Assert.Empty(seen.Analyzer);
        Assert.Contains("Codec.ReadCancellationToken", seen.Exporter, StringComparison.Ordinal);
        var run = await Run([source], new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("CallTask(argument, _viewModel.Apply)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("Codec.ReadCancellationToken", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("member 0 method Apply()", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("member 0 method Apply(item: CancellationToken)", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generated_base_can_remove_the_last_named_type_from_the_contract()
    {
        const string source = """
            using AdamE.Oahu;
            using System;
            namespace App;
            public class Group { public sealed record TimeSpan(int X); }
            public partial class Outer { public class Middle : Group { } }
            public class Parent { public class Group { } }
            public class Leaf : Outer.Middle { [OahuContract] public interface IScreen { void Apply(TimeSpan item); } }
            public static class Extensions
            {
                public static void Apply(this Leaf.IScreen screen, Group.TimeSpan item) => screen.Apply(System.TimeSpan.FromSeconds(item.X));
            }
            """;
        var seen = await Run([source], new Writes(OuterBase, Output.Initialization));
        Assert.Empty(seen.Compiler);
        Assert.Empty(seen.Generator);
        Assert.Empty(seen.Analyzer);
        Assert.Contains("ReadDuration()", seen.Exporter, StringComparison.Ordinal);
        var run = await Run([source], new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("Codec.ReadTimeSpan", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadDuration()", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false, "Data")]
    [InlineData(false, true, "Data")]
    [InlineData(true, false, "Data")]
    [InlineData(true, true, "Data")]
    [InlineData(true, true, "Payload")]
    public async Task A_shared_child_reports_once_no_diagnostic_names_its_parent_field(bool aliasAndBase, bool sharedEnvelope, string replacementField)
    {
        const string originalAmount = "namespace Fallback; public sealed record Amount(int X);";
        const string newAmount = """
            public sealed record Amount(int X, int Z)
            {
                public static implicit operator global::Fallback.Amount(Amount item) => new(item.X);
            }
            """;
        var fieldType = sharedEnvelope ? "Envelope" : "Amount";
        var declarations = $$"""
            using Fallback;
            namespace App;
            public partial class Holder
            {
                public sealed record Envelope(Amount Measure);
                public sealed record Detail({{fieldType}} Data);
                public class Parent
                {
                    public sealed record Detail({{fieldType}} {{replacementField}}, int Y)
                    {
                        public static implicit operator global::App.Holder.Detail(Detail item) => new(item.{{replacementField}});
                    }
                }
            }
            """;
        var source = declarations + (aliasAndBase ? $"public class Amounts {{ {newAmount} }}" : "");
        var added = aliasAndBase
            ? "global using Amount = App.Amounts.Amount; namespace App; public partial class Holder : Amounts { }"
            : $"namespace App; public partial class Holder {{ {newAmount} }}";
        const string basePart = "public partial class Holder { public partial class Outer : Parent { } }";
        const string outerBase = "namespace App; " + basePart;

        var visible = await Run(Sources(false), new Writes(added + basePart, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var handwrittenBase = await Run([.. Sources(false), outerBase], new Writes(added));
        Assert.Contains("writer.WriteInt(value.Y)", handwrittenBase.Exporter, StringComparison.Ordinal);
        AssertMissingAmount(handwrittenBase, ["Value"]);

        var visibleAmount = await Run(Sources(false), new Writes(outerBase, initialization: added));
        Assert.Empty(visibleAmount.Compiler);
        Assert.Empty(visibleAmount.Generator);
        Assert.Contains("writer.WriteInt(value.Z)", visibleAmount.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", visibleAmount.Exporter, StringComparison.Ordinal);
        AssertLocations(visibleAmount, ["Outer"]);

        foreach (var suppressOuter in new[] { true, false })
        {
            var ordinary = await Run(Sources(suppressOuter), new Writes(added + basePart));
            Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
            if (!aliasAndBase)
            {
                AssertMissingAmount(ordinary, suppressOuter ? ["Value"] : ["Outer", "Value"]);
                continue;
            }

            // No single declaration explains the child here, so only the general check can report it. The stream
            // already has the base's diagnostic, and the child is reported once that base is in source, as above.
            Assert.Empty(ordinary.Compiler);
            Assert.Empty(ordinary.Generator);
            Assert.DoesNotContain("writer.WriteInt(value.Z)", ordinary.Exporter, StringComparison.Ordinal);
            AssertLocations(ordinary, suppressOuter ? [] : ["Outer"]);
        }

        string[] Sources(bool suppressOuter) =>
        [
            Contract("IOahuState<Holder.Outer.Shape> Value { get; }"), originalAmount, source,
            "namespace App;\n" + WithSuppression("public partial class Holder { public partial class Outer { public sealed record Shape(Detail Item); } }", suppressOuter),
        ];

        void AssertMissingAmount(Ran run, string[] locations)
        {
            Assert.Empty(run.Compiler);
            Assert.Empty(run.Generator);
            Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteInt(value.Z)", run.Exporter, StringComparison.Ordinal);
            AssertLocations(run, locations);
            var message = aliasAndBase ? "type Amount = record {X: int, Z: int}" : "App.Holder.Amount";
            Assert.Single(run.Analyzer, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains(message, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_child_rebound_only_in_the_replacement_parent_keeps_its_stream_diagnostic(bool useAlias, bool generatedTag)
    {
        const string types = """
            namespace Old { public sealed record Detail(App.Amount Data); }
            namespace App
            {
                public sealed record Amount(int X);
                public partial class Parent
                {
                    public sealed record Detail(Amount Data, int Y, Tag Flag)
                    {
                        public static implicit operator Old.Detail(Detail item) => new(item.Data);
                    }
                }
            }
            """;
        const string shape = """
            using Old;
            namespace App;
            #pragma warning disable OAHU047
            public partial class Outer { public sealed record Shape(Detail Item); }
            """;
        const string child = """
            namespace App
            {
                public partial class Parent
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator global::App.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        var binding = useAlias ? "global using Detail = App.Parent.Detail;" : "namespace App { public partial class Outer : Parent { } }";
        const string tag = "namespace App { public enum Tag { One, Two } }";
        var lateTag = generatedTag ? tag : "";
        string[] sources = [Contract("IOahuState<Outer.Shape> Value { get; }"), types + (generatedTag ? "" : tag), shape];

        var ordinary = await Run(sources, new Writes(binding + child + lateTag));
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        AssertMissingChild(ordinary);

        var bindingInSource = await Run([.. sources, binding + lateTag], new Writes(child));
        Assert.Contains("writer.WriteInt(value.Y)", bindingInSource.Exporter, StringComparison.Ordinal);
        AssertMissingChild(bindingInSource);

        // With the nested Amount already visible, selecting the replacement parent explains both fields.
        var childInSource = await Run([.. sources, child], new Writes(binding + lateTag));
        Assert.Empty(childInSource.Compiler);
        Assert.Empty(childInSource.Generator);
        Assert.Empty(childInSource.Analyzer);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", childInSource.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", childInSource.Exporter, StringComparison.Ordinal);

        var visible = await Run(sources, new Writes(binding + child + lateTag, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        static void AssertMissingChild(Ran run)
        {
            Assert.Empty(run.Compiler);
            Assert.Empty(run.Generator);
            Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteInt(value.Z)", run.Exporter, StringComparison.Ordinal);
            AssertLocations(run, ["Value"]);
            Assert.Contains("App.Parent.Amount", Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_child_codec_still_reports_when_the_replacement_parent_is_generated(bool useAlias)
    {
        const string types = """
            namespace Old { public sealed record Detail(App.Amount Data); }
            namespace App
            {
                public sealed record Amount(int X);
                public partial class Parent { }
            }
            """;
        const string shape = """
            using Old;
            namespace App;
            #pragma warning disable OAHU047
            public partial class Outer { public sealed record Shape(Detail Item); }
            """;
        var binding = useAlias ? "global using Detail = App.Parent.Detail;" : "namespace App { public partial class Outer : Parent { } }";
        const string parent = """
            namespace App
            {
                public partial class Parent
                {
                    public sealed record Detail(Amount Data, int Y)
                    {
                        public static implicit operator Old.Detail(Detail item) => new(item.Data);
                    }
                }
            }
            """;
        const string child = """
            namespace App
            {
                public partial class Parent
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator global::App.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        string[] sources = [Contract("IOahuState<Outer.Shape> Value { get; }"), types, shape];

        var visible = await Run(sources, new Writes(binding + parent + child, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var parentVisible = await Run(sources, new Writes(child, initialization: binding + parent));
        Assert.Contains("writer.WriteInt(value.Y)", parentVisible.Exporter, StringComparison.Ordinal);
        AssertMissingChild(parentVisible);

        var ordinary = await Run(sources, new Writes(binding + parent + child));
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        AssertMissingChild(ordinary);

        static void AssertMissingChild(Ran run)
        {
            Assert.Empty(run.Compiler);
            Assert.Empty(run.Generator);
            Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteInt(value.Z)", run.Exporter, StringComparison.Ordinal);
            AssertLocations(run, ["Value"]);
            Assert.Contains("App.Parent.Amount", Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_generated_nested_record_and_its_independently_generated_child_are_reported_separately()
    {
        const string source = """
            using Old;
            namespace Old { public sealed record Detail(global::App.Amount Data); }
            namespace App
            {
                public sealed record Amount(int X);
                public partial class Outer { public sealed record Shape(Detail Item); }
            }
            """;
        const string parent = """
            namespace App
            {
                public partial class Outer
                {
                    public sealed record Detail(Amount Data, int Y)
                    {
                        public static implicit operator Old.Detail(Detail item) => new(item.Data);
                    }
                }
            }
            """;
        const string child = """
            namespace App
            {
                public partial class Outer
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator global::App.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        string[] sources = [Contract("IOahuState<Outer.Shape> Value { get; }"), source];

        var visible = await Run(sources, new Writes(parent + child, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var parentVisible = await Run(sources, new Writes(child, initialization: parent));
        AssertRun(parentVisible, writesY: true, "Amount");

        var childVisible = await Run(sources, new Writes(parent, initialization: child));
        AssertRun(childVisible, writesY: false, "Detail");

        var ordinary = await Run(sources, new Writes(parent + child));
        AssertRun(ordinary, writesY: false, "Amount", "Detail");

        static void AssertRun(Ran run, bool writesY, params string[] reported)
        {
            Assert.Empty(run.Compiler);
            Assert.Empty(run.Generator);
            Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
            Assert.Equal(writesY, run.Exporter.Contains("writer.WriteInt(value.Y)", StringComparison.Ordinal));
            Assert.DoesNotContain("writer.WriteInt(value.Z)", run.Exporter, StringComparison.Ordinal);
            AssertLocations(run, Enumerable.Repeat("Value", reported.Length));
            foreach (var type in reported)
                Assert.Single(run.Analyzer, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains($"App.Outer.{type}", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_child_rebound_by_both_an_alias_and_a_base_is_reported_once_its_replacement_parent_is_visible()
    {
        const string source = """
            using Old;
            namespace Old { public sealed record Detail(global::Fallback.Amount Data); }
            namespace Fallback { public sealed record Amount(int X); }
            namespace App
            {
                public partial class Outer { public sealed record Shape(Detail Item); }
                public class Amounts
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator global::Fallback.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        const string parent = """
            namespace App
            {
                public partial class Outer
                {
                    public sealed record Detail(Amount Data, int Y)
                    {
                        public static implicit operator Old.Detail(Detail item) => new(item.Data);
                    }
                }
            }
            """;
        const string alias = "global using Amount = App.Amounts.Amount; ";
        const string import = "using Fallback; ";
        const string basePart = "namespace App { public partial class Outer : Amounts { } }";
        string[] sources = [Contract("IOahuState<Outer.Shape> Value { get; }"), source];

        var visible = await Run(sources, new Writes(alias + import + basePart + parent, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var parentVisible = await Run(sources, new Writes(alias + basePart, initialization: import + parent));
        Assert.Empty(parentVisible.Compiler);
        Assert.Empty(parentVisible.Generator);
        Assert.Contains("writer.WriteInt(value.Y)", parentVisible.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", parentVisible.Exporter, StringComparison.Ordinal);
        Assert.Contains("Z: int", Assert.Single(parentVisible.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var childBindingsVisible = await Run(sources, new Writes(import + parent, initialization: alias + basePart));
        Assert.Empty(childBindingsVisible.Compiler);
        Assert.Empty(childBindingsVisible.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", childBindingsVisible.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", childBindingsVisible.Exporter, StringComparison.Ordinal);
        AssertLocations(childBindingsVisible, ["Value"]);
        Assert.Contains("App.Outer.Detail", Assert.Single(childBindingsVisible.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var ordinary = await Run(sources, new Writes(alias + import + basePart + parent));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", ordinary.Exporter, StringComparison.Ordinal);
        // The stream has the replacement record's diagnostic. The child that no single declaration explains is
        // reported once the record is visible to the generator, as in the run above.
        AssertLocations(ordinary, ["Value"]);
        Assert.Contains("App.Outer.Detail", Assert.Single(ordinary.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_replacement_record_keeps_a_child_diagnostic_below_an_aliased_envelope()
    {
        const string source = """
            using Old;
            using Fallback;
            namespace Old
            {
                public sealed record Envelope(global::Fallback.Amount Measure);
                public sealed record Detail(Envelope Data);
            }
            namespace Fallback { public sealed record Amount(int X); }
            namespace App
            {
                public partial class Outer { public sealed record Shape(Detail Item); }
                public partial class Holder
                {
                    public sealed record Envelope(Amount Measure)
                    {
                        public static implicit operator global::Old.Envelope(Envelope item) => new(item.Measure);
                    }
                }
                public class Amounts
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator global::Fallback.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        const string parent = """
            namespace App
            {
                public partial class Outer
                {
                    public sealed record Detail(Envelope Data, int Y)
                    {
                        public static implicit operator Old.Detail(Detail item) => new(item.Data);
                    }
                }
            }
            """;
        const string aliases = "global using Amount = App.Amounts.Amount; global using Envelope = App.Holder.Envelope; ";
        const string import = "using Old; ";
        const string basePart = "namespace App { public partial class Holder : Amounts { } }";
        string[] sources = [Contract("IOahuState<Outer.Shape> Value { get; }"), source];

        var visible = await Run(sources, new Writes(aliases + import + basePart + parent, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var parentVisible = await Run(sources, new Writes(aliases + basePart, initialization: import + parent));
        Assert.Empty(parentVisible.Compiler);
        Assert.Empty(parentVisible.Generator);
        Assert.Contains("writer.WriteInt(value.Y)", parentVisible.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", parentVisible.Exporter, StringComparison.Ordinal);
        AssertLocations(parentVisible, ["Value"]);
        Assert.Contains("Z: int", Assert.Single(parentVisible.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var ordinary = await Run(sources, new Writes(aliases + import + basePart + parent));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.Contains(ordinary.Analyzer, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Outer.Detail", StringComparison.Ordinal));
        Assert.Contains(ordinary.Analyzer, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("Z: int", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_alias_diagnostic_comes_before_an_independent_amount_change_on_the_stream(bool suppressItem)
    {
        const string declarations = """
            using Old;
            namespace Old
            {
                public sealed record Amount(int X);
                public sealed record Price(int X);
                public sealed record Detail(Price P, App.Holder.Envelope Data);
            }
            namespace New
            {
                public sealed record Price(int X, int Y);
                public sealed record Detail(Price P, App.Holder.Envelope Data)
                {
                    public static implicit operator Old.Detail(Detail item) => new(new(item.P.X), item.Data);
                }
            }
            namespace App
            {
                public partial class Holder { public sealed record Envelope(Amount Measure); }
                public class Amounts
                {
                    public sealed record Amount(int X, int Z)
                    {
                        public static implicit operator Old.Amount(Amount item) => new(item.X);
                    }
                }
            }
            """;
        const string detailAlias = "global using Detail = New.Detail;";
        const string amount = "global using Amount = App.Amounts.Amount; namespace App; public partial class Holder : Amounts { }";
        var shape = "using Old; namespace App;\n" + WithSuppression("public sealed record Shape(Detail Item);", suppressItem);
        string[] sources = [Contract(), declarations, shape];
        var visible = await Run(sources, new Writes(detailAlias + amount, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Z)", visible.Exporter, StringComparison.Ordinal);

        var amountVisible = await Run([.. sources, amount], new Writes(detailAlias));
        AssertRepair(amountVisible, "Z", "Y", "type Price = record {X: int, Y: int}", suppressItem ? [] : ["Item"]);
        var detailVisible = await Run([.. sources, detailAlias], new Writes(amount));
        AssertRepair(detailVisible, "Y", "Z", "type Amount = record {X: int, Z: int}", ["Value"]);

        var run = await Run(sources, new Writes(detailAlias + amount));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Z)", run.Exporter, StringComparison.Ordinal);
        // The stream has the alias diagnostic on Item. The amount change, which only the general check can
        // report, appears on the stream once the alias is visible to the generator, as in detailVisible.
        AssertLocations(run, suppressItem ? [] : ["Item"]);
        if (!suppressItem)
        {
            // The alias diagnostic quotes the first definition that differs below Item, whichever declaration changed it.
            Assert.Contains("for App.Shape.Item", Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }

        static void AssertRepair(Ran run, string written, string omitted, string difference, string[] locations)
        {
            Assert.Empty(run.Compiler);
            Assert.Empty(run.Generator);
            Assert.Contains($"writer.WriteInt(value.{written})", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain($"writer.WriteInt(value.{omitted})", run.Exporter, StringComparison.Ordinal);
            AssertLocations(run, locations);
            Assert.All(run.Analyzer, diagnostic => Assert.Contains(difference, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_generated_base_and_an_independent_nested_type_are_reported_at_their_own_uses(bool baseFirst)
    {
        const string source = """
            namespace App;
            public sealed record Detail(int X);
            public partial class Parent { public sealed record Existing(Detail Item); }
            #pragma warning disable OAHU047
            public partial class Outer { public sealed record SecondShape(Detail Item); }
            #pragma warning restore OAHU047
            """;
        const string added = """
            namespace App;
            public partial class Outer : Parent { }
            public partial class Parent
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator global::App.Detail(Detail d) => new(d.X);
                }
            }
            """;
        const string nestedStream = "IOahuState<Parent.Existing> First { get; }";
        const string inheritedStream = "IOahuState<Outer.SecondShape> Second { get; }";
        var sources = new[] { Contract(baseFirst ? inheritedStream + nestedStream : nestedStream + inheritedStream), source };
        var visible = await Run(sources, new Writes(added, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        var run = await Run(sources, new Writes(added));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("First", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_base_and_alias_can_independently_supply_the_same_rebound_field_type(bool markInputs)
    {
        var sources = new[] { Contract("IOahuState<Outer.Shape> Value { get; }"), AliasedDetail };
        var seen = await Run(sources, markInputs, new Writes(AliasedBase, Output.Initialization));
        Assert.Empty(seen.Compiler);
        Assert.Empty(seen.Generator);
        Assert.Empty(seen.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", seen.Exporter, StringComparison.Ordinal);
        var run = await Run(sources, markInputs, new Writes(AliasedBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        var message = error.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("type Detail = record {X: int}", message, StringComparison.Ordinal);
        Assert.Contains("type Detail = record {X: int, Y: int}", message, StringComparison.Ordinal);
        if (!markInputs)
            Assert.Equal(Location.None, error.Location);
        else
            Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_suppressed_partial_record_omission_leaves_an_independent_signature_difference(bool suppressOther)
    {
        const string streams = "IOahuState<Other> Extra { get; } IOahuState<Outer.Shape> Value { get; }";
        var other = (suppressOther ? "#pragma warning disable OAHU047\n" : "") + "namespace App; public sealed partial record Other;";
        var sources = new[] { Contract(streams), AliasedDetail, other };
        const string addition = AliasedBase + "\npublic sealed partial record Other(int Count);";
        var visible = await Run(sources, new Writes(addition, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Count)", visible.Exporter, StringComparison.Ordinal);

        var run = await Run(sources, new Writes(addition));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Count)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer, diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("type Detail = record {X: int, Y: int}", StringComparison.Ordinal));
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        if (suppressOther)
            Assert.Single(run.Analyzer);
        else
            Assert.Contains("field Count", Assert.Single(run.Analyzer, otherError => otherError != error).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private const string AliasedDetail = """
        using Fallback;
        namespace Fallback { public sealed record Detail(int X); }
        namespace App
        {
            public partial class Outer { public sealed record Shape(Detail Item); }
            public class Parent
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator Fallback.Detail(Detail value) => new(value.X);
                }
            }
        }
        """;
    private const string AliasedBase = "global using Detail = App.Parent.Detail; namespace App; public partial class Outer : Parent { }";

    private const string InheritedDetail = """
        namespace App;
        public sealed record Detail(int X);
        public partial class Outer { public sealed record Shape(Detail Item); }
        public class Parent
        {
            public sealed record Detail(int X, int Y)
            {
                public static implicit operator global::App.Detail(Detail d) => new(d.X);
            }
        }
        """;

    private const string OuterBase = "namespace App; public partial class Outer : Parent { }";

    public static TheoryData<bool, bool, Output, string?> FieldCoverageCases
    {
        get
        {
            var cases = new TheoryData<bool, bool, Output, string?>();
            foreach (var shared in new[] { true, false })
            {
                foreach (var handwritten in new[] { true, false })
                {
                    foreach (var suppressed in new string?[] { null, "First", "Second" })
                        cases.Add(shared, handwritten, Output.Ordinary, suppressed);
                    cases.Add(shared, handwritten, Output.Initialization, null);
                }
            }
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(FieldCoverageCases))]
    public async Task Each_stream_keeps_its_own_generated_base_diagnostic(bool shared, bool handwritten, Output output, string? suppressed)
    {
        var declarations = shared ? InheritedDetail : InheritedDetail.Replace("record Shape(Detail Item);",
            "record Shape(Detail Item); public sealed record Other(Detail Item);", StringComparison.Ordinal);
        var contract = Contract(WithSuppression("IOahuState<Outer.Shape> First { get; }", suppressed == "First") +
            WithSuppression($"IOahuState<Outer.{(shared ? "Shape" : "Other")}> Second {{ get; }}", suppressed == "Second") +
            "IOahuState<int> Unaffected { get; }");
        var run = handwritten
            ? await Run([contract, declarations], new Writes(OuterBase, output))
            : await Run([contract], new Writes(OuterBase, output, initialization: declarations));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        if (output == Output.Initialization)
        {
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
            return;
        }

        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var expected = handwritten ? (shared ? new[] { "Outer" } : ["Outer", "Outer"]) :
            new[] { "First", "Second" }.Where(member => member != suppressed).ToArray();
        AssertLocations(run, expected);
        Assert.All(run.Analyzer, diagnostic => Assert.Contains("Outer : Parent", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("First")]
    [InlineData("Second")]
    [InlineData("Apply")]
    public async Task Every_use_gets_an_unexplained_signature_difference(string? suppressed)
    {
        var declarations = AliasedDetail.Replace("public static implicit operator Fallback.Detail",
            "public static implicit operator Detail(Fallback.Detail value) => new(value.X, 0); public static implicit operator Fallback.Detail", StringComparison.Ordinal);
        var contract = Contract(WithSuppression("IOahuState<Outer.Shape> First { get; }", suppressed == "First") +
            WithSuppression("IOahuState<Outer.Shape> Second { get; }", suppressed == "Second") +
            WithSuppression("void Apply(Outer.Shape item);", suppressed == "Apply") + "IOahuState<int> Unaffected { get; }");
        var run = await Run([contract, declarations], new Writes(AliasedBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        AssertLocations(run, new[] { "First", "Second", "Apply" }.Where(name => name != suppressed)
            .Select(name => name == "Apply" ? "item" : name));
        Assert.All(run.Analyzer, diagnostic => Assert.Contains("type Detail = record {X: int, Y: int}", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    private static string WithSuppression(string declaration, bool suppressed) => suppressed
        ? $"\n#pragma warning disable OAHU047\n{declaration}\n#pragma warning restore OAHU047\n" : declaration + "\n";

    private static void AssertLocations(Ran run, IEnumerable<string> expected)
    {
        Assert.All(run.Analyzer, diagnostic => Assert.Equal(ContractRules.UnseenParts, diagnostic.Id));
        var actual = run.Analyzer.Select(diagnostic =>
            diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(Output.Ordinary)]
    [InlineData(Output.Initialization)]
    [InlineData(null)]
    public async Task A_field_rebound_through_a_base_class_needs_a_codec_for_the_inherited_type(Output? output)
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var run = output is { } generated
            ? await Run([contract, InheritedDetail], new Writes(OuterBase, generated))
            : await Run([contract, InheritedDetail, OuterBase]);

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(run.Output.GetTypeByMetadataName("App.Outer+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Parent.Detail", item.Type.ToDisplayString());
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        if (output == Output.Ordinary)
        {
            Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("0x69a4cf7e7ead8a6bUL", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            var message = error.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("App.Detail", message, StringComparison.Ordinal);
            Assert.Contains("App.Parent.Detail", message, StringComparison.Ordinal);
            Assert.Contains("Outer : Parent", message, StringComparison.Ordinal);
            Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
            var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
            Assert.Equal(error.Location, documentError.Location);
            Assert.Equal(error.Id, documentError.Id);
        }
        else
        {
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Contains("0xcf1779915e541b4fUL", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
        }
    }

    // The other stream already gives the exporter a writer for Parent.Detail, so the missing codec cannot show the
    // rebinding. Only the field's own codec does: the exporter writes it as the duration the alias named.
    [Theory]
    [InlineData(Output.Ordinary)]
    [InlineData(Output.Initialization)]
    [InlineData(null)]
    public async Task A_generated_base_that_hides_an_alias_is_reported_when_another_stream_already_has_the_inherited_writer(Output? output)
    {
        const string source = """
            using Detail = System.TimeSpan;
            namespace App;

            public partial class Outer { public sealed record Shape(Detail Item); }

            public class Parent
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator global::System.TimeSpan(Detail d) =>
                        global::System.TimeSpan.FromTicks(d.X);
                }
            }
            """;
        var contract = Contract("IOahuState<Outer.Shape> Value { get; } IOahuState<Parent.Detail> Other { get; }");
        var run = output is { } generated
            ? await Run([contract, source], new Writes(OuterBase, generated))
            : await Run([contract, source, OuterBase]);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(run.Output.GetTypeByMetadataName("App.Outer+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Parent.Detail", item.Type.ToDisplayString());
        Assert.Contains("WriteDetail(global::AdamE.Oahu.Wire.OahuWriter writer, global::App.Parent.Detail value)", run.Exporter, StringComparison.Ordinal);
        Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        if (output == Output.Ordinary)
        {
            Assert.Contains("writer.WriteDuration(value.Item)", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Equal("The exporter of Screen was written for System.TimeSpan at App.Outer.Shape.Item, but the built contract uses App.Parent.Detail. " +
                "The wire definition at this use differs from the exporter's. " +
                "Declare the base class (Outer : Parent) in source or post-initialization output so Oahu sees the same field type.",
                error.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains(error.Location.SourceTree, run.ProjectSources);
            Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
            var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
            Assert.Equal(error.Location, documentError.Location);
            Assert.Equal(error.Id, documentError.Id);
        }
        else
        {
            Assert.Empty(run.Analyzer);
            Assert.Contains("Codec.WriteDetail(writer, global::AdamE.Oahu.Wire.OahuWriter.NotNull<global::App.Parent.Detail>(value.Item, \"Shape.Item\"))", run.Exporter, StringComparison.Ordinal);
            Assert.DoesNotContain("writer.WriteDuration(value.Item)", run.Exporter, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(Output.Ordinary, false)]
    [InlineData(Output.Ordinary, true)]
    [InlineData(Output.Initialization, false)]
    public async Task A_generated_base_can_rebind_the_qualifier_of_a_field_type(Output output, bool throughAncestor)
    {
        var source = """
            namespace App;
            public class Group { public sealed record Detail(int X); }
            public partial class Outer { public sealed record Shape(Group.Detail Item); }
            public class Parent
            {
                public class Group
                {
                    public sealed record Detail(int X, int Y)
                    {
                        public static implicit operator global::App.Group.Detail(Detail d) => new(d.X);
                    }
                }
            }
            """;
        var derived = throughAncestor ? "Middle" : "Outer";
        if (throughAncestor)
            source += "\npublic partial class Middle { } public partial class Outer : Middle { }";
        var generated = $"namespace App; public partial class {derived} : Parent {{ }}";
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), source], new Writes(generated, output));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        if (output == Output.Ordinary)
        {
            Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            var message = error.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("App.Parent.Group.Detail", message, StringComparison.Ordinal);
            Assert.Contains($"{derived} : Parent", message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
        }
    }

    private const string InheritedGroup = """
        namespace App;
        public class Group { public sealed record Detail(int X); }
        public partial class Outer { public class Middle : Group { } }
        public class Parent
        {
            public class Group
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator global::App.Group.Detail(Detail d) => new(d.X);
                }
            }
        }
        """;

    [Theory]
    [InlineData(Output.Ordinary)]
    [InlineData(Output.Initialization)]
    public async Task A_generated_base_can_rebind_the_name_in_an_ancestors_handwritten_base_list(Output output)
    {
        const string source = InheritedGroup + "\npublic class Leaf : Outer.Middle { public sealed record Shape(Detail Item); }";
        var run = await Run([Contract("IOahuState<Leaf.Shape> Value { get; }"), source], new Writes(OuterBase, output));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Equal("App.Parent.Group", run.Output.GetTypeByMetadataName("App.Outer+Middle")!.BaseType!.ToDisplayString());
        if (output == Output.Ordinary)
        {
            Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
        }
    }

    [Theory]
    [InlineData("public sealed record Shape(Outer.Middle.Detail Item);", "Shape")]
    [InlineData("public partial class Outer { public sealed record Shape(Selected Item); }", "Outer.Shape")]
    [InlineData("public sealed record Shape(Selected Item);", "Shape")]
    public async Task A_qualified_field_tracks_the_base_that_supplies_its_type_even_through_an_alias(string declaration, string shape)
    {
        var sources = new[]
        {
            Contract($"IOahuState<{shape}> Value {{ get; }}"), InheritedGroup, "namespace App; " + declaration,
            "global using Selected = App.Outer.Middle.Detail;",
        };
        var ordinary = await Run(sources, new Writes(OuterBase));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.Contains("writer.WriteInt(value.X)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var visible = await Run(sources, new Writes(OuterBase, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
        Assert.Empty(visible.Analyzer);
    }

    [Fact]
    public async Task A_changed_base_can_remove_an_inherited_name_and_expose_a_namespace_type()
    {
        const string source = """
            namespace App;
            public class Group { public sealed record Detail(int X); }
            public partial class Outer { public class Middle : Group { } }
            public class Parent { public class Group { } }
            public sealed record Detail(int X, int Y)
            {
                public static implicit operator global::App.Group.Detail(Detail d) => new(d.X);
            }
            public class Leaf : Outer.Middle { public sealed record Shape(Detail Item); }
            """;
        var sources = new[] { Contract("IOahuState<Leaf.Shape> Value { get; }"), source };
        var visible = await Run(sources, new Writes(OuterBase, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);

        var run = await Run(sources, new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(run.Output.GetTypeByMetadataName("App.Leaf+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Detail", item.Type.ToDisplayString());
        Assert.Contains("writer.WriteInt(value.X)", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
        Assert.Equal(error.Location, documentError.Location);

        // In an editor, qualifying the field can leave the same stale codec and the same generated base.
        // The base no longer changes lookup at this use.
        var tree = run.ProjectSources.Single(part => part.FilePath == "Source1.cs");
        var qualified = source.Replace("Shape(Detail Item)", "Shape(global::App.Detail Item)", StringComparison.Ordinal);
        var edit = CSharpSyntaxTree.ParseText(qualified, (CSharpParseOptions)tree.Options, tree.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(tree, edit), run.ProjectSources));
    }

    private const string InheritedBox = """
        namespace App;
        public class Group { public class Box { public sealed record Detail(int X); } }
        public partial class Outer { public class Middle : Group { } }
        public class Parent
        {
            public class Group
            {
                public class Box
                {
                    public sealed record Detail(int X, int Y)
                    {
                        public static implicit operator global::App.Group.Box.Detail(Detail d) => new(d.X);
                    }
                }
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_static_import_can_supply_a_field_type_through_a_generated_base(bool globalImport)
    {
        const string import = "using static App.Outer.Middle.Box;";
        const string shape = "namespace App; public sealed record Shape(Detail Item);";
        string[] sources = globalImport ? [Contract(), InheritedBox, "global " + import, shape]
            : [Contract(), InheritedBox, import + "\n" + shape];

        var ordinary = await Run(sources, new Writes(OuterBase));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(ordinary.Output.GetTypeByMetadataName("App.Shape")!.GetMembers("Item")));
        Assert.Equal("App.Parent.Group.Box.Detail", item.Type.ToDisplayString());
        Assert.Contains("writer.WriteInt(value.X)", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Outer", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));

        var visible = await Run(sources, new Writes(OuterBase, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_field_edit_that_uses_an_inherited_name_does_not_blame_a_shadowed_static_import()
    {
        const string before = """
            using static App.Outer.Middle.Box;
            namespace App;
            public class Holder : Parent.Group.Box { public sealed record Shape(global::App.Group.Box.Detail Item); }
            """;
        const string contract = "IOahuState<Holder.Shape> Value { get; } IOahuState<Outer.Marker> Marker { get; }";
        var run = await Run([Contract(contract), InheritedBox + "\npublic partial class Outer { public sealed record Marker; }", before],
            new Writes(OuterBase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);

        // Outer was recorded through Marker. The edit changes the field to the same type the import
        // would supply, but Holder already inherits Detail from the base written in project source.
        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source2.cs");
        var edited = CSharpSyntaxTree.ParseText(before.Replace("global::App.Group.Box.Detail Item", "Detail Item", StringComparison.Ordinal),
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        var output = run.Output.ReplaceSyntaxTree(source, edited);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(output.GetTypeByMetadataName("App.Holder+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Parent.Group.Box.Detail", item.Type.ToDisplayString());
        Assert.Empty(await Analyze(output, run.ProjectSources));
    }

    [Fact]
    public async Task A_field_edit_does_not_blame_a_base_when_the_generator_inputs_already_use_its_type()
    {
        const string fallback = "namespace Fallback; public sealed record Detail(int X);";
        const string before = """
            using static App.Parent;
            namespace App;
            public partial class Outer { public sealed record Shape(global::Fallback.Detail Item); }
            public class Parent
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator global::Fallback.Detail(Detail item) => new(item.X);
                }
            }
            """;
        const string added = "global using Detail = Fallback.Detail; " + OuterBase;
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var run = await Run([contract, fallback, before], new Writes(added));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);

        var after = before.Replace("global::Fallback.Detail Item", "Detail Item", StringComparison.Ordinal);
        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source2.cs");
        var cancellationToken = TestContext.Current.CancellationToken;
        var edited = CSharpSyntaxTree.ParseText(after, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: cancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.DoesNotContain(stale.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var item = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(stale.GetTypeByMetadataName("App.Outer+Shape")!.GetMembers("Item")));
        Assert.Equal("App.Parent.Detail", item.Type.ToDisplayString());
        Assert.Empty(await Analyze(stale, run.ProjectSources, edited));
        Assert.Empty(await Analyze(stale, run.ProjectSources));

        var regenerated = await Run([contract, fallback, after], new Writes(added));
        Assert.Empty(regenerated.Compiler);
        Assert.Empty(regenerated.Generator);
        Assert.Empty(regenerated.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", regenerated.Exporter, StringComparison.Ordinal);

        // With only the fallback import in source, ordinary generated output still changes the codec.
        var withoutStaticImport = after.Replace("using static App.Parent;", "using Fallback;", StringComparison.Ordinal);
        var missed = await Run([contract, fallback, withoutStaticImport], new Writes(added));
        Assert.Empty(missed.Compiler);
        Assert.Empty(missed.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", missed.Exporter, StringComparison.Ordinal);
        AssertLocations(missed, ["Outer"]);
        Assert.Contains("Outer : Parent", Assert.Single(missed.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handwritten_base_list_can_use_an_alias_whose_target_inherits_a_different_type()
    {
        const string source = InheritedBox + "\npublic class Leaf : SelectedBox { public sealed record Shape(Detail Item); }";
        var run = await Run([Contract("IOahuState<Leaf.Shape> Value { get; }"), source, "global using SelectedBox = App.Outer.Middle.Box;"],
            new Writes(OuterBase));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Outer : Parent", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_base_on_a_constructed_ancestor_is_reported_on_its_declaration()
    {
        var source = InheritedDetail.Replace("class Outer {", "class Outer : Wrapper<int>.Middle {", StringComparison.Ordinal)
            + "\npublic partial record Wrapper<T> { public partial class Middle { } }";
        const string generated = "namespace App; public partial record Wrapper<T> { public partial class Middle : Parent { } }";
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), source], new Writes(generated));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Middle", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        var documentError = Assert.Single(await Analyze(run.Output, run.ProjectSources, error.Location.SourceTree));
        Assert.Equal(error.Location, documentError.Location);
        Assert.Equal(error.Id, documentError.Id);
    }

    [Fact]
    public async Task Editing_a_field_does_not_blame_a_base_already_visible_in_post_initialization()
    {
        var before = InheritedDetail.Replace("Shape(Detail Item)", "Shape(global::App.Detail Item)", StringComparison.Ordinal);
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), before], new Writes(OuterBase, Output.Initialization));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);

        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var edited = CSharpSyntaxTree.ParseText(InheritedDetail, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), run.ProjectSources));
    }

    [Fact]
    public async Task A_base_class_added_in_project_source_before_generators_run_again_is_not_reported()
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var run = await Run([contract, InheritedDetail]);
        var tree = CSharpSyntaxTree.ParseText(OuterBase, (CSharpParseOptions)run.ProjectSources.First().Options,
            "Source2.cs", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await Analyze(run.Output.AddSyntaxTrees(tree), run.ProjectSources.Append(tree)));
    }

    [Theory]
    [InlineData("namespace App; public partial class Outer : Parent { }")]
    [InlineData("namespace App; public interface IMarker { } public partial class Outer : IMarker { }")]
    public async Task A_generated_part_does_not_hide_a_base_class_already_declared_in_source(string generated)
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var before = InheritedDetail.Replace("Shape(Detail Item)", "Shape(global::App.Detail Item)", StringComparison.Ordinal);
        var run = await Run([contract, before, OuterBase], new Writes(generated));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);

        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var edited = CSharpSyntaxTree.ParseText(InheritedDetail, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), run.ProjectSources));
    }

    [Fact]
    public async Task A_generated_nested_record_can_hide_an_alias_for_a_differently_named_record()
    {
        const string source = """
            using Detail = App.Legacy;
            namespace App;
            public sealed record Legacy(int X);
            public partial class Outer { public sealed record Shape(Detail Item); }
            """;
        const string added = """
            namespace App;
            public partial class Outer
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator Legacy(Detail value) => new(value.X);
                }
            }
            """;
        await AssertMissingCodec(source, added, "WriteLegacy(", "App.Outer.Detail");
    }

    [Fact]
    public async Task A_generated_nested_record_can_hide_a_builtin_with_no_named_codec()
    {
        const string source = """
            using System;
            namespace App;
            public partial class Outer { public sealed record Shape(TimeSpan Item); }
            """;
        const string added = """
            namespace App;
            public partial class Outer
            {
                public sealed record TimeSpan(int X, int Y)
                {
                    public static implicit operator global::System.TimeSpan(TimeSpan value) =>
                        global::System.TimeSpan.FromTicks(value.X);
                }
            }
            """;
        await AssertMissingCodec(source, added, "writer.WriteDuration(value.Item)", "App.Outer.TimeSpan");
    }

    private static async Task AssertMissingCodec(string source, string added, string oldWriter, string nestedType)
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; }");
        var generated = await Run([contract, source], new Writes(added));
        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        Assert.Contains(oldWriter, generated.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", generated.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(generated.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains(nestedType, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var inSource = await Run([contract, source, added]);
        Assert.Empty(inSource.Compiler);
        Assert.Empty(inSource.Generator);
        Assert.Empty(inSource.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", inSource.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_nested_type_first_reached_through_an_added_field_is_reported_only_at_the_partial_record(bool suppress)
    {
        const string nested = "namespace App; public static class Models { public sealed record Detail(int X); }";
        const string field = "namespace App; public sealed partial record Shape(Models.Detail Item);";
        var shape = (suppress ? "#pragma warning disable OAHU047\n" : "") + Declared;
        var generated = await Run([Contract(), shape], new Writes(field, initialization: nested));
        var inSource = await Run([Contract(), shape, nested], new Writes(field));

        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        // The post-initialization file has a recorded fingerprint. The writer and its signature must still match.
        Assert.Equal(inSource.Exporter.Split('\n'),
            generated.Exporter.Split('\n').Where(line => !line.Contains(GeneratorInputs.Constant, StringComparison.Ordinal)));
        Assert.DoesNotContain("value.Item", generated.Exporter, StringComparison.Ordinal);
        if (suppress)
        {
            Assert.Empty(generated.Analyzer);
        }
        else
        {
            var error = Assert.Single(generated.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Contains("its field Item", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("Shape", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        }
    }

    [Fact]
    public async Task A_missing_codec_reached_through_both_an_added_and_a_rebound_field_is_reported_at_the_rebound_use()
    {
        var contract = Contract("IOahuState<Shape> First { get; } IOahuState<Outer.Existing> Second { get; }");
        const string source = """
            using Detail = App.Legacy;
            namespace App;
            public sealed record Legacy(int X);
            public partial class Outer { public sealed record Existing(Detail Item); }
            """;
        const string added = """
            namespace App;
            public sealed partial record Shape(Outer.Detail Item);
            public partial class Outer
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator Legacy(Detail value) => new(value.X);
                }
            }
            """;
        var run = await Run([contract, "#pragma warning disable OAHU047\n" + Declared, source], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("Existing.Item", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Second", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task A_missing_reader_used_directly_by_a_method_is_reported_at_its_parameter()
    {
        const string contract = """
            using AdamE.Oahu;
            using Detail = App.Legacy;
            namespace App;
            public sealed record Legacy(int X);
            public partial class Outer
            {
                [OahuContract] public interface IScreen { IOahuState<Shape> First { get; } void Apply(Detail item); }
            }
            // The old exporter still compiles: its method group binds to the extension taking the old value.
            public static class Extensions { public static void Apply(this Outer.IScreen screen, Legacy item) { } }
            """;
        const string added = """
            namespace App;
            public sealed partial record Shape(Outer.Detail Item);
            public partial class Outer { public sealed record Detail(int X, int Y); }
            """;
        var run = await Run([contract, "#pragma warning disable OAHU047\n" + Declared], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("item", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task A_rebound_method_parameter_is_compared_with_its_previous_nullable_reader()
    {
        const string contract = """
            using AdamE.Oahu;
            using Detail = System.Nullable<Models.Detail>;
            namespace App;
            public partial class Outer
            {
                [OahuContract] public interface IScreen { void Apply(Detail item); }
            }
            public static class Extensions { public static void Apply(this Outer.IScreen screen, Models.Detail? item) { } }
            """;
        const string model = "namespace Models; public readonly record struct Detail(int X);";
        const string added = "namespace App; public partial class Outer { public sealed record Detail(int X); }";
        var generated = await Run([contract, model], new Writes(added));
        var source = await Run([contract, model, added]);
        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        Assert.Empty(source.Compiler);
        Assert.Empty(source.Generator);
        Assert.Empty(source.Analyzer);
        Assert.Contains("ReadPresence()", generated.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadPresence()", source.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(generated.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("item", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    private const string NestedToken = "namespace App; public partial class Outer { public sealed record CancellationToken(int X); }";

    private const string TopLevelToken = "namespace App; public sealed record CancellationToken(int X);";

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task A_screen_token_that_becomes_a_generated_record_is_reported_on_the_parameter(bool withStream, bool nested)
    {
        var token = nested ? NestedToken : TopLevelToken;
        var stream = withStream ? "IOahuState<int> Count { get; }" : "";
        var contract = $$"""
            using AdamE.Oahu;
            using System.Threading;
            using System.Threading.Tasks;
            namespace App;
            public partial class Outer
            {
                [OahuContract] public interface IScreen { Task Apply(CancellationToken item); {{stream}} }
            }
            public static class Extensions
            {
                public static Task Apply(this Outer.IScreen screen, System.Threading.CancellationToken item) => Task.CompletedTask;
            }
            """;

        var generated = await Run([contract], new Writes(token));
        var source = await Run([contract, token]);
        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        Assert.Empty(source.Compiler);
        Assert.Empty(source.Generator);
        Assert.Empty(source.Analyzer);
        Assert.Contains("CallTask(argument, _viewModel.Apply)", generated.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("ReadCancellationToken", generated.Exporter, StringComparison.Ordinal);
        Assert.Contains(nested ? "CallTask<global::App.Outer.CancellationToken>" : "CallTask<global::App.CancellationToken>", source.Exporter, StringComparison.Ordinal);
        Assert.Contains("Codec.ReadCancellationToken", source.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(generated.Analyzer);
        Assert.Contains("cancellation token to Apply", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("item", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData("", "CancellationToken item")]
    [InlineData("System.Threading.CancellationToken token", "CancellationToken item, System.Threading.CancellationToken token")]
    public async Task Adding_a_wire_parameter_in_an_editor_edit_is_not_a_rebound_screen_token(string original, string editedParameters)
    {
        var extensionParameter = original.Length == 0 ? "" : ", " + original;
        var contract = $$"""
            using AdamE.Oahu;
            using System.Threading;
            using System.Threading.Tasks;
            namespace App;
            public partial class Outer
            {
                [OahuContract] public interface IScreen { Task Apply({{original}}); Task Refresh(System.Threading.CancellationToken token); }
            }
            public static class Extensions { public static Task Apply(this Outer.IScreen screen{{extensionParameter}}) => Task.CompletedTask; }
            """;
        var before = await Run([contract], new Writes(NestedToken));
        Assert.Empty(before.Compiler);
        Assert.Empty(before.Generator);
        Assert.Empty(before.Analyzer);
        var tree = before.ProjectSources.Single();
        var edit = contract.Replace($"Task Apply({original});", $"Task Apply({editedParameters});", StringComparison.Ordinal);
        var edited = CSharpSyntaxTree.ParseText(edit, (CSharpParseOptions)tree.Options, tree.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var output = before.Output.ReplaceSyntaxTree(tree, edited);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, [edited]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_changed_codec_is_reported_on_the_stream_whose_exporter_reaches_it(bool suppressFirst)
    {
        var first = "IOahuState<Shape> First { get; }";
        if (suppressFirst)
            first = "\n#pragma warning disable OAHU047\n" + first + "\n#pragma warning restore OAHU047\n";
        var contract = Contract(first + " IOahuState<Outer.Existing> Second { get; }");
        const string source = """
            namespace App;
            public sealed record Detail(int X);
            public partial class Outer { public sealed record Existing(Detail Item); }
            """;
        const string added = """
            namespace App;
            public sealed partial record Shape(Outer.Detail Item);
            public partial class Outer
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator global::App.Detail(Detail d) => new(d.X);
                }
            }
            """;
        var run = await Run([contract, "#pragma warning disable OAHU047\n" + Declared, source], new Writes(added));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Second", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Shape")]
    [InlineData("SecondShape")]
    public async Task Suppressing_one_stream_keeps_the_rebound_codec_diagnostic_on_the_other_stream(string secondShape)
    {
        const string shapes = OuterShape + "\npublic partial class Outer { public sealed record SecondShape(Detail Item); }";
        var contract = Contract($$"""

            #pragma warning disable OAHU047
            IOahuState<Outer.Shape> First { get; }
            #pragma warning restore OAHU047
            IOahuState<Outer.{{secondShape}}> Second { get; }
            """);
        var sources = new[] { contract, shapes };
        var visible = await Run(sources, new Writes(NestedDetail, Output.Initialization));
        Assert.Empty(visible.Compiler);
        Assert.Empty(visible.Generator);
        Assert.Empty(visible.Analyzer);
        Assert.Contains("writer.WriteInt(value.Y)", visible.Exporter, StringComparison.Ordinal);

        var ordinary = await Run(sources, new Writes(NestedDetail));
        Assert.Empty(ordinary.Compiler);
        Assert.Empty(ordinary.Generator);
        Assert.Contains("NotNull<global::App.Detail>", ordinary.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", ordinary.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(ordinary.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Second", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Fact]
    public async Task A_reader_only_exporter_is_compared_when_a_generated_nested_type_changes_its_contract()
    {
        const string added = """
            namespace App;
            public partial class Outer
            {
                public sealed record Detail(int X, int Y)
                {
                    public static implicit operator Detail(global::App.Detail d) => new Detail(d.X, 0);
                }
            }
            """;
        var run = await Run([Contract("void Apply(Outer.Shape value);"), OuterShape], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("WriteDetail(", run.Exporter, StringComparison.Ordinal);
        Assert.Equal(ContractRules.UnseenParts, Assert.Single(run.Analyzer).Id);
    }

    [Fact]
    public async Task A_rebound_type_with_the_same_wire_definition_keeps_the_contract_hash_and_is_reported()
    {
        var added = NestedDetail.Replace("int X, int Y", "int X", StringComparison.Ordinal);
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), OuterShape], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        // The writer converts the generated record to the one Oahu read, which the exporter written for the build would
        // not: OAHU047 on the contract, though the wire signature is the same.
        Assert.Equal([ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Contains("0x69a4cf7e7ead8a6bUL", run.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wire_compatible_rebinding_is_not_reported_when_another_stream_gains_a_field(bool suppressOther)
    {
        var contract = Contract("IOahuState<Outer.Shape> Value { get; } IOahuState<Other> Another { get; }");
        var other = (suppressOther ? "#pragma warning disable OAHU047\n" : "") + "namespace App; public sealed partial record Other;";
        var added = NestedDetail.Replace("int X, int Y", "int X", StringComparison.Ordinal) + "\npublic sealed partial record Other(int Count);";
        var run = await Run([contract, OuterShape, other], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Count)", run.Exporter, StringComparison.Ordinal);
        if (suppressOther)
        {
            Assert.Empty(run.Analyzer);
        }
        else
        {
            var error = Assert.Single(run.Analyzer);
            Assert.Equal(ContractRules.UnseenParts, error.Id);
            Assert.Contains("field Count", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Equal("Other", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        }
    }

    [Fact]
    public async Task A_rebinding_is_reported_when_only_its_field_type_has_a_different_wire_definition()
    {
        const string source = """
            namespace App;
            public sealed record Leaf(int X);
            public sealed record Detail(Leaf Part);
            public partial class Outer { public sealed record Shape(Detail Item); }
            """;
        const string added = """
            namespace App;
            public partial class Outer
            {
                public sealed record Detail(global::Models.Leaf Part)
                {
                    public static implicit operator global::App.Detail(Detail value) => new(new global::App.Leaf(value.Part.X));
                }
            }
            """;
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), source,
            "namespace Models; public sealed record Leaf(int X, int Y);"], new Writes(added));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("writer.WriteInt(value.Y)", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("App.Outer.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.Nullable<Models.Detail>", "writer.WritePresence(true)", false)]
    [InlineData("AdamE.Oahu.OahuList<Models.Detail>", "writer.WriteList<global::Models.Detail>", true)]
    [InlineData("Models.Legacy", "writer.WriteInt(value.Version)", false)]
    public async Task A_rebinding_that_changes_only_the_field_using_the_record_is_reported_at_that_stream(string alias, string staleWrite, bool union)
    {
        // Both streams end up using Outer.Detail. Only the second stream changes its field's wire type.
        var contract = Contract("IOahuState<Outer.Compatible> First { get; } IOahuState<Outer.Shape> Second { get; }");
        const string models = """
            namespace Models;
            public readonly record struct Detail(int X);
            public sealed record Legacy(int Version, Detail Part);
            """;
        const string compatible = """
            using Models;
            namespace App;
            public partial class Outer { public sealed record Compatible(Detail Item); }
            """;
        var declaration = union
            ? "public abstract record Shape { public sealed record Selected(Detail Item) : Shape; public sealed record Other(int Item) : Shape; }"
            : "public sealed record Shape(Detail Item);";
        var shape = $"using Detail = {alias};\nnamespace App; public partial class Outer {{ {declaration} }}";
        const string added = """
            namespace App;
            public partial class Outer
            {
                public sealed record Detail(int X)
                {
                    public static implicit operator Models.Detail(Detail d) => new(d.X);
                    public static implicit operator AdamE.Oahu.OahuList<Models.Detail>(Detail d) => [new(d.X)];
                    public static implicit operator Models.Legacy(Detail d) => new(1, new(d.X));
                }
            }
            """;

        var generated = await Run([contract, models, compatible, shape], new Writes(added));
        var inSource = await Run([contract, models, compatible, shape, added]);
        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        Assert.Empty(inSource.Compiler);
        Assert.Empty(inSource.Generator);
        Assert.Contains(staleWrite, generated.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain(staleWrite, inSource.Exporter, StringComparison.Ordinal);
        Assert.Empty(inSource.Analyzer);
        var error = Assert.Single(generated.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("App.Outer.Detail", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains(union ? "Shape.Selected.Item" : "Shape.Item", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Second", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_alias_to_a_nested_record_from_post_initialization_is_reported_only_on_the_field(bool suppressField)
    {
        const string nested = """
            namespace New;
            public static class Models
            {
                public sealed record Double(int Amount)
                {
                    public static implicit operator double(Double value) => value.Amount;
                }
            }
            """;
        var shape = suppressField ? "#pragma warning disable OAHU047\n" + CountRecord : CountRecord;
        var run = await Run([Contract(), shape], new Writes("global using Double = New.Models.Double;", initialization: nested));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("writer.WriteDouble(value.Count)", run.Exporter, StringComparison.Ordinal);
        if (suppressField)
        {
            Assert.Empty(run.Analyzer);
            return;
        }

        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("global using alias Double", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Count", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_nested_record_added_to_an_existing_unmarked_input_is_an_editor_edit(bool hasFields)
    {
        const string method = """
            using AdamE.Oahu;
            using Detail = System.Int32;
            namespace App;
            public partial class Outer { [OahuContract] public interface IScreen { void Apply(Detail item); } }
            public static class Extensions { public static void Apply(this Outer.IScreen screen, int item) { } }
            """;
        string[] sources = hasFields
            ? [Contract("IOahuState<Outer.Shape> Value { get; }"), OuterShape, ""]
            : [method, ""];
        var nested = hasFields ? NestedDetail : "namespace App; public partial class Outer { public sealed record Detail(int X); }";
        var before = await Run(sources, markInputs: false);
        Assert.Empty(before.Compiler);
        Assert.Empty(before.Generator);
        Assert.Empty(before.Analyzer);

        var source = before.ProjectSources.Last();
        var edited = CSharpSyntaxTree.ParseText(nested, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var output = before.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, []));

        var generated = await Run(sources, markInputs: false, new Writes(nested));
        Assert.Empty(generated.Compiler);
        Assert.Empty(generated.Generator);
        Assert.Equal(before.Exporter, generated.Exporter);
        var error = Assert.Single(generated.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(Location.None, error.Location);
    }

    [Fact]
    public async Task A_nested_record_added_in_project_source_before_generators_run_again_is_not_reported()
    {
        var run = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), OuterShape]);
        var tree = CSharpSyntaxTree.ParseText(NestedDetail, (CSharpParseOptions)run.ProjectSources.First().Options,
            "Source2.cs", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(await Analyze(run.Output.AddSyntaxTrees(tree), run.ProjectSources.Append(tree)));
    }

    // A part that adds nothing the wire has, as a computed property, is a part the generator did not see, and that
    // changes nothing it read: of a record that is a row, too.
    [Theory]
    [InlineData(Fields)]
    [InlineData("namespace App;\npublic sealed partial record Shape(string Key, int Count) : AdamE.Oahu.IOahuKeyed;")]
    public async Task A_part_that_adds_nothing_on_the_wire_is_not_reported(string declared)
    {
        var run = await Run(
            [Contract(), declared], new Writes("namespace App;\npublic sealed partial record Shape { public int Twice => Count * 2; }"));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
    }

    // An editor may run the generators only when a file is saved, and analyze the source as it is typed, with the
    // exporter written before. The record then has fields the exporter did not read, and as many declarations.
    [Fact]
    public async Task An_exporter_written_before_an_edit_is_not_reported()
    {
        var before = await Run([Contract(), Fields]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var edited = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic sealed partial record Shape(int Count, int Total);",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains(PartsRead.Constant, before.Exporter, StringComparison.Ordinal);
        Assert.Empty(await Analyze(edited, before.ProjectSources));

        // A part added then is reported, until the generators run: the analyzer cannot tell it from another generator's.
        var newPart = CSharpSyntaxTree.ParseText(
            "namespace App;\npublic sealed partial record Shape { public int Twice => Count * 2; }",
            (CSharpParseOptions)source.Options, "Source2.cs", cancellationToken: TestContext.Current.CancellationToken);
        var errors = await Analyze(edited.AddSyntaxTrees(newPart), before.ProjectSources.Append(newPart));
        Assert.Equal([ContractRules.UnseenParts], errors.Select(diagnostic => diagnostic.Id));
    }

    // A contract that uses no partial type gets the exporter it always had, to the byte: the example's is written out,
    // and it is what the generator writes. One partial record adds the constant, and nothing else.
    [Fact]
    public void An_exporter_with_no_partial_type_carries_nothing_more()
    {
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "GeneratorExample", "DownloadViewModelExporter.g.cs"));
        var example = Generated.Run(GeneratorExampleTests.ExampleSource);
        Assert.Equal(expected, ExporterGeneratorTests.WithoutVersion(Assert.Single(example.Files).Text));
        Assert.DoesNotContain($"string {PartsRead.Constant} ", expected, StringComparison.Ordinal);

        var partial = GeneratorExampleTests.ExampleSource.Replace(
            "public sealed record PartRow(", "public sealed partial record PartRow(", StringComparison.Ordinal);
        Assert.NotEqual(GeneratorExampleTests.ExampleSource, partial);
        var text = ExporterGeneratorTests.WithoutVersion(Assert.Single(Generated.Run(partial).Files).Text);
        var lines = text.Split('\n').ToList();
        var at = lines.FindIndex(line => line.Contains($"private const string {PartsRead.Constant} = ", StringComparison.Ordinal));
        Assert.True(at > 2, text);
        Assert.Equal("\"1 global::App.Screens.PartRow type PartRow = keyed record {Key: string, Name: string, Priority: Priority, Tags: list<string>}\";", lines[at][(lines[at].IndexOf('"', StringComparison.Ordinal))..]);
        lines.RemoveRange(at - 2, 4);
        Assert.Equal(expected, string.Join('\n', lines));
    }

    // Each model the tests' sources give, with its partial types, is generated, then analyzed with the exporter: what
    // the generator read of each partial type is read back as the analyzer reads it, so nothing is reported. Nothing
    // else generates, so no type has more declarations than were read, and the fields are not compared at all. So each
    // partial type is also compared as if it had one more: what the exporter carries, read back, equals the type the
    // analyzer reads in the project as built, field by field.
    [Fact]
    public async Task No_model_of_the_tests_sources_is_reported_when_nothing_else_generates()
    {
        var compared = 0;
        foreach (var held in TestSources.All)
        {
            var compilation = GeneratorCompilations.Create(held);
            if (Models(compilation) is not { } models || !models.Any(model => model.Types.Any(PartsRead.Read)))
                continue;

            var run = Generated.Run(compilation);
            Assert.All(await Analyze(run.Output, compilation.SyntaxTrees), diagnostic => Assert.NotEqual(ContractRules.UnseenParts, diagnostic.Id));
            foreach (var model in Models(run.Output)!.Where(model => model.Types.Any(PartsRead.Read)))
            {
                var text = run.Files.Single(file => file.HintName == ExporterEmitter.HintName(model)).Text;
                var start = text.IndexOf($"{PartsRead.Constant} = \"", StringComparison.Ordinal) + PartsRead.Constant.Length + 4;
                var read = PartsRead.Read(text[start..text.IndexOf("\";", start, StringComparison.Ordinal)].Replace("\\n", "\n", StringComparison.Ordinal));
                Assert.NotNull(read);
                foreach (var type in model.Types.Where(PartsRead.Read))
                {
                    var seen = read[type.QualifiedName];
                    Assert.Equal((type.Parts, type.Interfaces), (seen.Parts, seen.Interfaces));
                    Assert.Null(PartsRead.Unseen(seen, type with { Parts = seen.Parts + 1 }, ownGrown: true, rowThroughGrown: true));
                    compared++;
                }
            }
        }

        Assert.True(compared >= 20, $"{compared} partial types compared.");

        static List<ContractModel>? Models(Compilation compilation) =>
            ContractValues.Create(compilation) is { } values
                ? values.Contracts(TestContext.Current.CancellationToken)
                    .Where(values.Declares)
                    .Select(contract => ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Model)
                    .OfType<ContractModel>()
                    .ToList()
                : null;
    }

    // With no exporter, nothing says what the generator read, and nothing is compared.
    [Fact]
    public async Task With_no_generator_run_nothing_is_compared()
    {
        var compilation = GeneratorCompilations.Create(Contract(), Declared, "namespace App;\npublic sealed partial record Shape(int Count);");

        Assert.Empty(await Analyze(compilation));
    }

    // The exporter as the generator writes it, with its body left out: the analyzer reads its constant. The compiler's
    // errors in a class with no body do not stop the analyzer. Its file, the last, is the generator's output: where the
    // generator writes it, and not the project's source. One anywhere else is a copy, which takes the exporter's name,
    // OAHU053.
    private const string ExporterClass = "internal sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter";
    private const string Exporter = "[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"AdamE.Oahu\", \"1.0.0.0\")]\n" + ExporterClass;

    // The exporter is found as the generator writes it. A class of its name that is file-local, that is no OahuExporter,
    // or that is not marked as generated by Oahu is another, and says nothing of what was read. One that is not
    // file-local takes the exporter's name, OAHU053.
    [Theory]
    [InlineData(Exporter, ContractRules.UnseenParts)]
    [InlineData("file sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter", null)]
    [InlineData("[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"AdamE.Oahu\", \"1.0.0.0\")]\nfile sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter", null)]
    [InlineData("[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"AdamE.Oahu\", \"1.0.0.0\")]\ninternal sealed class ScreenExporter", ContractRules.ExporterName)]
    [InlineData("[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"Other\", \"1.0.0.0\")]\ninternal sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter", ContractRules.ExporterName)]
    [InlineData("internal sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter", ContractRules.ExporterName)]
    [InlineData("[global::System.Obsolete(\"AdamE.Oahu\")]\ninternal sealed class ScreenExporter : global::AdamE.Oahu.Hosting.OahuExporter", ContractRules.ExporterName)]
    public async Task Only_the_exporter_the_generator_writes_is_read(string declaration, string? reported)
    {
        var compilation = GeneratorCompilations.Create(
            Contract(), Declared, Fields, $"namespace App;\n{declaration} {{ private const string OahuRead = \"1 global::App.Shape type Shape = record {{}}\"; }}");

        compilation = AsGenerated(compilation);
        var analyzed = await Analyze(compilation, SourcesBeforeTheExporter(compilation));

        Assert.Equal(reported is null ? [] : [reported], analyzed.Select(diagnostic => diagnostic.Id));
    }

    // A project can declare its own GeneratedCodeAttribute. A params constructor packs the tool and version into
    // one array. Reading it must preserve the diagnostics of this contract and of the others in the compilation.
    private const string ArrayAttribute = """
        namespace System.CodeDom.Compiler;
        public sealed class GeneratedCodeAttribute : System.Attribute
        {
            public GeneratedCodeAttribute(params string[] args) { }
        }
        """;

    [Fact]
    public async Task The_exporter_is_found_when_the_attribute_packs_the_tool_and_version_into_an_array()
    {
        const string Invalid = "namespace App; [AdamE.Oahu.OahuContract] public interface IInvalid { int Count(); }";
        var run = await Run([Contract(), Declared, ArrayAttribute, Invalid], new Writes(Fields));

        Assert.Empty(run.Compiler);
        Assert.Equal(["OAHU900"], run.Generator);
        Assert.Contains("Problem: OAHU012 ", Assert.Single(run.GeneratorMessages), StringComparison.Ordinal);
        Assert.Equal([ContractRules.MethodReturns, ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("\"Other\", \"AdamE.Oahu\"")]
    public async Task An_array_with_no_tool_or_another_tool_first_does_not_identify_the_exporter(string arguments)
    {
        var declaration = $"[global::System.CodeDom.Compiler.GeneratedCodeAttribute({arguments})]\n{ExporterClass}";
        var compilation = GeneratorCompilations.Create(
            Contract(), Declared, Fields, ArrayAttribute,
            $"namespace App;\n{declaration} {{ private const string OahuRead = \"1 global::App.Shape type Shape = record {{}}\"; }}");

        // The class is not the exporter, so nothing it holds is compared, and it takes the exporter's name.
        Assert.Equal([ContractRules.ExporterName], (await Analyze(compilation)).Select(diagnostic => diagnostic.Id));
    }

    // A type of the project's with the exporter's name, in a file of its own, is not the exporter. A file-local class
    // is beside the exporter, which compiles: the name probe leaves no stub out for it, the lookup of what the generator
    // read passes over it, and the part another generator wrote is reported. A class of the project's takes the
    // exporter's name, so the contract has that problem and no exporter, and nothing is compared.
    [Theory]
    [InlineData("file sealed class ScreenExporter { }", new string[0], ContractRules.UnseenParts)]
    [InlineData("internal sealed class ScreenExporter { }", new[] { "OAHU900" }, ContractRules.ExporterName)]
    public async Task A_type_of_the_exporter_s_name_is_not_the_exporter_the_generator_wrote(string declaration, string[] generator, string analyzer)
    {
        var run = await Run([Contract(), Declared, $"namespace App;\n{declaration}"], new Writes(Fields));

        Assert.Equal(generator, run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Equal([analyzer], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // Only the constant as the generator writes it is read: of the exporter, a constant string that is the generator's
    // text, and nothing else.
    [Theory]
    [InlineData("private const string OahuRead = \"1 global::App.Shape type Shape = record {}\";", true)]
    [InlineData("private const string OahuRead = \"1 global::App.Shape type Shape = record {\";", false)]
    [InlineData("private const string OahuRead = \"1 global::App.Shape Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1 type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1  type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1  type Other = record {}\\n1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1 global::App.Other type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1 global::App.Outer<int, string>.Inner type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1 global::App.Shape type Shape = record {}\\n1 global::App.Shape type Other = record {}\";", false)]
    [InlineData("private const string OahuRead = \"1 global::B.Shape type Shape = record {}\\n1 global::App.Shape type Shape = record {}\";", true)]
    [InlineData("private const string OahuRead = \"1 global::App.Shape type Shape = record {} \";", false)]
    [InlineData("private const string OahuRead = \"0 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow=1 global::App.Shape type Shape = record {}\";", true)]
    [InlineData("private const string OahuRead = \"0+App.Board+IRow`1=2,App.IA=1 global::App.Shape type Shape = record {}\";", true)]
    [InlineData("private const string OahuRead = \"0+App.IRow=0 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow=x global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow=1=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow=1, global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IRow=1,App.IRow=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+App.IB=1,App.IA=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"0+ global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"+App.IRow=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"x+App.IRow=1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const string OahuRead = \"x global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private static readonly string OahuRead = \"1 global::App.Shape type Shape = record {}\";", false)]
    [InlineData("private const int OahuRead = 1;", false)]
    public async Task Only_the_generator_s_text_is_compared(string constant, bool reported)
    {
        var compilation = GeneratorCompilations.Create(
            Contract(), Declared, Fields, $"namespace App;\n{Exporter} {{ {constant} }}");

        compilation = AsGenerated(compilation);
        var analyzed = await Analyze(compilation, SourcesBeforeTheExporter(compilation));

        Assert.Equal(reported ? [ContractRules.UnseenParts] : [], analyzed.Select(diagnostic => diagnostic.Id));
    }

    // A record that implements a partial interface is a row when a part of that interface lists IOahuKeyed, and the
    // part another generator writes is not seen: the exporter is written for a record that is no row, with that
    // contract hash. With the part in source, the record is a row, and the hash is another.
    private const string Row = "namespace App;\npublic partial interface IRow { }\npublic sealed record Shape(string Key) : IRow;";

    private const string RowPart = "namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }";

    [Fact]
    public async Task A_record_that_is_a_row_through_another_generator_s_part_of_an_interface_is_OAHU047()
    {
        var run = await Run([Contract(), Row], new Writes(RowPart));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("0xd8aa24237752a29aUL", run.Exporter, StringComparison.Ordinal);
        Assert.Contains("\"0+App.IRow=1 global::App.Shape type Shape = record {Key: string}\"", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source1.cs", error.Location.SourceTree!.FilePath);
        Assert.Equal(
            "Record Shape is a row through App.IRow, which has a part another source generator writes. No generator sees what " +
            "another writes in its ordinary output, so Oahu's generator read Shape without it, and its exporter was written without IOahuKeyed, " +
            "which makes it a row. Declare that part in source, or have that generator write it in its post-initialization " +
            "output, which every generator sees.",
            error.GetMessage(CultureInfo.InvariantCulture));

        var inSource = await Run([Contract(), Row, RowPart]);
        Assert.Empty(inSource.Compiler);
        Assert.Empty(inSource.Analyzer);
        Assert.Contains("0x1a6199051e6788b9UL", inSource.Exporter, StringComparison.Ordinal);
    }

    // Each partial interface through which the record is a row and that has more declarations than the generator read
    // is named: not one that has as many, even one through which the record is a row.
    [Theory]
    [InlineData("namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }",
        "Record Shape is a row through App.IRow, which has a part another source generator writes. ")]
    [InlineData("namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }\npublic partial interface IOther { }",
        "Record Shape is a row through App.IOther and App.IRow, which have parts another source generator writes. ")]
    public async Task Each_partial_interface_with_a_part_unseen_that_makes_it_a_row_is_named(string written, string message)
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic partial interface IRow { }\npublic partial interface IOther : IRow { }\npublic sealed record Shape(string Key) : IOther;"],
            new Writes(written));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(message, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // An interface is named by its namespaces, the types it is nested in and its metadata name: one nested in a type,
    // a generic one in the global namespace, and a generic one the record implements twice, which is one interface.
    [Theory]
    [InlineData(
        "namespace App;\npublic static partial class Board { public partial interface IRow { } }\npublic sealed record Shape(string Key) : Board.IRow;",
        "namespace App;\npublic static partial class Board { public partial interface IRow : AdamE.Oahu.IOahuKeyed { } }",
        "0+App.Board+IRow=1 ")]
    [InlineData(
        "namespace App;\npublic sealed record Shape(string Key) : global::IRow<int>;\n",
        "public partial interface IRow<T> : AdamE.Oahu.IOahuKeyed { }",
        "0+IRow`1=1 ")]
    [InlineData(
        "namespace App;\npublic partial interface IRow<T> { }\npublic sealed record Shape(string Key) : IRow<int>, IRow<string>;",
        "namespace App;\npublic partial interface IRow<T> : AdamE.Oahu.IOahuKeyed { }",
        "0+App.IRow`1=1 ")]
    public async Task An_interface_is_named_by_its_metadata_name(string declared, string written, string line)
    {
        var sources = declared.Contains("global::IRow", StringComparison.Ordinal)
            ? new[] { Contract(), declared, "public partial interface IRow<T> { }" }
            : new[] { Contract(), declared };
        var run = await Run(sources, new Writes(written));

        Assert.Empty(run.Compiler);
        Assert.Contains($"\"{line}global::App.Shape type Shape = record {{Key: string}}\"", run.Exporter, StringComparison.Ordinal);
        Assert.Equal([ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // Only a partial interface that makes the record a row is named: not one through which it is a row that has no
    // other part, nor a partial one that does not make it a row.
    [Fact]
    public async Task Only_a_partial_interface_that_makes_it_a_row_is_named()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic partial interface IRow { }\npublic interface IOther : IRow { }\npublic partial interface IPlain { }\npublic sealed record Shape(string Key) : IOther, IPlain;"],
            new Writes(RowPart));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape is a row through App.IRow, which has a part another source generator writes. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // Every generator sees what another writes at its initialization, so the record is read as the row it is.
    [Fact]
    public async Task An_interface_part_another_generator_writes_at_its_initialization_is_read()
    {
        var run = await Run([Contract(), Row], new Writes(RowPart, Output.Initialization));

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Contains("0x1a6199051e6788b9UL", run.Exporter, StringComparison.Ordinal);
    }

    // An exporter written before an edit has as many declarations of the interface as the source: an edit that makes
    // the record a row through the interface, or that adds a field to a record that is no partial one, is not
    // reported, until the generators run again.
    [Theory]
    [InlineData("namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }\npublic sealed record Shape(string Key) : IRow;")]
    [InlineData("namespace App;\npublic partial interface IRow { }\npublic sealed record Shape(string Key, int Count) : IRow;")]
    [InlineData("namespace App;\npublic partial interface IRow { }\npublic sealed partial record Shape(string Key, int Count) : IRow;")]
    public async Task An_exporter_written_before_an_edit_of_an_interface_is_not_reported(string edited)
    {
        var before = await Run([Contract(), Row]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(edited, (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Empty(await Analyze(after, before.ProjectSources));
    }

    // An interface that another generator writes a part of has more declarations than the source, which the exporter
    // read. An edit that adds IOahuKeyed to the interface in source is then reported as that generator's part, until
    // the generators run again: the analyzer cannot tell which part brought it.
    [Fact]
    public async Task An_edit_of_an_interface_another_generator_writes_a_part_of_is_reported_until_the_generators_run()
    {
        var before = await Run([Contract(), Row], new Writes("namespace App;\npublic partial interface IRow { }"));
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }\npublic sealed record Shape(string Key) : IRow;",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Contains("\"0+App.IRow=1 global::App.Shape type Shape = record {Key: string}\"", before.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(await Analyze(after, before.ProjectSources));
        Assert.StartsWith(
            "Record Shape is a row through App.IRow, which has a part another source generator writes. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A record edited to implement an interface it did not, which was declared before and makes it a row, before the
    // generators run again: the interface was not one the generator read, so no part of it was unseen. Another part
    // of an interface it reached then still is one, and is reported.
    [Theory]
    [InlineData("public sealed record Shape(string Key) : IPlain, IRow;", null)]
    [InlineData("public sealed record Shape(string Key) : IPlain;\npublic partial interface IPlain : AdamE.Oahu.IOahuKeyed { }",
        "Record Shape is a row through App.IPlain, which has a part another source generator writes. ")]
    public async Task An_interface_the_record_reaches_only_after_an_edit_is_not_one_the_generator_read(string edited, string? message)
    {
        const string Interfaces = "namespace App;\npublic partial interface IPlain { }\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }\n";
        var before = await Run([Contract(), Interfaces + "public sealed record Shape(string Key) : IPlain;"]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(Interfaces + edited, (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        var analyzed = await Analyze(after, before.ProjectSources);
        if (message is null)
        {
            Assert.Empty(analyzed);
        }
        else
        {
            var error = Assert.Single(analyzed);
            Assert.StartsWith(message, error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    // A part of an interface that another generator writes and that makes nothing a row says nothing of a record's
    // fields: a field added in source before the generators run again, beside it, is not reported.
    [Fact]
    public async Task An_interface_part_that_adds_no_row_says_nothing_of_fields()
    {
        var before = await Run([Contract(), Row], new Writes("namespace App;\npublic partial interface IRow { }"));
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic partial interface IRow { }\npublic sealed record Shape(string Key, int Count) : IRow;",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Empty(await Analyze(after, before.ProjectSources));
    }

    // A record that implements only interfaces no declaration of which is partial carries nothing: no part of them
    // can be written elsewhere.
    [Fact]
    public async Task A_record_of_an_interface_that_is_not_partial_carries_nothing()
    {
        var run = await Run([Contract(), "namespace App;\npublic interface IRow { }\npublic sealed record Shape(string Key) : IRow;"]);

        Assert.DoesNotContain($"string {PartsRead.Constant} ", run.Exporter, StringComparison.Ordinal);
    }

    // A part of the record's own that another generator writes is named as the record's, whatever else is.
    [Fact]
    public async Task A_part_of_the_record_s_own_is_named_as_the_record_s()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic partial interface IRow { }\npublic sealed partial record Shape(string Key) : IRow;"],
            new Writes("namespace App;\npublic sealed partial record Shape : AdamE.Oahu.IOahuKeyed { }"));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith("Record Shape has a part another source generator writes. No ", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A part of the record's own and a part of an interface that makes it a row, both written by another generator: both
    // are named, as the part of the record's own may add nothing that the exporter is written without.
    [Fact]
    public async Task A_part_of_the_record_s_own_and_of_an_interface_are_both_named()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic partial interface IMarked { }\npublic sealed partial record Shape(string Key) : IMarked;"],
            new Writes("namespace App;\npublic sealed partial record Shape { public int Twice => 2; }\npublic partial interface IMarked : AdamE.Oahu.IOahuKeyed { }"));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape has a part another source generator writes, and is a row through App.IMarked, which has one too. No " +
            "generator sees what another writes in its ordinary output, so Oahu's generator read Shape without it, and its exporter was written " +
            "without IOahuKeyed, which makes it a row. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // An interface with a part another generator writes is named only where it can be what the exporter was written
    // without: when it makes the record a row. Here the part of the record's own is.
    [Fact]
    public async Task An_interface_that_makes_no_row_is_not_named()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic partial interface IPlain { }\npublic sealed partial record Shape(string Key) : IPlain;"],
            new Writes("namespace App;\npublic sealed partial record Shape : AdamE.Oahu.IOahuKeyed { }\npublic partial interface IPlain { }"));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith("Record Shape has a part another source generator writes. No ", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // An interface with fewer declarations than the generator read was edited, as two parts merged into one before the
    // generators run again: no part of it was unseen, even when the part left makes the record a row.
    [Fact]
    public async Task An_interface_with_fewer_declarations_after_an_edit_is_not_reported()
    {
        var before = await Run([Contract(), "namespace App;\npublic partial interface IRow { }\npublic partial interface IRow { }\npublic sealed record Shape(string Key) : IRow;"]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }\npublic sealed record Shape(string Key) : IRow;",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Contains("\"0+App.IRow=2 global::App.Shape type Shape = record {Key: string}\"", before.Exporter, StringComparison.Ordinal);
        Assert.Empty(await Analyze(after, before.ProjectSources));
    }

    // An interface of a referenced project has declarations in that project's compilation, where no generator of this
    // one writes: it is not counted, whether the project is referenced as a project or as its assembly. An interface of
    // this compilation with the same name is, and the part another generator writes of it is reported.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_interface_of_a_referenced_project_is_not_counted(bool asProject)
    {
        var run = await Run(
            [Contract(), "extern alias Lib;\nnamespace App;\npublic partial interface IRow { }\npublic sealed record Shape(string Key) : IRow, Lib::App.IRow;"],
            new Writes(RowPart),
            Library("namespace App;\npublic partial interface IRow { }", asProject));

        Assert.Empty(run.Compiler);
        Assert.Contains("\"0+App.IRow=1 global::App.Shape type Shape = record {Key: string}\"", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape is a row through App.IRow, which has a part another source generator writes. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A referenced interface of the same name as one the model counts is not that one: when a part another generator
    // writes of the local interface makes the record a row through the referenced one, only the local one is named.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_referenced_interface_of_a_counted_one_s_name_is_not_named(bool asProject)
    {
        var run = await Run(
            [Contract(), Row],
            new Writes("extern alias Lib;\nnamespace App;\npublic partial interface IRow : Lib::App.IRow { }"),
            Library("namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }", asProject));

        Assert.Empty(run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape is a row through App.IRow, which has a part another source generator writes. No generator",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A record edited to implement a referenced interface that makes it a row, before the generators run again, beside
    // a local interface of the same name that another generator writes a part of: the edit is what makes it a row, and
    // nothing is reported.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_referenced_interface_an_edit_adds_is_not_blamed_on_a_counted_one_s_part(bool asProject)
    {
        var before = await Run(
            [Contract(), Row],
            new Writes("namespace App;\npublic partial interface IRow { }"),
            Library("namespace App;\npublic partial interface IRow : AdamE.Oahu.IOahuKeyed { }", asProject));
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "extern alias Lib;\nnamespace App;\npublic partial interface IRow { }\npublic sealed record Shape(string Key) : IRow, Lib::App.IRow;",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Contains("\"0+App.IRow=1 global::App.Shape type Shape = record {Key: string}\"", before.Exporter, StringComparison.Ordinal);
        Assert.Empty(after.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(after, before.ProjectSources));
    }

    // A record nested in a type that is not partial has its parts in that type's one declaration, which no generator
    // writes: its own declarations are counted, but not compared, so a part added there in an edit is not reported. The partial
    // interfaces it implements are, and one nested in a partial type is too.
    [Fact]
    public async Task A_record_in_a_type_that_is_not_partial_compares_no_declarations_of_its_own()
    {
        var before = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), "namespace App;\npublic class Outer { public sealed partial record Shape; }"]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic class Outer { public sealed partial record Shape; public sealed partial record Shape(int Count); }",
                (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Compiler);
        Assert.Contains("\"1 global::App.Outer.Shape type Shape = record {}\"", before.Exporter, StringComparison.Ordinal);
        Assert.Empty(after.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(after, before.ProjectSources));

        // Every type it is nested in, not only the nearest.
        const string Deeper = "namespace App;\npublic class Outer { public partial class Middle { public sealed partial record Shape; } }";
        var deeper = await Run([Contract("IOahuState<Outer.Middle.Shape> Value { get; }"), Deeper]);
        var nested = deeper.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var grown = deeper.Output.ReplaceSyntaxTree(
            nested,
            CSharpSyntaxTree.ParseText(
                "namespace App;\npublic class Outer { public partial class Middle { public sealed partial record Shape; public sealed partial record Shape(int Count); } }",
                (CSharpParseOptions)nested.Options, nested.FilePath, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(deeper.Compiler);
        Assert.Contains("\"1 global::App.Outer.Middle.Shape type Shape = record {}\"", deeper.Exporter, StringComparison.Ordinal);
        Assert.Empty(await Analyze(grown, deeper.ProjectSources));

        var row = await Run(
            [Contract("IOahuState<Outer.Shape> Value { get; }"), "namespace App;\npublic partial interface IRow { }\npublic class Outer { public sealed partial record Shape(string Key) : IRow; }"],
            new Writes(RowPart));
        Assert.Contains("\"1+App.IRow=1 global::App.Outer.Shape type Shape = record {Key: string}\"", row.Exporter, StringComparison.Ordinal);
        Assert.Equal([ContractRules.UnseenParts], row.Analyzer.Select(diagnostic => diagnostic.Id));

        var partial = await Run(
            [Contract("IOahuState<Outer.Shape> Value { get; }"), "namespace App;\npublic partial class Outer { public sealed partial record Shape; }"],
            new Writes("namespace App;\npublic partial class Outer { public sealed partial record Shape(int Count); }"));
        Assert.Contains("\"1 global::App.Outer.Shape type Shape = record {}\"", partial.Exporter, StringComparison.Ordinal);
        Assert.Equal([ContractRules.UnseenParts], partial.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // An interface in a namespace named by a keyword is carried by the name the compilation finds it by, and named in
    // the message as C# names it.
    [Fact]
    public async Task An_interface_in_a_keyword_namespace_is_carried_by_its_metadata_name()
    {
        var run = await Run(
            [Contract(), "namespace @event { public partial interface IRow { } }\nnamespace App { public sealed record Shape(string Key) : @event.IRow; }"],
            new Writes("namespace @event { public partial interface IRow : AdamE.Oahu.IOahuKeyed { } }"));

        Assert.Empty(run.Compiler);
        Assert.Contains("\"0+event.IRow=1 global::App.Shape type Shape = record {Key: string}\"", run.Exporter, StringComparison.Ordinal);
        Assert.NotNull(run.Output.GetTypeByMetadataName("event.IRow"));
        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape is a row through @event.IRow, which has a part another source generator writes. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A union whose cases are all in a part another generator writes has none that Oahu's generator sees: the contract
    // has no exporter, and the generator's error says why. The analyzer, which sees the case, reports nothing.
    [Fact]
    public async Task A_union_whose_cases_another_generator_writes_has_no_exporter()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic abstract partial record Shape;"],
            new Writes("namespace App;\npublic abstract partial record Shape { public sealed record Circle(int R) : Shape; }"));

        Assert.Equal("", run.Exporter);
        Assert.Equal(["OAHU900"], run.Generator);
        Assert.Empty(run.Analyzer);
    }

    // An exporter that reads a record, for a member that takes one, constructs it with the fields the generator read:
    // with a field another generator writes, the compiler reports the constructor in the exporter, beside OAHU047.
    [Fact]
    public async Task An_exporter_that_reads_a_record_with_a_field_it_did_not_see_does_not_compile()
    {
        var run = await Run([Contract("void Apply(Shape value);"), Declared], new Writes(Fields));

        Assert.Equal([ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Contains("CS7036", run.Compiler);
    }

    [Fact]
    public async Task Optional_constructor_parameters_can_make_the_generated_reader_s_call_ambiguous()
    {
        const string Overloads = """
            namespace App;
            public sealed partial record Shape(int Count = 1)
            {
                public Shape(string text = "") : this(text.Length) { }
            }
            """;
        var contract = Contract("void Apply(Shape value);");
        var generated = await Run([contract, Declared], new Writes(Overloads));

        Assert.Empty(generated.Generator);
        Assert.Equal([ContractRules.UnseenParts], generated.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Equal(["CS0121"], generated.Compiler);
        Assert.Contains("new global::App.Shape();", generated.Exporter, StringComparison.Ordinal);

        var inSource = await Run([contract, Declared, Overloads]);
        Assert.Empty(inSource.Generator);
        Assert.Empty(inSource.Analyzer);
        Assert.Empty(inSource.Compiler);
    }

    // A record struct has a parameterless constructor, so an exporter that reads one without the field the generator did
    // not see compiles, and reads the value without it: OAHU047 is what reports it.
    [Fact]
    public async Task An_exporter_that_reads_a_record_struct_with_a_field_it_did_not_see_compiles_without_it()
    {
        var run = await Run(
            [Contract("void Apply(Shape value);"), "namespace App;\npublic readonly partial record struct Shape;"],
            new Writes("namespace App;\npublic readonly partial record struct Shape(int Count);"));

        Assert.Equal([ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Contains("new global::App.Shape();", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain("Count", run.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Output.Ordinary, true)]
    [InlineData(Output.Ordinary, false)]
    [InlineData(Output.Initialization, false)]
    public async Task A_record_keeps_its_field_diagnostic_when_a_method_parameter_becomes_a_wrapper(Output phase, bool aliasInSource)
    {
        const string contract = """
            using AdamE.Oahu;
            using Old;
            namespace App;
            [OahuContract] public interface IScreen
            {
            #pragma warning disable OAHU047
                void Apply(Selected value);
            #pragma warning restore OAHU047
            }
            """;
        const string types = """
            namespace Old { public readonly partial record struct Selected; }
            namespace App
            {
                public sealed record Wrapper(Old.Selected Item);
                public static class Extensions
                {
                    public static void Apply(this IScreen screen, Old.Selected value) { }
                }
            }
            """;
        const string alias = "global using Selected = App.Wrapper;";
        const string field = "namespace Old; public readonly partial record struct Selected(int Count);";
        var run = await Run([contract, types, aliasInSource ? alias : ""], new Writes(aliasInSource ? field : alias + "\n" + field, phase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        if (phase == Output.Initialization)
        {
            Assert.Contains("reader.ReadInt()", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
            return;
        }

        Assert.Contains("new global::Old.Selected();", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Contains("field Count", error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Selected", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(Output.Ordinary)]
    [InlineData(Output.Initialization)]
    public async Task A_record_keeps_its_field_diagnostic_when_aliases_swap_two_method_parameters(Output phase)
    {
        const string contract = """
            using AdamE.Oahu;
            using Old;
            namespace App;
            [OahuContract] public interface IScreen
            {
            #pragma warning disable OAHU047
                void First(Left value);
                void Second(Right value);
            #pragma warning restore OAHU047
            }
            """;
        const string types = """
            namespace Old
            {
                public readonly partial record struct Left;
                public readonly record struct Right(long Value);
            }
            namespace App
            {
                public static class Extensions
                {
                    public static void First(this IScreen screen, Old.Left value) { }
                    public static void Second(this IScreen screen, Old.Right value) { }
                }
            }
            """;
        const string generated = """
            global using Left = Old.Right;
            global using Right = Old.Left;
            namespace Old;
            public readonly partial record struct Left(int Count);
            """;
        var run = await Run([contract, types], new Writes(generated, phase));
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        if (phase == Output.Initialization)
        {
            Assert.Contains("reader.ReadInt()", run.Exporter, StringComparison.Ordinal);
            Assert.Empty(run.Analyzer);
            return;
        }

        Assert.Contains("new global::Old.Left();", run.Exporter, StringComparison.Ordinal);
        AssertLocations(run, ["Left"]);
        Assert.Contains("field Count", Assert.Single(run.Analyzer).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A keyed list takes only rows: a record that is a row only through a part of an interface another generator writes
    // is no row to Oahu's generator, which refuses the list and writes no exporter. The analyzer sees the row.
    [Fact]
    public async Task A_keyed_list_of_a_row_through_another_generator_s_part_has_no_exporter()
    {
        var run = await Run([Contract("IOahuKeyedList<Shape> Rows { get; }"), Row], new Writes(RowPart));

        Assert.Equal("", run.Exporter);
        Assert.Equal(["OAHU900"], run.Generator);
        Assert.Contains("Problem: OAHU037 ", Assert.Single(run.GeneratorMessages), StringComparison.Ordinal);
        Assert.Empty(run.Analyzer);
    }

    // An attribute of the project's whose first parameter is an array, beside the tool and version, is not Oahu's: its
    // first argument is an array, whose value is not read as the tool's name.
    [Fact]
    public async Task An_attribute_whose_first_argument_is_an_array_does_not_identify_the_exporter()
    {
        const string TwoConstructors = """
            namespace System.CodeDom.Compiler;
            public sealed class GeneratedCodeAttribute : System.Attribute
            {
                public GeneratedCodeAttribute(string tool, string version) { }
                public GeneratedCodeAttribute(string[] tools, string version) { }
            }
            """;
        var compilation = GeneratorCompilations.Create(
            Contract(), Declared, Fields, TwoConstructors,
            $"namespace App;\n[global::System.CodeDom.Compiler.GeneratedCodeAttribute(new[] {{ \"AdamE.Oahu\" }}, \"1.0.0.0\")]\n{ExporterClass} {{ private const string OahuRead = \"1 global::App.Shape type Shape = record {{}}\"; }}");

        // The class is not the exporter, so nothing it holds is compared, and it takes the exporter's name.
        Assert.Equal([ContractRules.ExporterName], (await Analyze(compilation)).Select(diagnostic => diagnostic.Id));
    }

    // Without the generated field the item takes no bytes. A nullable item still has its presence byte, so only
    // that list gets an exporter for the analyzer to compare with the record as built.
    [Fact]
    public async Task A_list_of_a_record_with_only_generated_fields_needs_a_nullable_item_to_get_an_exporter()
    {
        var list = await Run([Contract("IOahuState<OahuList<Shape>> Value { get; }"), Declared], new Writes(Fields));

        Assert.Empty(list.Compiler);
        Assert.Empty(list.Exporter);
        Assert.Equal(["OAHU900"], list.Generator);
        Assert.Contains("Problem: OAHU036 ", Assert.Single(list.GeneratorMessages), StringComparison.Ordinal);
        Assert.Empty(list.Analyzer);

        var nullable = await Run([Contract("IOahuState<OahuList<Shape?>> Value { get; }"), Declared], new Writes(Fields));

        Assert.Empty(nullable.Compiler);
        Assert.Empty(nullable.Generator);
        Assert.NotEmpty(nullable.Exporter);
        Assert.Equal([ContractRules.UnseenParts], nullable.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // Cases another generator writes at its initialization or before the compilation are seen: the union is read with
    // them, and gets its exporter.
    [Theory]
    [InlineData(Output.Initialization)]
    [InlineData(Output.PreCompilation)]
    public async Task A_union_whose_cases_another_generator_writes_where_every_generator_sees_them_is_read(Output output)
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic abstract partial record Shape;"],
            new Writes("namespace App;\npublic abstract partial record Shape { public sealed record Circle(int R) : Shape; }", output));

        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Analyzer);
        Assert.Contains("value.R", run.Exporter, StringComparison.Ordinal);
    }

    // A record nested in a type that is not partial keeps its own count, which is not compared while that type is not
    // partial. An edit that makes it partial is compared with the declarations the record had, and a part another
    // generator writes then is reported.
    [Theory]
    [InlineData("public sealed partial record Shape(string Key, int Count) : IMark;")]
    [InlineData("public sealed partial record Shape(string Key) : IMark, AdamE.Oahu.IOahuKeyed;")]
    public async Task A_record_s_count_in_a_type_made_partial_is_the_one_it_had(string edited)
    {
        const string Before = "namespace App;\npublic partial interface IMark { }\npublic class Outer { public sealed partial record Shape(string Key) : IMark; public sealed partial record Shape; }";
        var before = await Run([Contract("IOahuState<Outer.Shape> Value { get; }"), Before]);
        var source = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source1.cs");
        var options = (CSharpParseOptions)source.Options;
        var after = before.Output.ReplaceSyntaxTree(
            source,
            CSharpSyntaxTree.ParseText(
                $"namespace App;\npublic partial interface IMark {{ }}\npublic partial class Outer {{ {edited} public sealed partial record Shape; }}",
                options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Compiler);
        Assert.Contains("\"2+App.IMark=1 global::App.Outer.Shape type Shape = record {Key: string}\"", before.Exporter, StringComparison.Ordinal);
        Assert.Empty(after.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(after, before.ProjectSources));

        var added = after.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace App;\npublic partial class Outer { public sealed partial record Shape { public int Twice => 2; } }",
            options, "Added.g.cs", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal([ContractRules.UnseenParts], (await Analyze(added, before.ProjectSources)).Select(diagnostic => diagnostic.Id));
    }

    // A record of a referenced project has its declarations in that project's compilation, where no generator of this
    // one writes: it is not counted, and the exporter carries nothing of it.
    [Fact]
    public async Task A_record_of_a_referenced_project_is_not_counted()
    {
        var library = GeneratorCompilations.Create("namespace Lib;\npublic sealed partial record Shape(int Count);\npublic sealed partial record Shape;")
            .WithAssemblyName("Library");

        var run = await Run([Contract("IOahuState<Lib.Shape> Value { get; }")], references: library.ToMetadataReference());

        Assert.Empty(run.Compiler);
        Assert.Contains("ScreenExporter", run.Exporter, StringComparison.Ordinal);
        Assert.DoesNotContain($"string {PartsRead.Constant} ", run.Exporter, StringComparison.Ordinal);
    }

    // A type is found by its name in C#, its namespaces included.
    [Fact]
    public async Task A_type_in_a_namespace_of_its_own_is_compared()
    {
        var run = await Run(
            [Contract("IOahuState<Models.Shape> Value { get; }"), "namespace App.Models;\npublic sealed partial record Shape;"],
            new Writes("namespace App.Models;\npublic sealed partial record Shape(int Count);"));

        Assert.Contains("\"1 global::App.Models.Shape type Shape = record {}\"", run.Exporter, StringComparison.Ordinal);
        Assert.Equal([ContractRules.UnseenParts], run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A file-local interface, or one in a file-local type, is not counted: no generator writes in its file, and its
    // name has its file's path in it. The interfaces it extends that are not file-local are. So the exporter is the
    // same wherever the file is.
    [Fact]
    public async Task A_file_local_interface_is_not_counted_and_the_exporter_is_the_same_wherever_its_file_is()
    {
        const string Local =
            "namespace App;\npublic partial interface IRow { }\nfile partial interface IFile : IRow { }\n" +
            "file static class Holder { public partial interface INested : IRow { } }\n" +
            "public sealed record Shape(string Key) : IFile, Holder.INested;";
        var first = await Run([Contract(), Local], new Writes(RowPart));
        var moved = await Run([Contract(), "namespace App;", Local], new Writes(RowPart));

        Assert.Empty(first.Compiler);
        Assert.Contains("\"0+App.IRow=1 global::App.Shape type Shape = record {Key: string}\"", first.Exporter, StringComparison.Ordinal);
        Assert.Equal(first.Exporter, moved.Exporter);
        Assert.Equal([ContractRules.UnseenParts], first.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Equal([ContractRules.UnseenParts], moved.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A stream that now has another type of the same name on the wire, before the generators run again: the type the
    // generator read is another in C#, so nothing is compared, though the type now has more declarations and fields.
    [Fact]
    public async Task A_type_is_the_one_the_generator_read_only_by_its_name_in_CSharp()
    {
        string[] types =
        [
            "namespace App.A;\npublic sealed partial record Shape;",
            "namespace App.B;\npublic sealed partial record Shape(int Count);\npublic sealed partial record Shape;",
        ];
        var before = await Run([Contract("IOahuState<A.Shape> Value { get; }"), .. types]);
        var contract = before.Output.SyntaxTrees.Single(tree => tree.FilePath == "Source0.cs");
        var after = before.Output.ReplaceSyntaxTree(
            contract,
            CSharpSyntaxTree.ParseText(
                Contract("IOahuState<B.Shape> Value { get; }"), (CSharpParseOptions)contract.Options, contract.FilePath,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Empty(before.Analyzer);
        Assert.Contains("\"1 global::App.A.Shape type Shape = record {}\"", before.Exporter, StringComparison.Ordinal);
        Assert.Empty(await Analyze(after, before.ProjectSources));
    }

    // Two interfaces of one name are named as the error list names them, with their namespaces and type parameters.
    [Fact]
    public async Task Interfaces_are_named_as_the_error_list_names_them()
    {
        var run = await Run(
            [
                Contract(), "namespace App.A;\npublic partial interface IRow { }", "namespace App.B;\npublic partial interface IRow<T> { }",
                "namespace App;\npublic sealed record Shape(string Key) : App.A.IRow, App.B.IRow<int>;",
            ],
            new Writes(
                "namespace App.A { public partial interface IRow : AdamE.Oahu.IOahuKeyed { } }\n" +
                "namespace App.B { public partial interface IRow<T> : AdamE.Oahu.IOahuKeyed { } }"));

        var error = Assert.Single(run.Analyzer);
        Assert.StartsWith(
            "Record Shape is a row through App.A.IRow and App.B.IRow<T>, which have parts another source generator writes. ",
            error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A record in a generic type is generic, which a value is not: the contract has no model, and so no exporter that
    // names it, as its name in C# would have the generic type's arguments, and a space between them.
    [Fact]
    public async Task A_record_in_a_generic_type_has_no_exporter_to_compare()
    {
        var run = await Run(
            [Contract("IOahuState<Outer<int, string>.Inner> Value { get; }"), "namespace App;\npublic class Outer<T, U> { public sealed partial record Inner(int X); }"],
            new Writes("namespace App;\npublic partial class Outer<T, U> { public sealed partial record Inner { public int Twice => 2; } }"));

        Assert.Equal("", run.Exporter);
        Assert.Contains(ContractRules.NotGenericValues, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.DoesNotContain(ContractRules.UnseenParts, run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A contract with a problem has no model and no exporter, and its problem is what is reported.
    [Fact]
    public async Task A_contract_with_a_problem_is_not_compared()
    {
        var run = await Run(
            [Contract("IOahuState<Shape> Value { get; } IOahuState<Bad> Other { get; }"), Declared, "namespace App;\npublic sealed record Bad(int N) { public int M { get; set; } }"],
            new Writes(Fields));

        Assert.DoesNotContain(ContractRules.UnseenParts, run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Contains(ContractRules.NoSetters, run.Analyzer.Select(diagnostic => diagnostic.Id));
    }

    // A case another generator declares in a part of a union breaks the rule on a union's cases, which reads every
    // part, generated or not. So that rule is reported, and OAHU047 says the exporter was written for the union without
    // it, which a #pragma on the rule leaves.
    [Fact]
    public async Task A_case_in_another_generator_s_part_is_the_case_order_rule()
    {
        var run = await Run(
            [Contract(), "namespace App;\npublic abstract partial record Shape { public sealed record Circle(int R) : Shape; }"],
            new Writes("namespace App;\npublic abstract partial record Shape { public sealed record Square(int S) : Shape; }"));

        Assert.Empty(run.Generator);
        Assert.Equal([ContractRules.CaseOrder, ContractRules.CaseOrder, ContractRules.UnseenParts],
            run.Analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
    }

    // A contract is one declaration, so a part another generator writes of it is that rule's, and the compiler's too
    // when the contract is not partial.
    [Theory]
    [InlineData("[OahuContract] public partial interface IScreen", new string[0])]
    [InlineData("[OahuContract] public interface IScreen", new[] { "CS0260" })]
    public async Task A_part_of_a_contract_another_generator_writes_is_not_OAHU047(string declared, string[] compiler)
    {
        var run = await Run(
            [Usings + $"namespace App;\n{declared} {{ IOahuState<int> Value {{ get; }} }}"],
            new Writes("namespace App;\npublic partial interface IScreen { AdamE.Oahu.IOahuState<int> Other { get; } }"));

        Assert.Equal([ContractRules.OneDeclaration], run.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.Equal(compiler, run.Compiler);
    }

    [Theory]
    [InlineData(false, Output.Ordinary)]
    [InlineData(true, Output.Ordinary)]
    [InlineData(false, Output.Initialization)]
    [InlineData(true, Output.Initialization)]
    [InlineData(false, Output.PreCompilation)]
    [InlineData(true, Output.PreCompilation)]
    public async Task A_build_names_the_exporter_if_the_contract_or_its_attribute_alias_arrives_after_discovery(bool alias, Output phase)
    {
        var source = alias ? "namespace App; [Marker] public interface IScreen { AdamE.Oahu.IOahuState<int> Value { get; } }" : "";
        var generated = alias ? "global using Marker = AdamE.Oahu.OahuContractAttribute;" : Contract("IOahuState<int> Value { get; }");
        var run = await RunWithDiscovery([source], new Writes(generated, phase), build: true);

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        if (phase == Output.Ordinary)
        {
            Assert.Empty(run.Exporter);
            var diagnostic = Assert.Single(run.Analyzer);
            Assert.Equal("OAHU051", diagnostic.Id);
            Assert.Contains("did not see contract App.IScreen, so it did not write ScreenExporter", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(alias, diagnostic.Location.IsInSource);

            // A design-time analyzer can see build output from before an edit. It waits for the next build.
            Assert.Empty(await Analyze(run.Output, run.ProjectSources));
        }
        else
        {
            Assert.NotEmpty(run.Exporter);
            Assert.Empty(run.Analyzer);
        }

        var project = await RunWithDiscovery([source, generated], null, build: true);
        Assert.NotEmpty(project.Exporter);
        Assert.Empty(project.Compiler);
        Assert.Empty(project.Generator);
        Assert.Empty(project.Analyzer);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_contract_with_an_invalid_property_still_reports_the_missing_exporter(bool suppressPropertyError)
    {
        var pragma = suppressPropertyError ? "#pragma warning disable OAHU008\n" : "";
        var run = await RunWithDiscovery([""], new Writes(pragma + Contract("int Value { get; }")), build: true);

        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Exporter);
        var discovery = Assert.Single(run.Analyzer, diagnostic => diagnostic.Id == "OAHU051");
        Assert.Contains("did not see contract App.IScreen, so it did not write ScreenExporter", discovery.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal(suppressPropertyError ? Array.Empty<string>() : ["OAHU008"],
            run.Analyzer.Where(diagnostic => diagnostic.Id != "OAHU051").Select(diagnostic => diagnostic.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edit_in_a_generator_input_can_still_produce_the_exporter(bool markInputs)
    {
        var before = await RunWithDiscovery(["namespace App;"], null, build: true, markInputs);
        var source = Assert.Single(before.ProjectSources);
        var edited = CSharpSyntaxTree.ParseText(Contract("IOahuState<int> Value { get; }"), (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var output = before.Output.ReplaceSyntaxTree(source, edited);
        Assert.Empty(await Analyze(output, markInputs ? [edited] : [], build: true));
    }

    // Two or more unmarked inputs are recorded packed in the discovery inventory. An edit in any of them can still
    // produce the exporter, and a file the generator never saw cannot.
    [Fact]
    public async Task The_packed_inventory_keeps_every_unmarked_input_the_generator_saw()
    {
        var before = await RunWithDiscovery(["namespace App;", "namespace Other;"], null, build: true, markInputs: false);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        Assert.StartsWith("// !", inventory.GetText(TestContext.Current.CancellationToken).Lines[1].ToString(), StringComparison.Ordinal);

        var source = before.ProjectSources.Last();
        var contract = Contract("IOahuState<int> Value { get; }");
        var edited = CSharpSyntaxTree.ParseText(contract, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(before.Output.ReplaceSyntaxTree(source, edited), [], build: true));

        var added = CSharpSyntaxTree.ParseText(contract, (CSharpParseOptions)source.Options, "Added.cs",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("OAHU051", Assert.Single(await Analyze(before.Output.AddSyntaxTrees(added), [], build: true)).Id);
    }

    // A project that compiles the generator's output folder again compiles the previous run's inventory too, as a
    // Compile item at the path of this run's, so with the same options. The inventory read is this run's, the one the
    // compiler adds after the project's files: the previous one lists a contract the generator did not see now, which
    // another generator's ordinary output declares since.
    [Fact]
    public async Task An_inventory_compiled_again_from_the_previous_run_is_not_read()
    {
        var before = await RunWithDiscovery([Contract("IOahuState<int> Value { get; }")], null, build: true);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        Assert.Contains("// App.IScreen", inventory.GetText(TestContext.Current.CancellationToken).ToString(), StringComparison.Ordinal);

        var compilation = GeneratorCompilations.Create("namespace App;");
        var stale = CSharpSyntaxTree.ParseText(inventory.GetText(TestContext.Current.CancellationToken),
            (CSharpParseOptions)compilation.SyntaxTrees.First().Options, inventory.FilePath, TestContext.Current.CancellationToken);
        compilation = compilation.AddSyntaxTrees(stale);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes(Contract("IOahuState<int> Value { get; }"), Output.Ordinary).AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, [], build: true),
            parseOptions: (CSharpParseOptions)stale.Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        Assert.Equal(2, output.SyntaxTrees.Count(tree => tree.FilePath == inventory.FilePath));
        var found = await Analyze(output, compilation.SyntaxTrees, build: true);
        Assert.Equal("OAHU051", Assert.Single(found).Id);
    }

    // A host can give the saved inventory and this run's different separators, and the analyzer config still gives both
    // the Compile item's options. This run's inventory is still the one read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_inventory_compiled_again_with_other_separators_is_not_read(bool savedWithBackslashes)
    {
        var before = await RunWithDiscovery([Contract("IOahuState<int> Value { get; }")], null, build: true);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        // Both spellings are made from the path the run gives, whichever separator the platform uses there.
        var slashed = inventory.FilePath.Replace('\\', '/');
        var backslashed = inventory.FilePath.Replace('/', '\\');
        Assert.NotEqual(slashed, backslashed);
        Assert.DoesNotContain('\\', slashed);
        Assert.DoesNotContain('/', backslashed);
        var (savedPath, freshPath) = savedWithBackslashes ? (backslashed, slashed) : (slashed, backslashed);

        var compilation = GeneratorCompilations.Create("namespace App;");
        var stale = CSharpSyntaxTree.ParseText(inventory.GetText(TestContext.Current.CancellationToken),
            (CSharpParseOptions)compilation.SyntaxTrees.First().Options, savedPath, TestContext.Current.CancellationToken);
        compilation = compilation.AddSyntaxTrees(stale);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes(Contract("IOahuState<int> Value { get; }"), Output.Ordinary).AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, [], build: true),
            parseOptions: (CSharpParseOptions)stale.Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        var fresh = output.SyntaxTrees.Last(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        Assert.NotSame(stale, fresh);
        output = output.ReplaceSyntaxTree(fresh, fresh.WithFilePath(freshPath));
        Assert.Equal([savedPath, freshPath],
            output.SyntaxTrees.Select(tree => tree.FilePath).Where(path => path.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal)));

        var found = await Analyze(output, compilation.SyntaxTrees, build: true);
        Assert.Equal("OAHU051", Assert.Single(found).Id);
    }

    // Two paths are one inventory path exactly when the analyzer config gives both the options of one section: asked of a
    // real analyzer config with one absolute section, the compiler's own matching decides, and PathOf agrees with it.
    [Theory]
    [InlineData("{root}work/generated/{inventory}", true)]
    [InlineData("{root}work\\generated\\{inventory}", true)]
    [InlineData("{root}work/generated//{inventory}", true)]
    [InlineData("{root}work/generated/./{inventory}", true)]
    [InlineData("{root}work/other/../generated/{inventory}", true)]
    [InlineData("{lower}work/generated/{inventory}", true)]
    [InlineData("{root}work/Generated/{inventory}", false)]
    [InlineData("work/generated/{inventory}", false)]
    [InlineData("{root}other/generated/{inventory}", false)]
    public void An_inventory_path_is_matched_as_the_analyzer_config_matches_it(string spelling, bool marked)
    {
        // A global section's name is an absolute path: under a drive on Windows, under '/' elsewhere.
        var root = OperatingSystem.IsWindows() ? "C:/" : "/";
        var lower = OperatingSystem.IsWindows() ? "c:/" : "/";
        const string Inventory = "AdamE.Oahu.Analyzers/AdamE.Oahu.Analyzers.Generation.ExporterGenerator/Oahu.ContractDiscovery.g.cs";
        var section = root + "work/generated/" + Inventory;
        var path = spelling.Replace("{root}", root, StringComparison.Ordinal).Replace("{lower}", lower, StringComparison.Ordinal)
            .Replace("{inventory}", Inventory, StringComparison.Ordinal);
        var config = AnalyzerConfig.Parse($"is_global = true\n[{section}]\nbuild_metadata.Compile.OahuProjectSource = true\n", root + "work/.globalconfig");
        var options = AnalyzerConfigSet.Create(new[] { config }).GetOptionsForSourcePath(path).AnalyzerOptions;

        Assert.Equal(marked, options.ContainsKey("build_metadata.Compile.OahuProjectSource"));
        Assert.Equal(marked, ContractDiscovery.PathOf(path) == ContractDiscovery.PathOf(section));
    }

    // Reading the inventory looks at every tree's path, so it costs little for a tree that is no inventory: only paths that
    // end with the inventory's file name are normalised.
    [Fact]
    public async Task Reading_the_inventory_normalises_only_inventory_paths()
    {
        var before = await RunWithDiscovery([Contract("IOahuState<int> Value { get; }")], null, build: true);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        var options = (CSharpParseOptions)inventory.Options;
        var plain = Enumerable.Range(0, 5000).Select(index => CSharpSyntaxTree.ParseText("", options, $"/work/src/./Folder{index}//File{index}.cs",
            cancellationToken: TestContext.Current.CancellationToken)).ToArray();
        var compilation = GeneratorCompilations.Create("namespace App;").AddSyntaxTrees(plain).AddSyntaxTrees(inventory);
        var provider = new ProjectSourceOptions(plain, [], build: true);
        Assert.NotNull(ContractDiscovery.Read(compilation, provider, TestContext.Current.CancellationToken));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.NotNull(ContractDiscovery.Read(compilation, provider, TestContext.Current.CancellationToken));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 256 * 1024);
    }

    // A project that targets two frameworks, each with its own generated-files folder, and compiles both folders again has
    // two saved inventories at different paths, each a Compile item alone at its path. Without Oahu's generator neither
    // is this run's, so nothing is read.
    [Fact]
    public async Task Saved_inventories_at_two_paths_without_one_from_this_run_are_not_read()
    {
        var (compilation, _) = await WithSavedInventories(["namespace App;"]);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new Writes(Contract("IOahuState<int> Value { get; }"), Output.Ordinary).AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, [], build: true),
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, compilation.SyntaxTrees, build: true));
    }

    // The same two saved inventories, which list the contract, with Oahu's generator run: this run's inventory, at its own
    // path or at one of theirs, is the one read, and it does not list the contract another generator writes.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Of_saved_inventories_at_two_paths_this_runs_is_read(bool atSavedPath)
    {
        var (compilation, saved) = await WithSavedInventories([Contract("IOahuState<int> Value { get; }")]);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator(), new Writes(Contract("IOahuState<int> Value { get; }"), Output.Ordinary).AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, [], build: true),
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        var fresh = output.SyntaxTrees.Last(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(fresh, saved);
        if (atSavedPath)
            output = output.ReplaceSyntaxTree(fresh, fresh.WithFilePath(saved[1].FilePath));
        var found = await Analyze(output, compilation.SyntaxTrees, build: true);
        Assert.Equal("OAHU051", Assert.Single(found).Id);
    }

    // A compilation with the inventory of a build of these sources saved under two framework folders, as Compile items.
    private static async Task<(Compilation Compilation, SyntaxTree[] Saved)> WithSavedInventories(string[] sources)
    {
        var before = await RunWithDiscovery(sources, null, build: true);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        var compilation = GeneratorCompilations.Create("namespace App;");
        SyntaxTree[] saved = [.. new[] { "net8.0", "net9.0" }.Select(framework => CSharpSyntaxTree.ParseText(
            inventory.GetText(TestContext.Current.CancellationToken), (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
            $"Generated/{framework}/" + inventory.FilePath.Replace('\\', '/'), TestContext.Current.CancellationToken))];
        return (compilation.AddSyntaxTrees(saved), saved);
    }

    // An analyzer run without Oahu's generator, as a host that runs analyzers alone, over a project that compiles the
    // generator's output folder again: the only inventory is the previous build's, a Compile item. Discovery did not
    // run, so nothing is compared, as with no inventory at all.
    [Fact]
    public async Task A_saved_inventory_without_one_from_this_run_is_not_read()
    {
        var before = await RunWithDiscovery(["namespace App;"], null, build: true);
        var inventory = before.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Oahu.ContractDiscovery.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain("// App.", inventory.GetText(TestContext.Current.CancellationToken).ToString(), StringComparison.Ordinal);

        var compilation = GeneratorCompilations.Create("namespace App;");
        var saved = CSharpSyntaxTree.ParseText(inventory.GetText(TestContext.Current.CancellationToken),
            (CSharpParseOptions)compilation.SyntaxTrees.First().Options, inventory.FilePath, TestContext.Current.CancellationToken);
        compilation = compilation.AddSyntaxTrees(saved);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new Writes(Contract("IOahuState<int> Value { get; }"), Output.Ordinary).AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, [], build: true),
            parseOptions: (CSharpParseOptions)saved.Options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(await Analyze(output, compilation.SyntaxTrees, build: true));
    }

    [Fact]
    public async Task An_analyzer_without_the_exporter_generator_has_no_discovery_inventory_to_compare()
    {
        var compilation = GeneratorCompilations.Create(Contract("IOahuState<int> Value { get; }"));
        Assert.Empty(await Analyze(compilation, build: true));
    }

    [Fact]
    public async Task A_contract_refused_before_another_generator_completes_its_model_was_still_discovered()
    {
        var run = await RunWithDiscovery([Contract()], new Writes("namespace App; public sealed record Shape(int X);"), build: true);
        Assert.Empty(run.Exporter);
        Assert.Contains("OAHU900", run.Generator);
        Assert.DoesNotContain(run.Analyzer, diagnostic => diagnostic.Id == "OAHU051");
    }

    // What the analyzer compares, read back: the generator's line for each partial type.
    [Fact]
    public void A_union_s_cases_are_not_compared()
    {
        var read = PartsRead.Read("1 global::App.Shape type Shape = union {Circle {R: int}}")!["global::App.Shape"];
        var now = ContractSignature.ParseLine("type Shape = union {Circle {R: int}, Square {S: int}}")! with { Parts = 2 };

        Assert.Null(PartsRead.Unseen(read, now, ownGrown: true, rowThroughGrown: false));
        Assert.Equal("IOahuKeyed, which makes it a row", PartsRead.Unseen(read, now with { IsKeyed = true }, ownGrown: true, rowThroughGrown: false));
    }

    private const string RootAlias = "global using RootAlias = App.Shape;";

    // The case is in the union as built and not in the exporter: the error names it on the stream that reaches the union.
    [Theory]
    [InlineData("int N", "", "public sealed record End(int N) : Shape(N);", "Extra", "IOahuState<Shape>")]
    [InlineData("int N", "", "public sealed record Loop(int N, Shape Inner) : Shape(N); public sealed record End(int N) : Shape(N);", "Extra", "IOahuState<Shape>")]
    [InlineData("string Key", " : IOahuKeyed", "public sealed record A(string Key) : Shape(Key);", "End", "IOahuKeyedList<Shape>")]
    [InlineData("", "", "public sealed record A : Shape;", "Extra", "IOahuState<Shape>")]
    public async Task A_case_that_binds_through_another_generators_alias_is_named(
        string parameter, string interfaces, string visible, string missing, string stream)
    {
        var argument = parameter.Length == 0 ? "" : $"({parameter.Split(' ')[1]})";
        var parameters = parameter.Length == 0 ? "" : $"({parameter})";
        var shape = Usings + $"namespace App; public abstract record Shape{parameters}{interfaces} {{ " +
            $"{visible} public sealed record {missing}{parameters} : RootAlias{argument}; }}";
        var contract = Contract($"{stream} Value {{ get; }}");
        var late = await Run([contract, shape], new Writes(RootAlias));
        var early = await Run([contract, shape, RootAlias]);
        var initialization = await Run([contract, shape], new Writes(RootAlias, Output.Initialization));

        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        var error = Assert.Single(late.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Source0.cs", error.Location.SourceTree!.FilePath);
        Assert.Equal(MissingCase(missing), error.GetMessage(CultureInfo.InvariantCulture));
        Assert.DoesNotContain($"case global::App.Shape.{missing} ", late.Exporter, StringComparison.Ordinal);
        Assert.Contains($"case global::App.Shape.{missing} ", early.Exporter, StringComparison.Ordinal);
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Empty(initialization.Compiler);
        Assert.Empty(initialization.Generator);
        Assert.Empty(initialization.Analyzer);

        // The post-initialization alias comes from an unmarked input file. Its recorded path is
        // the only allowed difference from an exporter generated with the same alias in source.
        var aliasTree = initialization.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Added.g.cs", StringComparison.Ordinal));
        var fileId = GeneratorInputs.FileId(initialization.Output, aliasTree);
        var inputFile = $"private const string {GeneratorInputs.Constant} = \"{fileId}\";";
        Assert.Equal(early.Exporter.Split('\n'), initialization.Exporter.Split('\n').Where(line => line.Trim() != inputFile));
    }

    [Fact]
    public async Task An_unseen_terminating_case_leaves_the_existing_generation_error()
    {
        const string Shape = "namespace App; public abstract record Shape(int N) { " +
            "public sealed record Loop(int N, Shape Inner) : Shape(N); public sealed record End(int N) : RootAlias(N); }";
        var late = await Run([Contract(), Shape], new Writes(RootAlias));
        var early = await Run([Contract(), Shape, RootAlias]);

        Assert.Empty(late.Exporter);
        Assert.Contains("OAHU900", late.Generator);
        Assert.DoesNotContain(ContractRules.UnseenParts, late.Analyzer.Select(diagnostic => diagnostic.Id));
        Assert.NotEmpty(early.Exporter);
        Assert.Empty(early.Analyzer);
    }

    [Fact]
    public async Task A_nested_helper_with_a_generated_generic_base_keeps_the_same_exporter()
    {
        const string Shape = "namespace App; public abstract record Shape(int N) { public sealed record End(int N) : Shape(N); " +
            "public sealed record Helper(int N) : GeneratedBase<int>(N); }";
        const string Other = "namespace App; public abstract record GeneratedBase<T>(T N);";
        var late = await Run([Contract(), Shape], new Writes(Other));
        var early = await Run([Contract(), Shape, Other]);

        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Empty(late.Analyzer);
        Assert.NotEmpty(late.Exporter);
        Assert.Equal(early.Exporter, late.Exporter);
    }

    [Fact]
    public async Task A_new_handwritten_case_is_not_reported_against_a_stale_exporter()
    {
        const string Shape = "namespace App; public abstract record Shape { public sealed record End : Shape; " +
            "public sealed record Helper : GeneratedBase; }";
        var run = await Run([Contract(), Shape], new Writes("namespace App; public abstract record GeneratedBase;"));
        Assert.Empty(run.Analyzer);

        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var edited = CSharpSyntaxTree.ParseText(Shape.Replace("record End", "record Extra : Shape; public sealed record End", StringComparison.Ordinal),
            (CSharpParseOptions)source.Options, source.FilePath, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), run.ProjectSources));
    }

    private const string ShapeWithImportedBase = "using Fallback; namespace App; public abstract record Shape { public sealed record End : Shape; " +
        "public sealed record Extra : RootAlias; }";
    private const string FallbackBase = "namespace Fallback; public abstract record RootAlias;";

    [Fact]
    public async Task An_alias_that_replaces_an_imported_base_is_reported()
    {
        var late = await Run([Contract(), ShapeWithImportedBase, FallbackBase], new Writes(RootAlias));
        var early = await Run([Contract(), ShapeWithImportedBase, FallbackBase, RootAlias]);

        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal("App.Shape", late.Output.GetTypeByMetadataName("App.Shape+Extra")!.BaseType!.ToDisplayString());
        Assert.DoesNotContain("case global::App.Shape.Extra ", late.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(late.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(MissingCase("Extra"), error.GetMessage(CultureInfo.InvariantCulture));
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Contains("case global::App.Shape.Extra ", early.Exporter, StringComparison.Ordinal);
    }

    // An unrelated stream added in the editor makes the exporter one the generator would not write now. The generator's
    // view as it is now still lacks the case, so the error stays until the base is fixed, and regeneration keeps it.
    [Fact]
    public async Task A_missing_case_stays_reported_while_an_unrelated_stream_edit_awaits_regeneration()
    {
        const string Shape = "namespace App; public abstract record Shape { public sealed record End : Shape; public sealed record Extra : RootAlias; }";
        var late = await Run([Contract(), Shape], new Writes(RootAlias));
        Assert.Equal(MissingCase("Extra"), Assert.Single(late.Analyzer).GetMessage(CultureInfo.InvariantCulture));

        var source = late.ProjectSources.Single(tree => tree.FilePath == "Source0.cs");
        const string Members = "IOahuState<Shape> Value { get; } IOahuState<int> Count { get; }";
        var edited = CSharpSyntaxTree.ParseText(Contract(Members), (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var pending = Assert.Single(await Analyze(late.Output.ReplaceSyntaxTree(source, edited), late.ProjectSources));
        Assert.Equal("Value", pending.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(pending.Location.SourceSpan));
        Assert.Equal(MissingCase("Extra"), pending.GetMessage(CultureInfo.InvariantCulture));

        var regenerated = await Run([Contract(Members), Shape], new Writes(RootAlias));
        Assert.Empty(regenerated.Compiler);
        Assert.Equal(MissingCase("Extra"), Assert.Single(regenerated.Analyzer).GetMessage(CultureInfo.InvariantCulture));
    }

    // A second stream of the union added while the exporter awaits regeneration: the generator's view as it is now still
    // lacks the case, and it reaches the union from both streams, so both report, as after regeneration.
    [Fact]
    public async Task A_missing_case_is_reported_on_a_stream_added_while_the_exporter_awaits_regeneration()
    {
        const string Shape = "namespace App; public abstract record Shape { public sealed record End : Shape; public sealed record Extra : RootAlias; }";
        var late = await Run([Contract(), Shape], new Writes(RootAlias));
        Assert.Single(late.Analyzer);

        var source = late.ProjectSources.Single(tree => tree.FilePath == "Source0.cs");
        const string Members = "IOahuState<Shape> Value { get; } IOahuState<Shape> Other { get; }";
        var edited = CSharpSyntaxTree.ParseText(Contract(Members), (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var pending = await Analyze(late.Output.ReplaceSyntaxTree(source, edited), late.ProjectSources);
        var regenerated = await Run([Contract(Members), Shape], new Writes(RootAlias));
        Assert.Empty(regenerated.Compiler);
        foreach (var found in new[] { pending, regenerated.Analyzer })
        {
            Assert.Equal([("Value", MissingCase("Extra")), ("Other", MissingCase("Extra"))],
                found.OrderBy(diagnostic => diagnostic.Location.SourceTree!.FilePath, StringComparer.Ordinal)
                .ThenBy(diagnostic => diagnostic.Location.SourceSpan.Start).Select(diagnostic => (diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan),
                    diagnostic.GetMessage(CultureInfo.InvariantCulture))));
        }
    }

    // The edit that makes the exporter stale is the first stream that reaches the union: the generator's view as it is now
    // reaches it and lacks the case, so the editor reports it as regeneration does.
    [Fact]
    public async Task A_missing_case_is_reported_on_the_first_stream_that_reaches_the_union_while_the_exporter_awaits_regeneration()
    {
        const string Shape = "namespace App; public abstract record Shape { public sealed record End : Shape; public sealed record Extra : RootAlias; }";
        var late = await Run([Contract("IOahuState<int> Count { get; }"), Shape], new Writes(RootAlias));
        Assert.Empty(late.Analyzer);

        var source = late.ProjectSources.Single(tree => tree.FilePath == "Source0.cs");
        const string Members = "IOahuState<int> Count { get; } IOahuState<Shape> Value { get; }";
        var edited = CSharpSyntaxTree.ParseText(Contract(Members), (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var pending = await Analyze(late.Output.ReplaceSyntaxTree(source, edited), late.ProjectSources);
        var regenerated = await Run([Contract(Members), Shape], new Writes(RootAlias));
        Assert.Empty(regenerated.Compiler);
        foreach (var found in new[] { pending, regenerated.Analyzer })
        {
            var error = Assert.Single(found);
            Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
            Assert.Equal(MissingCase("Extra"), error.GetMessage(CultureInfo.InvariantCulture));
        }
    }

    // Another generator writes, in this project, a union with the qualified name of a referenced assembly's union, with
    // other cases. The build reads the generated one: the replacement is reported, and no case, as the two are different
    // unions with one name.
    [Fact]
    public async Task A_generated_union_that_replaces_a_referenced_one_with_its_name_reports_no_case()
    {
        var library = GeneratorCompilations.Create("namespace Lib; public abstract record Detail { public sealed record Old : Detail; }")
            .WithAssemblyName("Library");
        var run = await Run([Contract("IOahuState<Lib.Detail> Value { get; }")],
            new Writes("namespace Lib; public abstract record Detail { public sealed record New : Detail; }"), library.ToMetadataReference());
        Assert.Empty(run.Generator);
        Assert.Equal(["CS0426"], run.Compiler);
        Assert.Equal(["CS0436"], run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning).Select(diagnostic => diagnostic.Id).Distinct());
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal("The exporter of Screen was written for Lib.Detail from a referenced assembly, but the built contract uses the type " +
            "of that name in this project. The wire definition at this use differs from the exporter's. Declare the type in source, or " +
            "have its generator write it in post-initialization output so Oahu's generator sees it.", error.GetMessage(CultureInfo.InvariantCulture));
    }

    // Another generator's union of the same name in the contract's namespace replaces the one in source, and their cases
    // differ. Each case still derives from its own union: the replacement is what the generated-type diagnostic names,
    // and no case is reported.
    [Fact]
    public async Task A_generated_union_that_replaces_one_with_other_cases_reports_no_case()
    {
        const string Screen = Usings + "namespace App.Screens;\n[OahuContract] public interface IScreen { IOahuState<Detail> Value { get; } }";
        const string Detail = "namespace App; public abstract record Detail { public sealed record A : Detail; }";
        var run = await Run([Screen, Detail], new Writes("namespace App.Screens; public abstract record Detail { public sealed record B : Detail; }"));
        Assert.Empty(run.Generator);
        Assert.Equal(["CS1503"], run.Compiler);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal("Value", error.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
        Assert.Equal("The exporter of Screen uses App.Detail, but the built contract uses App.Screens.Detail. The wire definition at this " +
            "use differs from the exporter's. Declare the type in source, or have its generator write it in post-initialization output so " +
            "Oahu's generator sees it.", error.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_new_unmarked_union_alias_file_can_be_project_source_awaiting_regeneration()
    {
        var before = await Run([Contract(), ShapeWithImportedBase, FallbackBase], markInputs: false);
        Assert.Empty(before.Compiler);
        Assert.Empty(before.Generator);
        Assert.Empty(before.Analyzer);
        Assert.DoesNotContain("case global::App.Shape.Extra ", before.Exporter, StringComparison.Ordinal);

        var regenerated = await Run([Contract(), ShapeWithImportedBase, FallbackBase, RootAlias], markInputs: false);
        var stale = before.Output.AddSyntaxTrees(regenerated.ProjectSources.Last());
        Assert.Empty(stale.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var error = Assert.Single(await Analyze(stale, []));
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(MissingCase("Extra"), error.GetMessage(CultureInfo.InvariantCulture));

        Assert.Empty(regenerated.Compiler);
        Assert.Empty(regenerated.Generator);
        Assert.Empty(regenerated.Analyzer);
        Assert.Contains("case global::App.Shape.Extra ", regenerated.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Editing_a_helpers_base_to_the_union_is_not_reported_against_a_stale_exporter()
    {
        const string Shape = "namespace App; public abstract record Shape { public sealed record End : Shape; " +
            "public sealed record Helper : GeneratedBase; }";
        var other = new Writes("namespace App; public abstract record GeneratedBase;");
        var run = await Run([Contract(), Shape], other);
        Assert.Empty(run.Analyzer);

        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var changed = Shape.Replace("Helper : GeneratedBase", "Helper : Shape", StringComparison.Ordinal);
        var edited = CSharpSyntaxTree.ParseText(changed, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(await Analyze(run.Output.ReplaceSyntaxTree(source, edited), run.ProjectSources));

        var saved = await Run([Contract(), changed], other);
        Assert.Empty(saved.Compiler);
        Assert.Empty(saved.Generator);
        Assert.Empty(saved.Analyzer);
        Assert.Contains("case global::App.Shape.Helper ", saved.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("global using RootAlias = Fallback.RootAlias;")]
    [InlineData("")]
    public async Task Editing_a_handwritten_alias_leaves_a_stale_exporter_quiet(string originalAlias)
    {
        var run = await Run([Contract(), ShapeWithImportedBase, FallbackBase, originalAlias]);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
        Assert.DoesNotContain("case global::App.Shape.Extra ", run.Exporter, StringComparison.Ordinal);

        var source = run.ProjectSources.Single(tree => tree.FilePath == "Source3.cs");
        var edited = CSharpSyntaxTree.ParseText(RootAlias, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Equal("App.Shape", stale.GetTypeByMetadataName("App.Shape+Extra")!.BaseType!.ToDisplayString());
        Assert.Empty(await Analyze(stale, run.ProjectSources));

        var saved = await Run([Contract(), ShapeWithImportedBase, FallbackBase, RootAlias]);
        Assert.Empty(saved.Compiler);
        Assert.Empty(saved.Generator);
        Assert.Empty(saved.Analyzer);
        Assert.Contains("case global::App.Shape.Extra ", saved.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "Generated.Shape")]
    [InlineData("global using Parent = App.Generated;", "Parent.Shape")]
    public async Task A_generated_qualifier_can_be_replaced_by_naming_the_union_directly(string alias, string baseName)
    {
        var shape = "namespace App; public class Holder { public abstract record Shape { public sealed record End : Shape; " +
            $"public sealed record Extra : {baseName}; }} }}";
        var other = new Writes("namespace App; public class Generated : Holder {}");
        var contract = Contract("IOahuState<Holder.Shape> Value { get; }");
        var run = await Run([contract, shape, alias], other);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.DoesNotContain("case global::App.Holder.Shape.Extra ", run.Exporter, StringComparison.Ordinal);
        var error = Assert.Single(run.Analyzer);
        Assert.Equal(ContractRules.UnseenParts, error.Id);
        Assert.Equal(MissingCase("Extra"), error.GetMessage(CultureInfo.InvariantCulture));

        var direct = await Run([contract, shape.Replace(baseName, "Shape", StringComparison.Ordinal), alias], other);
        Assert.Empty(direct.Compiler);
        Assert.Empty(direct.Generator);
        Assert.Empty(direct.Analyzer);
        Assert.Contains("case global::App.Holder.Shape.Extra ", direct.Exporter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public async Task Editing_a_namespace_import_leaves_a_stale_exporter_quiet(bool global, bool parentsFromInitialization, bool markInputs)
    {
        const string Shape = "namespace App; public class Holder { public abstract record Shape { public sealed record End : Shape; " +
            "public sealed record Extra : Parent.Shape; } }";
        const string Parents = "namespace V1 { public class Parent { public abstract record Shape; } } " +
            "namespace V2 { public class Parent : App.Holder { } }";
        var contract = Contract("IOahuState<Holder.Shape> Value { get; }");
        string[] sources = [contract, global ? Shape : "using V1; " + Shape, parentsFromInitialization ? "" : Parents, global ? "global using V1;" : ""];
        var other = parentsFromInitialization ? new Writes(Parents, Output.Initialization) : null;
        var run = await Run(sources, markInputs, other);
        Assert.Empty(run.Compiler);
        Assert.Empty(run.Generator);
        Assert.Empty(run.Analyzer);
        Assert.DoesNotContain("case global::App.Holder.Shape.Extra ", run.Exporter, StringComparison.Ordinal);

        var file = global ? 3 : 1;
        sources[file] = sources[file].Replace("using V1;", "using V2;", StringComparison.Ordinal);
        var source = run.ProjectSources.Single(tree => tree.FilePath == $"Source{file}.cs");
        var edited = CSharpSyntaxTree.ParseText(sources[file], (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var stale = run.Output.ReplaceSyntaxTree(source, edited);
        Assert.Equal("App.Holder.Shape", stale.GetTypeByMetadataName("App.Holder+Shape+Extra")!.BaseType!.ToDisplayString());
        Assert.Empty(await Analyze(stale, markInputs ? run.ProjectSources : []));

        var saved = await Run(sources, markInputs, other);
        Assert.Empty(saved.Compiler);
        Assert.Empty(saved.Generator);
        Assert.Empty(saved.Analyzer);
        Assert.Contains("case global::App.Holder.Shape.Extra ", saved.Exporter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generated_global_namespace_import_that_supplies_the_qualifier_is_reported()
    {
        const string Shape = "namespace App; public class Holder { public abstract record Shape { public sealed record End : Shape; " +
            "public sealed record Extra : Parent.Shape; } }";
        const string Parent = "namespace Imported; public class Parent : App.Holder { }";
        const string Import = "global using Imported;";
        var contract = Contract("IOahuState<Holder.Shape> Value { get; }");
        var late = await Run([contract, Shape, Parent], new Writes(Import));
        Assert.Empty(late.Compiler);
        Assert.Empty(late.Generator);
        Assert.Equal(MissingCase("Extra"),
            Assert.Single(late.Analyzer).GetMessage(CultureInfo.InvariantCulture));
        Assert.DoesNotContain("case global::App.Holder.Shape.Extra ", late.Exporter, StringComparison.Ordinal);

        var source = late.ProjectSources.Single(tree => tree.FilePath == "Source1.cs");
        var edited = CSharpSyntaxTree.ParseText("using System; " + Shape, (CSharpParseOptions)source.Options, source.FilePath,
            cancellationToken: TestContext.Current.CancellationToken);
        var stale = late.Output.ReplaceSyntaxTree(source, edited);
        Assert.Equal(MissingCase("Extra"),
            Assert.Single(await Analyze(stale, late.ProjectSources)).GetMessage(CultureInfo.InvariantCulture));

        var early = await Run([contract, Shape, Parent, Import]);
        Assert.Empty(early.Compiler);
        Assert.Empty(early.Generator);
        Assert.Empty(early.Analyzer);
        Assert.Contains("case global::App.Holder.Shape.Extra ", early.Exporter, StringComparison.Ordinal);
    }

    // One generator's output changes a case's field codec and gives the union a case it did not have, on one stream:
    // each cause is reported. An assembly attribute in the same output gives the build's own assembly another identity
    // than the generator's view has: the union is still the project's own in both, and the case is still reported.
    [Theory]
    [InlineData("")]
    [InlineData("[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]")]
    public async Task A_missing_case_beside_a_field_codec_change_on_one_stream_is_reported_with_it(string attribute)
    {
        const string Shape = "using System; namespace App; public abstract record Shape { public sealed record End(Double Count) : Shape; " +
            "public sealed record Extra : RootAlias; }";
        var run = await Run([Contract(), Shape], new Writes(CountAlias + "\n" + RootAlias + "\n" + attribute));
        Assert.Empty(run.Generator);
        Assert.Empty(run.Compiler);
        Assert.Contains("writer.WriteDouble(value.Count)", run.Exporter, StringComparison.Ordinal);
        Assert.Equal(
            [
                ("Value", MissingCase("Extra")),
                ("Count", "The exporter uses double for App.Shape.End.Count, but the built contract uses int. Regenerate the exporter " +
                    "after a source edit. If another generator supplies any of these global using aliases (Double, RootAlias), use " +
                    "project source or post-initialization output so Oahu sees the same aliases."),
            ],
            run.Analyzer.OrderBy(diagnostic => diagnostic.Location.SourceTree!.FilePath, StringComparer.Ordinal)
                .ThenBy(diagnostic => diagnostic.Location.SourceSpan.Start).Select(diagnostic => (diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan),
                diagnostic.GetMessage(CultureInfo.InvariantCulture))));
        Assert.All(run.Analyzer, diagnostic => Assert.Equal(ContractRules.UnseenParts, diagnostic.Id));
    }

    // The error for a case of union Shape that the built contract has and the exporter does not write.
    private static string MissingCase(string @case) =>
        $"Oahu's generator does not see case Shape.{@case} of union Shape, which the built contract has, and does not write it in " +
        "exporter ScreenExporter: its base does not bind to the union in the sources the generator reads. Regenerate the exporter after a source edit. If the case is still " +
        "missing, name the union directly in the case's base list, or supply the alias or qualifying type in source or in the other " +
        "generator's post-initialization output so Oahu can include the case and its tag.";

    // A field writer's conversion warning, beside the error that the exporter is not the one Oahu's generator writes for
    // the contract as built: the warning names no cause of a different exporter.
    private static Diagnostic ConvertedBesideGeneral(IReadOnlyList<Diagnostic> analyzer)
    {
        Assert.Equal([ContractRules.UnseenParts, ContractRules.ConvertedField], analyzer.Select(diagnostic => diagnostic.Id).Order(StringComparer.Ordinal));
        return Assert.Single(analyzer, diagnostic => diagnostic.Id == ContractRules.ConvertedField);
    }

    private static Task<Ran> Run(string[] sources, IIncrementalGenerator? other = null, params MetadataReference[] references) =>
        Run(sources, markInputs: true, other, references);

    private static Task<Ran> Run(string[] sources, bool markInputs, IIncrementalGenerator? other = null, params MetadataReference[] references) =>
        RunWithDiscovery(sources, other, false, markInputs, references);

    private static async Task<Ran> RunWithDiscovery(string[] sources, IIncrementalGenerator? other, bool build, bool markInputs = true, params MetadataReference[] references)
    {
        var compilation = GeneratorCompilations.Create(sources).AddReferences(references);
        var marked = markInputs ? compilation.SyntaxTrees : [];
        ISourceGenerator[] generators = other is null
            ? [new ExporterGenerator().AsSourceGenerator()]
            : [new ExporterGenerator().AsSourceGenerator(), other.AsSourceGenerator()];
        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, optionsProvider: new ProjectSourceOptions(marked, [], build),
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generator, TestContext.Current.CancellationToken);
        ExporterPurity.Check(compilation);
        var files = output.SyntaxTrees.Except(compilation.SyntaxTrees).ToList();
        var exporter = files.SingleOrDefault(tree => tree.FilePath.EndsWith("ScreenExporter.g.cs", StringComparison.Ordinal));
        var diagnostics = await Analyze(output, marked, build: build, includeSuppressed: true);
        var exporters = driver.GetRunResult().Results[0].GeneratedSources
            .Where(source => source.HintName.EndsWith("Exporter.g.cs", StringComparison.Ordinal))
            .ToDictionary(source => source.HintName, source => source.SyntaxTree);
        await AssertFreshSignatures(output, exporters, marked, build, diagnostics);
        return new Ran(
            output,
            compilation.SyntaxTrees,
            [.. files.Select(tree => Path.GetFileName(tree.FilePath)).Order(StringComparer.Ordinal)],
            exporter?.GetText(TestContext.Current.CancellationToken).ToString() ?? "",
            [.. generator.Select(diagnostic => diagnostic.Id)],
            [.. generator.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))],
            [.. output.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Id)],
            [.. diagnostics.Where(diagnostic => !diagnostic.IsSuppressed)]);
    }

    private static async Task AssertFreshSignatures(Compilation output, Dictionary<string, SyntaxTree> exporters,
        IEnumerable<SyntaxTree> marked, bool build, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (ContractValues.Create(output) is not { } values)
            return;

        var token = TestContext.Current.CancellationToken;
        foreach (var contract in values.Contracts(token))
        {
            if (ContractModelBuilder.Build(contract, values, token).Model is not { } model ||
                !exporters.TryGetValue(ExporterEmitter.HintName(model), out var tree))
                continue;
            var generated = contract.ContainingNamespace.GetTypeMembers(ExporterEmitter.ClassName(model))
                .Single(type => type.DeclaringSyntaxReferences.Any(part => part.SyntaxTree == tree));
            var signature = ExporterSignature.Recorded(generated, ExporterSignature.Signature);
            if (model.Signature == signature)
                continue;

            // In a multi-contract fixture, identify this exporter's diagnostics using only its
            // exporter tree. Require the diagnostic to have been reported in the full run too.
            var omissions = diagnostics.Where(d => d.Id is ContractRules.UnseenParts);
            if (exporters.Count > 1 && omissions.Any())
            {
                var isolated = output.RemoveSyntaxTrees(exporters.Values.Where(other => other != tree));
                var attributed = await Analyze(isolated, marked, build: build, includeSuppressed: true);
                omissions = omissions.Where(d => attributed.Any(each => each.Id == d.Id && each.Location.Equals(d.Location) &&
                    each.GetMessage(CultureInfo.InvariantCulture) == d.GetMessage(CultureInfo.InvariantCulture)));
            }

            if (!omissions.Any())
                Assert.Equal(model.Signature, signature);
        }
    }

    // A referenced project of these sources under the alias Lib, as a project or as its assembly.
    private static MetadataReference Library(string source, bool asProject)
    {
        var library = GeneratorCompilations.Create(source).WithAssemblyName("Library");
        if (asProject)
            return library.ToMetadataReference(aliases: ["Lib"]);

        using var image = new MemoryStream();
        Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return MetadataReference.CreateFromImage(image.ToArray()).WithAliases(["Lib"]);
    }

    // Each file of the compilation but the last, as the project's source.
    private static IEnumerable<SyntaxTree> SourcesBeforeTheExporter(Compilation compilation) => compilation.SyntaxTrees.SkipLast(1);

    // The compilation with its last file where Oahu's generator writes the exporter, as the compiler names that file.
    private static CSharpCompilation AsGenerated(CSharpCompilation compilation)
    {
        var last = compilation.SyntaxTrees.Last();
        return compilation.ReplaceSyntaxTree(last, last.WithFilePath($"AdamE.Oahu.Analyzers/{typeof(ExporterGenerator).FullName}/ScreenExporter.g.cs"));
    }

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(
        Compilation compilation, IEnumerable<SyntaxTree>? projectSources = null, SyntaxTree? document = null,
        IEnumerable<SyntaxTree>? notProjectSources = null, bool build = false, bool includeSuppressed = false)
    {
        var options = new AnalyzerOptions([], new ProjectSourceOptions(projectSources ?? compilation.SyntaxTrees, notProjectSources ?? [], build));
        var analyzed = compilation.WithAnalyzers([new ContractAnalyzer()], new CompilationWithAnalyzersOptions(
            options, onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: includeSuppressed));
        return document is null
            ? await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)
            : await analyzed.GetAnalyzerSemanticDiagnosticsAsync(analyzed.Compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken);
    }

    private sealed record Ran(
        Compilation Output,
        IEnumerable<SyntaxTree> ProjectSources,
        IReadOnlyList<string> Files,
        string Exporter,
        IReadOnlyList<string> Generator,
        IReadOnlyList<string> GeneratorMessages,
        IReadOnlyList<string> Compiler,
        IReadOnlyList<Diagnostic> Analyzer);

    // Neither hint name nor file contents need to mark source as generated. Oahu sees the declaration during
    // initialization and learns of the field only when the analyzer runs.
    private sealed class WritesShape(bool disableWarnings) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var pragma = disableWarnings ? "#pragma warning disable\n" : "";
            context.RegisterPostInitializationOutput(each => each.AddSource("Shape.cs", pragma + Declared));
            context.RegisterSourceOutput(context.CompilationProvider, (each, _) => each.AddSource("Fields.cs", pragma + Fields));
        }
    }

    // Another generator that writes the contract and the record at its initialization, which Oahu's generator sees, and
    // the record's field in its ordinary output, which it does not; each file, if asked, turning every warning off.
    private sealed class WritesContract(bool disableWarnings) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var pragma = disableWarnings ? "#pragma warning disable\n" : "";
            context.RegisterPostInitializationOutput(each =>
            {
                each.AddSource("Screen.cs", pragma + Contract());
                each.AddSource("Shape.cs", pragma + Declared);
            });
            context.RegisterSourceOutput(context.CompilationProvider, (each, _) => each.AddSource("Fields.cs", pragma + Fields));
        }
    }

    // Another package's generator, which writes one file: in its ordinary output, which no other generator sees, or
    // at its initialization, which every generator sees. A generated file has nullable reference types off unless it
    // turns them on, as this one does.
    private sealed class Writes(string written, Output output = Output.Ordinary, string? initialization = null) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            if (initialization is not null)
                context.RegisterPostInitializationOutput(each => each.AddSource("Initial.g.cs", "#nullable enable\n" + initialization));

            var source = "#nullable enable\n" + written;
            switch (output)
            {
                case Output.Initialization:
                    context.RegisterPostInitializationOutput(each => each.AddSource("Added.g.cs", source));
                    break;
                case Output.PreCompilation:
                    // Experimental in Roslyn: what a generator writes before the compilation is seen by the others.
#pragma warning disable RSEXPERIMENTAL007
                    context.RegisterPreCompilationSourceOutput(context.ParseOptionsProvider, (each, _) => each.AddSource("Added.g.cs", source));
#pragma warning restore RSEXPERIMENTAL007
                    break;
                default:
                    context.RegisterSourceOutput(context.CompilationProvider, (each, _) => each.AddSource("Added.g.cs", source));
                    break;
            }
        }
    }

    // Where another generator writes: in its ordinary output, at its initialization, or before the compilation.
    public enum Output
    {
        Ordinary,
        Initialization,
        PreCompilation,
    }
}

// The SDK provides Compile item metadata by file path, also for a replacement tree after an edit.
internal sealed class ProjectSourceOptions(IEnumerable<SyntaxTree> projectSources, IEnumerable<SyntaxTree> notProjectSources, bool build = false) : AnalyzerConfigOptionsProvider
{
    // As the analyzer config does, a path matches with either separator.
    private readonly HashSet<string> _projectFiles = projectSources.Select(tree => Path(tree)).ToHashSet(StringComparer.Ordinal);
    private readonly HashSet<string> _otherFiles = notProjectSources.Select(tree => Path(tree)).ToHashSet(StringComparer.Ordinal);
    private static readonly AnalyzerConfigOptions ProjectFile = new SingleOption("build_metadata.Compile.OahuProjectSource", "true");
    private static readonly AnalyzerConfigOptions OtherFile = new SingleOption("build_metadata.Compile.OahuProjectSource", "false");
    public override AnalyzerConfigOptions GlobalOptions { get; } = build
        ? new SingleOption("build_property.OahuCheckContractDiscovery", "true")
        : new AnalyzerOptions([]).AnalyzerConfigOptionsProvider.GlobalOptions;
    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
        _projectFiles.Contains(Path(tree)) ? ProjectFile : _otherFiles.Contains(Path(tree)) ? OtherFile : GlobalOptions;

    private static string Path(SyntaxTree tree) => tree.FilePath.Replace('\\', '/');
    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

    private sealed class SingleOption(string option, string setting) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
        {
            value = KeyComparer.Equals(key, option) ? setting : null;
            return value is not null;
        }
    }
}
