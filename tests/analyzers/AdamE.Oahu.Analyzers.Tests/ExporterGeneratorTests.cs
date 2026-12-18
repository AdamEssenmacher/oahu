using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The exporter generator: the text it writes for a contract, that the text compiles in every kind of project, when it
/// writes nothing, and that it does no more work than an edit calls for.
/// </summary>
public sealed class ExporterGeneratorTests
{
    internal const string Usings = "using System;\nusing System.Threading;\nusing System.Threading.Tasks;\nusing AdamE.Oahu;\n";

    private static readonly string BuiltInValuesDirectory = Path.Combine(AppContext.BaseDirectory, "GeneratorBuiltInValues");

    private static readonly string ExampleDirectory = Path.Combine(AppContext.BaseDirectory, "GeneratorExample");

    private static string BuiltInValuesSource => File.ReadAllText(Path.Combine(BuiltInValuesDirectory, "Contract.cs"));

    // ---- The text.

    [Fact]
    public void A_contract_of_built_in_values_gets_the_exporter_written_out_beside_it()
    {
        var run = Generated.Run(BuiltInValuesSource);

        var file = Assert.Single(run.Files);
        Assert.Equal("ClockViewModelExporter.g.cs", file.HintName);
        Assert.Equal(
            File.ReadAllText(Path.Combine(BuiltInValuesDirectory, "ClockViewModelExporter.g.cs")),
            WithoutVersion(file.Text));
    }

    // The example has a union, a record, an enum, a list, nullable values and a keyed list: every kind of codec.
    [Fact]
    public void The_example_contract_gets_the_exporter_written_out_beside_it()
    {
        var run = Generated.Run(File.ReadAllText(Path.Combine(ExampleDirectory, "Contract.cs")));

        var file = Assert.Single(run.Files);
        Assert.Equal("DownloadViewModelExporter.g.cs", file.HintName);
        Assert.Equal(
            File.ReadAllText(Path.Combine(ExampleDirectory, "DownloadViewModelExporter.g.cs")),
            WithoutVersion(file.Text));
        AssertCompilesClean(run);
    }

    // A day and a time of day are written and read by the wire format's own methods, as a value, nullable, in a list
    // and as a field, and the exporter compiles.
    [Fact]
    public void A_contract_of_days_and_times_of_day_gets_an_exporter_that_writes_and_reads_them()
    {
        var run = Generated.Run(ContractModelTests.DaysAndTimesSource);

        var file = Assert.Single(run.Files);
        Assert.Contains("Forward<global::System.DateOnly>(stream, _viewModel.Today,", file.Text, StringComparison.Ordinal);
        Assert.Contains("writer.WriteDay(", file.Text, StringComparison.Ordinal);
        Assert.Contains("reader.ReadDay()", file.Text, StringComparison.Ordinal);
        Assert.Contains("writer.WriteTime(", file.Text, StringComparison.Ordinal);
        Assert.Contains("reader.ReadTime()", file.Text, StringComparison.Ordinal);
        Assert.Contains("default(global::System.DateOnly?)", file.Text, StringComparison.Ordinal);
        Assert.Contains("global::AdamE.Oahu.OahuList<global::System.TimeOnly?>", file.Text, StringComparison.Ordinal);
        AssertCompilesClean(run);
    }

    // Bytes are written and read by the wire format's own methods, as a value, nullable, in a list and as a field, and
    // the exporter compiles.
    [Fact]
    public void A_contract_of_bytes_gets_an_exporter_that_writes_and_reads_them()
    {
        var run = Generated.Run(ContractModelTests.BytesSource);

        var file = Assert.Single(run.Files);
        Assert.Contains("Forward<global::AdamE.Oahu.OahuBytes>(stream, _viewModel.Photo,", file.Text, StringComparison.Ordinal);
        Assert.Contains("writer.WriteBytes(", file.Text, StringComparison.Ordinal);
        Assert.Contains("reader.ReadBytes()", file.Text, StringComparison.Ordinal);
        Assert.Contains("default(global::AdamE.Oahu.OahuBytes?)", file.Text, StringComparison.Ordinal);
        Assert.Contains("global::AdamE.Oahu.OahuList<global::AdamE.Oahu.OahuBytes>", file.Text, StringComparison.Ordinal);
        AssertCompilesClean(run);
    }

    // A state is only written, a member's argument only read, and an editable both.
    [Theory]
    [InlineData("IOahuState<T0> Value { get; }", true, false)]
    [InlineData("void Take(T0 value);", false, true)]
    [InlineData("IOahuEditable<T0> Value { get; }", true, true)]
    public void The_exporter_writes_codecs_for_a_deep_chain_on_a_small_stack(string use, bool writes, bool reads)
    {
        const int length = 1_500;
        var source = new System.Text.StringBuilder(Usings +
            $"[OahuContract] public interface IDeep {{ {use} }}\n");
        for (var i = 0; i < length; i++)
            source.Append(CultureInfo.InvariantCulture, $"public sealed record T{i}(T{i + 1}? Next);\n");
        source.Append(CultureInfo.InvariantCulture, $"public sealed record T{length}(int End);");
        var compilation = GeneratorCompilations.Compile(source.ToString());
        var (model, problems) = ContractModelBuilder.Build(compilation.GetTypeByMetadataName("IDeep")!,
            ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.Empty(problems);

        var text = ContractModelTests.OnASmallStack(() => ExporterEmitter.Emit(model!));

        Assert.Equal(writes, text.Contains("public static void WriteT0(", StringComparison.Ordinal));
        Assert.Equal(writes, text.Contains("public static void WriteT1500(", StringComparison.Ordinal));
        Assert.Equal(reads, text.Contains(" ReadT0(ref ", StringComparison.Ordinal));
        Assert.Equal(reads, text.Contains(" ReadT1500(ref ", StringComparison.Ordinal));
    }

    [Fact]
    public void The_exporter_passes_its_contracts_native_name_and_hash_to_the_base()
    {
        var compilation = GeneratorCompilations.Compile(BuiltInValuesSource);
        var (model, _) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("App.Screens.IClockViewModel")!,
            ContractValues.Create(compilation)!,
            TestContext.Current.CancellationToken);

        var text = Assert.Single(Generated.Run(compilation).Files).Text;

        Assert.Contains($": base(\"{model!.NativeName}\", 0x{ContractSignature.HashText(model.Hash)}UL)", text);
    }

    [Theory]
    [InlineData("namespace A.B { [OahuContract] public interface IScreen { void Go(); } }", "namespace A.B\n{\n", "    public sealed class ScreenExporter :", "global::A.B.IScreen")]
    [InlineData("namespace A.B { [OahuContract] internal interface IScreen { void Go(); } }", "namespace A.B\n{\n", "    internal sealed class ScreenExporter :", "global::A.B.IScreen")]
    [InlineData("namespace A { public static class Outer { [OahuContract] public interface IScreen { void Go(); } } }", "namespace A\n{\n", "    public sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace A { internal static class Outer { [OahuContract] public interface IScreen { void Go(); } } }", "namespace A\n{\n", "    internal sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace A { public static class Outer { [OahuContract] internal interface IScreen { void Go(); } } }", "namespace A\n{\n", "    internal sealed class ScreenExporter :", "global::A.Outer.IScreen")]
    [InlineData("namespace @namespace.Deep.@class { [OahuContract] public interface IScreen { void Go(); } }", "namespace @namespace.Deep.@class\n{\n", "    public sealed class ScreenExporter :", "global::@namespace.Deep.@class.IScreen")]
    [InlineData("[OahuContract] public interface IScreen { void Go(); }", "[assembly: global::ScreenExporter.RegistrationAttribute(Signature = global::ScreenExporter.OahuSignature)]\n\n/// <summary>", "\npublic sealed class ScreenExporter :", "global::IScreen")]
    [InlineData("public static class Outer { [OahuContract] public interface IScreen { void Go(); } }", "[assembly: global::ScreenExporter.RegistrationAttribute(Signature = global::ScreenExporter.OahuSignature)]\n\n/// <summary>", "\npublic sealed class ScreenExporter :", "global::Outer.IScreen")]
    public void The_exporter_is_at_the_top_of_its_contracts_namespace_and_as_visible_as_its_contract(
        string source, string opening, string declaration, string contract)
    {
        var run = Generated.Run("#nullable enable\n" + Usings + source);

        var file = Assert.Single(run.Files);
        Assert.Equal("ScreenExporter.g.cs", file.HintName);
        Assert.Contains(opening, file.Text);
        Assert.Contains(declaration, file.Text);
        Assert.Contains($"private readonly {contract} _viewModel;", file.Text);
        Assert.Contains($"ScreenExporter({contract} viewModel)", file.Text);
        AssertCompilesClean(run);
    }

    // ---- The text compiles, with no warning in it, whatever the project.

