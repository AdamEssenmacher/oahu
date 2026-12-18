using System.Collections.Immutable;
using System.Reflection;
using AdamE.Oahu.Analyzers.Generation;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// The contract model, its canonical signature and its hash: the vectors in tests/conformance/contract-model, each
/// read with the types it uses in source and in a compiled assembly, and what the signature covers and leaves out.
/// </summary>
public sealed partial class ContractModelTests
{
    private static readonly string VectorsDirectory = SignatureTexts.VectorsDirectory;

    private static readonly MetadataReference[] References =
    [
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Runtime.dll")),
        MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "refs", "System.Collections.dll")),
        MetadataReference.CreateFromFile(typeof(OahuContractAttribute).Assembly.Location),
    ];

    public static TheoryData<string> Vectors => SignatureTexts.Vectors;

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Each_vectors_contract_has_its_signature_and_hash_over_types_in_source_and_in_a_compiled_assembly(string vector)
    {
        var directory = Path.Combine(VectorsDirectory, vector);
        var source = File.ReadAllText(Path.Combine(directory, "Contract.cs"));

        var signature = File.ReadAllText(Path.Combine(directory, "signature.txt")).TrimEnd('\n');
        var hash = File.ReadAllText(Path.Combine(directory, "hash.txt")).Trim();

        foreach (var model in Readings(source))
        {
            Assert.Equal(signature, model.Signature);
            Assert.Equal(hash, ContractSignature.HashText(model.Hash));
        }
    }

    // The registration attribute records the signature for the build to read from the compiled assembly. It names the
    // exporter's constant, so the text is written once.
    [Theory]
    [MemberData(nameof(Vectors))]
    public void Each_vectors_exporter_writes_its_signature_once_and_its_registration_names_it(string vector)
    {
        var model = FromSource(File.ReadAllText(Path.Combine(VectorsDirectory, vector, "Contract.cs")));
        var exporter = $"global::{model.Namespace}.{ExporterEmitter.ClassName(model)}";
        var literal = SymbolDisplay.FormatLiteral(model.Signature, quote: true);

        var text = ExporterEmitter.Emit(model);

        Assert.Contains($"\n[assembly: {exporter}.RegistrationAttribute(Signature = {exporter}.OahuSignature)]\n", text, StringComparison.Ordinal);
        Assert.Contains($"\n        internal const string OahuSignature = {literal};\n", text, StringComparison.Ordinal);
        Assert.Equal(2, text.Split(literal).Length);
    }

    // What generated code does with a record it reads from a compiled assembly: name it, build it from its fields by
    // position, each an expression of exactly the field's type, and read each field. It compiles in the contract's
    // assembly for every record and case of every vector.
    [Theory]
    [MemberData(nameof(Vectors))]
    public void Each_vectors_records_can_be_built_and_read_by_their_fields_from_another_assembly(string vector)
    {
        var source = File.ReadAllText(Path.Combine(VectorsDirectory, vector, "Contract.cs"));
        foreach (var reference in new[] { false, true })
        {
            var over = OverCompiledTypes(source, reference);
            var model = Model(over);
            var types = over.SourceModule.ReferencedAssemblySymbols.Single(assembly => assembly.Name == "Types")
                .GlobalNamespace.GetMembersRecursive().ToArray();
            var accesses = new List<string>();
            foreach (var type in model.Types.Where(type => type.Kind != NamedKind.Enum))
            {
                var symbol = types.Single(candidate => candidate.Name == type.Name && !IsCase(candidate));
                if (type.Kind == NamedKind.Record)
                    accesses.Add(Access(symbol, type.Fields));
                foreach (var @case in type.Cases)
                    accesses.Add(Access(symbol.GetTypeMembers(@case.Name).Single(), @case.Fields));
            }

            var generated = over.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
                $"internal static class Generated\n{{\n    internal static void Access()\n    {{\n{string.Join("\n", accesses)}\n    }}\n}}\n",
                cancellationToken: TestContext.Current.CancellationToken));
            var errors = generated.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        }

        static bool IsCase(INamedTypeSymbol type) =>
            type.ContainingType is { IsRecord: true, IsAbstract: true } union &&
            SymbolEqualityComparer.Default.Equals(type.BaseType, union);

        static string Access(INamedTypeSymbol record, EquatableArray<FieldModel> fields)
        {
            var name = record.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var arguments = string.Join(", ", fields.Select(field => $"default({Type(record, field.Name)})!"));
            var reads = string.Concat(fields.Select(field => $" _ = value.@{field.Name};"));
            return $"        {{ var value = new {name}({arguments});{reads} }}";
        }

        // The type of the property a field is read by, which the record has or inherits, as generated code writes it.
        static string Type(INamedTypeSymbol record, string field)
        {
            for (var type = record; ; type = type.BaseType!)
            {
                if (type.GetMembers(field).OfType<IPropertySymbol>().FirstOrDefault() is { } property)
                {
                    return property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
                        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
                }
            }
        }
    }

    // Every contract's native model is in one generated module, with the records, unions and enums the contracts use, so
    // one name there is one type. A generator's tests generate every vector, so the set is held to what one app is: each
    // contract has a native name of its own, a type listed by two vectors has one line in both, and no type has a
    // contract's native name. Two names are one when they are equal ignoring letter case and underscores, as the
    // contracts page says of a contract's names and of its types' names, and as the rules compare them.
    [Fact]
    public void The_vectors_can_be_generated_together()
    {
        const string Starts = "oahu 4 contract ";
        var signatures = Directory.GetDirectories(VectorsDirectory)
            .Select(vector => File.ReadAllText(Path.Combine(vector, "signature.txt")).TrimEnd('\n').Split('\n'))
            .ToArray();

        Assert.All(signatures, lines => Assert.StartsWith(Starts, lines[0], StringComparison.Ordinal));
        var contracts = signatures.Select(lines => ContractNames.Key(lines[0][Starts.Length..])).ToArray();
        Assert.Equal(contracts.Length, contracts.Distinct(StringComparer.Ordinal).Count());

        var types = signatures.SelectMany(lines => lines.Where(line => line.StartsWith("type ", StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .Select(line => ContractNames.Key(line.Split(' ')[1]))
            .ToArray();
        Assert.NotEmpty(types);
        Assert.Equal(types.Length, types.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(contracts.Intersect(types, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Each_vectors_signature_hashes_to_its_hash(string vector)
    {
        var directory = Path.Combine(VectorsDirectory, vector);
        var signature = File.ReadAllText(Path.Combine(directory, "signature.txt")).TrimEnd('\n');

        Assert.Equal(
            File.ReadAllText(Path.Combine(directory, "hash.txt")).Trim(),
            ContractSignature.HashText(ContractSignature.Hash(signature)));
    }

    [Theory]
    [InlineData("", "e3b0c44298fc1c14")]
    [InlineData("abc", "ba7816bf8f01cfea")]
    public void The_hash_is_the_first_eight_bytes_of_SHA_256_read_big_endian(string text, string hash) =>
        Assert.Equal(hash, ContractSignature.HashText(ContractSignature.Hash(text)));

    [Theory]
    [InlineData("IDownloadViewModel", "DownloadViewModel")]
    [InlineData("IOSSettings", "OSSettings")]
    [InlineData("IIOSSettings", "IOSSettings")]
    [InlineData("Index", "Index")]
    [InlineData("Iota", "Iota")]
    [InlineData("I", "I")]
    [InlineData("I_Settings", "I_Settings")]
    [InlineData("Settings", "Settings")]
    public void A_native_name_drops_a_leading_I_that_an_upper_case_letter_follows(string name, string native) =>
        Assert.Equal(native, ContractModelBuilder.NativeName(name));

    private const string Base = """
        using System.Threading;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Base;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Person> Person { get; }
            IOahuEditable<string> Title { get; }
            void Save();
            void Delete();
            Task Find(Query query);
        }

        public sealed record Person(string First, string Last, Mood Mood, Pet? Pet);

        public enum Mood { Calm, Busy }

        public partial interface IMarked { }

        public abstract partial record Pet : IMarked
        {
            public sealed record Cat(string Name) : Pet;
            public sealed record Dog(string Name) : Pet;
        }

        public sealed record Query(string Text);
        """;

    public static TheoryData<string, string, string> LeftOut => new()
    {
        { "a token", "Task Find(Query query);", "Task Find(Query query, CancellationToken cancellation);" },
        { "a record struct instead of a record class", "public sealed record Query(string Text);", "public readonly record struct Query(string Text);" },
        { "the namespace", "namespace Base;", "namespace Elsewhere.Entirely;" },
        { "the contract's accessibility", "public interface IScreen", "internal interface IScreen" },
        { "an enum's numeric values", "public enum Mood { Calm, Busy }", "public enum Mood { Calm = 5, Busy = 9 }" },
        { "an enum's underlying type", "public enum Mood { Calm, Busy }", "public enum Mood : byte { Calm, Busy }" },
    };

    [Theory]
    [MemberData(nameof(LeftOut))]
    public void What_native_code_is_not_generated_from_leaves_the_signature_as_it_is(string what, string from, string to)
    {
        Assert.Contains(from, Base, StringComparison.Ordinal);
        var changed = Base.Replace(from, to, StringComparison.Ordinal);

        Assert.Equal(FromSource(Base).Signature, FromSource(changed).Signature);
        Assert.NotNull(what);
    }

    public static TheoryData<string, string, string> Covered => new()
    {
        { "the contract's name", "public interface IScreen", "public interface IPage" },
        { "a stream's name", "IOahuState<Person> Person", "IOahuState<Person> Owner" },
        { "a stream's kind", "IOahuState<Person> Person", "IOahuEvents<Person> Person" },
        { "a stream's order", "IOahuState<Person> Person { get; }\nIOahuEditable<string> Title { get; }", "IOahuEditable<string> Title { get; }\nIOahuState<Person> Person { get; }" },
        { "a method's name", "void Delete();", "void Remove();" },
        { "a method that returns a Task instead of void", "void Save();", "Task Save();" },
        { "a method with a value that returns void instead of a Task", "Task Find(Query query);", "void Find(Query query);" },
        { "two methods' order", "void Save();\nvoid Delete();", "void Delete();\nvoid Save();" },
        { "an editable's place among the methods", "IOahuEditable<string> Title { get; }\nvoid Save();", "void Save();\nIOahuEditable<string> Title { get; }" },
        { "a parameter's name", "Task Find(Query query);", "Task Find(Query search);" },
        { "a parameter's type", "Task Find(Query query);", "Task Find(string query);" },
        { "a field's name", "Person(string First,", "Person(string Given," },
        { "two fields' order", "Person(string First, string Last,", "Person(string Last, string First," },
        { "a field's nullability", "Pet? Pet", "Pet Pet" },
        { "a type's name, everywhere it is used", "Query", "Search" },
        { "an enum member's name", "public enum Mood { Calm, Busy }", "public enum Mood { Calm, Hurried }" },
        { "two enum members' order", "public enum Mood { Calm, Busy }", "public enum Mood { Busy, Calm }" },
        { "a case's name", "public sealed record Dog(string Name) : Pet;", "public sealed record Hound(string Name) : Pet;" },
        { "two cases' order", "public sealed record Cat(string Name) : Pet;\npublic sealed record Dog(string Name) : Pet;", "public sealed record Dog(string Name) : Pet;\npublic sealed record Cat(string Name) : Pet;" },
        { "a list instead of a value", "public sealed record Query(string Text);", "public sealed record Query(OahuList<string> Text);" },
    };

    [Theory]
    [MemberData(nameof(Covered))]
    public void What_native_code_is_generated_from_changes_the_signature(string what, string from, string to)
    {
        var normalizedFrom = Indented(from);
        var normalizedTo = Indented(to);
        Assert.True(Base.Contains(normalizedFrom, StringComparison.Ordinal), $"{what}: '{normalizedFrom}' is not in the base.");
        var changed = Base.Replace(normalizedFrom, normalizedTo, StringComparison.Ordinal);

        Assert.NotEqual(FromSource(Base).Signature, FromSource(changed).Signature);
        Assert.NotEqual(FromSource(Base).Hash, FromSource(changed).Hash);
    }

    // Whether a record is a row changes the signature. A row's key is a positional parameter, so the record has one on
    // both sides, and the two differ in being a row alone.
    [Fact]
    public void A_record_that_is_a_row_has_another_signature_than_the_same_record_that_is_not()
    {
        var plain = FromSource(Base.Replace("Query(string Text);", "Query(string Key);", StringComparison.Ordinal));
        var row = FromSource(Base.Replace("Query(string Text);", "Query(string Key) : IOahuKeyed;", StringComparison.Ordinal));

        Assert.False(Assert.Single(plain.Types, type => type.Name == "Query").IsKeyed);
        Assert.True(Assert.Single(row.Types, type => type.Name == "Query").IsKeyed);
        Assert.NotEqual(plain.Signature, row.Signature);
        Assert.NotEqual(plain.Hash, row.Hash);
        Assert.Equal(plain.Signature.Replace("type Query = record", "type Query = keyed record", StringComparison.Ordinal), row.Signature);
    }

    public static TheoryData<string, string, string> Problems => new()
    {
        { "Task<int> Count();", "OAHU012", "Method Count returns System.Threading.Tasks.Task<int>." },
        { "void Pair(int left, int right);", "OAHU013", "Method Pair takes 2 values." },
        { "void Pick<T>();", "OAHU017", "Method Pick is generic." },
        { "int Count { get; }", "OAHU008", "Property Count is not a stream." },
        { "IOahuState<int> Count { get; set; }", "OAHU009", "Stream Count has a setter." },
        { "static abstract IScreen operator +(IScreen left, IScreen right);", "OAHU008", "Base.IScreen.operator +(Base.IScreen, Base.IScreen) is not a stream or a method." },
        { "static virtual IScreen operator -(IScreen left, IScreen right) => left;", "OAHU008", "Base.IScreen.operator -(Base.IScreen, Base.IScreen) is not a stream or a method." },
        { "static IScreen operator !(IScreen screen) => screen;", "OAHU008", "Base.IScreen.operator !(Base.IScreen) is not a stream or a method." },
        { "static IScreen() { }", "OAHU008", "Base.IScreen.IScreen() is not a stream or a method." },
        { "static int Limit = 3;", "OAHU008", "Limit is not a stream or a method. A contract declares streams and methods only." },
        { "ref Task Refresh();", "OAHU012", "Method Refresh returns by reference." },
        { "ref readonly Task Refresh();", "OAHU012", "Method Refresh returns by reference." },
        { "Task? Refresh();", "OAHU012", "Method Refresh returns System.Threading.Tasks.Task?." },
        {
            "[return: System.Diagnostics.CodeAnalysis.MaybeNull] Task Refresh();", "OAHU012",
            "Method Refresh may return null. A Task method returns a non-nullable Task: remove [MaybeNull]."
        },
        {
            "[return: System.Diagnostics.CodeAnalysis.MaybeNull] Task? Refresh();", "OAHU012",
            "Method Refresh may return null. A Task method returns a non-nullable Task: remove [MaybeNull] and the `?` on Task."
        },
        { "void Refresh(__arglist);", "OAHU015", "Method Refresh takes a variable argument list." },
        { "Task Refresh(Query query, __arglist);", "OAHU015", "Method Refresh takes a variable argument list." },
        { "IOahuState<int>? Count { get; }", "OAHU009", "Stream Count is nullable." },
        {
            "[System.Diagnostics.CodeAnalysis.MaybeNull] IOahuState<string?>? Count { get; }", "OAHU009",
            "Stream Count is nullable. A stream is never null: remove [MaybeNull] and the `?` on the stream."
        },
        {
            "IOahuState<string?> Count { [return: System.Diagnostics.CodeAnalysis.MaybeNull] get; }", "OAHU009",
            "Stream Count is nullable. A stream is never null: remove [MaybeNull]."
        },
        { "IOahuEvents<Person?>? Count { get; }", "OAHU009", "Stream Count is nullable." },
        { "event System.Action Changed;", "OAHU008", "Changed is not a stream or a method." },
        { "event System.Action Changed { add { } remove { } }", "OAHU008", "Changed is not a stream or a method." },
        { "IOahuState<float> Ratio { get; }", "OAHU019", "float is not a type a contract value may have." },
        { "IOahuState<System.Guid> Id { get; }", "OAHU019", "System.Guid is not a type a contract value may have." },
        { "IOahuState<System.DateTime> Day { get; }", "OAHU019", "System.DateTime is not a type a contract value may have." },
        { "IOahuState<Other.Result> Outcome { get; }", "OAHU023", "Other.Result.Done<T> is generic, or declared in a generic type." },
        { "static abstract string Shown { get; }", "OAHU008", "Property Shown is not a stream." },
        {
            "IOahuState<Other.Outer<int>.Mode> Mode { get; }", "OAHU023",
            "Other.Outer<T>.Mode is generic, or declared in a generic type. A record, a union, a union's case and an enum " +
            "are neither: declare one for each type."
        },
        { "IOahuState<int[]> Numbers { get; }", "OAHU019", "int[] is not a type a contract value may have." },
        { "IOahuState<System.Collections.Generic.List<int>> Numbers { get; }", "OAHU019", "System.Collections.Generic.List<int> is not a type a contract value may have." },
        { "IOahuState<Pet.Cat> Cat { get; }", "OAHU020", "Base.Pet.Cat is a case of the union Pet." },
        { "IOahuState<Other.Query> Other { get; }", "OAHU022", "Contract Base.IScreen uses the types Other.Query and Base.Query," },
        {
            "IOahuState<Other.Screen> Other { get; }", "OAHU022",
            "Contract Base.IScreen uses the type Other.Screen, whose name is the contract's native name Screen compared ignoring " +
            "letter case and underscores. The contract's native model and the types it uses are in one generated module: " +
            "rename the type or the interface."
        },
        { "void Step(ref int count);", "OAHU015", "Parameter count of Step is ref." },
        { "void Step(in int count);", "OAHU015", "Parameter count of Step is in." },
        { "void Step(out int count);", "OAHU015", "Parameter count of Step is out." },
        // A parameter refused for its modifier is not read again for a nullability attribute, OAHU038.
        { "void Step([System.Diagnostics.CodeAnalysis.AllowNull] ref string name);", "OAHU015", "Parameter name of Step is ref." },
        { "void Step([System.Diagnostics.CodeAnalysis.AllowNull] in string name);", "OAHU015", "Parameter name of Step is in." },
        { "void Step([System.Diagnostics.CodeAnalysis.AllowNull] out string name);", "OAHU015", "Parameter name of Step is out." },
        { "void Step(int count = 3);", "OAHU016", "Parameter count of Step is optional." },
        { "Task Step(CancellationToken cancellation = default);", "OAHU014", "Method Step gives its token a default value." },
        { "Task Step(CancellationToken first, CancellationToken second);", "OAHU014", "Method Step takes more than one token." },
        { "void Step(CancellationToken cancellation);", "OAHU014", "Method Step returns void and takes a token: its work is over when it returns, so there is nothing to cancel." },
        { "Task Step(CancellationToken cancellation, Query query);", "OAHU014", "Method Step takes its token before its value." },
        { "void Step(params OahuList<int> counts);", "OAHU015", "Parameter counts of Step is params." },
        { "void Step() { }", "OAHU010", "Method Step has a body." },
        { "IOahuState<int> Count => null!;", "OAHU010", "Stream Count has a body." },
    };

    [Theory]
    [MemberData(nameof(Problems))]
    public void A_rule_the_contract_breaks_is_a_problem_and_there_is_no_model(string member, string rule, string message)
    {
        var source = Base.Replace("void Save();", member + "\n    void Save();", StringComparison.Ordinal);

        var (model, problems) = Build(Compile(source, "namespace Other { public sealed record Query(int Number); public sealed record Screen(int Number); public static class Outer<T> { public enum Mode { One } } " +
            "public abstract record Result { public sealed record Done<T>(int Count) : Result; } }"), "Base.IScreen");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal(rule, problem.Rule);
        Assert.StartsWith(message, problem.Message, StringComparison.Ordinal);
    }

    // A params parameter is refused for its modifier, and its array for its type, but not read again for a nullability
    // attribute, OAHU038.
    [Fact]
    public void A_params_parameter_that_accepts_null_is_not_read_for_its_nullability()
    {
        var source = Base.Replace("void Save();",
            "void Step([System.Diagnostics.CodeAnalysis.AllowNull] params string[] names);\n    void Save();", StringComparison.Ordinal);

        var (model, problems) = Build(Compile(source), "Base.IScreen");

        Assert.Null(model);
        Assert.Equal([ContractRules.NoParameterModifiers, ContractRules.NotAValue], problems.Select(problem => problem.Rule));
    }

    // Every cause of a method's tokens is reported in one build, each once, in the order the rule gives them: the count,
    // a token before a value, the void return, a default value. A token that only another token follows is not before a
    // value: that is the count's problem. An optional value beside them is a problem of another rule.
    public static TheoryData<string, string[]> TokenCauses => new()
    {
        {
            "void Step(CancellationToken first, CancellationToken second = default);",
            [
                "Step: Method Step takes more than one token.",
                "Step: Method Step returns void and takes a token: its work is over when it returns, so there is nothing to cancel.",
                "second: Method Step gives its token a default value.",
            ]
        },
        {
            "void Step(CancellationToken first = default, Query? query = null, CancellationToken second = default);",
            [
                "Step: Method Step takes more than one token.",
                "first: Method Step takes its token before its value.",
                "Step: Method Step returns void and takes a token: its work is over when it returns, so there is nothing to cancel.",
                "first: Method Step gives its token a default value.",
                "second: Method Step gives its token a default value.",
            ]
        },
        {
            "void Step(CancellationToken cancellation = default);",
            [
                "cancellation: Method Step returns void and takes a token: its work is over when it returns, so there is nothing to cancel.",
                "cancellation: Method Step gives its token a default value.",
            ]
        },
        { "Task Step(CancellationToken first, CancellationToken second, CancellationToken third);", ["Step: Method Step takes more than one token."] },
    };

    [Theory]
    [MemberData(nameof(TokenCauses))]
    public void Each_cause_of_a_methods_tokens_is_one_problem_in_one_build(string member, string[] expected)
    {
        var source = Base.Replace("void Save();", member + "\n    void Save();", StringComparison.Ordinal);

        var (model, problems) = Build(Compile(source), "Base.IScreen");

        Assert.Null(model);
        var tokens = problems.Where(problem => problem.Rule == "OAHU014").ToArray();
        Assert.Equal(
            expected,
            tokens.Select(problem => $"{problem.Symbol.Name}: {problem.Message[..(problem.Message.IndexOf(". A Task method", StringComparison.Ordinal) + 1)]}"));
        Assert.All(tokens, problem => Assert.EndsWith(
            ". A Task method may take one CancellationToken, as its last parameter, with no default value.", problem.Message, StringComparison.Ordinal));
    }

    // A nullable stream, what its message says to write in its place, and what a reader might write and should not.
    // The message says to make the value nullable only where that gives a stream: not for a keyed list, not for
    // OahuUnit, which is never nullable, and not where the value is nullable already. A keyed list whose row is nullable
    // is told to write the row without its `?`.
    public static TheoryData<string, string, string, string?> NullableStreams => new()
    {
        {
            "IOahuState<int>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: for a value that may be absent, make the value nullable, as in IOahuState<T?>.",
            "IOahuState<int?> Shown { get; }", null
        },
        {
            "IOahuEditable<string>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: for a value that may be absent, make the value nullable, as in IOahuEditable<T?>.",
            "IOahuEditable<string?> Shown { get; }", null
        },
        {
            "IOahuEvents<Row>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: for a value that may be absent, make the value nullable, as in IOahuEvents<T?>.",
            "IOahuEvents<Row?> Shown { get; }", null
        },
        {
            "IOahuKeyedList<Row>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: write IOahuKeyedList<T>, without the `?`.",
            "IOahuKeyedList<Row> Shown { get; }", "IOahuKeyedList<Row?> Shown { get; }"
        },
        {
            "IOahuEvents<OahuUnit>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: write IOahuEvents<T>, without the `?`.",
            "IOahuEvents<OahuUnit> Shown { get; }", null
        },
        {
            "IOahuState<int?>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: write IOahuState<T>, without the `?`.",
            "IOahuState<int?> Shown { get; }", null
        },
        {
            "IOahuEditable<string?>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: write IOahuEditable<T>, without the `?`.",
            "IOahuEditable<string?> Shown { get; }", null
        },
        {
            "IOahuEvents<Row?>? Shown { get; }",
            "Stream Shown is nullable. A stream is never null: write IOahuEvents<T>, without the `?`.",
            "IOahuEvents<Row?> Shown { get; }", null
        },
        {
            "IOahuKeyedList<Row?> Shown { get; }",
            "Keyed list Shown's row is nullable. A row is never null: write the row's type without the `?`, and remove a row from the list rather than make it null.",
            "IOahuKeyedList<Row> Shown { get; }", null
        },
    };

    // The message says what to write, so what it says is checked to be a stream: it compiles with no warning and the
    // model reads it, and no value in it is an OahuUnit that is nullable. Where the message says only to take the `?`
    // away, what is written is the stream as it was without it, or, for a keyed list's row, the row without it. A keyed
    // list's row with the `?` in the stream's place is what the compiler warns of in the last column, so that message
    // does not say to move it there.
    [Theory]
    [MemberData(nameof(NullableStreams))]
    public void A_nullable_stream_is_a_problem_and_what_its_message_says_to_write_is_a_stream(
        string stream, string message, string written, string? notWritten)
    {
        string Source(string member) =>
            "using AdamE.Oahu;\nnamespace Rows;\n[OahuContract]\npublic interface IScreen { " + member + " }\n" +
            "public sealed record Row(string Key) : IOahuKeyed;\n";

        var (model, problems) = Build(Compile(Source(stream)), "Rows.IScreen");

        Assert.Null(model);
        Assert.Equal(message, Assert.Single(problems).Message);
        if (!message.Contains("<T?>", StringComparison.Ordinal))
        {
            var without = stream.Contains(">? Shown", StringComparison.Ordinal) ? ">? Shown" : "?> Shown";
            Assert.Equal(stream.Replace(without, "> Shown", StringComparison.Ordinal), written);
        }

        var corrected = Compile(Source(written));
        Assert.Empty(corrected.GetDiagnostics(TestContext.Current.CancellationToken));
        var (read, none) = Build(corrected, "Rows.IScreen");
        Assert.Empty(none);
        var shown = Assert.Single(read!.Streams);
        Assert.Equal("Shown", shown.Name);
        Assert.False(shown.Type is { Kind: ValueKind.Unit, IsNullable: true });

        if (notWritten is not null)
        {
            Assert.Contains(
                Compile(Source(notWritten)).GetDiagnostics(TestContext.Current.CancellationToken),
                diagnostic => diagnostic.Id == "CS8631");
        }
    }

    // A type with the contract's native name is the first of its name that the contract reaches, and is one problem. A
    // second type of that name is another, against the first.
    [Fact]
    public void A_type_with_the_contracts_native_name_is_one_problem_and_a_second_type_of_that_name_another()
    {
        var (model, problems) = Build(
            Compile(
                "using AdamE.Oahu;\nnamespace Names;\n[OahuContract]\npublic interface IScreen { IOahuState<Query> Shown { get; } }\n" +
                "public sealed record Query(Screen One, SCREEN Two);\npublic sealed record Screen(int Count);\npublic enum SCREEN { One }\n"),
            "Names.IScreen");

        Assert.Null(model);
        Assert.Equal(
            [
                (ContractRules.TypeNames, "Shown",
                    "Contract Names.IScreen uses the type Names.Screen, whose name is the contract's native name Screen compared " +
                    "ignoring letter case and underscores. The contract's native model and the types it uses are in one " +
                    "generated module: rename the type or the interface."),
                (ContractRules.TypeNames, "Shown",
                    "Contract Names.IScreen uses the types Names.Screen and Names.SCREEN, whose names are equal compared ignoring " +
                    "letter case and underscores. Native code names a type by its name alone: rename one."),
            ],
            problems.Select(problem => (problem.Rule, problem.Symbol.Name, problem.Message)));
    }

    // The compiler only warns of a keyed list whose row is nullable, and with nullable reference types disabled it warns
    // of the `?` and not of the row. The model refuses the row either way, and a list that is nullable as well as its row
    // has both problems.
    [Fact]
    public void A_keyed_list_whose_row_is_nullable_is_a_problem_whatever_the_compiler_says()
    {
        const string Row = "Keyed list Shown's row is nullable. A row is never null: write the row's type without the `?`, " +
            "and remove a row from the list rather than make it null.";
        string Source(string member, bool nullable) =>
            (nullable ? "" : "#nullable disable\n") +
            "using AdamE.Oahu;\nnamespace Rows;\n[OahuContract]\npublic interface IScreen { " + member + " }\n" +
            "public sealed record Row(string Key) : IOahuKeyed;\n";

        var disabled = Compile(Source("IOahuKeyedList<Row?> Shown { get; }", nullable: false));
        Assert.Contains(disabled.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Id == "CS8632");
        Assert.DoesNotContain(disabled.GetDiagnostics(TestContext.Current.CancellationToken), diagnostic => diagnostic.Id == "CS8631");
        var (model, problems) = Build(disabled, "Rows.IScreen");
        Assert.Null(model);
        var problem = Assert.Single(problems, problem => problem.Rule != ContractRules.NullableReferenceTypes);
        Assert.Equal((ContractRules.StreamShape, "Shown", Row), (problem.Rule, problem.Symbol.Name, problem.Message));

        // With nullable reference types disabled, the row and the contract are refused for it as well.
        Assert.Equal(
            ["Row", "IScreen"],
            problems.Where(problem => problem.Rule == ContractRules.NullableReferenceTypes).Select(problem => problem.Symbol.Name));

        (model, problems) = Build(Compile(Source("IOahuKeyedList<Row?>? Shown { get; }", nullable: true)), "Rows.IScreen");
        Assert.Null(model);
        Assert.Equal(
            [
                (ContractRules.StreamShape, "Shown", "Stream Shown is nullable. A stream is never null: write IOahuKeyedList<T>, without the `?`."),
                (ContractRules.StreamShape, "Shown", Row),
            ],
            problems.Select(problem => (problem.Rule, problem.Symbol.Name, problem.Message)));
    }

    // A row is a record or a union that implements IOahuKeyed, and it is one whatever uses it: native code gives a row
    // its identity from its key, and a type has one native declaration. So its line says keyed where the row is only a
    // state's value, an events stream's, a list's item or a method's, and where it implements the interface through
    // another. The line of a type that is no row does not: a record with a Key that does not implement the interface,
    // a union of which only a case does, and an enum.
    [Fact]
    public void A_record_or_union_that_implements_IOahuKeyed_is_keyed_in_its_line_whatever_uses_it()
    {
        const string Source = """
            using AdamE.Oahu;

            namespace Rows;

            [OahuContract]
            public interface IScreen
            {
                IOahuState<Plain> Plain { get; }
                IOahuState<Row> Row { get; }
                IOahuEvents<Small?> Small { get; }
                void Pick(Choice choice);
                IOahuState<Loose> Loose { get; }
                IOahuState<Mood> Mood { get; }
                IOahuKeyedList<Row> Rows { get; }
            }

            public sealed record Plain(string Key);

            public sealed record Row(string Key, OahuList<Small> Smalls) : IOahuKeyed;

            public interface IHasKey : IOahuKeyed;

            public readonly record struct Small(string Key) : IHasKey;

            public abstract record Choice(string Key) : IOahuKeyed
            {
                public sealed record One(string Key) : Choice(Key);
                public sealed record Two(string Key, int Count) : Choice(Key);
            }

            public abstract record Loose
            {
                public sealed record Only(string Key) : Loose, IOahuKeyed;
            }

            public enum Mood { Calm }
            """;
        const string Signature = """
            oahu 4 contract Screen
            stream 0 state Plain: Plain
            stream 1 state Row: Row
            stream 2 events Small: Small?
            stream 3 state Loose: Loose
            stream 4 state Mood: Mood
            stream 5 list Rows: Row
            member 0 method Pick(choice: Choice)
            type Plain = record {Key: string}
            type Row = keyed record {Key: string, Smalls: list<Small>}
            type Small = keyed record {Key: string}
            type Loose = union {Only {Key: string}}
            type Mood = enum {Calm}
            type Choice = keyed union {One {Key: string}, Two {Key: string, Count: int}}
            """;

        foreach (var model in Readings(Source))
        {
            Assert.Equal(Signature, model.Signature);
            Assert.Equal(
                [("Plain", false), ("Row", true), ("Small", true), ("Loose", false), ("Mood", false), ("Choice", true)],
                model.Types.Select(type => (type.Name, type.IsKeyed)));
        }
    }

    // The vector the set keeps of that: one record twice as a state's value, a row the second time. The two types'
    // lines are one under the other and differ in the type's name and the word keyed, and in nothing else.
    [Fact]
    public void The_vector_of_a_record_and_a_row_has_two_lines_that_differ_in_the_name_and_the_word_keyed()
    {
        static string[] Lines(string file) =>
            File.ReadAllText(Path.Combine(VectorsDirectory, "states-of-a-record-and-a-row", file)).TrimEnd('\n').Split('\n');

        var signature = Lines("signature.txt");

        Assert.Equal("type Item = record {Key: string}", signature[^2]);
        Assert.Equal("type ItemRow = keyed record {Key: string}", signature[^1]);
        Assert.Equal(signature[^1], signature[^2].Replace("Item = record", "ItemRow = keyed record", StringComparison.Ordinal));

        // In C# too the two records differ in the name and in what the second implements.
        var declared = Lines("Contract.cs").Where(line => line.StartsWith("public sealed record ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["public sealed record Item(string Key);", "public sealed record ItemRow(string Key) : IOahuKeyed;"], declared);
    }

    [Fact]
    public void A_contract_that_extends_an_interface_is_a_problem_and_there_is_no_model()
    {
        var source = Base.Replace("public interface IScreen", "public interface IScreen : IShared", StringComparison.Ordinal) +
            "\npublic interface IShared { IOahuState<int> Count { get; } void Reset(); }";

        var (model, problems) = Build(Compile(source), "Base.IScreen");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal("OAHU007", problem.Rule);
        Assert.StartsWith("Contract IScreen extends Base.IShared.", problem.Message, StringComparison.Ordinal);
    }

    // The values a contract is read with are made from the compilation the contract is taken from. An editor makes a
    // new compilation at every keystroke, and values kept from the one before know none of its symbols, so a contract
    // read with them would be read wrongly without a word. It is refused instead.
    [Fact]
    public void A_contract_is_not_read_with_the_values_of_another_compilation_of_the_same_source()
    {
        var before = Compile(Base);
        var after = before.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("// A keystroke.", cancellationToken: TestContext.Current.CancellationToken));
        var contract = after.GetTypeByMetadataName("Base.IScreen")!;

        Assert.Throws<ArgumentException>(
            "contract",
            () => ContractModelBuilder.Build(contract, ContractValues.Create(before)!, TestContext.Current.CancellationToken));
        Assert.NotNull(ContractModelBuilder.Build(contract, ContractValues.Create(after)!, TestContext.Current.CancellationToken).Model);
    }

    // The half of each test that reads compiled types reads every type from the assembly, and none from source. A
    // reference assembly says that it is one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Over_compiled_types_only_the_contract_is_in_source(bool reference)
    {
        var over = OverCompiledTypes(Base, reference);

        Assert.Equal(["IScreen"], over.SourceModule.GlobalNamespace.GetMembersRecursive().Select(type => type.Name));
        Assert.False(over.GetTypeByMetadataName("Base.IScreen")!.DeclaringSyntaxReferences.IsEmpty);
        Assert.Equal(
            reference,
            over.GetTypeByMetadataName("Base.Person")!.ContainingAssembly.GetAttributes()
                .Any(attribute => attribute.AttributeClass?.Name == "ReferenceAssemblyAttribute"));
        Assert.Equal(["Person", "Mood", "Pet", "Query"], FromSource(Base).Types.Select(type => type.Name));
        Assert.All(
            FromSource(Base).Types,
            type => Assert.True(over.GetTypeByMetadataName("Base." + type.Name)!.Locations.All(location => location.IsInMetadata)));
    }

    // Only the compilation that declares a contract reads it. A compiled assembly does not show a private member of an
    // interface to another assembly, so a contract read from one could be numbered otherwise than it was in source. A
    // referenced project's contract is another compilation's too, though it has syntax, as it does in an editor. A
    // reference assembly, which is what a build hands the compiler for a referenced project, is refused as the
    // assembly it stands for is.
    [Theory]
    [InlineData("project")]
    [InlineData("assembly")]
    [InlineData("reference assembly")]
    public void A_contract_of_another_assembly_is_not_read(string referenced)
    {
        var asProject = referenced == "project";
        var reference = referenced == "reference assembly";
        var declaring = Compile(Base);
        using var image = new MemoryStream();
        Assert.True(declaring.Emit(
            image,
            options: new EmitOptions(metadataOnly: reference, includePrivateMembers: !reference),
            cancellationToken: TestContext.Current.CancellationToken).Success);
        var referencing = Compile(
            "Referencing",
            [.. References, asProject ? declaring.ToMetadataReference() : MetadataReference.CreateFromImage(image.ToArray())]);
        Assert.Equal(asProject, !referencing.GetTypeByMetadataName("Base.IScreen")!.DeclaringSyntaxReferences.IsEmpty);
        Assert.Equal(
            reference,
            referencing.GetTypeByMetadataName("Base.IScreen")!.ContainingAssembly.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.Name == nameof(System.Runtime.CompilerServices.ReferenceAssemblyAttribute)));

        var refused = Assert.Throws<ArgumentException>("contract", () => Build(referencing, "Base.IScreen"));

        Assert.StartsWith(
            "Contract Base.IScreen is declared in the assembly Contracts, not in the compilation being read. A contract " +
            "is read in the compilation that declares it.",
            refused.Message,
            StringComparison.Ordinal);
        Assert.NotNull(Build(declaring, "Base.IScreen").Model);
    }

    // One type for each link, numbered by {0}, whose field is of the next, numbered by {1}, and its line in the signature.
    public static TheoryData<string, string, string> Chains => new()
    {
        { "records through a field", "public sealed record T{0}(T{1} Next);", "type T{0} = record {{Next: T{1}}}" },
        { "records through a nullable field", "public sealed record T{0}(T{1}? Next);", "type T{0} = record {{Next: T{1}?}}" },
        { "records through a list's items", "public sealed record T{0}(OahuList<T{1}> Items);", "type T{0} = record {{Items: list<T{1}>}}" },
        {
            "unions through a case's field",
            "public abstract record T{0} {{ public sealed record Stop : T{0}; public sealed record More(T{1} Next) : T{0}; }}",
            "type T{0} = union {{Stop {{}}, More {{Next: T{1}}}}}"
        },
    };

    // The model walks the types with a stack of its own. One call inside another for each type would run the thread
    // out of stack on a long chain, and that ends the compiler's process. The thread here has a stack of 128 KiB, so
    // that the chain is too long for it whatever stack the platform gives a thread. A stack overflow cannot be caught:
    // if the walk goes back to a call for each type, these tests do not fail by name. The test host dies with "Stack
    // overflow" and the run ends with an exit code and fewer tests than it has, so look here when it does.
    [Theory]
    [MemberData(nameof(Chains))]
    public void A_chain_of_types_too_long_for_the_stack_is_read_in_source_and_from_a_compiled_assembly(
        string chain, string link, string line)
    {
        const int Length = 1_500;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        // A null top value lets the required-field chain fit on the wire while every field remains required.
        var top = chain == "records through a field" ? "T0?" : "T0";
        var source = new System.Text.StringBuilder(
            $"using AdamE.Oahu;\nnamespace Deep;\n[OahuContract]\npublic interface IDeep {{ IOahuState<{top}> Top {{ get; }} }}\n");
        var signature = new System.Text.StringBuilder($"oahu 4 contract Deep\nstream 0 state Top: {top}\n");
        for (var i = 0; i < Length; i++)
        {
            source.AppendFormat(culture, link, i, i + 1).Append('\n');
            signature.AppendFormat(culture, line, i, i + 1).Append('\n');
        }

        source.Append(culture, $"public sealed record T{Length}(int End);\n");
        signature.Append(culture, $"type T{Length} = record {{End: int}}");

        Assert.NotEmpty(chain);
        foreach (var compilation in new[] { Compile(source.ToString()), OverCompiledTypes(source.ToString()) })
        {
            var (actual, problems) = OnASmallStack(() =>
            {
                var result = Build(compilation, "Deep.IDeep");
                return (result.Model?.Signature, result.Problems);
            });

            Assert.Empty(problems);
            Assert.Equal(signature.ToString(), actual);
        }
    }

    [Fact]
    public void An_editable_over_a_long_referenced_record_chain_builds_both_codecs_on_a_small_stack()
    {
        const int length = 1_500;
        var records = string.Concat(Enumerable.Range(0, length).Select(i => $"public sealed record T{i}(T{i + 1} Next);\n"));
        var compilation = OverCompiledTypes("using AdamE.Oahu;\nnamespace Deep;\n" +
            "[OahuContract] public interface IDeep { IOahuEditable<T0?> Top { get; } }\n" +
            records + $"public sealed record T{length}(int End);");

        var text = OnASmallStack(() =>
        {
            var (model, problems) = Build(compilation, "Deep.IDeep");
            Assert.Empty(problems);
            return ExporterEmitter.Emit(model!);
        });

        Assert.Contains($" WriteT{length}(", text, StringComparison.Ordinal);
        Assert.Contains($" ReadT{length}(", text, StringComparison.Ordinal);
    }

    internal static T OnASmallStack<T>(Func<T> read)
    {
        T result = default!;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? thrown = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = read();
                }
                catch (Exception exception)
                {
                    thrown = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception);
                }
            },
            maxStackSize: 128 * 1024);
        thread.Start();
        thread.Join();
        thrown?.Throw();
        return result;
    }

    [Fact]
    public void The_model_says_which_methods_return_a_Task_whatever_their_token()
    {
        var model = FromSource(Base.Replace("Task Find(Query query);", "Task Find(Query query, CancellationToken cancellation);",
            StringComparison.Ordinal));

        var find = Assert.Single(model.Members, member => member.Name == "Find");
        Assert.True(find.ReturnsTask);
        var save = Assert.Single(model.Members, member => member.Name == "Save");
        Assert.False(save.ReturnsTask);
        var title = Assert.Single(model.Members, member => member.Kind == MemberKind.Edit);
        Assert.Equal(1, title.EditedStream);
        Assert.False(title.ReturnsTask);
    }

    // A method of one name and one value is written with "task" after its parentheses when it returns a Task, and
    // without when it returns void, so the two have other signatures and other hashes. The token is not written either
    // way, and each signature is read back into a model that says what the method returns.
    [Fact]
    public void A_method_that_returns_a_Task_and_the_same_method_that_returns_void_have_other_signatures()
    {
        var task = FromSource(Base);
        var token = FromSource(Base.Replace("Task Find(Query query);", "Task Find(Query query, CancellationToken cancellation);",
            StringComparison.Ordinal));
        var @void = FromSource(Base.Replace("Task Find(Query query);", "void Find(Query query);", StringComparison.Ordinal));

        Assert.Contains("member 3 method Find(query: Query) task", task.Signature.Split('\n'));
        Assert.Contains("member 3 method Find(query: Query)", @void.Signature.Split('\n'));
        Assert.Equal(task.Signature.Replace(" task", "", StringComparison.Ordinal), @void.Signature);
        Assert.NotEqual(task.Hash, @void.Hash);
        Assert.Equal(task.Signature, token.Signature);
        Assert.Equal(task.Hash, token.Hash);

        var readTask = ContractSignature.Parse(task.Signature).Model!;
        var readVoid = ContractSignature.Parse(@void.Signature).Model!;
        Assert.True(Assert.Single(readTask.Members, member => member.Name == "Find").ReturnsTask);
        Assert.False(Assert.Single(readVoid.Members, member => member.Name == "Find").ReturnsTask);
        Assert.Equal(task.Signature, readTask.Signature);
        Assert.Equal(@void.Signature, readVoid.Signature);
    }

    // Every fact of the model that is text, a number, a flag or a list of names, found by reflection from ContractModel,
    // so that a fact added later is checked without a row here. What a fact is for is said by its mark alone.
    public static TheoryData<string> Facts =>
    [
        .. ModelRecords().SelectMany(type => PrimaryConstructor(type)!.GetParameters()
            .Where(parameter => IsTextNumberOrFlag(parameter.ParameterType) || parameter.ParameterType == typeof(EquatableArray<string>))
            .Select(parameter => $"{type.Name}.{parameter.Name}")).Order(StringComparer.Ordinal),
    ];

    // A fact marked [CSharpOnly] is the C# generator's alone: changing it leaves the signature and the hash as they
    // are. Any other fact is one native code is generated from: changing it changes the signature. So a fact cannot
    // be added to the model without saying which it is, and cannot be said to be one and behave as the other. What
    // kind a stream, a member, a value or a type is, and what a record or a list holds, are in the rows of the
    // theories above. Base has every one of the model's records.
    [Theory]
    [MemberData(nameof(Facts))]
    public void A_fact_is_in_the_signature_unless_it_is_marked_as_the_CSharp_generators_alone(string fact)
    {
        var names = fact.Split('.');
        var property = ModelRecords().Single(type => type.Name == names[0]).GetProperty(names[1])!;
        var model = FromSource(Base);

        var changed = (ContractModel)Rewrite(model, property, value => value switch
        {
            string text => text + "X",
            bool flag => !flag,
            int number => number + 1,
            EquatableArray<string> names => (EquatableArray<string>)ImmutableArray.CreateRange(names.Append("X")),
            _ => throw new InvalidOperationException($"Say how to change {fact}."),
        });

        Assert.False(model.Equals(changed), $"{fact} is not in the model read from Base, or the model's equality leaves it out.");
        if (property.IsDefined(typeof(CSharpOnlyAttribute)))
        {
            Assert.Equal(model.Signature, changed.Signature);
            Assert.Equal(model.Hash, changed.Hash);
        }
        else
        {
            Assert.NotEqual(model.Signature, changed.Signature);
        }
    }

    [Fact]
    public void The_facts_marked_as_the_CSharp_generators_alone_are_the_ones_the_page_lists() =>
        Assert.Equal(
            [
                "CaseModel.QualifiedName", "ContractModel.ExternAliases", "ContractModel.InputFiles", "ContractModel.IsPublic", "ContractModel.Namespace", "ContractModel.QualifiedName",
                "NamedTypeModel.IsValueType", "NamedTypeModel.QualifiedName",
            ],
            typeof(ContractModel).Assembly.GetTypes()
                .SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
                .Where(property => property.IsDefined(typeof(CSharpOnlyAttribute)))
                .Select(property => $"{property.DeclaringType!.Name}.{property.Name}").Order(StringComparer.Ordinal));

    private static bool IsTextNumberOrFlag(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type) is var fact && (fact == typeof(string) || fact == typeof(bool) || fact == typeof(int));

    // The model's records, found from ContractModel through what each holds. Anything a record holds that is not text,
    // a number, a flag, an enum, another of the records or an array of those fails here: a symbol would keep a whole
    // compilation alive and never equal the next run's, and an array of the framework's equals only itself.
    private static HashSet<Type> ModelRecords()
    {
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>([typeof(ContractModel)]);
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            if (!seen.Add(type))
                continue;

            var constructor = PrimaryConstructor(type);
            Assert.True(constructor is not null, $"{type} is not one of the model's records.");
            Assert.True(typeof(IEquatable<>).MakeGenericType(type).IsAssignableFrom(type), $"{type.Name} is not a record.");
            foreach (var parameter in constructor!.GetParameters())
            {
                var fact = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
                if (fact.IsGenericType && fact.GetGenericTypeDefinition() == typeof(EquatableArray<>))
                    fact = fact.GetGenericArguments()[0];
                if (IsTextNumberOrFlag(fact) || fact.IsEnum)
                    continue;

                Assert.True(PrimaryConstructor(fact) is not null,
                    $"{type.Name}.{parameter.Name} is a {parameter.ParameterType}, which does not compare by value.");
                pending.Push(fact);
            }
        }

        return seen;
    }

    // A copy of a part of a model in which one property of every record that has it is changed.
    private static object Rewrite(object node, PropertyInfo target, Func<object, object> change)
    {
        var type = node.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EquatableArray<>))
        {
            var items = ((System.Collections.IEnumerable)node).Cast<object>().Select(item => Rewrite(item, target, change));
            return typeof(ContractModelTests).GetMethod(nameof(ArrayOf), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(null, [items])!;
        }

        if (PrimaryConstructor(type) is not { } constructor)
            return node;

        return constructor.Invoke([.. constructor.GetParameters().Select(parameter =>
        {
            var property = type.GetProperty(parameter.Name!)!;
            var value = property.GetValue(node);
            if (value is not null)
                value = Rewrite(value, target, change);
            return value is not null && property.DeclaringType == target.DeclaringType && property.Name == target.Name
                ? change(value)
                : value;
        })]);
    }

    private static object ArrayOf<T>(IEnumerable<object> items)
        where T : IEquatable<T> => new EquatableArray<T>([.. items.Cast<T>()]);

    // The constructor of one of the model's records that takes its facts, or null for any other type.
    private static ConstructorInfo? PrimaryConstructor(Type type) =>
        type.Namespace == typeof(ContractModel).Namespace && type.IsClass
            ? type.GetConstructors().SingleOrDefault(constructor => constructor.GetParameters().Length > 0)
            : null;

    // An incremental generator keeps the model between runs and generates again only when it changes. So the model
    // holds nothing that does not compare by value: ModelRecords fails on anything that does not.
    [Fact]
    public void Every_fact_of_the_model_compares_by_value() => Assert.Equal(8, ModelRecords().Count);

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Two_readings_of_a_contract_give_equal_models(string vector)
    {
        var source = File.ReadAllText(Path.Combine(VectorsDirectory, vector, "Contract.cs"));
        var model = FromSource(source);

        var readings = Readings(source);
        foreach (var again in readings)
            AssertSameReading(model, again);

        Assert.False(model.Equals(FromSource(Base)));

        static void AssertSameReading(ContractModel expected, ContractModel again)
        {
            Assert.NotSame(expected, again);
            Assert.Equal(expected, again);
            Assert.Equal(expected.GetHashCode(), again.GetHashCode());
        }
    }

    [Fact]
    public void A_type_has_the_name_generated_CSharp_writes_and_whether_it_is_a_value_type()
    {
        const string Source = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IGlobal
            {
                IOahuState<Top> Top { get; }
                IOahuState<App.Deep.Mood?> Mood { get; }
                IOahuState<App.Deep.Point?> Point { get; }
                IOahuState<App.Deep.Shape> Shape { get; }
                IOahuState<@namespace.@class.Inner> Inner { get; }
            }

            public sealed record Top(int Number);

            namespace App.Deep
            {
                public enum Mood { Calm, Busy }

                public readonly record struct Point(double X, double Y);

                public abstract record Shape
                {
                    public sealed record Circle(double Radius) : Shape;
                    public sealed record Nothing : Shape;
                }
            }

            namespace @namespace
            {
                public static class @class
                {
                    public sealed record Inner(int Number);
                }
            }
            """;

        foreach (var model in Readings(Source))
        {
            Assert.Equal("global::IGlobal", model.QualifiedName);
            Assert.Equal("", model.Namespace);
            Assert.True(model.IsPublic);
            Assert.Equal(
                [
                    ("Top", "global::Top", false),
                    ("Mood", "global::App.Deep.Mood", true),
                    ("Point", "global::App.Deep.Point", true),
                    ("Shape", "global::App.Deep.Shape", false),
                    ("Inner", "global::@namespace.@class.Inner", false),
                ],
                model.Types.Select(type => (type.Name, type.QualifiedName, type.IsValueType)));
            Assert.Equal(
                ["global::App.Deep.Shape.Circle", "global::App.Deep.Shape.Nothing"],
                model.Types[3].Cases.Select(@case => @case.QualifiedName));
        }
    }

    [Theory]
    [InlineData("namespace App.Screens { [OahuContract] public interface IScreen { } }", "App.Screens", true)]
    [InlineData("namespace App.Screens { [OahuContract] internal interface IScreen { } }", "App.Screens", false)]
    [InlineData("namespace App { public static class Outer { [OahuContract] public interface IScreen { } } }", "App", true)]
    [InlineData("namespace App { internal static class Outer { [OahuContract] public interface IScreen { } } }", "App", false)]
    [InlineData("namespace App { public static class Outer { [OahuContract] internal interface IScreen { } } }", "App", false)]
    [InlineData("namespace @namespace.Deep.@class { [OahuContract] public interface IScreen { } }", "@namespace.Deep.@class", true)]
    [InlineData("public static class Outer { [OahuContract] public interface IScreen { } }", "", true)]
    public void A_contract_has_its_namespace_as_generated_CSharp_writes_it_and_whether_it_is_public(
        string declaration, string space, bool isPublic)
    {
        var model = FromSource("using AdamE.Oahu;\n" + declaration);

        Assert.Equal(space, model.Namespace);
        Assert.Equal(isPublic, model.IsPublic);
        Assert.Equal("Screen", model.NativeName);
    }

    // A type declared under a framework type's name, beside the contract or in an assembly it refers to, is a record.
    // The model looks the framework's types up in the framework: a compilation looks a name up in its own assembly
    // first.
    public static TheoryData<string, string, string> Shadows => new()
    {
        {
            "System", "TimeSpan", """
            oahu 4 contract Clock
            stream 0 state Lap: Lap
            member 0 method Wait() task
            type Lap = record {Elapsed: TimeSpan, At: instant}
            type TimeSpan = record {Label: string}
            """
        },
        {
            "System", "DateTimeOffset", """
            oahu 4 contract Clock
            stream 0 state Lap: Lap
            member 0 method Wait() task
            type Lap = record {Elapsed: duration, At: DateTimeOffset}
            type DateTimeOffset = record {Label: string}
            """
        },
        {
            "System.Threading", "CancellationToken", """
            oahu 4 contract Clock
            stream 0 state Lap: Lap
            member 0 method Wait(until: CancellationToken) task
            type Lap = record {Elapsed: duration, At: instant}
            type CancellationToken = record {Label: string}
            """
        },
    };

    [Theory]
    [MemberData(nameof(Shadows))]
    public void A_record_named_like_a_framework_type_is_a_record_in_source_and_from_a_compiled_assembly(
        string space, string name, string signature)
    {
        var source = $$"""
            using AdamE.Oahu;

            namespace Shadow
            {
                [OahuContract]
                public interface IClock
                {
                    IOahuState<Lap> Lap { get; }
                    System.Threading.Tasks.Task Wait(System.Threading.CancellationToken until);
                }

                public sealed record Lap(System.TimeSpan Elapsed, System.DateTimeOffset At);
            }

            namespace {{space}}
            {
                public sealed record {{name}}(string Label);
            }
            """;

        Assert.Equal(signature, FromSource(source).Signature);

        // The contract itself names CancellationToken, and source that names a type two references declare does not
        // compile. The other two are reached through Lap, which names its own assembly's type. But global:: reaches the
        // framework's type of that full name too, so generated C# has no name for it, and that is the problem.
        if (name != "CancellationToken")
        {
            var (model, problems) = Build(OverCompiledTypes(source), "Shadow.IClock");
            Assert.Null(model);
            Assert.Equal([(ContractRules.QualifiedNames, $"{space}.{name}")], problems.Select(problem => (problem.Rule, problem.Symbol.ToDisplayString())));
        }
    }

    // A contract of days and times of day wherever a value may be: a state, an editable, an events stream, a row's
    // field, a record's field, a method's value, nullable and in a list. The generator's tests run its exporter.
    internal const string DaysAndTimesSource = """
        using System;
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Calendar;

        [OahuContract]
        public interface IPlannerViewModel
        {
            IOahuState<DateOnly> Today { get; }
            IOahuEditable<TimeOnly?> Alarm { get; }
            IOahuEvents<OahuList<DateOnly>> Holidays { get; }
            IOahuKeyedList<Slot> Slots { get; }
            IOahuState<Plan> Plan { get; }
            Task Move(DateOnly? to);
            void Ring(OahuList<TimeOnly?> at);
        }

        public sealed record Slot(string Key, DateOnly Day, TimeOnly Starts) : IOahuKeyed;

        public readonly record struct Plan(DateOnly? Due, OahuList<TimeOnly> Times);
        """;

    [Fact]
    public void A_DateOnly_is_a_day_and_a_TimeOnly_a_time_wherever_a_value_may_be()
    {
        const string Signature = """
            oahu 4 contract PlannerViewModel
            stream 0 state Today: day
            stream 1 editable Alarm: time?
            stream 2 events Holidays: list<day>
            stream 3 list Slots: Slot
            stream 4 state Plan: Plan
            member 0 edit Alarm: stream 1
            member 1 method Move(to: day?) task
            member 2 method Ring(at: list<time?>)
            type Slot = keyed record {Key: string, Day: day, Starts: time}
            type Plan = record {Due: day?, Times: list<time>}
            """;

        Assert.All(Readings(DaysAndTimesSource), model => Assert.Equal(Signature, model.Signature));
        var model = FromSource(DaysAndTimesSource);
        Assert.Equal(new ValueTypeModel(ValueKind.Day, false), model.Streams[0].Type);
        Assert.Equal(new ValueTypeModel(ValueKind.Time, true), model.Streams[1].Type);
        var (read, problem) = ContractSignature.Parse(Signature);
        Assert.Null(problem);
        Assert.Equal(Signature, read!.Signature);
        Assert.Equal(model.Streams, read.Streams);
    }

    // A contract of bytes wherever a value may be: a state, an editable, an events stream, a row's field, a record's
    // field, a union case's field, a method's value, nullable and in a list. The generator's tests run its exporter.
    internal const string BytesSource = """
        using System.Threading.Tasks;
        using AdamE.Oahu;

        namespace Album;

        [OahuContract]
        public interface IAlbumViewModel
        {
            IOahuState<OahuBytes> Photo { get; }
            IOahuEditable<OahuBytes?> Draft { get; }
            IOahuEvents<OahuList<OahuBytes>> Received { get; }
            IOahuKeyedList<Picture> Pictures { get; }
            IOahuState<Upload> Upload { get; }
            Task Attach(OahuBytes? content);
            void Send(OahuList<OahuBytes?> parts);
        }

        public sealed record Picture(string Key, OahuBytes Thumbnail) : IOahuKeyed;

        public abstract record Upload
        {
            public sealed record Idle : Upload;

            public sealed record Sending(OahuBytes Content, OahuBytes? Preview) : Upload;
        }
        """;

    [Fact]
    public void An_OahuBytes_is_bytes_wherever_a_value_may_be()
    {
        const string Signature = """
            oahu 4 contract AlbumViewModel
            stream 0 state Photo: bytes
            stream 1 editable Draft: bytes?
            stream 2 events Received: list<bytes>
            stream 3 list Pictures: Picture
            stream 4 state Upload: Upload
            member 0 edit Draft: stream 1
            member 1 method Attach(content: bytes?) task
            member 2 method Send(parts: list<bytes?>)
            type Picture = keyed record {Key: string, Thumbnail: bytes}
            type Upload = union {Idle {}, Sending {Content: bytes, Preview: bytes?}}
            """;

        Assert.All(Readings(BytesSource), model => Assert.Equal(Signature, model.Signature));
        var model = FromSource(BytesSource);
        Assert.Equal(new ValueTypeModel(ValueKind.Bytes, false), model.Streams[0].Type);
        Assert.Equal(new ValueTypeModel(ValueKind.Bytes, true), model.Streams[1].Type);
        var (read, problem) = ContractSignature.Parse(Signature);
        Assert.Null(problem);
        Assert.Equal(Signature, read!.Signature);
        Assert.Equal(model.Streams, read.Streams);
    }

    // Binary data in a shape the wire format has no word for is refused as a value, wherever it is, and the message
    // names the type that holds it: an array of bytes, a memory of them, read-only or not, or an OahuList of bytes,
    // each also nullable, which the message names without its `?`. A lone byte is no value either, but not binary data.
    [Theory]
    [InlineData("IOahuState<byte[]> Data { get; }", "byte[]")]
    [InlineData("IOahuState<byte[]?> Data { get; }", "byte[]")]
    [InlineData("IOahuState<System.ReadOnlyMemory<byte>> Data { get; }", "System.ReadOnlyMemory<byte>")]
    [InlineData("IOahuState<System.ReadOnlyMemory<byte>?> Data { get; }", "System.ReadOnlyMemory<byte>")]
    [InlineData("IOahuState<System.Memory<byte>> Data { get; }", "System.Memory<byte>")]
    [InlineData("IOahuState<System.Memory<byte>?> Data { get; }", "System.Memory<byte>")]
    [InlineData("IOahuState<OahuList<byte>> Data { get; }", "AdamE.Oahu.OahuList<byte>")]
    [InlineData("IOahuState<OahuList<byte>?> Data { get; }", "AdamE.Oahu.OahuList<byte>")]
    [InlineData("IOahuEditable<byte[]> Data { get; }", "byte[]")]
    [InlineData("IOahuState<Blob> Data { get; }", "byte[]")]
    [InlineData("IOahuState<Blob?> Data { get; }", "byte[]")]
    [InlineData("IOahuState<Chunks> Data { get; }", "System.ReadOnlyMemory<byte>")]
    [InlineData("IOahuState<Words> Data { get; }", "AdamE.Oahu.OahuList<byte>")]
    [InlineData("IOahuState<OahuList<byte[]>> Data { get; }", "byte[]")]
    [InlineData("IOahuState<OahuList<System.Memory<byte>?>> Data { get; }", "System.Memory<byte>")]
    [InlineData("IOahuState<OahuList<OahuList<byte>>> Data { get; }", "AdamE.Oahu.OahuList<byte>")]
    [InlineData("void Put(byte[] data);", "byte[]")]
    [InlineData("void Put(byte[]? data);", "byte[]")]
    [InlineData("Task Put(System.ReadOnlyMemory<byte> data);", "System.ReadOnlyMemory<byte>")]
    [InlineData("void Put(System.Memory<byte>? data);", "System.Memory<byte>")]
    [InlineData("void Put(OahuList<byte> data);", "AdamE.Oahu.OahuList<byte>")]
    public void Binary_data_that_is_not_an_OahuBytes_is_OAHU019_with_a_hint(string member, string shown)
    {
        var source = Base.Replace("void Save();", member + "\n    void Save();", StringComparison.Ordinal) + """

            public sealed record Blob(byte[] Content);
            public readonly record struct Chunks(int Count, System.ReadOnlyMemory<byte>? Last);
            public sealed record Words(OahuList<byte> Parts);
            """;

        var (model, problems) = Build(Compile(source), "Base.IScreen");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal(ContractRules.NotAValue, problem.Rule);
        Assert.StartsWith($"{shown} is not a type a contract value may have.", problem.Message, StringComparison.Ordinal);
        Assert.Contains("an OahuColor, an OahuBytes, an enum", problem.Message, StringComparison.Ordinal);
        Assert.EndsWith(" Binary data is an OahuBytes, made with OahuBytes.Create.", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IOahuState<byte> Data { get; }", "byte")]
    [InlineData("IOahuState<byte?> Data { get; }", "byte")]
    [InlineData("void Put(byte data);", "byte")]
    [InlineData("IOahuState<OahuList<int[]>> Data { get; }", "int[]")]
    [InlineData("IOahuState<System.ReadOnlyMemory<int>> Data { get; }", "System.ReadOnlyMemory<int>")]
    public void A_value_that_is_not_binary_data_has_no_hint(string member, string shown)
    {
        var source = Base.Replace("void Save();", member + "\n    void Save();", StringComparison.Ordinal);

        var (model, problems) = Build(Compile(source), "Base.IScreen");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal(ContractRules.NotAValue, problem.Rule);
        Assert.Equal(
            $"{shown} is not a type a contract value may have. A value is a bool, an int, a long, a double, a string, a " +
            "DateTimeOffset, a TimeSpan, a DateOnly, a TimeOnly, an OahuColor, an OahuBytes, an enum, a record, a union, " +
            "an OahuList<T> of values, or a nullable value of one of them.",
            problem.Message);
    }

    // A method that returns a record the contract's assembly declares as System.Threading.Tasks.Task returns no task.
    [Fact]
    public void A_record_named_Task_is_not_a_task()
    {
        const string source = """
            using AdamE.Oahu;

            namespace Shadow
            {
                [OahuContract]
                public interface IClock
                {
                    System.Threading.Tasks.Task Wait();
                }
            }

            namespace System.Threading.Tasks
            {
                public sealed record Task(string Label);
            }
            """;
        var (model, problems) = Build(Compile(source), "Shadow.IClock");

        Assert.Null(model);
        Assert.Equal("Wait", Assert.Single(problems).Symbol.Name);
    }

    // A record struct with no fields is a record with no fields, in source and from this compiler's assembly.
    [Fact]
    public void A_record_struct_with_no_fields_is_a_record_with_no_fields()
    {
        const string source = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IView
            {
                IOahuState<Marker> Current { get; }
            }

            public readonly record struct Marker;
            """;
        const string signature = """
            oahu 4 contract View
            stream 0 state Current: Marker
            type Marker = record {}
            """;

        Assert.Equal(signature, FromSource(source).Signature);
        Assert.Equal(signature, FromCompiledTypes(source).Signature);
    }

    // A Deconstruct the author declares beside the compiler's, of other types or another count, is not read: a compiled
    // assembly gives the fields of the one the compiler marks, as source gives the primary constructor's.
    [Fact]
    public void A_record_with_a_Deconstruct_of_its_own_has_the_same_fields_in_source_and_in_a_compiled_assembly()
    {
        const string source = """
            using AdamE.Oahu;

            [OahuContract]
            public interface IView
            {
                IOahuState<Item> Item { get; }
                IOahuState<Shape> Shape { get; }
            }

            public sealed record Item(string Name, int Count)
            {
                public Item(int Count) : this("", Count) { }
                public void Deconstruct(out int Count) => Count = this.Count;
            }

            public abstract record Shape(string Label)
            {
                public void Deconstruct(out string Label, out double Size) => (Label, Size) = (this.Label, 0);

                public sealed record Circle(string Label, double Radius) : Shape(Label);
            }
            """;
        const string signature = """
            oahu 4 contract View
            stream 0 state Item: Item
            stream 1 state Shape: Shape
            type Item = record {Name: string, Count: int}
            type Shape = union {Circle {Label: string, Radius: double}}
            """;

        Assert.Equal(signature, FromSource(source).Signature);
        Assert.Equal(signature, FromCompiledTypes(source).Signature);
        Assert.Equal(signature, FromCompiledTypes(source, reference: true).Signature);
    }

    // A compiled assembly tells a record struct by the equality operator the compiler writes for it and marks. Roslyn 4.0
    // and 4.1, the first C# 10 compilers, mark none of the members they write, so a record struct they compiled cannot
    // be told from an ordinary struct, and is not a value. Opaque has every member a record struct has; Ordinary has a
    // Deconstruct too.
    [Theory]
    [InlineData("LegacyReading")]
    [InlineData("LegacyMutable")]
    [InlineData("LegacyMarker")]
    [InlineData("Opaque")]
    [InlineData("Ordinary")]
    public void A_struct_from_a_compiler_before_Roslyn_4_2_is_not_a_value(string value)
    {
        var (model, problems) = FromLegacy("CSharp10", $$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IView
            {
                IOahuState<{{value}}> Current { get; }
            }
            """);

        Assert.Null(model);
        Assert.StartsWith($"{value} is not a type a contract value may have.", Assert.Single(problems).Message,
            StringComparison.Ordinal);
    }

    // A record class from a compiler before Roslyn 4.2 is a record, as its clone method shows, but its fields are not
    // shown: the Deconstruct the compiler wrote has no mark. Each of these was a way to guess them.
    [Theory]
    [InlineData("LegacyItem")]
    [InlineData("LegacyUnion")]
    [InlineData("LegacyMarkedUnion")]
    [InlineData("LegacySubsetUnion")]
    [InlineData("LegacyFieldlessUnion")]
    [InlineData("LegacyFieldlessUnionWithDeconstruct")]
    [InlineData("LegacyNonPositionalInit")]
    [InlineData("LegacySubsetEnvelope")]
    [InlineData("LegacyReorderedUnion")]
    [InlineData("LegacyReorderedEnvelope")]
    [InlineData("LegacyEnvelope")]
    [InlineData("LegacyDetail")]
    public void A_record_from_a_compiler_before_Roslyn_4_2_is_refused(string value)
    {
        var (model, problems) = FromLegacy("CSharp9", $$"""
            using AdamE.Oahu;

            [OahuContract]
            public interface IView
            {
                IOahuState<{{value}}> Current { get; }
            }
            """);

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal(ContractRules.OnePrimaryConstructor, problem.Rule);
        Assert.StartsWith("The assembly CSharp9 was compiled before Roslyn 4.2", problem.Message, StringComparison.Ordinal);
    }

    private static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) FromLegacy(string assembly, string contract)
    {
        var compilation = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText(contract, cancellationToken: TestContext.Current.CancellationToken)],
            [.. References, MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", assembly + ".dll"))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        return Build(compilation, "IView");
    }

    private static string Indented(string text) => text.Replace("\n", "\n    ", StringComparison.Ordinal);

    // The compiler's mark on an equality operator tells a compiled record struct from an ordinary struct, and asks
    // nothing more: a struct the compilation declares, or a class of a compiled assembly, whose operator is marked by
    // hand is no record.
    [Theory]
    [InlineData("struct", false)]
    [InlineData("class", true)]
    public void An_equality_operator_marked_by_hand_makes_no_record(string kind, bool compiled)
    {
        var source = $$"""
            using System.Runtime.CompilerServices;
            using AdamE.Oahu;

            [OahuContract]
            public interface ITally
            {
                IOahuState<Tally> Shown { get; }
            }

            public {{kind}} Tally
            {
                [CompilerGenerated] public static bool operator ==(Tally left, Tally right) => true;
                [CompilerGenerated] public static bool operator !=(Tally left, Tally right) => false;
                public override bool Equals(object? other) => false;
                public override int GetHashCode() => 0;
            }
            """;

        var (model, problems) = Build(compiled ? OverCompiledTypes(source) : Compile(source), "ITally");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal("OAHU019", problem.Rule);
        Assert.StartsWith("Tally is not a type a contract value may have.", problem.Message, StringComparison.Ordinal);
    }

    // Roslyn calls a contract declared in a generic type generic, and the problem says it may be either.
    [Fact]
    public void A_contract_declared_in_a_generic_type_is_told_it_may_be_either()
    {
        var (model, problems) = Build(
            Compile("using AdamE.Oahu;\npublic static class Outer<T> { [OahuContract] public interface IInner { IOahuState<int> Count { get; } } }"),
            "Outer`1+IInner");

        Assert.Null(model);
        var problem = Assert.Single(problems);
        Assert.Equal("OAHU004", problem.Rule);
        Assert.Equal(
            "Contract IInner is generic, or declared in a generic type. Neither a contract nor a type it is nested in has " +
            "type parameters: declare one for each type.",
            problem.Message);
    }

    private static ContractModel FromSource(string source) => Model(Compile(source));

    private static ContractModel FromCompiledTypes(string source, bool reference = false) =>
        Model(OverCompiledTypes(source, reference));

    // A contract's readings: over the types it uses in source, over the same types in a compiled assembly, over them
    // in its reference assembly, which is what a build hands the compiler for a referenced project, and over them in
    // that project itself, which is what an editor hands it.
    private static ContractModel[] Readings(string source) =>
    [
        FromSource(source), FromCompiledTypes(source), FromCompiledTypes(source, reference: true),
        Model(OverCompiledTypes(source, project: true)),
    ];

    // A contract where the analyzer and the C# generator read one: the interface in source, in a compilation that
    // refers to an assembly compiled from every other type the source declares, or to that assembly's reference
    // assembly. A contract is not read from a compiled assembly; the records, unions and enums it uses are. A contract
    // nested in a type cannot be split from it this way. With friend, the assembly gives the contract's assembly access
    // to what is internal to it, as InternalsVisibleTo does. With project, the compilation refers to the types'
    // compilation itself and not to an assembly emitted from it, as an editor's does for a referenced project: the types
    // then come with their syntax and with every member.
    internal static CSharpCompilation OverCompiledTypes(
        string source, bool reference = false, bool friend = false, CSharpParseOptions? parse = null, bool project = false)
    {
        var root = CSharpSyntaxTree.ParseText(source, parse, cancellationToken: TestContext.Current.CancellationToken)
            .GetCompilationUnitRoot(TestContext.Current.CancellationToken);
        var declared = root.DescendantNodes(node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .Where(node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
            .ToArray();
        var contracts = declared.OfType<InterfaceDeclarationSyntax>()
            .Where(type => type.AttributeLists.SelectMany(list => list.Attributes).Any(attribute => attribute.Name.ToString() == "OahuContract"))
            .ToArray();
        Assert.NotEmpty(contracts);

        var declarations = root.RemoveNodes(contracts, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString();
        var types = Compile(
            "Types",
            References,
            parse,
            friend ? [declarations, """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Contracts")]"""] : [declarations]);
        using var image = new MemoryStream();
        var emitted = types.Emit(
            image,
            options: new EmitOptions(metadataOnly: reference, includePrivateMembers: !reference),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));

        var over = Compile(
            "Contracts",
            [.. References, project ? types.ToMetadataReference() : MetadataReference.CreateFromImage(image.ToArray())],
            parse,
            root.RemoveNodes(declared.Except(contracts), SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString());

        // What this is for: the contracts are all that is in source, so every type they reach is read from the assembly.
        Assert.Equal(
            contracts.Select(contract => contract.Identifier.ValueText),
            over.SourceModule.GlobalNamespace.GetMembersRecursive().Where(type => type.ContainingType is null).Select(type => type.Name));
        return over;
    }

    private static ContractModel Model(Compilation compilation)
    {
        var contract = compilation.SourceModule.GlobalNamespace.GetMembersRecursive()
            .Single(type => type.TypeKind == TypeKind.Interface && type.GetAttributes().Any(attribute =>
                attribute.AttributeClass?.Name == nameof(OahuContractAttribute)));
        var (model, problems) = ContractModelBuilder.Build(
            contract, ContractValues.Create(compilation)!, TestContext.Current.CancellationToken);
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Select(problem => problem.Message)));
        return model!;
    }

    private static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) Build(Compilation compilation, string contract)
    {
        var values = ContractValues.Create(compilation)!;
        var type = compilation.GetTypeByMetadataName(contract)
            ?? throw new InvalidOperationException($"No type {contract}.");
        return ContractModelBuilder.Build(type, values, TestContext.Current.CancellationToken);
    }

    private static CSharpCompilation Compile(params string[] sources) => Compile("Contracts", References, sources);

    private static CSharpCompilation Compile(string name, MetadataReference[] references, params string[] sources) =>
        Compile(name, references, parse: null, sources);

    private static CSharpCompilation Compile(
        string name, MetadataReference[] references, CSharpParseOptions? parse, params string[] sources)
    {
        var compilation = CSharpCompilation.Create(
            name,
            sources.Select(source => CSharpSyntaxTree.ParseText(source, parse, cancellationToken: TestContext.Current.CancellationToken)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
        return compilation;
    }
}

internal static class NamespaceSymbols
{
    // Every type in a namespace and the namespaces in it, nested types included.
    public static IEnumerable<INamedTypeSymbol> GetMembersRecursive(this INamespaceSymbol @namespace)
    {
        foreach (var type in @namespace.GetTypeMembers())
        {
            foreach (var nested in WithNested(type))
                yield return nested;
        }

        foreach (var inner in @namespace.GetNamespaceMembers())
        {
            foreach (var type in inner.GetMembersRecursive())
                yield return type;
        }
    }

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
    {
        yield return type;
        foreach (var nested in type.GetTypeMembers())
        {
            foreach (var deeper in WithNested(nested))
                yield return deeper;
        }
    }
}
