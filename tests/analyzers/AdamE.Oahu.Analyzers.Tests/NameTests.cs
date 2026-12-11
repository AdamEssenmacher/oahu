using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The rules of names, as the analyzer reports them: every name that reaches generated native code is ASCII and starts
/// with a letter, a type's name starts with an upper-case letter, a union's cases have names of their own, and a name in
/// the module generated for an assembly's contracts is one thing.
/// </summary>
public sealed class NameTests
{
    // A name is the identifier as the compiler knows it: @event is event, \u0041ge is Age, and the compiler drops the
    // formatting character U+200D inside Ti\u200Dtle.
    internal const string Valid = """
        using System.Threading;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Names;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Order> Order { get; }
            IOahuState<Shape> Shape { get; }
            IOahuEditable<Level> Level { get; }
            IOahuEvents<string> Messages { get; }

            void Save();

            Task Pick(Order order, CancellationToken cancellation);
        }

        public sealed record Order(string Name, int Count2, bool @event, string \u0041ge, string Ti\u200Dtle, string Last_Name);

        public abstract record Shape(string Label)
        {
            public sealed record Circle(string Label, double Radius) : Shape(Label);

            public sealed record Square(string Label, double Side) : Shape(Label);
        }

        public enum Level
        {
            Low,
            High,
        }
        """;

    [Fact]
    public async Task Names_that_keep_the_rules_have_no_diagnostic()
    {
        Assert.Empty(await ValueDeclarationTests.Diagnostics(Valid));
    }