    internal const string EveryShape = """
        #nullable enable
        namespace App.Screens
        {
            [global::AdamE.Oahu.OahuContract]
            public interface IEveryShape
            {
                global::AdamE.Oahu.IOahuState<int> Count { get; }
                global::AdamE.Oahu.IOahuEditable<string> Title { get; }
                global::AdamE.Oahu.IOahuEvents<global::AdamE.Oahu.OahuUnit> Refreshed { get; }
                global::AdamE.Oahu.IOahuState<bool> Running { get; }
                global::AdamE.Oahu.IOahuState<long> Ticks { get; }
                global::AdamE.Oahu.IOahuState<double> Fraction { get; }
                global::AdamE.Oahu.IOahuState<global::System.DateTimeOffset> Started { get; }
                global::AdamE.Oahu.IOahuEditable<global::System.TimeSpan> Interval { get; }
                global::AdamE.Oahu.IOahuState<global::AdamE.Oahu.OahuColor> Tint { get; }
                global::AdamE.Oahu.IOahuState<int> @lock { get; }
                global::AdamE.Oahu.IOahuEditable<string> @string { get; }

                void Reset();
                void Add(int amount);
                void @event(int @class);
                global::System.Threading.Tasks.Task Refresh();
                global::System.Threading.Tasks.Task Load(string name);
                global::System.Threading.Tasks.Task Sync(global::System.Threading.CancellationToken cancellation);
                global::System.Threading.Tasks.Task Find(string text, global::System.Threading.CancellationToken cancellation);
                internal void Hidden();
            }
        }
        """;

    // Records, unions, enums, lists, nullable values and keyed lists, in every place a contract can have one, with
    // names that are keywords and a record named as the class that holds the codecs is. It is C# 9 throughout.
    internal const string ValueShapes = """
        #nullable enable
        namespace App.Screens
        {
            [global::AdamE.Oahu.OahuContract]
            public interface IValueShapes
            {
                global::AdamE.Oahu.IOahuState<Status> Status { get; }
                global::AdamE.Oahu.IOahuState<Status?> MaybeStatus { get; }
                global::AdamE.Oahu.IOahuEditable<Place> Place { get; }
                global::AdamE.Oahu.IOahuEditable<global::AdamE.Oahu.OahuList<Kind?>?> Kinds { get; }
                global::AdamE.Oahu.IOahuEvents<global::AdamE.Oahu.OahuList<global::AdamE.Oahu.OahuList<string?>>> Lines { get; }
                global::AdamE.Oahu.IOahuKeyedList<Row> Rows { get; }
                global::AdamE.Oahu.IOahuKeyedList<Entry> Entries { get; }
                global::AdamE.Oahu.IOahuState<Kind> Kind { get; }
                global::AdamE.Oahu.IOahuState<Empty> Nothing { get; }

                void Save(Place place);
                void Pick(Kind? kind);
                global::System.Threading.Tasks.Task Send(global::AdamE.Oahu.OahuList<Tree> trees, global::System.Threading.CancellationToken cancellation);
                void Mark(Codec codec);
            }

            public abstract record Status
            {
                public sealed record Waiting : Status;
                public sealed record Running(double Fraction, Place? Place) : Status;
                public sealed record Failed(string Reason, Kind Kind, global::AdamE.Oahu.OahuList<Tree> Trees) : Status;
            }

            public enum Kind { A, @default, C = 9 }

            public sealed record Place(
                string Folder, bool @class, Kind? Kind, string? Note, global::AdamE.Oahu.OahuColor? Tint, global::System.DateTimeOffset? At);

            public sealed record Tree(string Name, global::AdamE.Oahu.OahuList<Tree> Children, Tree? Parent);

            public sealed record Row(string Key, string Name, Kind Kind, global::AdamE.Oahu.OahuList<string> Tags) : global::AdamE.Oahu.IOahuKeyed;

            public abstract record Entry(string Key) : global::AdamE.Oahu.IOahuKeyed
            {
                public sealed record Header(string Key, string Title) : Entry(Key);
                public sealed record Line(string Key, Place Place) : Entry(Key);
            }

            public sealed record Codec(int Value);

            public sealed record Empty();
        }
        """;

    // Record structs, which C# has from version 10: as a value, a nullable value, a list's item and a row.
    internal const string StructShapes = """
        #nullable enable
        namespace App.Screens
        {
            [global::AdamE.Oahu.OahuContract]
            public interface IStructShapes
            {
                global::AdamE.Oahu.IOahuState<Point> Origin { get; }
                global::AdamE.Oahu.IOahuState<Point?> Maybe { get; }
                global::AdamE.Oahu.IOahuEditable<Size?> Size { get; }
                global::AdamE.Oahu.IOahuKeyedList<Cell> Cells { get; }

                void Move(Point to);
                void Fit(global::AdamE.Oahu.OahuList<Size?> sizes);
            }

            public readonly record struct Point(double X, double Y);

            public readonly record struct Size(int Width, Point? Corner);

            public readonly record struct Cell(string Key, Point At) : global::AdamE.Oahu.IOahuKeyed;
        }
        """;

