using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules for the declarations of the records, unions and enums a contract uses, as the analyzer reports them.
/// </summary>
public sealed class ValueDeclarationTests
{
    internal static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    // The field keyword is a preview feature of the compiler the tests run.
    internal static readonly CSharpParseOptions Parse = new(LanguageVersion.Preview);

    private const string Valid = """
        using System;
        using AdamE.Oahu;

        namespace Values;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Order> Order { get; }
            IOahuState<Shape> Shape { get; }
            IOahuState<Level> Level { get; }
        }

        public sealed record Order(string Id, int Count)
        {
            public bool Big => Count > 10;
        }

        public abstract record Shape(string Label)
        {
            public abstract double Area { get; }

            public sealed record Circle(string Label, double Radius) : Shape(Label)
            {
                public override double Area => Math.PI * Radius * Radius;
            }

            public sealed record Square(string Label, double Side) : Shape(Label)
            {
                public override double Area => Side * Side;
            }
        }

        public enum Level
        {
            Low,
            High,
        }
        """;

    [Fact]
    public async Task Values_that_keep_the_rules_have_no_diagnostic()
    {
        Assert.Empty(await Diagnostics(Valid));
    }

    // Each case gives its edits as pairs: a text of the valid contract, then what replaces it.
    public static TheoryData<string, string[], string[]> Broken => new()
    {
        { "a generic record", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Box<int>> Boxed { get; }", "public enum Level", "public sealed record Box<T>(T Value);\n\npublic enum Level"], ["OAHU023 Boxed"] },
        { "a generic case", ["public sealed record Square(", "public sealed record Generic<T>(string Label) : Shape(Label) { public override double Area => 0; }\n\n    public sealed record Square("], ["OAHU023 Generic"] },
        { "a record nested as protected internal", ["public interface IScreen", "internal interface IScreen", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Outer.Deep> Deep { get; }", "public enum Level", "public class Outer { protected internal sealed record Deep(int X); }\n\npublic enum Level"], ["OAHU024 Deep"] },
        { "a stored property", ["public bool Big => Count > 10;", "public bool Big { get; } = true;"], ["OAHU025 Big"] },
        { "a property that stores through the field keyword", ["public bool Big => Count > 10;", "public bool Big { get => field; } = true;"], ["OAHU025 Big"] },
        { "a property whose getter keeps a value in its field", ["public bool Big => Count > 10;", "public bool Big => field = Count > 10;"], ["OAHU025 Big"] },
        { "a field", ["public bool Big => Count > 10;", "public int Extra = 1;"], ["OAHU025 Extra"] },
        { "a field with a parameter's name", ["public bool Big => Count > 10;", "public string Id = Id;"], ["OAHU025 Id"] },
        { "a redeclared positional property", ["public bool Big => Count > 10;", "public string Id { get; init; } = Id;"], ["OAHU025 Id"] },
        { "a case that hides its union's property", ["public override double Area => Side * Side;", "public override double Area => Side * Side;\n        public new string Label => \"x\";"], ["OAHU025 Label"] },
        { "a copy constructor of its own", ["public bool Big => Count > 10;", "private Order(Order other) { Id = other.Id; Count = other.Count; }"], ["OAHU026 Order"] },
        { "a record that derives from a record", ["public sealed record Order(string Id, int Count)", "public record Base(string Id);\n\npublic sealed record Order(string Id, int Count) : Base(Id)"], ["OAHU027 Order"] },
        { "a union that derives from a record", ["public abstract record Shape(string Label)", "public abstract record Thing;\n\npublic abstract record Shape(string Label) : Thing"], ["OAHU027 Shape"] },
        { "a case that lacks its union's parameter", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(double Radius) : Shape(\"circle\")"], ["OAHU027 Circle", "OAHU027 Circle"] },
        { "a case that passes a changed value", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius) : Shape(Label + \"!\")"], ["OAHU027 Circle"] },
        { "a case that passes a value with !", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, double Radius) : Shape(Label!)"], ["OAHU027 Circle"] },
        { "a case that passes another parameter", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, string Other, double Radius) : Shape(Other)"], ["OAHU027 Circle"] },
        { "a case that passes a parameter of another type", ["public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string? Label, double Radius) : Shape(Label ?? \"\")"], ["OAHU027 Circle", "OAHU027 Circle"] },
        { "a record with no parameter list, which keeps the rules", ["public enum Level", "public sealed record Marker;\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], [] },
        { "a case parameter named like a property it inherits", ["public abstract double Area { get; }", "public abstract double Area { get; }\n    public string Kind => \"shape\";", "public sealed record Circle(string Label, double Radius) : Shape(Label)", "public sealed record Circle(string Label, string Kind, double Radius) : Shape(Label)"], ["OAHU027 Kind"] },
        { "a record with no parameter list and no constructor without parameters", ["public enum Level", "public sealed record Marker\n{\n    public Marker(int x) { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Marker"] },
        { "a record with no parameter list and a private constructor without parameters", ["public enum Level", "public sealed record Marker\n{\n    private Marker() { }\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Marker> Marker { get; }"], ["OAHU028 Marker"] },
        { "a Deconstruct of the primary constructor's parameters", ["public bool Big => Count > 10;", "public void Deconstruct(out string Id, out int Count) { Id = this.Id; Count = this.Count; }"], ["OAHU028 Deconstruct"] },
        { "a Deconstruct of another constructor's parameters", ["public bool Big => Count > 10;", "public Order(int Count) : this(\"x\", Count) { }\n    public void Deconstruct(out int Count) { Count = this.Count; }"], ["OAHU028 Deconstruct"] },
        { "a union's Deconstruct of a case's constructor's parameters", ["public abstract double Area { get; }", "public abstract double Area { get; }\n    public void Deconstruct(out string Label, out double Radius) { Label = this.Label; Radius = 0; }"], ["OAHU028 Deconstruct"] },
        { "a required member", ["public bool Big => Count > 10;", "public required int Extra { get => 1; init { } }"], ["OAHU029 Extra"] },
        { "a union with no case", ["IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Empty> Empty { get; }", "public enum Level", "public abstract record Empty;\n\npublic enum Level"], ["OAHU030 Empty"] },
        { "a case that is protected", ["public sealed record Square(", "protected sealed record Square("], ["OAHU024 Square"] },
        { "a case that is not sealed", ["public sealed record Square(", "public record Square("], ["OAHU030 Square"] },
        { "a record nested deeper that derives from the union", ["public override double Area => Math.PI * Radius * Radius;", "public override double Area => Math.PI * Radius * Radius;\n\n        public sealed record Deep(string Label) : Shape(Label) { public override double Area => 0; }"], ["OAHU030 Deep"] },
        { "a case in another declaration of the union", ["public abstract record Shape(string Label)", "public abstract partial record Shape\n{\n    public sealed record Triangle(string Label) : Shape(Label) { public override double Area => 0; }\n}\n\npublic abstract partial record Shape(string Label)"], ["OAHU031 Triangle"] },
        { "a case in another declaration of a union with no parameter list", ["public enum Level", "public abstract partial record Mode\n{\n    public sealed record Auto : Mode;\n}\n\npublic abstract partial record Mode\n{\n    public sealed record On : Mode;\n    public sealed record Off : Mode;\n}\n\npublic enum Level", "IOahuState<Level> Level { get; }", "IOahuState<Level> Level { get; }\n    IOahuState<Mode> Mode { get; }"], ["OAHU031 Auto"] },
        { "a case declared in two parts", ["public sealed record Square(string Label, double Side) : Shape(Label)", "public sealed partial record Square { public double Twice => Side * 2; }\n\n    public sealed partial record Square(string Label, double Side) : Shape(Label)"], ["OAHU031 Square"] },
        { "an enum with no member", ["public enum Level\n{\n    Low,\n    High,\n}", "public enum Level\n{\n}"], ["OAHU032 Level"] },
        { "an enum with [Flags]", ["public enum Level", "[Flags]\npublic enum Level"], ["OAHU032 Level"] },
        { "two enum members with one number", ["    Low,\n    High,", "    Low = 1,\n    High = 1,"], ["OAHU032 High"] },
        { "two enum members with equal names", ["    Low,\n    High,", "    Low,\n    LOW,"], ["OAHU032 LOW"] },
        { "two fields with names that differ in case", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, int Count, int count)"], ["OAHU033 count"] },
        { "two fields with names that differ in underscores", ["public sealed record Order(string Id, int Count)", "public sealed record Order(string Id, int Count, string I_d)"], ["OAHU033 I_d"] },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Each_rule_a_value_type_breaks_is_one_diagnostic_on_what_breaks_it(string what, string[] edits, string[] expected)
    {
        var source = Valid;
        for (var i = 0; i < edits.Length; i += 2)
        {
            Assert.True(source.Contains(edits[i], StringComparison.Ordinal), $"{what}: '{edits[i]}' is not in the contract.");
            source = source.Replace(edits[i], edits[i + 1], StringComparison.Ordinal);
        }

        var diagnostics = await Diagnostics(source);

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_record_that_two_contracts_use_is_reported_once()
    {
        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IFirst
            {
                IOahuState<Stored> Stored { get; }
            }

            [OahuContract]
            public interface ISecond
            {
                IOahuState<Stored> Stored { get; }
            }

            public sealed record Stored(int Count)
            {
                public int Twice { get; } = 2;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU025", diagnostic.Id);
    }

    [Fact]
    public async Task A_record_of_a_referenced_assembly_that_breaks_a_rule_is_reported_on_the_contract()
    {
        var values = CSharpCompilation.Create(
            "Values",
            [CSharpSyntaxTree.ParseText("""
                namespace Referenced;

                public sealed record Stored(int Count)
                {
                    public int Twice { get; } = 2;
                }
                """, Parse, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        Assert.True(values.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);

        var diagnostics = await Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Stored> Stored { get; }
            }
            """, MetadataReference.CreateFromImage(stream.ToArray()));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("OAHU025", diagnostic.Id);
        Assert.Equal(
            "IScreen",
            diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
    }

    // The analyzer's diagnostics on a source that compiles, with nullable annotations enabled.
    internal static async Task<ImmutableArray<Diagnostic>> Diagnostics(string source, params MetadataReference[] more)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, Parse, cancellationToken: TestContext.Current.CancellationToken)],
            [.. References, .. more],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        return await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }
}