    // Each case gives its edits as pairs: a text of the valid contract, then what replaces it.
    public static TheoryData<string, string[], string[]> Broken => new()
    {
        { "a contract", ["IScreen", "IÉcran"], ["OAHU039 IÉcran"] },
        { "a stream", ["IOahuEvents<string> Messages { get; }", "IOahuEvents<string> Nachrichtenübersicht { get; }"], ["OAHU039 Nachrichtenübersicht"] },
        { "a method", ["void Save();", "void Spéichern();"], ["OAHU039 Spéichern"] },
        { "a method's parameter", ["Task Pick(Order order,", "Task Pick(Order ordré,"], ["OAHU039 ordré"] },
        { "a record", ["public sealed record Order(", "public sealed record Ordér(", "IOahuState<Order> Order", "IOahuState<Ordér> Order", "Task Pick(Order order,", "Task Pick(Ordér order,"], ["OAHU039 Ordér"] },
        { "a field", ["int Count2,", "int Größe,"], ["OAHU039 Größe"] },
        { "a union and the fields its cases repeat", ["(string Label)", "(string Labél)", "(string Label, double Radius) : Shape(Label)", "(string Labél, double Radius) : Shape(Labél)", "(string Label, double Side) : Shape(Label)", "(string Labél, double Side) : Shape(Labél)"], ["OAHU039 Labél"] },
        { "a case", ["public sealed record Circle(", "public sealed record Cërcle("], ["OAHU039 Cërcle"] },
        { "an enum member", ["    High,", "    Höch,"], ["OAHU039 Höch"] },
        { "a name with a digit in another script", ["int Count2,", "int Count٢,"], ["OAHU039 Count٢"] },
        { "a stream that starts with an underscore", ["IOahuEvents<string> Messages { get; }", "IOahuEvents<string> _Messages { get; }"], ["OAHU040 _Messages"] },
        { "a method that starts with an underscore", ["void Save();", "void _Save();"], ["OAHU040 _Save"] },
        { "a parameter that starts with an underscore", ["Task Pick(Order order,", "Task Pick(Order _order,"], ["OAHU040 _order"] },
        { "a field that starts with an underscore", ["int Count2,", "int _Count2,"], ["OAHU040 _Count2"] },
        { "an enum member that starts with an underscore", ["    High,", "    _High,"], ["OAHU040 _High"] },
        { "a record that starts with an underscore", ["public sealed record Order(", "public sealed record _Order(", "IOahuState<Order> Order", "IOahuState<_Order> Order", "Task Pick(Order order,", "Task Pick(_Order order,"], ["OAHU040 _Order"] },
        { "a contract that starts with a lower-case letter", ["IScreen", "iScreen"], ["OAHU041 iScreen"] },
        { "a record that starts with a lower-case letter", ["public sealed record Order(", "public sealed record order(", "IOahuState<Order> Order", "IOahuState<order> Order", "Task Pick(Order order,", "Task Pick(order value,"], ["OAHU041 order"] },
        { "a union that starts with a lower-case letter", ["public abstract record Shape(string Label)", "public abstract record shape(string Label)", "IOahuState<Shape> Shape", "IOahuState<shape> Shape", " : Shape(Label);", " : shape(Label);"], ["OAHU041 shape"] },
        { "a case that starts with a lower-case letter", ["public sealed record Circle(", "public sealed record circle("], ["OAHU041 circle"] },
        { "an enum that starts with a lower-case letter", ["public enum Level", "public enum level", "IOahuEditable<Level> Level", "IOahuEditable<level> Level"], ["OAHU041 level"] },
        { "a cancellation token's name, which native code does not use", ["CancellationToken cancellation", "CancellationToken _annulación"], [] },
        { "a case with its union's name", ["public sealed record Square(", "public sealed record SHAPE("], ["OAHU042 SHAPE"] },
        { "a case with the name of its union's field", ["public sealed record Square(", "public sealed record LA_BEL("], ["OAHU042 LA_BEL"] },
        { "two cases with equal names", ["public sealed record Square(", "public sealed record CIRCLE("], ["OAHU042 CIRCLE"] },
        { "two contracts with one native name", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface Screen\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 IScreen", "OAHU043 Screen"] },
        { "two contracts whose native names differ in letter case and underscores", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IS_CREEN\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 IS_CREEN", "OAHU043 IScreen"] },
        { "two contracts in two namespaces", ["namespace Names;", "namespace Names.Other\n{\n    [OahuContract]\n    public interface IScreen\n    {\n        IOahuState<int> Count { get; }\n    }\n}\n\nnamespace Names\n{", "public enum Level\n{\n    Low,\n    High,\n}", "public enum Level\n{\n    Low,\n    High,\n}\n}"], ["OAHU043 IScreen", "OAHU043 IScreen"] },
        { "two contracts whose names differ but not their native names' first letter", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface Iscreen\n{\n    IOahuState<int> Count { get; }\n}"], [] },
        { "a type with another contract's native name", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOrder\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 Order"] },
        { "a type whose name is another contract's native name in other letter case and underscores", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IO_RDER\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 Order"] },
        { "a type reached through a field, with another contract's native name", ["string Last_Name);", "string Last_Name, Note Memo);\n\npublic sealed record Note(string Text);", "namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface INote\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 Order"] },
        { "an enum with another contract's native name", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface ILevel\n{\n    IOahuState<int> Count { get; }\n}"], ["OAHU043 Level"] },
        { "a union's case with another contract's native name, which its union scopes", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface ICircle\n{\n    IOahuState<int> Count { get; }\n}"], [] },
        { "two types of one name in two contracts", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOther\n{\n    IOahuState<Other.Order> Current { get; }\n}\n\npublic static class Other\n{\n    public sealed record Order(int N);\n}"], ["OAHU043 Current", "OAHU043 Order"] },
        { "two types of two contracts whose names differ in letter case and underscores", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOther\n{\n    IOahuState<Other.O_RDER> Current { get; }\n}\n\npublic static class Other\n{\n    public sealed record O_RDER(int N);\n}"], ["OAHU043 Current", "OAHU043 Order"] },
        { "two contracts that use one type", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOther\n{\n    IOahuState<Order> Current { get; }\n}"], [] },
        { "a type of one contract named as a union's case of another", ["namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOther\n{\n    IOahuState<Other.Circle> Current { get; }\n}\n\npublic static class Other\n{\n    public sealed record Circle(int N);\n}"], [] },
        { "a contract that uses two types of one name, beside one that uses one of them", ["IOahuEvents<string> Messages { get; }", "IOahuEvents<string> Messages { get; }\n    IOahuState<Other.Order> Theirs { get; }", "namespace Names;", "namespace Names;\n\n[OahuContract]\npublic interface IOther\n{\n    IOahuState<Other.Order> Current { get; }\n}\n\npublic static class Other\n{\n    public sealed record Order(int N);\n}"], ["OAHU022 Theirs", "OAHU043 Current"] },
    };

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
    public async Task Each_rule_a_name_breaks_is_one_diagnostic_on_the_name(string what, string[] edits, string[] expected)
    {
        var diagnostics = await ValueDeclarationTests.Diagnostics(Edited(what, edits));

        Assert.Equal(
            expected.Order(StringComparer.Ordinal),
            diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal));
    }

    // The message names the character by its code point, as Unicode writes it.
    [Fact]
    public async Task A_name_that_is_not_ASCII_is_reported_with_its_first_other_character()
    {
        var diagnostic = Assert.Single(await ValueDeclarationTests.Diagnostics(Edited("Café", ["int Count2,", "int Café,"])));

        Assert.Equal("OAHU039", diagnostic.Id);
        Assert.StartsWith(
            "Field Café has the character U+00E9. A name in a contract is ASCII",
            diagnostic.GetMessage(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    // C# takes no letter past U+FFFF in a name, but an assembly can have one, which is two UTF-16 units in the name
    // Roslyn gives: the message names the letter, not its first unit. Metadata writes a name in UTF-8, so the record
    // here is compiled with four ASCII letters that are then written over with the four bytes of U+1D465.
    [Fact]
    public async Task A_letter_past_U_FFFF_in_a_compiled_name_is_reported_as_one_character()
    {
        var library = CSharpCompilation.Create(
            "Values",
            [CSharpSyntaxTree.ParseText("namespace Referenced;\n\npublic sealed record Widget(int QQQQValue);", cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        Assert.True(library.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        var image = stream.ToArray();
        byte[] placeholder = "QQQQ"u8.ToArray(), letter = Encoding.UTF8.GetBytes("\U0001D465");
        for (var at = image.AsSpan().IndexOf(placeholder); at >= 0; at = image.AsSpan().IndexOf(placeholder))
            letter.CopyTo(image, at);

        var diagnostics = await ValueDeclarationTests.Diagnostics("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Referenced.Widget> Widget { get; }
            }
            """, MetadataReference.CreateFromImage(image));

        Assert.Contains("Field \U0001D465Value has the character U+1D465. A name in a contract is ASCII",
            Assert.Single(diagnostics).GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> NamedAsABuiltIn => new MatrixTheoryData<string, string>(
        ["bool", "int", "long", "double", "string", "instant", "duration", "color", "unit"],
        ["public sealed record NAME(int N);", "public enum NAME { One }", "public abstract record NAME { public sealed record A(int N) : NAME; }"]);

    // The signature writes a built-in value by a word that starts with a lower-case letter, and a record, union or enum by
    // its name. A type with such a word for its name would be written as the built-in value: Lap(@int A, int B) and
    // Lap(int A, @int B) would have one signature and one hash. A type's name starts with an upper-case letter, so there
    // is no model of such a contract to write.
    [Theory]
    [MemberData(nameof(NamedAsABuiltIn))]
    public void A_type_named_as_the_signature_writes_a_built_in_value_is_refused(string word, string declaration)
    {
        var source = $$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Lap> Lap { get; }
            }

            public sealed record Lap(@{{word}} A, int B);

            {{declaration.Replace("NAME", "@" + word, StringComparison.Ordinal)}}
            """;
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.DoesNotContain(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var (model, problems) = ContractModelBuilder.Build(
            compilation.GetTypeByMetadataName("IScreen")!, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);

        Assert.Null(model);
        Assert.Equal([$"{ContractRules.TypeNameCase} {word}"], problems.Select(problem => $"{problem.Rule} {problem.Symbol.Name}"));
    }

    // A clash names one other contract and counts the rest, so a problem's message does not grow with how many contracts
    // share a native name, nor does the work of writing them all.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(1000)]
    public void A_native_name_clash_names_one_other_contract_and_counts_the_rest(int count)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(string.Concat(Enumerable.Range(0, count).Select(n => $$"""
                namespace N{{n:D4}}
                {
                    [AdamE.Oahu.OahuContract]
                    public interface IScreen
                    {
                        AdamE.Oahu.IOahuState<int> Count { get; }
                    }
                }

                """)), cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var messages = Clashes(compilation).Select(clash => clash.Problem.Message).ToArray();

        Assert.Equal(count, messages.Length);
        var rest = count switch
        {
            2 => "does N0001.IScreen,",
            3 => "do N0001.IScreen and 1 other contract,",
            _ => $"do N0001.IScreen and {count - 2} other contracts,",
        };
        Assert.StartsWith($"Contract N0000.IScreen has the native name Screen, and so {rest}", messages.Single(message => message.StartsWith("Contract N0000.", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.StartsWith($"Contract N0001.IScreen has the native name Screen, and so {rest.Replace("N0001", "N0000", StringComparison.Ordinal)}", messages.Single(message => message.StartsWith("Contract N0001.", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.All(messages, message => Assert.InRange(message.Length, 0, 300));
    }

    // Two contracts with one native name are a problem of each: each is reported on its own interface, in a build and in
    // the analysis of its own document, which an editor runs while the document is open.
    [Fact]
    public async Task Each_contract_with_a_native_name_another_has_is_reported_in_its_own_document()
    {
        SyntaxTree Contract(string name, string path) => CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface {{name}}
            {
                IOahuState<int> Count { get; }
            }
            """, path: path, cancellationToken: TestContext.Current.CancellationToken);
        var first = Contract("IScreen", "First.cs");
        var second = Contract("Screen", "Second.cs");
        var alone = Contract("IOther", "Other.cs");
        var analyzed = CSharpCompilation.Create(
            "Contracts", [first, second, alone], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable))
            .WithAnalyzers([new ContractAnalyzer()]);

        async Task<string[]> In(SyntaxTree? document) =>
            [.. (document is null
                    ? await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)
                    : await analyzed.GetAnalyzerSemanticDiagnosticsAsync(
                        analyzed.Compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken))
                .Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.FilePath} {diagnostic.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal)];

        Assert.Equal(["OAHU043 First.cs IScreen", "OAHU043 Second.cs Screen"], await In(null));
        Assert.Equal(["OAHU043 First.cs IScreen"], await In(first));
        Assert.Equal(["OAHU043 Second.cs Screen"], await In(second));
        Assert.Empty(await In(alone));
    }

    // The rows that compare two contracts' names, which read the types of both.
    public static TheoryData<string> AcrossContracts =>
    [
        "a type with another contract's native name",
        "a type reached through a field, with another contract's native name",
        "an enum with another contract's native name",
        "a union's case with another contract's native name, which its union scopes",
        "two types of one name in two contracts",
        "two contracts that use one type",
        "a type of one contract named as a union's case of another",
        "a contract that uses two types of one name, beside one that uses one of them",
    ];

    // A clash across contracts is of the types' names, which a compiled assembly shows as source does: over the types
    // compiled, as an assembly and as a reference assembly, each contract has the same diagnostics, on its own stream.
    [Theory]
    [MemberData(nameof(AcrossContracts))]
    public async Task A_clash_across_contracts_is_the_same_over_compiled_types(string what)
    {
        var source = BrokenSources.Single(broken => broken.What == what).Source;
        var inSource = Described(await ValueDeclarationTests.Diagnostics(source));

        foreach (var reference in new[] { false, true })
        {
            var over = ContractModelTests.OverCompiledTypes(source, reference);
            Assert.Equal(inSource, Described(await over.WithAnalyzers([new ContractAnalyzer()])
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)));
        }

        static string[] Described(IEnumerable<Diagnostic> diagnostics) =>
            [.. diagnostics.Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}")
                .Order(StringComparer.Ordinal)];
    }

    // A type with the native name of another contract names that contract, and counts the others of its native name,
    // which clash with it as well; two types of one name in two contracts name one other contract and its type, and
    // count the other types. So a message does not grow with how many clash.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1000)]
    public void A_clash_of_a_type_across_contracts_names_one_other_and_counts_the_rest(int count)
    {
        var named = Clashes(Compile(string.Concat(Enumerable.Range(0, count).Select(n => $$"""
            namespace N{{n:D4}}
            {
                [AdamE.Oahu.OahuContract]
                public interface IItem
                {
                    AdamE.Oahu.IOahuState<int> Count { get; }
                }
            }

            """)) + """
            [AdamE.Oahu.OahuContract]
            public interface IUser
            {
                AdamE.Oahu.IOahuState<Item> Current { get; }
            }

            public sealed record Item(int N);
            """));
        var user = Assert.Single(named, clash => clash.Contract.Name == "IUser").Problem;
        Assert.Equal((ContractRules.NativeNames, "Current"), (user.Rule, user.Symbol.Name));
        var rest = count switch
        {
            1 => "contract N0000.IItem,",
            2 => "contract N0000.IItem and 1 other contract,",
            _ => $"contract N0000.IItem and {count - 1} other contracts,",
        };
        Assert.StartsWith($"Contract IUser uses the type Item, whose name is the native name of {rest}", user.Message, StringComparison.Ordinal);
        Assert.InRange(user.Message.Length, 0, 300);

        var typed = Clashes(Compile(string.Concat(Enumerable.Range(0, count + 1).Select(n => $$"""
            namespace N{{n:D4}}
            {
                [AdamE.Oahu.OahuContract]
                public interface IView{{n:D4}}
                {
                    AdamE.Oahu.IOahuState<Item> Current { get; }
                }

                public sealed record Item(int N);
            }

            """))));
        Assert.Equal(count + 1, typed.Length);
        var first = typed.Single(clash => clash.Contract.Name == "IView0000").Problem;
        Assert.Equal((ContractRules.NativeNames, "Current"), (first.Rule, first.Symbol.Name));
        var others = count switch
        {
            1 => "",
            2 => ", and contracts use 1 other type of that name",
            _ => $", and contracts use {count - 1} other types of that name",
        };
        Assert.StartsWith(
            $"Contract N0000.IView0000 uses the type N0000.Item, and contract N0001.IView0001 uses the type N0001.Item{others}, whose names are equal",
            first.Message, StringComparison.Ordinal);
        Assert.All(typed, clash => Assert.InRange(clash.Problem.Message.Length, 0, 400));
    }

    // A type that two other contracts use is one type: a clash with it names it once, and counts no other.
    [Fact]
    public void A_type_that_two_other_contracts_use_is_counted_once()
    {
        var clashes = Clashes(Compile("""
            namespace X
            {
                [AdamE.Oahu.OahuContract]
                public interface IFirst { AdamE.Oahu.IOahuState<Item> Current { get; } }

                public sealed record Item(int N);
            }

            namespace Y
            {
                [AdamE.Oahu.OahuContract]
                public interface ISecond { AdamE.Oahu.IOahuState<Item> Current { get; } }

                [AdamE.Oahu.OahuContract]
                public interface IThird { AdamE.Oahu.IOahuState<Item> Current { get; } }

                public sealed record Item(int N);
            }
            """));

        Assert.Equal(
            "Contract X.IFirst uses the type X.Item, and contract Y.ISecond uses the type Y.Item, whose names are equal " +
            "compared ignoring letter case and underscores. Native code names a type by its name alone, and every " +
            "contract's types are in one generated module: rename one.",
            Assert.Single(clashes, clash => clash.Contract.Name == "IFirst").Problem.Message);
        Assert.Equal(["IFirst", "ISecond", "IThird"], clashes.Select(clash => clash.Contract.Name).Order(StringComparer.Ordinal));
    }

    // A clash of two contracts' types is a problem of each contract, on its own stream, in a build and in the analysis of
    // its own document.
    [Fact]
    public async Task Each_contract_whose_type_clashes_with_anothers_is_reported_in_its_own_document()
    {
        SyntaxTree Contract(string name, string path) => CSharpSyntaxTree.ParseText($$"""
            using AdamE.Oahu;

            namespace {{name}}s
            {
                [OahuContract]
                public interface I{{name}}
                {
                    IOahuState<Item> Current { get; }
                }

                public sealed record Item(int N);
            }
            """, path: path, cancellationToken: TestContext.Current.CancellationToken);
        var first = Contract("First", "First.cs");
        var second = Contract("Second", "Second.cs");
        var alone = CSharpSyntaxTree.ParseText("""
            using AdamE.Oahu;

            [OahuContract]
            public interface IOther
            {
                IOahuState<int> Count { get; }
            }
            """, path: "Other.cs", cancellationToken: TestContext.Current.CancellationToken);
        var analyzed = CSharpCompilation.Create(
            "Contracts", [first, second, alone], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable))
            .WithAnalyzers([new ContractAnalyzer()]);

        async Task<string[]> In(SyntaxTree? document) =>
            [.. (document is null
                    ? await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)
                    : await analyzed.GetAnalyzerSemanticDiagnosticsAsync(
                        analyzed.Compilation.GetSemanticModel(document), null, TestContext.Current.CancellationToken))
                .Select(diagnostic =>
                    $"{diagnostic.Id} {diagnostic.Location.SourceTree!.FilePath} {diagnostic.Location.SourceTree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan)}")
                .Order(StringComparer.Ordinal)];

        Assert.Equal(["OAHU043 First.cs Current", "OAHU043 Second.cs Current"], await In(null));
        Assert.Equal(["OAHU043 First.cs Current"], await In(first));
        Assert.Equal(["OAHU043 Second.cs Current"], await In(second));
        Assert.Empty(await In(alone));
    }

    // Of the other types of a name, the one a problem names is the first by the type's name, and of one type, by the
    // first contract that uses it: here Why.Item, which IBeta uses, before Zed.Item, which IAlpha uses.
    [Fact]
    public void A_clash_names_the_other_type_first_by_its_name()
    {
        var named = Clashes(Compile("""
            [AdamE.Oahu.OahuContract]
            public interface IAlpha
            {
                AdamE.Oahu.IOahuState<Zed.Item> Current { get; }
            }

            [AdamE.Oahu.OahuContract]
            public interface IBeta
            {
                AdamE.Oahu.IOahuState<Why.Item> Current { get; }
            }

            [AdamE.Oahu.OahuContract]
            public interface IGamma
            {
                AdamE.Oahu.IOahuState<Why.Item> Current { get; }
            }

            [AdamE.Oahu.OahuContract]
            public interface IUser
            {
                AdamE.Oahu.IOahuState<Item> Current { get; }
            }

            public sealed record Item(int N);

            namespace Why { public sealed record Item(int N); }

            namespace Zed { public sealed record Item(int N); }
            """));

        var user = Assert.Single(named, clash => clash.Contract.Name == "IUser").Problem;
        Assert.StartsWith(
            "Contract IUser uses the type Item, and contract IBeta uses the type Why.Item, and contracts use 1 other type of that name,",
            user.Message, StringComparison.Ordinal);
    }

    // The other types of a name are counted without saying whose they are: here the contract named first uses them all,
    // so a message that said other contracts use them would name the wrong owner.
    [Fact]
    public void The_other_types_of_a_name_are_counted_without_naming_who_uses_them()
    {
        var named = Clashes(Compile("""
            [AdamE.Oahu.OahuContract]
            public interface IC
            {
                AdamE.Oahu.IOahuState<A.Item> Current { get; }
            }

            [AdamE.Oahu.OahuContract]
            public interface ID
            {
                AdamE.Oahu.IOahuState<B.Item> First { get; }
                AdamE.Oahu.IOahuState<E.Item> Second { get; }
            }

            namespace A { public sealed record Item(int N); }

            namespace B { public sealed record Item(int N); }

            namespace E { public sealed record Item(int N); }
            """));

        var c = Assert.Single(named, clash => clash.Contract.Name == "IC").Problem;
        Assert.StartsWith(
            "Contract IC uses the type A.Item, and contract ID uses the type B.Item, and contracts use 1 other type of that name,",
            c.Message, StringComparison.Ordinal);
    }

    // The types of one name are grouped and ordered once, and each use only skips its own contract's. When they were
    // grouped and ordered again at each use, n contracts that each use their own record Item cost the square of n:
    // 1,000 allocated 277 MB. Contracts of one native name are counted, and only the first other one is taken, where
    // each contract copied all the others. Here ten times the contracts allocate far less than a hundred times as much.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_clashes_of_many_contracts_grow_with_their_count_and_not_its_square(bool oneNativeName)
    {
        var hundred = Allocated(100, oneNativeName);
        var thousand = Allocated(1000, oneNativeName);

        Assert.True(thousand < 20 * hundred, $"1,000 contracts allocated {thousand} bytes, and 100 {hundred}.");

        static long Allocated(int count, bool oneNativeName)
        {
            var compilation = Compile(string.Concat(Enumerable.Range(0, count).Select(n => oneNativeName
                ? $$"""
                    namespace N{{n:D4}}
                    {
                        [AdamE.Oahu.OahuContract]
                        public interface IView
                        {
                            AdamE.Oahu.IOahuState<int> Current { get; }
                        }
                    }

                    """
                : $$"""
                    namespace N{{n:D4}}
                    {
                        [AdamE.Oahu.OahuContract]
                        public interface IView{{n:D4}}
                        {
                            AdamE.Oahu.IOahuState<Item> Current { get; }
                        }

                        public sealed record Item(int N);
                    }

                    """)));
            var values = ContractValues.Create(compilation)!;
            var read = values.Contracts(TestContext.Current.CancellationToken)
                .Select(contract => (contract, ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken).Types))
                .ToArray();

            var before = GC.GetAllocatedBytesForCurrentThread();
            var clashes = ContractModelBuilder.NativeNameClashes(read).ToArray();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(count, clashes.Length);
            return allocated;
        }
    }

    // A contract that uses its own Lib.R and the Lib.R of an assembly referenced by an extern alias names each of them
    // with its assembly in OAHU022, as OAHU035 names records that read alike: the two do not hold each other here, so
    // OAHU035 does not run.
    [Fact]
    public async Task Two_types_of_one_full_name_a_contract_uses_are_named_with_their_assemblies()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record R(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(int N); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<Lib.R> Mine { get; } IOahuState<other::Lib.R> Theirs { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            "Contract IScreen uses the types Lib.R, in Contracts, and Lib.R, in Other, whose names are equal compared " +
            "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // Two types whose names differ are named as before, without their assemblies, though they are of two assemblies.
    [Fact]
    public async Task Two_types_of_one_name_and_two_full_names_are_named_without_their_assemblies()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace B;\npublic sealed record R(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "using AdamE.Oahu;\nnamespace A { public sealed record R(int N); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<A.R> Mine { get; } IOahuState<B.R> Theirs { get; } }",
            other);

        Assert.Equal(
            "Contract IScreen uses the types A.R and B.R, whose names are equal compared ignoring letter case and " +
            "underscores. Native code names a type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // Two versions of one signed assembly, each referenced by an extern alias, declare Lib.R: their names are alike too,
    // so each R is named with its assembly's identity.
    [Fact]
    public async Task Two_types_of_one_full_name_of_two_versions_of_one_assembly_are_named_with_its_identities()
    {
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias one;\nextern alias two;\nusing AdamE.Oahu;\n" +
            "[OahuContract] public interface IScreen { IOahuState<one::Lib.R> First { get; } IOahuState<two::Lib.R> Second { get; } }",
            one.WithAliases(["one"]), two.WithAliases(["two"]));

        Assert.Equal(
            "Contract IScreen uses the types Lib.R, in Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54, " +
            "and Lib.R, in Lib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54, whose names are equal " +
            "compared ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // An assembly whose name has the message's marks is named in quotes, as OAHU035 names it.
    [Theory]
    [InlineData("Other, and Lib.R", "\"Other, and Lib.R\"")]
    [InlineData("Other\"\nB", "\"Other\\\"\\nB\"")]
    public async Task An_assembly_whose_name_has_the_message_s_marks_is_named_in_quotes(string assembly, string named)
    {
        var other = ValueGraphTests.Emitted(assembly, "namespace Lib;\npublic sealed record R(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(int N); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<Lib.R> Mine { get; } IOahuState<other::Lib.R> Theirs { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            $"Contract IScreen uses the types Lib.R, in Contracts, and Lib.R, in {named}, whose names are equal compared " +
            "ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // OAHU022 names the contract in full, and the type it uses with the contract's native name: a contract Widget that
    // uses the Widget of an assembly referenced by an extern alias, of its own full name, in the global namespace or in
    // Lib, names each with its assembly; a contract Screen.Widget that uses the Widget of the global namespace names
    // neither with it.
    [Theory]
    [InlineData("", "", "Widget, in Contracts,", "Widget, in Other")]
    [InlineData("Lib", "Lib", "Lib.Widget, in Contracts,", "Lib.Widget, in Other")]
    [InlineData("", "Screen", "Screen.Widget", "Widget")]
    public async Task A_type_the_contract_s_name_would_read_as_names_the_contract_in_full(
        string typeSpace, string contractSpace, string contractShown, string typeShown)
    {
        var declared = typeSpace.Length == 0 ? "public sealed record Widget(int N);" : $"namespace {typeSpace};\npublic sealed record Widget(int N);";
        var other = ValueGraphTests.Emitted("Other", declared);
        var used = typeSpace.Length == 0 ? "Widget" : $"{typeSpace}.Widget";
        var contract = $"[OahuContract] public interface Widget {{ IOahuState<other::{used}> Shown {{ get; }} }}";

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\n" + (contractSpace.Length == 0 ? contract : $"namespace {contractSpace} {{ {contract} }}"),
            other.WithAliases(["other"]));

        Assert.Equal(
            $"Contract {contractShown} uses the type {typeShown}, whose name is the contract's native name Widget " +
            "compared ignoring letter case and underscores. The contract's native model and the types it uses are in one " +
            "generated module: rename the type or the interface.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // A contract Lib.IWidget that uses a Widget of another assembly and namespace is named in full, and neither with its
    // assembly.
    [Fact]
    public async Task A_type_of_the_contract_s_native_name_and_another_full_name_is_named_without_its_assembly()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Models;\npublic sealed record Widget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "using AdamE.Oahu;\nnamespace Lib { [OahuContract] public interface IWidget { IOahuState<Models.Widget> Shown { get; } } }",
            other);

        Assert.Equal(
            "Contract Lib.IWidget uses the type Models.Widget, whose name is the contract's native name Widget compared ignoring " +
            "letter case and underscores. The contract's native model and the types it uses are in one generated module: " +
            "rename the type or the interface.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // A reference of the project's own identity, an assembly named Contracts of the same version, culture and key, can
    // declare the Lib.R the project declares. Their identities read alike, so the project's is named as this project's
    // assembly and the other as the referenced assembly.
    [Fact]
    public async Task A_type_of_a_reference_of_the_project_s_own_identity_is_named_as_the_referenced_assembly_s()
    {
        var other = ValueGraphTests.Emitted("Contracts", "namespace Lib;\npublic sealed record R(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(int N); }\n" +
            "[OahuContract] public interface IScreen { IOahuState<Lib.R> Mine { get; } IOahuState<other::Lib.R> Theirs { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            "Contract IScreen uses the types Lib.R, in this project's assembly Contracts, Version=0.0.0.0, Culture=neutral, " +
            "PublicKeyToken=null, and Lib.R, in the referenced assembly Contracts, Version=0.0.0.0, Culture=neutral, " +
            "PublicKeyToken=null, whose names are equal compared ignoring letter case and underscores. Native code names a " +
            "type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // Two contracts, each file-local in a file of its own, each use the file-local Lib.R of their file. The two Rs read
    // alike but are of one assembly, which would read alike too, so OAHU043 names them as they are, beside the
    // accessibility errors of each. A contract cannot use two of them: a file-local type is named in its own file alone.
    [Fact]
    public async Task Two_types_of_one_full_name_of_one_assembly_are_named_without_it()
    {
        SyntaxTree Tree(string contract, string path) => CSharpSyntaxTree.ParseText(
            $"namespace Lib {{ [AdamE.Oahu.OahuContract] file interface {contract} {{ AdamE.Oahu.IOahuState<R> Value {{ get; }} }} " +
            "file sealed record R(int N); }",
            ValueDeclarationTests.Parse, path: $"/{path}.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Contracts", [Tree("IOne", "One"), Tree("ITwo", "Two")], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU005");
        Assert.Equal(
            [
                "Contract Lib.IOne uses the type Lib.R, and contract Lib.ITwo uses the type Lib.R, whose names are equal " +
                "compared ignoring letter case and underscores. Native code names a type by its name alone, and every " +
                "contract's types are in one generated module: rename one.",
                "Contract Lib.ITwo uses the type Lib.R, and contract Lib.IOne uses the type Lib.R, whose names are equal " +
                "compared ignoring letter case and underscores. Native code names a type by its name alone, and every " +
                "contract's types are in one generated module: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }

    // Every contract and type a message shows is in one group, the contract whose problem it is included. A contract
    // Screen.Widget that uses the Widget of the global namespace and Lib.Widget reads as neither: OAHU022 names all three
    // in full, and none with its assembly.
    [Fact]
    public async Task A_contract_whose_name_alone_reads_as_a_type_it_uses_is_named_in_full_in_both_messages()
    {
        var other = ValueGraphTests.Emitted("Other", "public sealed record Widget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record Widget(int N); }\n" +
            "namespace Screen { [OahuContract] public interface Widget { IOahuState<other::Widget> First { get; } IOahuState<Lib.Widget> Second { get; } } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            [
                "Contract Screen.Widget uses the type Widget, whose name is the contract's native name Widget compared ignoring " +
                "letter case and underscores. The contract's native model and the types it uses are in one generated module: " +
                "rename the type or the interface.",
                "Contract Screen.Widget uses the types Widget and Lib.Widget, whose names are equal compared ignoring letter " +
                "case and underscores. Native code names a type by its name alone: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU022").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }

    // A contract IWidget of the global namespace that uses the IWidget of the global namespace of a referenced assembly,
    // and Models.IWidget: the contract reads as the first type, so OAHU022 names both with their assemblies.
    [Fact]
    public async Task A_contract_of_a_type_s_full_name_is_named_with_its_assembly_in_the_message_of_two_types()
    {
        var other = ValueGraphTests.Emitted("Other", "public sealed record IWidget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Models { public sealed record IWidget(int N); }\n" +
            "[OahuContract] public interface IWidget { IOahuState<other::IWidget> First { get; } IOahuState<Models.IWidget> Second { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            "Contract IWidget, in Contracts, uses the types IWidget, in Other, and Models.IWidget, whose names are equal " +
            "compared ignoring letter case and underscores. Native code names a type by its name alone: rename one.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU022").GetMessage(CultureInfo.InvariantCulture));
    }

    // A contract Lib.IWidget, of native name Widget, uses the Lib.IWidget of a referenced assembly, whose name is the
    // native name of a contract Lib.IIWidget: OAHU043 names the contract that uses it and the type with their assemblies.
    [Fact]
    public async Task A_contract_of_the_full_name_of_a_type_of_another_contract_s_native_name_is_named_with_its_assembly()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record IWidget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { [OahuContract] public interface IWidget { IOahuState<other::Lib.IWidget> Shown { get; } } " +
            "[OahuContract] public interface IIWidget { IOahuState<int> Count { get; } } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            "Contract Lib.IWidget, in Contracts, uses the type Lib.IWidget, in Other, whose name is the native name of contract " +
            "Lib.IIWidget, compared ignoring letter case and underscores. Every contract's native model and the types the " +
            "contracts use are in one generated module: rename the type or the interface.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU043").GetMessage(CultureInfo.InvariantCulture));
    }

    // A contract Lib.IWidget uses the Lib.IWidget of a referenced assembly, and a contract Lib.IOther uses Models.IWidget:
    // each OAHU043 names the contract Lib.IWidget and the type it reads as with their assemblies, whichever contract's
    // problem it is.
    [Fact]
    public async Task A_contract_of_the_full_name_of_a_type_another_contract_s_type_clashes_with_is_named_with_its_assembly()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record IWidget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Models { public sealed record IWidget(int N); }\n" +
            "namespace Lib { [OahuContract] public interface IWidget { IOahuState<other::Lib.IWidget> Shown { get; } } " +
            "[OahuContract] public interface IOther { IOahuState<Models.IWidget> Shown { get; } } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            [
                "Contract Lib.IOther uses the type Models.IWidget, and contract Lib.IWidget, in Contracts, uses the type " +
                "Lib.IWidget, in Other, whose names are equal compared ignoring letter case and underscores. Native code names " +
                "a type by its name alone, and every contract's types are in one generated module: rename one.",
                "Contract Lib.IWidget, in Contracts, uses the type Lib.IWidget, in Other, and contract Lib.IOther uses the type " +
                "Models.IWidget, whose names are equal compared ignoring letter case and underscores. Native code names a " +
                "type by its name alone, and every contract's types are in one generated module: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }

    // Two contracts can share a full name only as file-local interfaces in two files, refused as not accessible: they
    // are of one assembly, which would read alike too, so OAHU043 names them as they are.
    [Fact]
    public async Task Two_contracts_of_one_full_name_of_one_assembly_are_named_without_it()
    {
        SyntaxTree Tree(string path) => CSharpSyntaxTree.ParseText(
            "namespace Lib { [AdamE.Oahu.OahuContract] file interface IWidget { AdamE.Oahu.IOahuState<int> Count { get; } } }",
            ValueDeclarationTests.Parse, path: $"/{path}.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CSharpCompilation.Create("Contracts", [Tree("One"), Tree("Two")], ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new ContractAnalyzer()]).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "OAHU005");
        Assert.Equal(
            Enumerable.Repeat(
                "Contract Lib.IWidget has the native name Widget, and so does Lib.IWidget, compared ignoring letter case and " +
                "underscores. Every contract's native model is in one generated module: rename all but one of the interfaces.", 2),
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)));
    }

    // A contract uses Lib.R of Other and of two signed versions of Lib, each by an extern alias. Every OAHU022 message
    // names each R as the contract's messages of the rule tell it apart: Other's by its name, and the two of Lib by
    // their identities, though each message shows only two of them.
    [Fact]
    public async Task Types_of_one_full_name_are_named_as_every_message_of_the_contract_tells_them_apart()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record R(int N);");
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nextern alias one;\nextern alias two;\nusing AdamE.Oahu;\n" +
            "[OahuContract] public interface IScreen { IOahuState<other::Lib.R> A { get; } IOahuState<one::Lib.R> B { get; } " +
            "IOahuState<two::Lib.R> C { get; } }",
            other.WithAliases(["other"]), one.WithAliases(["one"]), two.WithAliases(["two"]));

        Assert.Equal(
            [
                "Contract IScreen uses the types Lib.R, in Other, and Lib.R, in Lib, Version=1.0.0.0, Culture=neutral, " +
                "PublicKeyToken=65b97b136e6cba54, whose names are equal compared ignoring letter case and underscores. Native " +
                "code names a type by its name alone: rename one.",
                "Contract IScreen uses the types Lib.R, in Other, and Lib.R, in Lib, Version=2.0.0.0, Culture=neutral, " +
                "PublicKeyToken=65b97b136e6cba54, whose names are equal compared ignoring letter case and underscores. Native " +
                "code names a type by its name alone: rename one.",
            ],
            diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}")
                .Where(text => text.StartsWith("OAHU022 ", StringComparison.Ordinal)).Select(text => text[8..]).Order(StringComparer.Ordinal));
        Assert.Equal(["OAHU022", "OAHU022"], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    // Three contracts each use one of those three Rs. Every OAHU043 message names each R as the messages of the rule
    // tell them apart, though each shows only two of them.
    [Fact]
    public async Task Types_of_one_full_name_are_named_as_every_message_of_the_contracts_tells_them_apart()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record R(int N);");
        var one = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);
        var two = ValueGraphTests.Emitted("Lib", "[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\nnamespace Lib { public sealed record R(int N); }",
            ValueGraphTests.SigningKey);

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nextern alias one;\nextern alias two;\nusing AdamE.Oahu;\n" +
            "[OahuContract] public interface IA { IOahuState<other::Lib.R> Value { get; } }\n" +
            "[OahuContract] public interface IB { IOahuState<one::Lib.R> Value { get; } }\n" +
            "[OahuContract] public interface IC { IOahuState<two::Lib.R> Value { get; } }",
            other.WithAliases(["other"]), one.WithAliases(["one"]), two.WithAliases(["two"]));

        const string Rest = ", and contracts use 1 other type of that name, whose names are equal compared ignoring letter case " +
            "and underscores. Native code names a type by its name alone, and every contract's types are in one generated " +
            "module: rename one.";
        const string One = "Lib.R, in Lib, Version=1.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54";
        const string Two = "Lib.R, in Lib, Version=2.0.0.0, Culture=neutral, PublicKeyToken=65b97b136e6cba54";
        Assert.Equal(
            [
                $"Contract IA uses the type Lib.R, in Other, and contract IB uses the type {One}{Rest}",
                $"Contract IB uses the type {One}, and contract IA uses the type Lib.R, in Other{Rest}",
                $"Contract IC uses the type {Two}, and contract IA uses the type Lib.R, in Other{Rest}",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
        Assert.All(diagnostics, diagnostic => Assert.Equal("OAHU043", diagnostic.Id));
    }

    // Two contracts that use two types of one full name, each its own, name each type with its assembly in OAHU043.
    [Fact]
    public async Task Two_types_of_one_full_name_two_contracts_use_are_named_with_their_assemblies()
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record R(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\nnamespace Lib { public sealed record R(int N); }\n" +
            "[OahuContract] public interface IOne { IOahuState<global::Lib.R> Mine { get; } }\n" +
            "[OahuContract] public interface ITwo { IOahuState<other::Lib.R> Theirs { get; } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            [
                "Contract IOne uses the type Lib.R, in Contracts, and contract ITwo uses the type Lib.R, in Other, whose " +
                "names are equal compared ignoring letter case and underscores. Native code names a type by its name alone, " +
                "and every contract's types are in one generated module: rename one.",
                "Contract ITwo uses the type Lib.R, in Other, and contract IOne uses the type Lib.R, in Contracts, whose " +
                "names are equal compared ignoring letter case and underscores. Native code names a type by its name alone, " +
                "and every contract's types are in one generated module: rename one.",
            ],
            diagnostics.Where(diagnostic => diagnostic.Id == "OAHU043").Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal));
    }

    // A type of a referenced assembly can have the full name of a contract here, Lib.Widget, whose native name is its
    // own: OAHU043 names each with its assembly where another contract uses the type, and sets the contract's assembly
    // off by commas before the count of other contracts of that native name.
    [Theory]
    [InlineData("", "Lib.Widget, in Contracts")]
    [InlineData("namespace X { [OahuContract] public interface IWidget { IOahuState<int> Count { get; } } }\n",
        "Lib.Widget, in Contracts, and 1 other contract")]
    public async Task A_type_of_a_contract_s_full_name_is_named_with_its_assembly_and_the_contract_s(string more, string contract)
    {
        var other = ValueGraphTests.Emitted("Other", "namespace Lib;\npublic sealed record Widget(int N);");

        var diagnostics = await ValueDeclarationTests.Diagnostics(
            "extern alias other;\nusing AdamE.Oahu;\n" + more +
            "namespace Lib { [OahuContract] public interface Widget { IOahuState<int> Count { get; } } }\n" +
            "namespace Lib { [OahuContract] public interface IUser { IOahuState<other::Lib.Widget> Shown { get; } } }",
            other.WithAliases(["other"]));

        Assert.Equal(
            $"Contract Lib.IUser uses the type Lib.Widget, in Other, whose name is the native name of contract {contract}, " +
            "compared ignoring letter case and underscores. Every contract's native model and the types the contracts use " +
            "are in one generated module: rename the type or the interface.",
            Assert.Single(diagnostics, diagnostic => diagnostic.Id == "OAHU043" &&
                diagnostic.GetMessage(CultureInfo.InvariantCulture).StartsWith("Contract Lib.IUser ", StringComparison.Ordinal))
                .GetMessage(CultureInfo.InvariantCulture));
    }

    private static CSharpCompilation Compile(string source) =>
        CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            ValueDeclarationTests.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    // The clashes across the compilation's contracts, as the analyzer asks for them: with each contract's types.
    private static (INamedTypeSymbol Contract, ModelProblem Problem)[] Clashes(Compilation compilation)
    {
        var values = ContractValues.Create(compilation)!;
        return [.. ContractModelBuilder.NativeNameClashes(values.Contracts(TestContext.Current.CancellationToken)
            .Select(contract => (contract, ContractModelBuilder.BuildWithTypes(contract, values, recordCaseCandidates: true, TestContext.Current.CancellationToken).Types))
            .ToArray())];
    }
}