    [Theory]
    [InlineData("ReadPoint", false)]
    [InlineData("ReadSize", true)]
    public void Only_a_struct_reader_that_descends_requires_its_own_frame(string name, bool needsFrame)
    {
        var run = Generated.Run(StructShapes);
        var codec = run.Output.GetTypeByMetadataName("App.Screens.StructShapesExporter+Codec")!;
        var destinationReader = Assert.Single(codec.GetMembers(name).OfType<IMethodSymbol>(),
            method => method.Parameters.Length == 2 && method.Parameters[1].RefKind == RefKind.Out);

        Assert.Equal(needsFrame, destinationReader.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining));
    }

    // Records and cases whose readers keep their fields aside: those of a type that cannot contain itself, and those
    // of one that can, directly, through another record, a nullable field, a list, its own case or another union's,
    // as a record struct, as a keyed list's row, and with more than eight fields. A case of a union that contains
    // itself through another case cannot reach the union itself.
    internal const string KeptFields = """
        #nullable enable
        namespace App.Screens
        {
            [global::AdamE.Oahu.OahuContract]
            public interface IKeptFields
            {
                global::AdamE.Oahu.IOahuKeyedList<Line> Lines { get; }

                void TakeRows(global::AdamE.Oahu.OahuList<Row> rows);
                void TakeStructRows(global::AdamE.Oahu.OahuList<StructRow> rows);
                void TakeLeaf(Leaf leaf);
                void TakeNine(Nine nine);
                void TakeNode(Node node);
                void TakeOuter(Outer outer);
                void TakeMaybe(MaybeA maybe);
                void TakeShape(Shape shape);
                void TakeHolder(Holder holder);
                void TakeBranch(Branch branch);
                void TakeWideNine(WideNine nine);
                void TakeLine(Line line);
                void TakeShared(global::Shared.SharedNode node);
                void TakeSharedRows(global::AdamE.Oahu.OahuList<global::Shared.SharedRow> rows);
            }

            public readonly record struct Point(int X, int Y);

            public sealed record Row(string Key, Point At, Point? Was);

            public readonly record struct StructRow(string Key, Point At, global::AdamE.Oahu.OahuList<int> Tags);

            public abstract record Leaf
            {
                public sealed record Dot(Point? At) : Leaf;
            }

            public sealed record Nine(
                string A, int B, long C, double D, string? E, int? F, global::AdamE.Oahu.OahuList<int> G, int H, string I);

            public sealed record Node(Point At, global::AdamE.Oahu.OahuList<Node> Kids);

            public sealed record Outer(Point At, Inner In);

            public sealed record Inner(global::AdamE.Oahu.OahuList<Outer> Back);

            public sealed record MaybeA(Point At, MaybeB? B);

            public sealed record MaybeB(MaybeA? A);

            public abstract record Shape
            {
                public sealed record Group(Point At, global::AdamE.Oahu.OahuList<Shape> Items) : Shape;
                public sealed record Empty : Shape;
                public sealed record Dot(Point At) : Shape;
            }

            public sealed record Holder(Point At, Tree Tree);

            public abstract record Tree
            {
                public sealed record Fork(Holder Left) : Tree;
                public sealed record Tip : Tree;
            }

            public readonly record struct Branch(Point At, Twig Twig);

            public abstract record Twig
            {
                public sealed record More(global::AdamE.Oahu.OahuList<Branch> Items) : Twig;
                public sealed record None : Twig;
            }

            public sealed record WideNine(
                string A, int B, long C, double D, string? E, int? F, global::AdamE.Oahu.OahuList<WideNine> G, int H, string I);

            public sealed record Line(string Key, Point At, global::AdamE.Oahu.OahuList<Line> Replies) : global::AdamE.Oahu.IOahuKeyed;
        }
        """;

    // Values the contract above takes from another assembly, or from its own.
    internal const string KeptSharedFields = """
        #nullable enable
        namespace Shared
        {
            public readonly record struct SharedPoint(int X, int Y);

            public sealed record SharedNode(SharedPoint At, global::AdamE.Oahu.OahuList<SharedNode> Kids);

            public sealed record SharedRow(string Key, SharedPoint At);
        }
        """;

    // Only a type that can contain itself keeps its fields in a box on the heap while they are read. Any other keeps
    // them in a frame of its own, which is never inlined.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_fields_of_a_type_that_can_contain_itself_are_kept_on_the_heap(bool referenced)
    {
        Generated run;
        if (referenced)
        {
            using var image = new MemoryStream();
            var shared = GeneratorCompilations.Compile(KeptSharedFields).WithAssemblyName("Shared");
            Assert.True(shared.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            run = Generated.Run(
                GeneratorCompilations.Create(KeptFields).AddReferences(MetadataReference.CreateFromImage(image.ToArray())));
        }
        else
        {
            run = Generated.Run(KeptFields, KeptSharedFields);
        }

        run.AssertCompilesClean();
        var codec = run.Output.GetTypeByMetadataName("App.Screens.KeptFieldsExporter+Codec")!;
        (string Method, bool OnTheHeap)[] expected =
        [
            ("Fields_Row", false),
            ("Fields_StructRow", false),
            ("CaseFields_Leaf_0", false),
            ("Fields_Nine", false),
            ("Fields_SharedRow", false),
            ("Fields_Node", true),
            ("Fields_Outer", true),
            ("Fields_MaybeA", true),
            ("CaseFields_Shape_0", true),
            ("CaseFields_Shape_2", false),
            ("Fields_Holder", true),
            ("Fields_Branch", true),
            ("Fields_WideNine", true),
            ("Fields_Line", true),
            ("Fields_SharedNode", true),
        ];
        Assert.Equal(
            expected.Select(method => method.Method).Order(StringComparer.Ordinal),
            codec.GetMembers().OfType<IMethodSymbol>().Select(method => method.Name)
                .Where(name => name.StartsWith("Fields_", StringComparison.Ordinal) || name.StartsWith("CaseFields_", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal));
        foreach (var (name, onTheHeap) in expected)
        {
            var method = Assert.Single(codec.GetMembers(name).OfType<IMethodSymbol>());
            var text = method.DeclaringSyntaxReferences.Single().GetSyntax(TestContext.Current.CancellationToken).ToString();
            Assert.True(
                onTheHeap == text.Contains("new global::System.Runtime.CompilerServices.StrongBox<", StringComparison.Ordinal),
                $"{name} keeps its fields {(onTheHeap ? "on the stack" : "on the heap")}.");
            Assert.True(
                onTheHeap != method.MethodImplementationFlags.HasFlag(MethodImplAttributes.NoInlining),
                $"{name} {(onTheHeap ? "is" : "is not")} kept out of its caller's frame.");
        }
    }

    // The call that builds a referenced record with another constructor is bound in a reader of its own, which
    // declares only the record's direct field codecs. Where it keeps the record's fields is decided from the whole
    // contract, as in the exporter, including types nested deeper than its fields.
    [Fact]
    public void A_referenced_record_whose_call_is_bound_on_its_own_keeps_its_exporter()
    {
        const string shared = """
            #nullable enable
            namespace Shared
            {
                public readonly record struct Spot(int X, int Y);

                public sealed record Entry(Spot At, Bundle In)
                {
                    public Entry(int x) : this(new Spot(x, x), new Bundle(default)) { }
                }

                public sealed record Bundle(global::AdamE.Oahu.OahuList<Item> Items);

                public sealed record Item(int X);
            }
            """;
        const string contract = """
            #nullable enable
            namespace App.Screens
            {
                [global::AdamE.Oahu.OahuContract]
                public interface IEntries
                {
                    void Take(global::Shared.Entry entry);
                }
            }
            """;
        using var image = new MemoryStream();
        Assert.True(GeneratorCompilations.Compile(shared).WithAssemblyName("Shared")
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var run = Generated.Run(
            GeneratorCompilations.Create(contract).AddReferences(MetadataReference.CreateFromImage(image.ToArray())));

        Assert.Equal(["EntriesExporter.g.cs"], run.Files.Select(file => file.HintName));
        run.AssertCompilesClean();
    }

    // The components of the contract's graph are found only for a reader that keeps fields aside, and once for all of
    // them: an exporter that only sends its records reads none, and one that takes them finds the components once.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void The_types_that_reach_themselves_are_found_once_and_only_for_a_reader(bool takes, int finds)
    {
        var source = $$"""
            #nullable enable
            namespace App.Screens
            {
                [global::AdamE.Oahu.OahuContract]
                public interface IChain
                {
                    global::AdamE.Oahu.IOahuState<First> Head { get; }
                    {{(takes ? "void Take(First first);" : "")}}
                }

                public readonly record struct Spot(int X, int Y);

                public sealed record First(Spot At, Second? Next);

                public sealed record Second(Spot At, First? Back);
            }
            """;
        var compilation = GeneratorCompilations.Compile(source);
        var contract = compilation.GetTypeByMetadataName("App.Screens.IChain")!;
        var (model, problems) = ContractModelBuilder.Build(
            contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Select(problem => problem.Message)));

        var found = 0;
        var text = ExporterEmitter.Emit(model!, types =>
        {
            found++;
            return CodecUsage.Components(types);
        });

        Assert.Equal(finds, found);
        Assert.Equal(takes, text.Contains("Fields_First", StringComparison.Ordinal));
        Assert.Equal(ExporterEmitter.Emit(model!), text);
    }

    // The components are found among the types the exporter reads: a long chain of records it only sends is not
    // walked for them, and the text is the one the components of the whole contract give.
    [Fact]
    public void The_types_that_reach_themselves_are_found_among_the_types_read()
    {
        var chain = string.Join(Environment.NewLine, Enumerable.Range(0, 200).Select(i =>
            $"public sealed record Link{i}(Spot At, {(i < 199 ? $"Link{i + 1}?" : "int")} Next);"));
        var source = $$"""
            #nullable enable
            namespace App.Screens
            {
                [global::AdamE.Oahu.OahuContract]
                public interface IChain
                {
                    global::AdamE.Oahu.IOahuState<Link0> Head { get; }
                    void Take(Pair pair);
                }

                public readonly record struct Spot(int X, int Y);

                public sealed record Pair(Spot At, Pair? Next);

                {{chain}}
            }
            """;
        var compilation = GeneratorCompilations.Compile(source);
        var contract = compilation.GetTypeByMetadataName("App.Screens.IChain")!;
        var (model, problems) = ContractModelBuilder.Build(
            contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Select(problem => problem.Message)));

        var given = new List<string>();
        var text = ExporterEmitter.Emit(model!, types =>
        {
            var list = types.ToList();
            given.AddRange(list.Select(type => type.Name));
            return CodecUsage.Components(list);
        });

        Assert.Equal(["Pair", "Spot"], given.Order(StringComparer.Ordinal));
        Assert.Contains("Fields_Pair", text, StringComparison.Ordinal);
        Assert.Contains("WriteLink199", text, StringComparison.Ordinal);
        Assert.Equal(ExporterEmitter.Emit(model!, _ => CodecUsage.Components(model!.Types)), text);
        Assert.Equal(ExporterEmitter.Emit(model!), text);
    }

    // The components of the contract's graph are found in one pass: one more record in a chain, or in a ring, costs
    // one more lookup of a declaration, however long the chain is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_types_that_reach_themselves_are_found_in_one_pass(bool ring)
    {
        (Dictionary<string, int> Components, int Lookups) Find(int count)
        {
            var spot = new NamedTypeModel(NamedKind.Record, "Spot", ImmutableArray.Create(
                new FieldModel("X", new ValueTypeModel(ValueKind.Int, false))), [], [], false, "global::Spot", true);
            var types = new Dictionary<string, NamedTypeModel>(StringComparer.Ordinal) { ["Spot"] = spot };
            for (var i = 0; i < count; i++)
            {
                var next = i + 1 < count ? $"Link{i + 1}" : ring ? "Link0" : null;
                var fields = ImmutableArray.Create(new FieldModel("At", new ValueTypeModel(ValueKind.Named, false, Name: "Spot")));
                if (next is not null)
                    fields = fields.Add(new FieldModel("Next", new ValueTypeModel(ValueKind.Named, true, Name: next)));
                types[$"Link{i}"] = new NamedTypeModel(NamedKind.Record, $"Link{i}", fields, [], [], false, $"global::Link{i}", false);
            }

            var lookups = 0;
            var components = CodecUsage.Components(types.Values, name =>
            {
                lookups++;
                return types.TryGetValue(name, out var type) ? type : null;
            });
            return (components, lookups);
        }

        var (shorter, shorterLookups) = Find(500);
        var (longer, longerLookups) = Find(1000);

        Assert.Equal(500, longerLookups - shorterLookups);
        Assert.Equal(1001, longer.Count);
        Assert.Equal(ring ? 2 : 1001, longer.Values.Distinct().Count());
        Assert.Equal(ring ? 2 : 501, shorter.Values.Distinct().Count());
        Assert.NotEqual(longer["Spot"], longer["Link0"]);
        Assert.Equal(ring, longer["Link0"] == longer["Link999"]);
    }

    // Types of the app's own with the names generated code would otherwise reach for.
    internal const string NamesOfTheApps = """
        namespace App.Screens
        {
            public static class System { }
            public static class AdamE { }
            public static class Task { }
            public static class String { }
            public static class OahuWriter { }
            public static class OahuReader { }
            public static class OahuExporter { }
            public static class IDisposable { }
            public static class ArgumentNullException { }
            public static class OahuList { }
            public static class OahuColor { }
            public static class DateTimeOffset { }
            public static class UnreachableException { }
            public static class Diagnostics { }
            public static class Wire { }
        }
        """;

    [Theory]
    [InlineData(LanguageVersion.CSharp9, true, false)]
    [InlineData(LanguageVersion.CSharp10, true, true)]
    [InlineData(LanguageVersion.Latest, true, true)]
    [InlineData(LanguageVersion.Latest, false, true)]
    public void The_exporter_compiles_with_no_diagnostic_in_it(LanguageVersion language, bool nullable, bool structs)
    {
        var parse = CSharpParseOptions.Default.WithLanguageVersion(language).WithDocumentationMode(DocumentationMode.Diagnose);
        string[] sources = structs
            ? [EveryShape, ValueShapes, StructShapes, NamesOfTheApps]
            : [EveryShape, ValueShapes, NamesOfTheApps];
        var run = Generated.Run(GeneratorCompilations.Create(sources, parse, nullable));

        Assert.Equal(sources.Length - 1, run.Files.Count);
        AssertCompilesClean(run);
    }

    public static TheoryData<string> ContractModelVectors =>
        [.. Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "ContractModel")).Select(directory => Path.GetFileName(directory)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(ContractModelVectors))]
    public void Each_contract_of_the_models_vectors_gets_an_exporter_that_compiles(string vector)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ContractModel", vector);
        var run = Generated.Run(File.ReadAllText(Path.Combine(directory, "Contract.cs")));

        var file = Assert.Single(run.Files);
        Assert.Contains($", 0x{File.ReadAllText(Path.Combine(directory, "hash.txt")).Trim()}UL)", file.Text);
        AssertCompilesClean(run);
    }

    // Generated code builds a record or a case by position, with an argument of each field's own type, so the
    // constructor the fields are declared by is the one called even beside a second constructor that takes them in
    // another order, in types they convert to, with an optional parameter more or with a params one. A call by name
    // would be ambiguous for the first record here. The project the generator runs in calls each of these through
    // its exporter, and counts the second constructors run.
    [Fact]
    public async Task A_record_or_case_with_a_second_constructor_is_built_by_position_and_nothing_is_reported()
    {
        var run = Generated.Run(Usings + """
            namespace App;

            [OahuContract]
            public interface IScreen
            {
                void Take(Swapped value);
                void TakeWidened(Widened value);
                void TakeShape(Shape value);
                void TakeOptional(Optional value);
                void TakeParams(Params value);
            }

            public sealed record Optional(string Name, int N)
            {
                public Optional(string Name, int N, int More = 1) : this(Name, N + More) { }
            }

            public sealed record Params(string Name, int N)
            {
                public Params(string Name, params int[] N) : this(Name, N.Length) { }
            }

            public sealed record Swapped(string Name, int N)
            {
                public Swapped(int N, string Name) : this(Name, N) { }
            }

            public sealed record Widened(int N, int? M, double X)
            {
                public Widened(long N, long? M, double X) : this((int)N, (int?)M, X) { }
            }

            public abstract record Shape
            {
                public sealed record Named(string Name, int N) : Shape
                {
                    public Named(int N, string Name) : this(Name, N) { }
                }
            }
            """);

        Assert.True(run.Diagnostics.Count == 0, Generated.Lines(run.Diagnostics));
        var reported = await AnalyzerDiagnostics(run.Input);
        Assert.True(reported.IsEmpty, Generated.Lines(reported));
        var text = Assert.Single(run.Files).Text;
        Assert.Contains("new global::App.Swapped(\n", text, StringComparison.Ordinal);
        var tree = Assert.Single(run.GeneratedTrees);
        var arguments = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .SelectMany(creation => creation.ArgumentList!.Arguments);
        Assert.All(arguments, argument => Assert.Null(argument.NameColon));
        AssertCompilesClean(run);
    }

    // A second constructor with a higher [OverloadResolutionPriority] would take the call by position wherever the
    // fields convert to its parameters: the compiler looks at no constructor of a lower priority. Built through it, a
    // record sent with N of 7 would reach the view model with 8. So the contract has no model and no exporter, and the
    // error quotes the rule, for a record and for a case alike.
    [Fact]
    public void A_record_or_case_whose_second_constructor_has_a_higher_priority_gets_no_exporter()
    {
        var run = Generated.Run(Usings + """
            namespace App;

            [OahuContract]
            public interface IScreen
            {
                void Run(Reading value);
                void Take(Shape value);
            }

            public sealed record Reading(int N)
            {
                [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                public Reading(long other) : this(N: checked((int)other + 1)) { }
            }

            public abstract record Shape
            {
                public sealed record Named(string Name, int N) : Shape
                {
                    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
                    public Named(string name, long n) : this(Name: name, N: checked((int)n + 1)) { }
                }
            }
            """);

        Assert.Empty(run.Files);
        var text = Assert.Single(run.Diagnostics).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains(" The contract has 2 problems. ", text, StringComparison.Ordinal);
        Assert.Contains(
            " Problem 1 of 2: OAHU028 on constructor App.Reading.Reading(long) at Source0.cs(17,12): Reading has the " +
            "constructor App.Reading.Reading(long) with [OverloadResolutionPriority(1)], above the constructor that takes its fields.",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            " Problem 2 of 2: OAHU028 on constructor App.Shape.Named.Named(string, long) at Source0.cs(25,16): Named has the " +
            "constructor App.Shape.Named.Named(string, long) with [OverloadResolutionPriority(1)], above the constructor that takes its fields.",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Referenced_constructors_with_unrecognized_priority_signatures_keep_the_default_priority()
    {
        var reference = MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "PriorityModels.dll"));
        var run = Generated.Run(GeneratorCompilations.Create(Usings + """
            namespace App;
            [OahuContract] public interface IShapes { IOahuState<Lib.Shape> Shape { get; } }
            [OahuContract] public interface IBroken { int Count(); }
            """).AddReferences(reference));

        Assert.Equal("ShapesExporter.g.cs", Assert.Single(run.Files).HintName);
        run.AssertCompilesClean();
        var refusal = Assert.Single(run.Diagnostics);
        Assert.Equal("OAHU900", refusal.Id);
        Assert.Contains("OAHU012 on method App.IBroken.Count()", refusal.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("OAHU012", Assert.Single(await AnalyzerDiagnostics(run.Input)).Id);
    }

    // The vectors are a set that one module can hold, because the tests of every generator generate all of them into
    // one. So they compile together: each contract gets its exporter, and neither the analyzer nor the generator
    // reports anything. A vector that repeats the native name of another fails here.
    [Fact]
    public async Task The_models_vectors_compile_together_and_nothing_is_reported()
    {
        var folders = Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "ContractModel")).Order(StringComparer.Ordinal).ToArray();

        var run = Generated.Run([.. folders.Select(folder => File.ReadAllText(Path.Combine(folder, "Contract.cs")))]);

        Assert.True(run.Diagnostics.Count == 0, Generated.Lines(run.Diagnostics));
        var reported = await AnalyzerDiagnostics(run.Input);
        Assert.True(reported.IsEmpty, Generated.Lines(reported));
        Assert.Equal(folders.Length, run.Files.Count);
        AssertCompilesClean(run);
    }

    // The codecs are in a class of their own, so a type's name cannot make a member of the exporter that is already
    // there. Flat in the exporter, WriteFooExporter would be both the class and the method that writes FooExporter.
    [Theory]
    [InlineData("[OahuContract] public interface IWriteFoo { IOahuState<FooExporter> Foo { get; } }\npublic sealed record FooExporter(int Value);")]
    [InlineData("[OahuContract] public interface IReadFoo { void Take(FooExporter foo); }\npublic sealed record FooExporter(int Value);")]
    [InlineData("[OahuContract] public interface ICodecUser { IOahuEditable<Codec> Codec { get; } }\npublic sealed record Codec(int Value);")]
    [InlineData("[OahuContract] public interface IScreen { IOahuEditable<OpenStream> Stream { get; } void CallMember(Member member); }\npublic enum OpenStream { Forward, Call }\npublic sealed record Member(int ViewModel);")]
    public void A_type_named_as_something_of_the_exporter_still_compiles(string source)
    {
        var run = Generated.Run(Usings + "namespace A;\n" + source);

        Assert.Single(run.Files);
        AssertCompilesClean(run);
    }

    // Records, unions and enums of another assembly, public ones and ones the contract's assembly is let see. The cases
    // and the enum's members are not in the order of their names or numbers, so an order read wrongly would show.
    private const string SharedValues = """
        #nullable enable
        using AdamE.Oahu;

        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Contracts")]

        namespace Shared
        {
            public abstract record Status
            {
                public sealed record Waiting : Status;
                public sealed record Failed(string Reason, Kind Kind) : Status;
                public sealed record Active(double Fraction, Place? Place) : Status;
            }

            public enum Kind { Second = 2, First = 1, Third = 3 }

            public sealed record Place(string Folder, Kind? Kind, string? Note, OahuList<Place> Inside);

            public readonly record struct Point(double X, double Y);

            public sealed record Row(string Key, Point At, Point? Was) : IOahuKeyed;

            internal sealed record Hidden(string Name, Level Level, OahuList<Hidden?> More);

            internal enum Level { Low, High }
        }
        """;

    private const string UsesSharedValues = """
        #nullable enable
        using AdamE.Oahu;
        using Shared;

        namespace App.Screens
        {
            [OahuContract]
            public interface IShared
            {
                IOahuState<Status> Status { get; }
                IOahuEditable<Place> Place { get; }
                IOahuKeyedList<Row> Rows { get; }
                IOahuEvents<OahuList<Point?>> Points { get; }

                void Pick(Kind kind);
                void Save(Place? place);
            }

            [OahuContract]
            internal interface IHiddenValues
            {
                IOahuEditable<Hidden> Hidden { get; }

                void Set(Level level);
            }
        }
        """;

    // The generator reads a value's declaration from a referenced assembly as it reads it from source: from another
    // project of the solution, which the compiler gives as source, and from a compiled assembly.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Values_of_a_referenced_assembly_get_the_same_codecs(bool compiled)
    {
        var inOne = Generated.Run(UsesSharedValues, SharedValues);
        inOne.AssertCompilesClean();

        var shared = GeneratorCompilations.Compile(SharedValues).WithAssemblyName("Shared");
        MetadataReference reference;
        if (compiled)
        {
            using var image = new MemoryStream();
            Assert.True(shared.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
            reference = MetadataReference.CreateFromImage(image.ToArray());
        }
        else
        {
            reference = shared.ToMetadataReference();
        }

        var run = Generated.Run(GeneratorCompilations.Create(UsesSharedValues).AddReferences(reference));

        Assert.Equal(["HiddenValuesExporter.g.cs", "SharedExporter.g.cs"], run.Files.Select(file => file.HintName).Order());
        foreach (var (hint, text) in run.Files)
            Assert.Equal(inOne.Files.Single(file => file.HintName == hint).Text, text);

        run.AssertCompilesClean();
    }

    // A positional property that another assembly marks obsolete as an error is the compiler's CS0619 in the file when
    // the exporter sends the record, as the contracts page says: it reads the property, and nothing reports it before.
    // That is so for each value whose fields it reads: a record class, a record struct, a union's case, and a keyed
    // list's row, whose key is a field. A record the exporter only takes is built by its constructor, and the property
    // is not read.
    [Theory]
    [InlineData("public sealed record Label([property: Obsolete(\"Gone\", true)] int Size, string Text);", "IOahuState<Lib.Label> Label { get; }", "Label.Size")]
    [InlineData("public readonly record struct Label([property: Obsolete(\"Gone\", true)] int Size, string Text);", "IOahuState<Lib.Label> Label { get; }", "Label.Size")]
    [InlineData("public abstract record Shape { public sealed record Circle([property: Obsolete(\"Gone\", true)] int Radius) : Shape; }", "IOahuState<Lib.Shape> Shape { get; }", "Shape.Circle.Radius")]
    [InlineData("public sealed record Row([property: Obsolete(\"Gone\", true)] string Key, string Text) : AdamE.Oahu.IOahuKeyed;", "IOahuKeyedList<Lib.Row> Rows { get; }", "Row.Key")]
    [InlineData("public sealed record Label([property: Obsolete(\"Gone\", true)] int Size, string Text);", "void Take(Lib.Label label);", null)]
    public void A_positional_property_of_another_assembly_obsolete_as_an_error_is_CS0619_in_the_file_where_the_record_is_sent(
        string value, string member, string? read)
    {
        using var image = new MemoryStream();
        Assert.True(GeneratorCompilations.Compile("using System;\nnamespace Lib;\n" + value)
            .WithAssemblyName("Lib").Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var run = Generated.Run(GeneratorCompilations.Create(
                Usings + "namespace App;\n[OahuContract] public interface IScreen { " + member + " }")
            .AddReferences(MetadataReference.CreateFromImage(image.ToArray())));

        Assert.Equal(["ScreenExporter.g.cs"], run.Files.Select(file => file.HintName));
        Assert.Empty(run.Diagnostics);
        var errors = run.InGenerated();
        Assert.Equal(read is not null, errors.Count > 0);
        Assert.All(errors, error => Assert.Equal(
            ("CS0619", $"'{read}' is obsolete: 'Gone'"), (error.Id, error.GetMessage(CultureInfo.InvariantCulture))));
    }

    // The text has numbers and names in it, and none is written or compared as the build machine's culture would: one
    // that cases letters its own way, two that write numbers their own way, and one with another calendar.
    [Theory]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    public void The_text_is_the_same_in_every_culture(string culture)
    {
        string[] sources = [EveryShape, ValueShapes, StructShapes, GeneratorExampleTests.ExampleSource];
        var expected = Generated.Run(sources).Files;
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        IReadOnlyList<(string HintName, string Text)> written;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(culture, CultureInfo.CurrentCulture.Name);
            written = Generated.Run(sources).Files;
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
        }

        Assert.Equal(4, written.Count);
        Assert.Equal(expected, written);
    }

    // ---- The codecs.

    [Fact]
    public void A_type_gets_a_writer_when_the_contract_sends_it_and_a_reader_when_the_contract_receives_it()
    {
        var text = Assert.Single(Generated.Run(Usings + """
            namespace A;
            [OahuContract] public interface IScreen
            {
                IOahuState<Sent> Out { get; }
                IOahuEditable<Both> Edit { get; }
                IOahuKeyedList<Row> Rows { get; }
                void Take(OahuList<Received?> values);
            }
            public sealed record Sent(Inner Inner, Shared Shared);
            public sealed record Inner(int Value);
            public sealed record Both(Kind Kind);
            public enum Kind { One, Two }
            public sealed record Row(string Key, Shared Shared) : IOahuKeyed;
            public abstract record Received { public sealed record Case(Deep Deep, Shared Shared) : Received; }
            public sealed record Deep(int Value);
            public sealed record Shared(int Value);
            """).Files).Text;

        string[] written = ["Sent", "Inner", "Both", "Kind", "Row", "Shared"];
        string[] read = ["Both", "Kind", "Received", "Deep", "Shared"];
        foreach (var name in written.Union(read))
        {
            Assert.Equal(written.Contains(name), text.Contains($"public static void Write{name}(", StringComparison.Ordinal));
            Assert.Equal(read.Contains(name), text.Contains($" Read{name}(ref global::AdamE.Oahu.Wire.OahuReader reader)", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_contract_of_built_in_values_has_no_class_of_codecs()
    {
        var text = Assert.Single(Generated.Run(BuiltInValuesSource).Files).Text;

        Assert.DoesNotContain("class Codec", text, StringComparison.Ordinal);
    }

    // The positions are what a refusal names: generated code gives each to OahuWriter.NotNull as it reads the value.
    [Fact]
    public void A_written_value_s_position_names_its_stream_or_its_field_and_the_lists_it_is_an_item_of()
    {
        Assert.Equal("Stream FileName's value", Position.OfStream("FileName").ToString());
        Assert.Equal("PartRow.Name", Position.OfField("PartRow", "Name").ToString());
        Assert.Equal("DownloadStatus.Failed.Reason", Position.OfField("DownloadStatus.Failed", "Reason").ToString());
        Assert.Equal("An item of PartRow.Tags", Position.OfField("PartRow", "Tags").Item().ToString());
        Assert.Equal("An item of an item of Grid.Rows", Position.OfField("Grid", "Rows").Item().Item().ToString());
        Assert.Equal("An item of stream Names's value", Position.OfStream("Names").Item().ToString());
    }

    // The pattern that finds a nullable value present gives the value itself, which is not null.
    [Fact]
    public void A_value_found_present_is_written_with_no_check_that_it_is_not_null()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n" +
            "public sealed record Note(string? Text, Note? Next, OahuList<string?> Lines);\n" +
            "[OahuContract] public interface IScreen { IOahuState<string?> Title { get; } IOahuState<Note?> Note { get; } }");

        var text = Assert.Single(run.Files).Text;
        Assert.DoesNotContain("NotNull", text, StringComparison.Ordinal);
        Assert.Contains("writer.WriteString(present1);", text, StringComparison.Ordinal);
        Assert.Contains("Codec.WriteNote(writer, present1);", text, StringComparison.Ordinal);
        AssertCompilesClean(run);
    }

    // ---- The emitter never fails.

    // The emitter's own defence: it writes a file for any model, whatever the builder promises of the models it gives.
    // Here that is every kind of stream and member over every shape of value, a record and a union that are keyed
    // and ones that are not, and a keyed list of a type that is no row among them. What the builder does give is
    // run through the emitter in EveryModelTests.
    [Fact]
    public void The_emitter_writes_a_file_for_every_kind_of_stream_and_member_over_every_shape_of_value()
    {
        var key = Of(new FieldModel("Key", new ValueTypeModel(ValueKind.String, false, null, null)));
        var row = new NamedTypeModel(NamedKind.Record, "Row", key, Of<CaseModel>(), Of<string>(), true, "global::A.Row", false);
        var record = new NamedTypeModel(NamedKind.Record, "Plain", key, Of<CaseModel>(), Of<string>(), false, "global::A.Plain", false);
        var structure = new NamedTypeModel(NamedKind.Record, "Point", Of<FieldModel>(), Of<CaseModel>(), Of<string>(), false, "global::A.Point", true);
        var union = new NamedTypeModel(
            NamedKind.Union, "Shape", Of<FieldModel>(), Of(new CaseModel("Dot", Of<FieldModel>(), "global::A.Shape.Dot")), Of<string>(), false, "global::A.Shape", false);
        var rows = new NamedTypeModel(
            NamedKind.Union, "Board", Of<FieldModel>(), Of(new CaseModel("Card", key, "global::A.Board.Card")), Of<string>(), true, "global::A.Board", false);
        var @enum = new NamedTypeModel(NamedKind.Enum, "Mode", Of<FieldModel>(), Of<CaseModel>(), Of("On"), false, "global::A.Mode", true);
        var types = new[] { row, record, structure, union, rows, @enum };

        var simple = new List<ValueTypeModel>();
        foreach (var kind in Enum.GetValues<ValueKind>())
        {
            if (kind is ValueKind.List or ValueKind.Named)
                continue;
            simple.Add(new ValueTypeModel(kind, false, null, null));
        }

        simple.AddRange(types.Select(type => new ValueTypeModel(ValueKind.Named, false, null, type.Name)));
        var shapes = new List<ValueTypeModel>();
        foreach (var value in simple)
        {
            var list = new ValueTypeModel(ValueKind.List, false, value, null);
            shapes.AddRange(
            [
                value,
                value with { IsNullable = true },
                list,
                list with { IsNullable = true },
                new ValueTypeModel(ValueKind.List, false, value with { IsNullable = true }, null),
                new ValueTypeModel(ValueKind.List, false, list, null),
            ]);
        }

        var written = 0;
        foreach (var shape in shapes)
        {
            foreach (var kind in Enum.GetValues<StreamKind>())
            {
                var stream = new StreamModel(0, kind, "Thing", shape);
                var members = new List<MemberModel>
                {
                    new(0, MemberKind.Method, "Take", new ParameterModel("value", shape), null, false),
                    new(1, MemberKind.Method, "Find", new ParameterModel("value", shape), null, true),
                    new(2, MemberKind.Method, "Go", null, null, false),
                };
                if (kind == StreamKind.Editable)
                    members.Add(new MemberModel(3, MemberKind.Edit, "Thing", null, 0, false));

                var model = new ContractModel("Screen", Of(stream), Of(members.ToArray()), Of(types), "global::A.IScreen", "A", true);

                var text = ExporterEmitter.Emit(model);

                Assert.Contains("class ScreenExporter", text, StringComparison.Ordinal);
                written++;
            }
        }

        Assert.Equal(shapes.Count * Enum.GetValues<StreamKind>().Length, written);
    }

    [Fact]
    public void A_contract_with_no_stream_and_no_member_gets_an_exporter_that_compiles()
    {
        var run = Generated.Run(Usings + "namespace A;\n[OahuContract] public interface IEmpty { }");

        Assert.Single(run.Files);
        AssertCompilesClean(run);
    }

    [Fact]
    public void Each_contract_gets_its_own_file()
    {
        var run = Generated.Run(
            Usings + "namespace A;\n[OahuContract] public interface IOne { void Go(); }",
            Usings + "namespace B;\n[OahuContract] public interface ITwo { IOahuState<int> Count { get; } }");

        Assert.Equal(["OneExporter.g.cs", "TwoExporter.g.cs"], run.Files.Select(file => file.HintName).Order());
        AssertCompilesClean(run);
    }

    // ---- When nothing is written.

    [Theory]
    [InlineData("a method that returns a value", "[OahuContract] public interface IScreen { int Count(); }")]
    [InlineData("a generic contract", "[OahuContract] public interface IScreen<T> { void Go(); }")]
    [InlineData("a contract that extends an interface", "[OahuContract] public interface IScreen : IDisposable { void Go(); }")]
    [InlineData("a stream of a type that is not a value", "[OahuContract] public interface IScreen { IOahuState<object> Thing { get; } }")]
    public void A_contract_with_a_problem_gets_no_exporter_and_the_generators_one_error(string what, string source)
    {
        _ = what;
        var run = Generated.Run(Usings + "namespace A;\n" + source);

        Assert.Empty(run.Files);
        Assert.Equal(NoExporter.Id, Assert.Single(run.Diagnostics).Id);
    }

    // The generator reads the contract, not what the analyzer said of it. A rule that is turned off takes the analyzer's
    // report away and leaves the problem, so there is still no exporter, and the generator's error still says why.
    [Theory]
    [InlineData("a pragma")]
    [InlineData("the project's options")]
    public async Task Turning_a_rule_off_takes_its_report_away_and_does_not_bring_the_exporter_back(string how)
    {
        const string source = "namespace A;\n[OahuContract] public interface IScreen { IOahuState<object> Thing { get; } }";
        var reported = await AnalyzerDiagnostics(GeneratorCompilations.Create(Usings + source));
        var rules = reported.Select(diagnostic => diagnostic.Id).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(rules);
        Assert.All(reported, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));

        var compilation = how == "a pragma"
            ? GeneratorCompilations.Create($"#pragma warning disable {string.Join(", ", rules)}\n" + Usings + source)
            : GeneratorCompilations.Create(Usings + source);
        if (how != "a pragma")
        {
            compilation = compilation.WithOptions(compilation.Options.WithSpecificDiagnosticOptions(
                rules.ToImmutableDictionary(rule => rule, _ => ReportDiagnostic.Suppress)));
        }

        Assert.Empty(await AnalyzerDiagnostics(compilation));
        var run = Generated.Run(compilation);
        Assert.Empty(run.Files);
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal(NoExporter.Id, error.Id);
        Assert.All(rules, rule => Assert.Contains(rule + " on ", error.GetMessage(CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface IScreen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface Screen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface ISCREEN { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } [OahuContract] public interface IS_creen { void Go(); } }")]
    [InlineData("namespace A { [OahuContract] public interface IScreen { void Go(); } } namespace B { [OahuContract] public interface IScreen { int Broken(); } }")]
    public void Contracts_with_one_native_name_get_no_exporter_any_of_them(string source)
    {
        var run = Generated.Run(Usings + source, Usings + "namespace C;\n[OahuContract] public interface IOther { void Go(); }");

        Assert.Equal("OtherExporter.g.cs", Assert.Single(run.Files).HintName);
        Assert.Equal(2, run.Diagnostics.Count);
        Assert.All(run.Diagnostics, error =>
        {
            Assert.Equal(NoExporter.Id, error.Id);
            Assert.Contains(ContractRules.NativeNames + " on ", error.GetMessage(CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public void An_attribute_of_the_same_name_that_is_not_the_cores_makes_no_contract()
    {
        var run = Generated.Run(
            "namespace Mine { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
            "namespace A { [Mine.OahuContract] public interface IScreen { void Go(); } }");

        Assert.Empty(run.Files);
    }

    // The app declares an attribute with the core's full name. The compiler binds the interface's attribute to the
    // app's, so the interface is no contract to the analyzer, and it is none here.
    [Fact]
    public void An_attribute_with_the_cores_full_name_declared_by_the_app_makes_no_contract()
    {
        var run = Generated.Run(
            "namespace AdamE.Oahu { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
            "namespace A { [AdamE.Oahu.OahuContract] public interface IScreen { void Go(); } }");

        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    [Fact]
    public void A_project_that_does_not_reference_the_core_gets_nothing()
    {
        var run = Generated.Run(GeneratorCompilations.Create(
            [
                "namespace AdamE.Oahu { public sealed class OahuContractAttribute : System.Attribute { } }\n" +
                "namespace A { [AdamE.Oahu.OahuContract] public interface IScreen { void Go(); } }",
            ],
            CSharpParseOptions.Default,
            withCore: false));

        Assert.Empty(run.Files);
        Assert.Empty(run.Diagnostics);
    }

    // ---- Source that does not compile.

    [Theory]
    [MemberData(nameof(SourceWithErrorsTests.Sources), MemberType = typeof(SourceWithErrorsTests))]
    public void Source_that_does_not_compile_is_generated_from_without_failing(string what, string source)
    {
        _ = what;

        // Generated.Run asserts that the generator threw nothing.
        var run = Generated.Run(Usings + source);

        Assert.All(run.Diagnostics, diagnostic => Assert.Equal(NoExporter.Id, diagnostic.Id));
    }

    [Theory]
    [InlineData(
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name",
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name); } }")]
    [InlineData(
        "namespace A { [OahuContract public interface IScreen { void Add(int amount); Task Load(string name); } }",
        "namespace A { [OahuContract] public interface IScreen { void Add(int amount); Task Load(string name); } }")]
    public void A_line_being_typed_gives_the_exporter_the_finished_line_gives(string typed, string finished)
    {
        var whileTyping = Generated.Run(Usings + typed);
        var whenFinished = Generated.Run(Usings + finished);

        Assert.Equal(Assert.Single(whenFinished.Files), Assert.Single(whileTyping.Files));
    }

    // ---- No more work than an edit calls for.

    private const string One = Usings + "namespace A;\n[OahuContract] public interface IOne { void Go(); IOahuState<int> Count { get; } }";

    private const string Two = Usings + "namespace B;\n[OahuContract] public interface ITwo { void Stop(); }";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_same_path_edit_classifies_only_the_replaced_tree(bool marked)
    {
        var sources = Enumerable.Repeat("", 2000).ToArray();
        sources[0] = One;
        var run = Generated.Run(sources);
        var options = new CountingOptions(new ProjectSourceOptions(marked ? run.Input.SyntaxTrees : [], []));
        var first = Generated.Run(run.Input, run.Driver.WithUpdatedAnalyzerConfigOptions(options));
        Assert.Equal(2000, options.TreeLookups);
        options.TreeLookups = 0;

        var original = first.Input.SyntaxTrees[1000];
        var edited = Parse("// edit", original);
        var second = Generated.Run(first.Input.ReplaceSyntaxTree(original, edited), first.Driver);
        Assert.Equal(1, options.TreeLookups);
        Assert.Equal(IncrementalStepRunReason.Cached, Assert.Single(second.Reasons(ExporterGenerator.InputFileHashesStep)));
        Assert.Equal(first.Files, second.Files);
    }

    [Fact]
    public void Changing_the_path_resolver_updates_the_inventory_without_editing_a_tree()
    {
        var marked = Generated.Run(One);
        var root = Path.GetFullPath(".");
        var resolver = new SourceFileResolver([], root);
        var input = marked.Input.WithOptions(marked.Input.Options.WithSourceReferenceResolver(resolver));
        var first = Generated.Run(input, marked.Driver.WithUpdatedAnalyzerConfigOptions(new ProjectSourceOptions([], [])));
        var tree = Assert.Single(input.SyntaxTrees);
        var original = GeneratorInputs.FileId(input, tree);
        Assert.Contains(original, Assert.Single(first.Files).Text, StringComparison.Ordinal);

        var mappedRoot = Path.Combine(root, "mapped");
        var mapped = new SourceFileResolver([], root, [new KeyValuePair<string, string>(root, mappedRoot)]);
        var changed = input.WithOptions(input.Options.WithSourceReferenceResolver(mapped));
        var second = Generated.Run(changed, first.Driver);
        var updated = GeneratorInputs.FileId(changed, tree);
        Assert.NotEqual(original, updated);
        Assert.Contains(updated, Assert.Single(second.Files).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(original, Assert.Single(second.Files).Text, StringComparison.Ordinal);
    }

    private sealed class CountingOptions(AnalyzerConfigOptionsProvider options) : AnalyzerConfigOptionsProvider
    {
        internal int TreeLookups;
        public override AnalyzerConfigOptions GlobalOptions => options.GlobalOptions;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => options.GetOptions(textFile);
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree)
        {
            Interlocked.Increment(ref TreeLookups);
            return options.GetOptions(tree);
        }
    }

    [Fact]
    public void Text_edits_reuse_unmarked_file_hashes_and_renames_change_the_exporter_metadata()
    {
        const string contract = Usings + "namespace A; [OahuContract] public interface IOne { void Take(Row row); }";
        const string row = "namespace A; public sealed record Row(int X);";
        var marked = Generated.Run(contract, row, Two);
        var first = Generated.Run(marked.Input, marked.Driver.WithUpdatedAnalyzerConfigOptions(new ProjectSourceOptions([], [])));
        Assert.Contains(GeneratorInputs.FileId(first.Input.SyntaxTrees[1].FilePath), FilesRead(first));

        var original = first.Input.SyntaxTrees[1];
        var edited = Parse(row + " // edit", original);
        var second = Generated.Run(first.Input.ReplaceSyntaxTree(original, edited), first.Driver);
        Assert.Equal(IncrementalStepRunReason.Cached, Assert.Single(second.Reasons(ExporterGenerator.InputFileHashesStep)));
        Assert.Equal(first.Files, second.Files);

        var renamed = edited.WithFilePath("Moved.cs");
        var third = Generated.Run(second.Input.ReplaceSyntaxTree(edited, renamed), second.Driver);
        var files = FilesRead(third);
        Assert.Contains(GeneratorInputs.FileId("Moved.cs"), files);
        Assert.DoesNotContain(GeneratorInputs.FileId(original.FilePath), files);

        var markedAgain = Generated.Run(third.Input, third.Driver.WithUpdatedAnalyzerConfigOptions(new ProjectSourceOptions([renamed], [])));
        Assert.DoesNotContain(GeneratorInputs.FileId("Moved.cs"), FilesRead(markedAgain));

        static HashSet<string> FilesRead(Generated run) => GeneratorInputs.Parse(GeneratorInputs.Read(run.Output.GetTypeByMetadataName("A.OneExporter")!));
    }

    [Fact]
    public void Large_exporter_snapshots_keep_every_unmarked_path_in_eight_bytes_per_fingerprint()
    {
        var sources = Enumerable.Repeat("// unrelated", 2000).ToArray();
        for (var i = 0; i < 20; i++)
        {
            var parameter = i < 10 ? $"Row{i}" : "int";
            sources[i] = Usings + $"namespace A; public sealed record Row{i}(int X); " +
                $"[OahuContract] public interface ISample{i} {{ void Take({parameter} value); }}";
        }
        sources[20] = Two;
        var marked = Generated.Run(sources);
        var run = Generated.Run(marked.Input, marked.Driver.WithUpdatedAnalyzerConfigOptions(new ProjectSourceOptions([], [])));
        var expected = run.Input.SyntaxTrees.Select(tree => GeneratorInputs.FileId(tree.FilePath)).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < 20; i++)
        {
            var snapshot = GeneratorInputs.Read(run.Output.GetTypeByMetadataName($"A.Sample{i}Exporter")!);
            Assert.Equal(21337, snapshot.Length);
            Assert.True(expected.SetEquals(GeneratorInputs.Parse(snapshot)));
        }
        // A contract with no value records them too: its interface and the types its methods return can rebind.
        var parameterless = run.Output.GetTypeByMetadataName("B.TwoExporter")!;
        Assert.True(expected.SetEquals(GeneratorInputs.Parse(GeneratorInputs.Read(parameterless))));
        Assert.Equal("oahu 4 contract Two\nmember 0 method Stop()", ExporterSignature.Recorded(parameterless, ExporterSignature.Signature));
    }

    [Fact]
    public void An_existing_exporters_hexadecimal_input_snapshot_is_still_readable()
    {
        const string first = "0123456789abcdef";
        const string second = "ffeeddccbbaa0099";
        Assert.True(GeneratorInputs.Parse($"{first} {second}").SetEquals([first, second]));
    }

    [Fact]
    public void An_edit_in_another_file_runs_no_output_again()
    {
        var first = Generated.Run(One, Two, "namespace C; public static class Helper { public static int Value => 1; }");

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[2],
            Parse("namespace C; public static class Helper { public static int Value => 2; public static void More() { } }", first.Input.SyntaxTrees[2]));
        var second = Generated.Run(edited, first.Driver);

        Assert.All(second.Reasons(ExporterGenerator.ContractsStep), reason => Assert.Contains(reason, UnchangedOrCached));
        Assert.All(second.OutputReasons(), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.Equal(first.Files, second.Files);
    }

    [Fact]
    public void A_comment_typed_into_a_contract_reads_it_again_and_runs_no_output_again()
    {
        var first = Generated.Run(One, Two);

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[0],
            Parse(One.Replace("void Go();", "// A way to go.\n    void Go();"), first.Input.SyntaxTrees[0]));
        var second = Generated.Run(edited, first.Driver);

        // Each contract is read again, and each reading is equal to the one before, so nothing after it runs.
        Assert.Equal(
            [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Unchanged],
            second.Reasons(ExporterGenerator.ReadingsStep));
        Assert.All(second.Reasons(ExporterGenerator.ContractsStep), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.All(second.OutputReasons(), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
    }

    [Fact]
    public void A_change_to_one_contract_writes_its_exporter_again_and_no_other()
    {
        var first = Generated.Run(One, Two);

        var edited = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[0], Parse(One.Replace("void Go();", "Task Go();"), first.Input.SyntaxTrees[0]));
        var second = Generated.Run(edited, first.Driver);

        Assert.Equal(
            [IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached],
            second.OutputReasons().Order());
        Assert.Contains("CallTask(argument, _viewModel.Go);", second.Files.Single(file => file.HintName == "OneExporter.g.cs").Text);
        Assert.Equal(
            first.Files.Single(file => file.HintName == "TwoExporter.g.cs"),
            second.Files.Single(file => file.HintName == "TwoExporter.g.cs"));
    }

    // A contract's model holds what it uses of its values, so an edit to a value in another file is a change to each
    // contract that uses it and to no other.
    [Fact]
    public void An_edit_to_a_record_in_another_file_writes_the_exporter_that_uses_it_again_and_no_other()
    {
        const string uses = Usings + "namespace A;\n[OahuContract] public interface IUses { IOahuState<Part> Part { get; } }";
        const string records = "namespace A;\npublic sealed record Part(string Name);\npublic sealed record Spare(int Size);";
        var first = Generated.Run(uses, Two, records);
        Assert.Equal(2, first.Files.Count);

        var used = first.Input.ReplaceSyntaxTree(
            first.Input.SyntaxTrees[2], Parse(records.Replace("Part(string Name)", "Part(string Name, int Count)"), first.Input.SyntaxTrees[2]));
        var second = Generated.Run(used, first.Driver);

        Assert.Equal(
            [IncrementalStepRunReason.Modified, IncrementalStepRunReason.Cached],
            second.OutputReasons().Order());
        Assert.Contains("writer.WriteInt(value.Count);", second.Files.Single(file => file.HintName == "UsesExporter.g.cs").Text);
        Assert.Equal(
            first.Files.Single(file => file.HintName == "TwoExporter.g.cs"),
            second.Files.Single(file => file.HintName == "TwoExporter.g.cs"));

        // A record no contract uses is in no model, so an edit to it writes nothing again.
        var unused = second.Input.ReplaceSyntaxTree(
            second.Input.SyntaxTrees[2],
            Parse(records.Replace("Part(string Name)", "Part(string Name, int Count)").Replace("Spare(int Size)", "Spare(int Size, int Weight)"), second.Input.SyntaxTrees[2]));
        var third = Generated.Run(unused, second.Driver);

        Assert.All(third.OutputReasons(), reason => Assert.Equal(IncrementalStepRunReason.Cached, reason));
        Assert.Equal(second.Files, third.Files);
    }

    [Fact]
    public void A_second_contract_with_one_native_name_takes_both_exporters_away_and_removing_it_brings_them_back()
    {
        var first = Generated.Run(One, Two);
        Assert.Equal(2, first.Files.Count);

        var clash = Parse(Usings + "namespace C;\n[OahuContract] public interface IOne { void Other(); }", first.Input.SyntaxTrees[0]);
        var second = Generated.Run(first.Input.AddSyntaxTrees(clash), first.Driver);
        Assert.Equal("TwoExporter.g.cs", Assert.Single(second.Files).HintName);

        var third = Generated.Run(second.Input.RemoveSyntaxTrees(clash), second.Driver);
        Assert.Equal(first.Files.OrderBy(file => file.HintName), third.Files.OrderBy(file => file.HintName));
    }

    [Fact]
    public void Nothing_a_step_keeps_holds_a_symbol_a_syntax_node_or_a_compilation()
    {
        var run = Generated.Run(BuiltInValuesSource, One, Usings + "namespace D;\n[OahuContract] public interface IBroken { int Bad(); }");
        var steps = run.Driver.GetRunResult().Results.Single().TrackedSteps;

        // The generator's own steps. The driver also tracks the compiler's, which hold the compilation and the syntax
        // by design; the steps between the generator's own pass on only what these three hold.
        string[] own =
        [
            ExporterGenerator.ReadingsStep, ExporterGenerator.ClashingStep, ExporterGenerator.ContractsStep, ExporterGenerator.RefusalsStep,
        ];
        var kept = own.SelectMany(name => steps[name]).SelectMany(step => step.Outputs).Select(output => output.Value);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var value in kept)
            AssertHoldsNothingOfTheCompiler(value, "a step's output", seen);
        Assert.True(seen.OfType<ContractModel>().Count() >= 2, "The walk did not reach the models.");
        Assert.True(seen.OfType<Refused>().Any() && seen.OfType<Refusal>().Any(), "The walk did not reach the contract with no exporter.");
    }

    private static readonly IncrementalStepRunReason[] UnchangedOrCached =
        [IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Cached];

    private static EquatableArray<T> Of<T>(params T[] items)
        where T : IEquatable<T> => ImmutableArray.Create(items);

    private static async Task<ImmutableArray<Diagnostic>> AnalyzerDiagnostics(CSharpCompilation compilation) =>
        await compilation.WithAnalyzers([new ContractAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

    private static SyntaxTree Parse(string source, SyntaxTree like) =>
        CSharpSyntaxTree.ParseText(
            source, (CSharpParseOptions)like.Options, like.FilePath, cancellationToken: TestContext.Current.CancellationToken);

    internal static string WithoutVersion(string text)
    {
        const string before = "GeneratedCodeAttribute(\"AdamE.Oahu\", \"";
        var start = text.IndexOf(before, StringComparison.Ordinal) + before.Length;
        return text[..start] + "VERSION" + text[text.IndexOf('"', start)..];
    }

    private static void AssertCompilesClean(Generated run) => run.AssertCompilesClean();

    private static void AssertHoldsNothingOfTheCompiler(object? value, string path, HashSet<object> seen)
    {
        if (value is null or string || value.GetType().IsPrimitive || value.GetType().IsEnum)
            return;

        Assert.False(
            value is ISymbol or SyntaxNode or SyntaxTree or SemanticModel or Compilation or Location or SyntaxReference or Diagnostic,
            $"{path} is a {value.GetType().FullName}.");
        if (!value.GetType().IsValueType && !seen.Add(value))
            return;

        if (value.GetType() is { IsGenericType: true } immutable &&
            immutable.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>) &&
            (bool)immutable.GetProperty("IsDefault")!.GetValue(value)!)
        {
            return;
        }

        if (value is IEnumerable items)
        {
            var index = 0;
            foreach (var item in items)
                AssertHoldsNothingOfTheCompiler(item, $"{path}[{index++}]", seen);
            return;
        }

        for (var type = value.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                AssertHoldsNothingOfTheCompiler(field.GetValue(value), $"{path}.{field.Name}", seen);
        }
    }
}

/// <summary>A run of the generator over a compilation, and what it produced.</summary>
internal sealed record Generated(
    CSharpCompilation Input,
    CSharpCompilation Output,
    IReadOnlyList<(string HintName, string Text)> Files,
    IReadOnlyList<Diagnostic> Diagnostics,
    GeneratorDriver Driver)
{
    /// <summary>Runs the generator over the sources, which may have errors.</summary>
    public static Generated Run(params string[] sources) => Run(GeneratorCompilations.Create(sources));

    /// <summary>
    /// Runs the generator over a compilation, tracking its steps: with a driver from an earlier run, as the next run
    /// of that driver.
    /// </summary>
    public static Generated Run(CSharpCompilation compilation, GeneratorDriver? driver = null)
    {
        driver ??= CSharpGeneratorDriver.Create(
            [new ExporterGenerator().AsSourceGenerator()],
            optionsProvider: new ProjectSourceOptions(compilation.SyntaxTrees, []),
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult().Results.Single();
        Assert.Null(result.Exception);
        ExporterPurity.Check(output, result.GeneratedSources.Select(file => file.SyntaxTree));
        return new Generated(
            compilation,
            (CSharpCompilation)output,
            [.. result.GeneratedSources.Select(file => (file.HintName, file.SourceText.ToString()))],
            diagnostics,
            driver);
    }

    /// <summary>The files the generator added to the compilation.</summary>
    public IReadOnlyList<SyntaxTree> GeneratedTrees => [.. Output.SyntaxTrees.Where(tree => !Input.SyntaxTrees.Contains(tree))];

    /// <summary>
    /// The compilation with its generated files, as it is, or with the line that turns warnings off taken out of each
    /// generated file so that what the line hides can be seen.
    /// </summary>
    public CSharpCompilation Compiled(bool warningsOn = false)
    {
        if (!warningsOn)
            return Output;

        var compilation = Output;
        foreach (var tree in GeneratedTrees)
        {
            var text = tree.GetText(TestContext.Current.CancellationToken).ToString();
            var line = ExporterEmitter.WarningsOff + "\n";
            var at = text.IndexOf(line, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{tree.FilePath} has no line that turns warnings off.");

            // The line is left empty, so every later line keeps its number.
            var without = text[..at] + text[(at + ExporterEmitter.WarningsOff.Length)..];
            compilation = compilation.ReplaceSyntaxTree(
                tree,
                CSharpSyntaxTree.ParseText(
                    without, (CSharpParseOptions)tree.Options, tree.FilePath, cancellationToken: TestContext.Current.CancellationToken));
        }

        return compilation;
    }

    /// <summary>Everything the compiler reports in a generated file, hidden diagnostics aside.</summary>
    public IReadOnlyList<Diagnostic> InGenerated(bool warningsOn = false)
    {
        var compilation = Compiled(warningsOn);
        var generated = compilation.SyntaxTrees.Where(tree => !Input.SyntaxTrees.Contains(tree)).ToHashSet();
        Assert.NotEmpty(generated);
        return
        [
            .. compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic =>
                diagnostic.Severity != DiagnosticSeverity.Hidden && diagnostic.Location.SourceTree is { } tree && generated.Contains(tree)),
        ];
    }

    /// <summary>
    /// The project compiles with the generated files added, and nothing at all is reported in a generated file: no
    /// warning, and nothing a project that treats warnings as errors would stop on. The files are compiled a second
    /// time with their warnings on, so a warning that is the emitter's own mistake fails here and never in an app. Pass
    /// false when the source has something of the app's that warns wherever it is named.
    /// </summary>
    public void AssertCompilesClean(bool alsoWithWarningsOn = true)
    {
        var errors = Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, Lines(errors));

        var asWritten = InGenerated();
        Assert.True(asWritten.Count == 0, Lines(asWritten));
        if (!alsoWithWarningsOn)
            return;

        var withWarningsOn = InGenerated(warningsOn: true);
        Assert.True(withWarningsOn.Count == 0, "With the file's warnings on:" + Environment.NewLine + Lines(withWarningsOn));
    }

    /// <summary>Diagnostics, one to a line.</summary>
    public static string Lines(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.ToString()));

    /// <summary>Why each output of a named step was made in this run.</summary>
    public IEnumerable<IncrementalStepRunReason> Reasons(string step) =>
        Driver.GetRunResult().Results.Single().TrackedSteps.TryGetValue(step, out var runs)
            ? runs.SelectMany(run => run.Outputs).Select(output => output.Reason)
            : [];

    /// <summary>Why each file was written, or not written again, in this run.</summary>
    public IEnumerable<IncrementalStepRunReason> OutputReasons() =>
        Driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(runs => runs).SelectMany(run => run.Outputs).Select(output => output.Reason);
}
