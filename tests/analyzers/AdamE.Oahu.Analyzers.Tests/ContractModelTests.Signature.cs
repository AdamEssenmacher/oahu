using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using AdamE.Oahu.Analyzers.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// Reading a signature back: each vector's text gives the model the contract gave, less what only the C# generator
/// reads, and nothing but the text a signature is written as is read.
/// </summary>
public sealed partial class ContractModelTests
{
    private const string OverBudgetRecords = """
        public sealed record Query(Group Value);
        public sealed record Group(Block A, Block B, Block C);
        public sealed record Block(Part A, Part B, Part C, Part D);
        public sealed record Part(Quad A, Quad B, Quad C, Quad D);
        public sealed record Quad(Leaf A, Leaf B, Leaf C, Leaf D);
        public readonly record struct Leaf;
        """;

    [Theory]
    [InlineData("Query", "Query")] // Each Query requires 257 constructions.
    [InlineData("Group", "Outer")] // Each Group requires 256, so Outer requires 513.
    public async Task An_over_budget_record_is_diagnosed_before_the_generator_writes_an_exporter(string fieldType, string reportedType)
    {
        var source = "using AdamE.Oahu;\n[OahuContract] public interface IScreen { void Take(Outer value); }\n" +
            $"public sealed record Outer({fieldType} Left, {fieldType} Right);\n" + OverBudgetRecords;
        var diagnostic = Assert.Single(await ValueDeclarationTests.Diagnostics(source));
        Assert.Equal("OAHU048", diagnostic.Id);
        Assert.Equal(reportedType, diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));

        var run = Generated.Run(source);
        Assert.Empty(run.Files);
        var error = Assert.Single(run.Diagnostics);
        Assert.Equal("OAHU900", error.Id);
        Assert.Contains(diagnostic.GetMessage(CultureInfo.InvariantCulture), error.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // A signature with every kind of line, to break one thing at a time, which AdamE.Oahu.Build's tests read too.
    private const string Sample = SignatureTexts.Sample;

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Each_vectors_signature_is_read_back_and_writes_the_same_text(string vector)
    {
        var directory = Path.Combine(VectorsDirectory, vector);
        var signature = File.ReadAllText(Path.Combine(directory, "signature.txt")).TrimEnd('\n');

        var (model, problem) = ContractSignature.Parse(signature);

        Assert.Null(problem);
        Assert.Equal(signature, model!.Signature);
        Assert.Equal(File.ReadAllText(Path.Combine(directory, "hash.txt")).Trim(), ContractSignature.HashText(model.Hash));
    }

    // The model a signature is read into is the model the contract gave, with every fact marked [CSharpOnly] empty or
    // false and nothing else changed. The marked facts are found by reflection, so one added later needs no row.
    [Theory]
    [MemberData(nameof(Vectors))]
    public void A_vectors_signature_is_read_into_its_model_less_what_only_the_CSharp_generator_reads(string vector) =>
        ReadsIntoItsModel(FromSource(File.ReadAllText(Path.Combine(VectorsDirectory, vector, "Contract.cs"))));

    [Fact]
    public void A_signature_is_read_into_its_model_less_what_only_the_CSharp_generator_reads()
    {
        var model = FromSource(Base.Replace("Task Find(Query query);", "Task Find(Query query, CancellationToken cancellation);",
            StringComparison.Ordinal));

        // Base is source alone, so none of its types is of an assembly referenced by an alias: the model is given one,
        // as such a reference gives it.
        model = model with
        {
            GlobalAliases = "Double",
            InputFiles = "1234",
            ExternAliases = ImmutableArray.Create("Models"),
            ReferencedTypes = ImmutableArray.Create(model.Types[0].Name),
            ClassesWithoutBase = ImmutableArray.Create("App.Outer"),
            Types = model.Types.Select(type => type.Kind == NamedKind.Union
                ? type with { CaseCandidates = ImmutableArray.Create(type.QualifiedName + ".Extra RootAlias") }
                : type).ToImmutableArray(),
        };

        // Base has each marked fact with a value that is not empty or false, so reading it back loses each of them.
        Assert.All(MarkedFacts(), fact => Assert.NotEqual(model, Rewrite(model, fact, Emptied)));
        ReadsIntoItsModel(model);
    }

    // Every model the builder accepts is read back from its signature into itself, less what only the C# generator
    // reads: from each contract of the rules' tests, broken or not, and from the contract each of them keeps valid, in
    // source, over its types compiled as an assembly and as a reference assembly, and over them as a referenced
    // project. So the reader refuses nothing the builder writes: a contract the builder writes and the reader refuses
    // fails here, as would one that reads back as another.
    [Fact]
    public void Every_model_the_builder_accepts_is_read_back_from_its_signature()
    {
        string[] forms = ["in source", "over an assembly", "over a reference assembly", "over a project"];
        (string What, string Source)[] valid =
        [
            ("the valid contract of the contract rules", ContractRulesTests.Valid),
            ("the valid contract of the value declarations", ValueDeclarationTests.Valid),
            ("the valid contract of the value graph", ValueGraphTests.Valid),
            ("the valid contract of the names", NameTests.Valid),
            ("the base contract of the model", Base),
        ];
        var failures = new List<string>();
        foreach (var (what, source) in SourceAndCompiledTests.All.Concat(valid))
        {
            foreach (var (compilation, form) in SourceAndCompiledTests.Readings(what, source).Zip(forms))
            {
                var values = ContractValues.Create(compilation)!;
                foreach (var contract in values.Contracts(TestContext.Current.CancellationToken))
                {
                    if (ContractModelBuilder.Build(contract, values, TestContext.Current.CancellationToken).Model is not { } model)
                    {
                        // A valid contract has a model however it is read, so the test never passes on none.
                        if (valid.Any(entry => entry.What == what))
                            failures.Add($"{what}, {form}: has no model");
                        continue;
                    }

                    var (read, problem) = ContractSignature.Parse(model.Signature);
                    if (problem is not null)
                        failures.Add($"{what}, {form}: {problem.Message} in\n{model.Signature}");
                    else if (read != MarkedFacts().Aggregate(model, (less, fact) => (ContractModel)Rewrite(less, fact, Emptied)))
                        failures.Add($"{what}, {form}: read back as another model, from\n{model.Signature}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n\n", failures));
    }

    private static void ReadsIntoItsModel(ContractModel model)
    {
        var (read, problem) = ContractSignature.Parse(model.Signature);

        Assert.Null(problem);
        Assert.Equal(MarkedFacts().Aggregate(model, (less, fact) => (ContractModel)Rewrite(less, fact, Emptied)), read);
    }

    private static PropertyInfo[] MarkedFacts() =>
    [
        .. ModelRecords().SelectMany(type => type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(property => property.IsDefined(typeof(CSharpOnlyAttribute))),
    ];

    private static object Emptied(object value) => value switch
    {
        string => "",
        bool => false,
        int => 0,
        EquatableArray<string> => default(EquatableArray<string>),
        EquatableArray<InterfaceParts> => default(EquatableArray<InterfaceParts>),
        _ => throw new InvalidOperationException($"Say what a signature leaves of a {value.GetType()}."),
    };

    // Whatever is read writes back to the text it was read from, character for character. So the hash of a signature
    // that was read is the contract's hash, and no two texts are one contract. Every vector's signature is changed by
    // one character in every place, in every way: each result is refused, or writes back as it is.
    [Theory]
    [MemberData(nameof(Vectors))]
    public void A_signature_changed_by_one_character_is_refused_or_writes_back_as_it_is(string vector)
    {
        var signature = File.ReadAllText(Path.Combine(VectorsDirectory, vector, "signature.txt")).TrimEnd('\n');
        const string Characters = " \n\r\t:,(){}<>=?_019aZé";
        var read = 0;
        var refused = 0;

        void Try(string changed)
        {
            var (model, problem) = ContractSignature.Parse(changed);
            if (problem is null)
            {
                Assert.Equal(changed, model!.Signature);
                read++;
            }
            else
            {
                Assert.Null(model);
                Assert.InRange(problem.Line, 1, changed.Count(character => character == '\n') + 1);
                Assert.NotEmpty(problem.Message);
                refused++;
            }
        }

        for (var at = 0; at <= signature.Length; at++)
        {
            if (at < signature.Length)
                Try(signature.Remove(at, 1));
            foreach (var character in Characters)
            {
                Try(signature.Insert(at, character.ToString()));
                if (at < signature.Length && signature[at] != character)
                    Try(signature.Remove(at, 1).Insert(at, character.ToString()));
            }
        }

        // Both happen: a name with one more letter is another contract's signature, and a line with one more space is none.
        Assert.True(read > 0);
        Assert.True(refused > read);
    }

    [Fact]
    public void The_sample_signature_is_read() => Assert.Null(ContractSignature.Parse(Sample).Problem);

    [Theory]
    [MemberData(nameof(SignatureTexts.NotSignatures), MemberType = typeof(SignatureTexts))]
    public void What_is_not_a_signature_is_refused_with_its_line(string what, string from, string to, int line, string message)
    {
        Assert.NotEmpty(what);
        Assert.Contains(from, Sample, StringComparison.Ordinal);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var (model, problem) = ContractSignature.Parse(Sample.Remove(index, from.Length).Insert(index, to));

        Assert.Null(model);
        Assert.Equal(new SignatureProblem(line, message), problem);
    }

    // Only the refusal of another version is one: each other refusal, of the first line too, is not. Every other
    // refusal of the first line is the grammar's, which starts with its column, and no other refusal is of line 1.
    [Theory]
    [MemberData(nameof(SignatureTexts.NotSignatures), MemberType = typeof(SignatureTexts))]
    public void Only_a_signature_of_another_version_is_refused_for_its_version(string what, string from, string to, int line, string message)
    {
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var problem = ContractSignature.Parse(Sample.Remove(index, from.Length).Insert(index, to)).Problem!;

        var otherVersion = what is "another version" or "a version with a zero before it";
        Assert.Equal(otherVersion, problem.IsOtherVersion);
        Assert.Equal(otherVersion, message.StartsWith(ContractSignature.OtherVersion, StringComparison.Ordinal));
        Assert.True(otherVersion || line != 1 || message.StartsWith("At column ", StringComparison.Ordinal), $"{what}: {message}");
    }

    // First lines that hold the reason's words, or stop after the version, or name a version past any number: only a
    // version that is not this one is refused for it, before the rest of the line is read.
    [Theory]
    [InlineData("oahu 1 contract")]
    [InlineData("oahu 1 contract The signature is of version 2")]
    [InlineData("The signature is of version 2, and this reads version 1.")]
    [InlineData("oahu 2")]
    [InlineData("oahu 99999999999999999999 contract Screen")]
    public void A_first_line_is_refused_for_its_version_only_when_it_names_another(string signature)
    {
        var problem = ContractSignature.Parse(signature).Problem!;

        Assert.Equal(1, problem.Line);
        Assert.Equal(signature.StartsWith("oahu 2", StringComparison.Ordinal) || signature.StartsWith("oahu 9", StringComparison.Ordinal), problem.IsOtherVersion);
    }

    // A text that breaks a rule of the contract model that is not the signature's grammar: each row names the rule,
    // and changes the sample in one place. A row that takes a type's only use away gives it another, on the next line,
    // so that the text is in the order its types are reached. The builder holds each such rule and the reader does not,
    // so the reader reads the text, and it writes back as it is.
    public static TheoryData<string, string, string, string, string, string> LeftToTheBuilder => new()
    {
        { ContractRules.StreamShape, "a list of nullable rows", "list Rows: Row", "list Rows: Row?", "IOahuKeyedList<Row> Rows", "IOahuKeyedList<Row?> Rows" },
        { ContractRules.MemberNames, "two streams whose names differ in case and underscores", "stream 0 state Person: Person", "stream 0 state R_OWS: Person", "IOahuState<Person> Person { get; }", "IOahuState<Person> R_OWS { get; }" },
        { ContractRules.MemberNames, "a method with a stream's name", "member 0 method Save()", "member 0 method TITLE()", "void Save();", "void TITLE();" },
        { ContractRules.MemberNames, "two methods whose names differ in case", "method Find(query: Query)", "method SAVE(query: Query)", "void Find(Query query);", "void SAVE(Query query);" },
        { ContractRules.NoValueOutsideEvents, "unit as an editable's value", "Title: string", "Title: unit", "IOahuEditable<string> Title", "IOahuEditable<OahuUnit> Title" },
        { ContractRules.NoValueOutsideEvents, "unit as a field", "{Text: string}", "{Text: unit}", "public sealed record Query(string Text);", "public sealed record Query(OahuUnit Text);" },
        { ContractRules.NoValueOutsideEvents, "a nullable unit", "{Text: string}", "{Text: unit?}", "public sealed record Query(string Text);", "public sealed record Query(OahuUnit? Text);" },
        { ContractRules.NoValueOutsideEvents, "unit as a list's item", "Tags: list<string?>?", "Tags: list<unit>?", "OahuList<string?>? Tags", "OahuList<OahuUnit>? Tags" },
        { ContractRules.NoValueOutsideEvents, "unit as a state's value", "stream 0 state Person: Person\nstream 1 editable Title: string", "stream 0 state Person: unit\nstream 1 editable Title: Person", "IOahuState<Person> Person { get; }\n    void Save();\n    IOahuEditable<string> Title { get; }", "IOahuState<OahuUnit> Person { get; }\n    void Save();\n    IOahuEditable<Person> Title { get; }" },
        { ContractRules.NoValueOutsideEvents, "a nullable unit of an events stream", "stream 0 state Person: Person\nstream 1 editable Title: string", "stream 0 events Person: unit?\nstream 1 editable Title: Person", "IOahuState<Person> Person { get; }\n    void Save();\n    IOahuEditable<string> Title { get; }", "IOahuEvents<OahuUnit?> Person { get; }\n    void Save();\n    IOahuEditable<Person> Title { get; }" },
        { ContractRules.NoValueOutsideEvents, "a list of unit as an events stream's value", "stream 0 state Person: Person\nstream 1 editable Title: string", "stream 0 events Person: list<unit>\nstream 1 editable Title: Person", "IOahuState<Person> Person { get; }\n    void Save();\n    IOahuEditable<string> Title { get; }", "IOahuEvents<OahuList<OahuUnit>> Person { get; }\n    void Save();\n    IOahuEditable<Person> Title { get; }" },
        { ContractRules.NoValueOutsideEvents, "unit as a method's value", "member 0 method Save()", "member 0 method Save(value: unit)", "void Save();", "void Save(OahuUnit value);" },
        { ContractRules.TypeNames, "two types whose names differ in case and underscores", "type Query = record {Text: string}", "type Query = record {Text: string, More: Q_UERY}\ntype Q_UERY = enum {A}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Q_UERY More);\n\npublic enum Q_UERY { A }" },
        { ContractRules.TypeNames, "a type with the contract's native name", "type Query = record {Text: string}", "type Query = record {Text: string, More: S_creen}\ntype S_creen = enum {A}", "public sealed record Query(string Text);", "public sealed record Query(string Text, S_creen More);\n\npublic enum S_creen { A }" },
        { ContractRules.Unions, "a union with no case", "union {Cat {Name: string}, Dog {}}", "union {}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog : Pet;\n}", "public abstract record Pet\n{\n}" },
        { ContractRules.Enums, "an enum with no member", "enum {Calm, Busy}", "enum {}", "public enum Mood { Calm, Busy }", "public enum Mood { }" },
        { ContractRules.Enums, "two enum members whose names differ in case and underscores", "{Calm, Busy}", "{Calm, C_ALM}", "{ Calm, Busy }", "{ Calm, C_ALM }" },
        { ContractRules.FieldNames, "two fields whose names differ in case and underscores", "{Text: string}", "{Text: string, T_EXT: int}", "public sealed record Query(string Text);", "public sealed record Query(string Text, int T_EXT);" },
        { ContractRules.FieldNames, "two fields of a case whose names differ in case", "Cat {Name: string}", "Cat {Name: string, name: int}", "record Cat(string Name)", "record Cat(string Name, int name)" },
        { ContractRules.Buildable, "a union with no case that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Name: string, Next: Pet}}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog : Pet;\n}", "public abstract record Pet\n{\n    public sealed record Cat(string Name, Pet Next) : Pet;\n}" },
        { ContractRules.Buildable, "a union that holds a union with no case that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Bad: Bad}}\ntype Bad = union {Again {Bad: Bad}}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog : Pet;\n}", "public abstract record Pet\n{\n    public sealed record Cat(Bad Bad) : Pet;\n}\n\npublic abstract record Bad\n{\n    public sealed record Again(Bad Bad) : Bad;\n}" },
        { ContractRules.Buildable, "a union that holds itself only through a union that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Way: Way, Bad: Bad}}\ntype Way = union {Back {Pet: Pet}, End {}}\ntype Bad = union {Again {Bad: Bad}}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog : Pet;\n}", "public abstract record Pet\n{\n    public sealed record Cat(Way Way, Bad Bad) : Pet;\n}\n\npublic abstract record Way\n{\n    public sealed record Back(Pet Pet) : Way;\n    public sealed record End : Way;\n}\n\npublic abstract record Bad\n{\n    public sealed record Again(Bad Bad) : Bad;\n}" },
        { ContractRules.Cycles, "a record that holds itself through records alone", "{Text: string}", "{Text: string, Next: Query}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Query Next);" },
        { ContractRules.Cycles, "three records that hold each other in a ring", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark}\ntype Mark = record {Back: Query}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Note Next);\n\npublic sealed record Note(Mark Next);\n\npublic sealed record Mark(Query Back);" },
        { ContractRules.Cycles, "a record that holds a ring of records it is not in", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark}\ntype Mark = record {Back: Note}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Note Next);\n\npublic sealed record Note(Mark Next);\n\npublic sealed record Mark(Note Back);" },
        { ContractRules.Cycles, "a record that holds, two ways, a record that holds one holding itself", "{Text: string}", "{Text: string, Cee: Cee, Ex: Ex}\ntype Cee = record {Loop: Loop}\ntype Loop = record {Again: Loop}\ntype Ex = record {Cee: Cee}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Cee Cee, Ex Ex);\n\npublic sealed record Cee(Loop Loop);\n\npublic readonly record struct Loop(Loop Again);\n\npublic sealed record Ex(Cee Cee);" },
        { ContractRules.Cycles, "two records that hold each other", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Back: Query}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Note Next);\n\npublic sealed record Note(Query Back);" },
        { ContractRules.Cycles, "a record that holds a record that holds itself", "{Text: string}", "{Text: string, Loop: Loop}\ntype Loop = record {Again: Loop}", "public sealed record Query(string Text);", "public sealed record Query(string Text, Loop Loop);\n\npublic readonly record struct Loop(Loop Again);" },
        { ContractRules.Cycles, "a union that holds a record that holds itself", "Dog {}}", "Dog {Loop: Loop}}\ntype Loop = record {Again: Loop}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog : Pet;\n}", "public abstract record Pet\n{\n    public sealed record Cat(string Name) : Pet;\n    public sealed record Dog(Loop Loop) : Pet;\n}\n\npublic readonly record struct Loop(Loop Again);" },
        {
            ContractRules.ZeroByteConstruction, "a zero-byte method argument requiring 257 record constructions",
            "{Text: string}", """
                {Value: Group}
                type Group = record {A: Block, B: Block, C: Block}
                type Block = record {A: Part, B: Part, C: Part, D: Part}
                type Part = record {A: Quad, B: Quad, C: Quad, D: Quad}
                type Quad = record {A: Leaf, B: Leaf, C: Leaf, D: Leaf}
                type Leaf = record {}
                """,
            "public sealed record Query(string Text);", OverBudgetRecords
        },
        {
            ContractRules.MinimumWireDepth, "a method argument with 65 required levels",
            "{Text: string}", "{Next: D1}\n" + string.Join("\n", Enumerable.Range(1, 63).Select(i => $"type D{i} = record {{Next: D{i + 1}}}")) + "\ntype D64 = record {N: int}",
            "public sealed record Query(string Text);", "public sealed record Query(D1 Next);\n" + WireDepthTests.Records(1)
        },
        { ContractRules.ListItems, "a list of a record that is no bytes", "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {}", "public sealed record Query(string Text);", "public sealed record Query(string Text, OahuList<Mark> Marks);\n\npublic sealed record Mark;" },
        { ContractRules.ListItems, "a list inside a list of a record that is no bytes", "{Text: string}", "{Text: string, Marks: list<list<Mark>?>}\ntype Mark = record {}", "public sealed record Query(string Text);", "public sealed record Query(string Text, OahuList<OahuList<Mark>?> Marks);\n\npublic sealed record Mark;" },
        { ContractRules.ListItems, "a list of a record of records that are no bytes", "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {Middle: Middle, Other: Blank}\ntype Middle = record {Blank: Blank}\ntype Blank = record {}", "public sealed record Query(string Text);", "public sealed record Query(string Text, OahuList<Mark> Marks);\n\npublic sealed record Mark(Middle Middle, Blank Other);\n\npublic sealed record Middle(Blank Blank);\n\npublic sealed record Blank;" },
        { ContractRules.Rows, "a list of a record that is no row", "= keyed record {", "= record {", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(string Key, OahuList<string?>? Tags);" },
        { ContractRules.Rows, "a list of a list of rows", "list Rows: Row", "list Rows: list<Row>", "IOahuKeyedList<Row> Rows", "IOahuKeyedList<OahuList<Row>> Rows" },
        { ContractRules.Rows, "a row with no key", "{Key: string, Tags", "{Tags", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(OahuList<string?>? Tags) : IOahuKeyed;" },
        { ContractRules.Rows, "a row whose key is nullable", "{Key: string, Tags", "{Key: string?, Tags", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(string? Key, OahuList<string?>? Tags) : IOahuKeyed;" },
        { ContractRules.Rows, "a case of a row with no key", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Tags: int}}", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public abstract record Row : IOahuKeyed\n{\n    public sealed record A(string Key) : Row;\n    public sealed record B(int Tags) : Row;\n}" },
        { ContractRules.Rows, "a row with a field named Id", "Tags: list<string?>?", "I_D: string", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(string Key, string I_D) : IOahuKeyed;" },
        { ContractRules.Rows, "a list of a union that is no row", "stream 2 list Rows: Row\nstream 3 editable Note: string?", "stream 2 list Rows: Pet\nstream 3 editable Note: Row?", "IOahuKeyedList<Row> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<string?> Note { get; }", "IOahuKeyedList<Pet> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<Row?> Note { get; }" },
        { ContractRules.Rows, "a list of an enum", "stream 2 list Rows: Row\nstream 3 editable Note: string?", "stream 2 list Rows: Mood\nstream 3 editable Note: Row?", "IOahuKeyedList<Row> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<string?> Note { get; }", "IOahuKeyedList<Mood> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<Row?> Note { get; }" },
        { ContractRules.Rows, "a list of a built-in value", "stream 2 list Rows: Row\nstream 3 editable Note: string?", "stream 2 list Rows: string\nstream 3 editable Note: Row?", "IOahuKeyedList<Row> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<string?> Note { get; }", "IOahuKeyedList<string> Rows { get; }\n    void Find(Query query);\n    IOahuEditable<Row?> Note { get; }" },
        { ContractRules.Rows, "a row whose key is not a string", "{Key: string, Tags", "{Key: int, Tags", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(int Key, OahuList<string?>? Tags) : IOahuKeyed;" },
        { ContractRules.Rows, "a row whose key is named in another case", "{Key: string, Tags", "{K_EY: string, Tags", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public sealed record Row(string K_EY, OahuList<string?>? Tags) : IOahuKeyed;" },
        { ContractRules.Rows, "a case of a row with a field named Id", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Key: string, id: int}}", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public abstract record Row(string Key) : IOahuKeyed\n{\n    public sealed record A(string Key) : Row(Key);\n    public sealed record B(string Key, int id) : Row(Key);\n}" },
        { ContractRules.CaseNames, "a case with its union's name", "Cat {Name: string}", "P_ET {Name: string}", "record Cat(string Name) : Pet;", "record P_ET(string Name) : Pet;" },
        { ContractRules.CaseNames, "two cases whose names differ in case and underscores", "Dog {}", "C_AT {}", "record Dog : Pet;", "record C_AT : Pet;" },
        { ContractRules.CaseNames, "a case of a row with the name of its key", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {K_EY {Key: string}, Card {Key: string}}", "public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;", "public abstract record Row(string Key) : IOahuKeyed\n{\n    public sealed record K_EY(string Key) : Row(Key);\n    public sealed record Card(string Key) : Row(Key);\n}" },
    };

    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void A_text_that_breaks_a_rule_the_builder_holds_is_read_and_writes_back(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        Assert.NotEmpty(rule);
        _ = (sourceFrom, sourceTo); // The row's change to the sample as C#, checked by the twin theory below.
        Assert.NotEmpty(what);
        Assert.Contains(from, Sample, StringComparison.Ordinal);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);
        var text = Sample.Remove(index, from.Length).Insert(index, to);

        var (model, problem) = ContractSignature.Parse(text);

        Assert.Null(problem);
        Assert.Equal(text, model!.Signature);
    }

    // The sample as C#: a contract whose model the builder writes as the sample's text, character for character. Each
    // row of LeftToTheBuilder changes it in one place, as the row changes the text, so each pair is one edit from a
    // contract with no problem.
    private const string SampleSource = """
        using AdamE.Oahu;

        namespace Twin;

        [OahuContract]
        public interface IScreen
        {
            IOahuState<Person> Person { get; }
            void Save();
            IOahuEditable<string> Title { get; }
            IOahuKeyedList<Row> Rows { get; }
            void Find(Query query);
            IOahuEditable<string?> Note { get; }
        }

        public sealed record Person(string First, Mood Mood, Pet? Pet);

        public enum Mood { Calm, Busy }

        public abstract record Pet
        {
            public sealed record Cat(string Name) : Pet;
            public sealed record Dog : Pet;
        }

        public sealed record Row(string Key, OahuList<string?>? Tags) : IOahuKeyed;

        public sealed record Query(string Text);
        """;

    [Fact]
    public void The_sample_as_CSharp_is_a_contract_whose_signature_is_the_sample()
    {
        var (model, problems) = Build(Compile(SampleSource), "Twin.IScreen");

        Assert.Empty(problems.Select(problem => problem.Message));
        Assert.Equal(Sample, model!.Signature);
    }

    // The builder holds each rule a row of LeftToTheBuilder leaves to it: the row's change to the sample as C# is a
    // contract the builder refuses with that rule, and with no other. So a row is not left to the builder under another
    // rule's ID, or one the builder never gives it.
    [Theory]
    [MemberData(nameof(LeftToTheBuilder))]
    public void The_builder_refuses_the_CSharp_twin_of_each_text_left_to_it_with_its_rule(
        string rule, string what, string from, string to, string sourceFrom, string sourceTo)
    {
        Assert.NotEmpty(what);
        OnceIn(Sample, from, "the sample");
        _ = to; // The row's change to the text, read back by the theory above.
        var at = OnceIn(SampleSource, sourceFrom, "the sample as C#");

        var (model, problems) = BuiltFrom(SampleSource.Remove(at, sourceFrom.Length).Insert(at, sourceTo));

        Assert.Null(model);
        Assert.Equal([rule], problems.Select(problem => problem.Rule).Distinct());
    }

    // Where a row's part is in a whole that holds it exactly once, so that the row names one place to change. An empty
    // part is in every place, so it is never in one place only.
    private static int OnceIn(string whole, string part, string wholeName)
    {
        var at = whole.IndexOf(part, StringComparison.Ordinal);
        Assert.True(at >= 0 && whole.IndexOf(part, at + 1, StringComparison.Ordinal) < 0,
            $"\"{part}\" is not in {wholeName} exactly once.");
        return at;
    }

    // The builder's model and problems for the contract in a source, which may not compile: the builder reads source
    // the compiler refuses, as an editor hands it, and checks for itself what the compiler would.
    private static (ContractModel? Model, ImmutableArray<ModelProblem> Problems) BuiltFrom(string source)
    {
        var compilation = CSharpCompilation.Create(
            "Contracts",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        return Build(compilation, "Twin.IScreen");
    }

    // What is a signature, near a text that breaks a rule the builder holds: each row changes the sample in one place,
    // and the text is read, and writes back as it is.
    public static TheoryData<string, string, string> Signatures => new()
    {
        { "a record that holds itself through a nullable field", "{Text: string}", "{Text: string, Next: Query?}" },
        { "a record that holds itself through a list", "{Text: string}", "{Text: string, Next: list<Query>}" },
        { "a record that holds itself through a union with a case that ends it", "Dog {}}", "Dog {}, Fox {Pet: Pet}}" },
        { "a record that holds a union that holds the record", "{Text: string}", "{Text: string, Pet: Choice}\ntype Choice = union {Again {Query: Query}, Done {}}" },
        { "a list of a nullable record that is no bytes", "{Text: string}", "{Text: string, Marks: list<Mark?>}\ntype Mark = record {}" },
        { "a list of a record of an enum", "{Text: string}", "{Text: string, Moods: list<Feeling>}\ntype Feeling = record {Mood: Mood}" },
        { "a list of a record of a union", "{Text: string}", "{Text: string, Pets: list<Owner>}\ntype Owner = record {Pet: Pet}" },
        { "a list of a record of a nullable record that is no bytes", "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {Blank: Blank?}\ntype Blank = record {}" },
        { "a record that is no bytes, not in a list", "{Text: string}", "{Text: string, Mark: Mark}\ntype Mark = record {}" },
        { "a union row with its key on each case", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Key: string, Tags: int}}" },
        { "a field named Id on a record that is no row", "{Text: string}", "{Text: string, Id: string}" },
        { "a field named Key that is no string on a record that is no row", "{Text: string}", "{Text: string, Key: int}" },
        { "fields with equal names on two records", "{First: string,", "{Text: string, First: string," },
        { "a case with the name of a field", "Dog {}", "Name {}" },
        { "a case named Key in a union that is no row", "Dog {}", "K_EY {}" },
        { "an enum member with the name of a case", "{Calm, Busy}", "{Calm, Busy, Cat}" },
    };

    [Theory]
    [MemberData(nameof(Signatures))]
    public void What_is_near_a_text_that_breaks_a_rule_is_read_and_writes_back(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        Assert.Contains(from, Sample, StringComparison.Ordinal);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);
        var text = Sample.Remove(index, from.Length).Insert(index, to);

        var (model, problem) = ContractSignature.Parse(text);

        Assert.Null(problem);
        Assert.Equal(text, model!.Signature);
    }

    // The rules of the contract model that are also the signature's grammar, by ID, each with the row of NotSignatures
    // that shows the reader refusing a text that breaks it, as not a signature. The reader holds no other rule.
    private static readonly Dictionary<string, string> GrammarOfASignature = new()
    {
        [ContractRules.StreamsAndMethodsOnly] = "a line that is none of the three",
        [ContractRules.OneValue] = "a method with two parameters",
        [ContractRules.NotAValue] = "a value that is no built-in",
        [ContractRules.CaseAlone] = "a case used as a type",
        [ContractRules.AsciiNames] = "a name that is not ASCII",
        [ContractRules.NameStarts] = "a name that starts with a digit",
        [ContractRules.TypeNameCase] = "a type named in lower case",
        [ContractRules.ListDepth] = "a ninth list",
    };

    // The rules of the contract model that no signature can break, by ID, each with what it is about that a signature
    // does not write.
    private static readonly Dictionary<string, string> NotWrittenInASignature = new()
    {
        [ContractRules.NoSetters] = "a record's accessors",
        [ContractRules.NoDeclaredInit] = "a record's init accessors",
        [ContractRules.ReadonlyRecordStructs] = "whether a record is a struct, and readonly",
        [ContractRules.NotGeneric] = "a contract's type parameters",
        [ContractRules.Accessible] = "a contract's accessibility",
        [ContractRules.NoNestedTypes] = "where a type is declared",
        [ContractRules.OneDeclaration] = "a contract's declarations and the interfaces it extends",
        [ContractRules.NoDefaultImplementations] = "a member's body",
        [ContractRules.AccessibleMembers] = "a member's accessibility",
        [ContractRules.MethodReturns] = "what a method returns",
        [ContractRules.Token] = "a method's cancellation token",
        [ContractRules.NoParameterModifiers] = "a parameter's modifiers",
        [ContractRules.NoOptionalParameters] = "a parameter's default value",
        [ContractRules.NoGenericMethods] = "a method's type parameters",
        [ContractRules.NotGenericValues] = "a type's type parameters, and the type it is declared in",
        [ContractRules.AccessibleValues] = "a type's accessibility",
        [ContractRules.RecordState] = "a record's body and the properties it declares",
        [ContractRules.CopyConstructors] = "a record's copy constructor",
        [ContractRules.DerivedRecords] = "what a record derives from, and what a case passes to its union",
        [ContractRules.OnePrimaryConstructor] = "a record's constructors and its Deconstruct",
        [ContractRules.NoRequiredMembers] = "a record's required members",
        [ContractRules.CaseOrder] = "the declarations a union's cases are in",
        [ContractRules.NullableReferenceTypes] = "whether a reference type is oblivious, with no nullable annotation",
        [ContractRules.NativeNames] = "the other contracts of an assembly",
        [ContractRules.ReferencedTypes] = "the assemblies a type's fields are in",
        [ContractRules.QualifiedNames] = "the assemblies and extern aliases that declare a type's full name",
        [ContractRules.ConvertedField] = "the conversion used by a generated field writer",
        [ContractRules.UnseenCase] = "which nested records and base names the generator saw before a base bound to the union",
        [ContractRules.UnseenContract] = "when the exporter generator discovered a contract",
        [ContractRules.UnseenParts] = "a type's declarations, and which source generator writes each",
        [ContractRules.ExporterName] = "the other types and namespaces of the contract's assembly",
    };

    // Every rule of the contract model is in one place, and one only: the grammar, which refuses a text that breaks it;
    // LeftToTheBuilder, whose rows show such a text read as it is written; or the rules no signature can write. A rule
    // added later fails here until it is put in one of them, so a rule the grammar should refuse is not left out of it
    // unnoticed.
    [Fact]
    public void Every_rule_of_the_model_is_grammar_left_to_the_builder_or_not_written_in_a_signature()
    {
        var rules = typeof(ContractRules).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal);
        var refused = SignatureTexts.NotSignatures.Select(row => row.Data.Item1).ToHashSet(StringComparer.Ordinal);
        var left = LeftToTheBuilder.Select(row => row.Data.Item1).Distinct(StringComparer.Ordinal);

        Assert.Equal(rules, GrammarOfASignature.Keys.Concat(left).Concat(NotWrittenInASignature.Keys).Order(StringComparer.Ordinal));
        foreach (var (rule, shown) in GrammarOfASignature)
            Assert.True(refused.Contains(shown), $"{rule}: no row of NotSignatures is \"{shown}\".");
        Assert.All(NotWrittenInASignature, pair => Assert.NotEmpty(pair.Value));
    }

    // A type's name is told from a built-in value's word by its first letter alone. Every kind of value the model
    // has, found from the enum, has a word that starts with a lower-case letter, and a type named with that word is
    // refused. So a kind of value added later cannot be written as a name a type may have.
    [Fact]
    public void Each_word_for_a_built_in_value_starts_in_lower_case_and_is_not_a_types_name()
    {
        Assert.Null(ContractSignature.Word(ValueKind.Named));
        foreach (var kind in Enum.GetValues<ValueKind>().Where(kind => kind != ValueKind.Named))
        {
            var word = ContractSignature.Word(kind);

            Assert.NotNull(word);
            Assert.InRange(word[0], 'a', 'z');
            var (model, problem) = ContractSignature.Parse(Sample.Replace("Query", word, StringComparison.Ordinal));
            Assert.Null(model);
            Assert.Contains($"`{word}`", problem!.Message, StringComparison.Ordinal);
        }
    }

    // Every kind the model has is written and read back, found from the enums, so a kind added later with no word, or
    // with a word the reader does not know, fails here. A record and a union are each there as a row and as no row,
    // and a keyed list's value is each row, never nullable, as the builder has it. A row's field is its key. `unit` is
    // the whole value of an events stream, the only place the builder allows it.
    [Fact]
    public void Every_kind_of_value_stream_and_type_is_read_back_as_it_was_written()
    {
        FieldModel Field(bool keyed) => keyed
            ? new FieldModel("Key", new ValueTypeModel(ValueKind.String, false))
            : new FieldModel("Field", new ValueTypeModel(ValueKind.Int, false));
        NamedTypeModel Record(string name, bool keyed) =>
            new(NamedKind.Record, name, ImmutableArray.Create(Field(keyed)),
                ImmutableArray<CaseModel>.Empty, ImmutableArray<string>.Empty, keyed, "", false);
        NamedTypeModel Union(string name, bool keyed) =>
            new(NamedKind.Union, name, ImmutableArray<FieldModel>.Empty,
                ImmutableArray.Create(new CaseModel("Case", ImmutableArray.Create(Field(keyed)), "")),
                ImmutableArray<string>.Empty, keyed, "", false);
        NamedTypeModel[] types =
        [
            Record("ARecord", false),
            Union("AUnion", false),
            new(NamedKind.Enum, "AnEnum", ImmutableArray<FieldModel>.Empty, ImmutableArray<CaseModel>.Empty,
                ImmutableArray.Create("Member"), false, "", false),
            Record("ARow", true),
            Union("ARowUnion", true),
        ];
        Assert.Equal(Enum.GetValues<NamedKind>(), types.Select(type => type.Kind).Distinct());
        Assert.Equal(
            [(NamedKind.Record, false), (NamedKind.Record, true), (NamedKind.Union, false), (NamedKind.Union, true)],
            types.Where(type => type.Kind != NamedKind.Enum).Select(type => (type.Kind, type.IsKeyed)).Order());
        var values = Enum.GetValues<ValueKind>().Where(kind => kind is not (ValueKind.Named or ValueKind.List or ValueKind.Unit))
            .Select(kind => new ValueTypeModel(kind, kind == ValueKind.Int))
            .Concat(types.Select(type => new ValueTypeModel(ValueKind.Named, type.Kind == NamedKind.Enum, Name: type.Name)))
            .ToArray();
        values = [.. values, .. values.Select(value => new ValueTypeModel(ValueKind.List, !value.IsNullable, value))];
        var rows = types.Where(type => type.IsKeyed)
            .Select(type => new ValueTypeModel(ValueKind.Named, false, Name: type.Name))
            .ToArray();
        var streams = Enum.GetValues<StreamKind>()
            .SelectMany(kind => kind == StreamKind.KeyedList ? rows : values, (kind, value) => (Kind: kind, Value: value))
            .Append((Kind: StreamKind.Events, Value: new ValueTypeModel(ValueKind.Unit, false)))
            .Select((stream, index) => new StreamModel(index, stream.Kind, $"S{index}", stream.Value))
            .ToImmutableArray();
        var model = new ContractModel(
            "Kinds",
            streams,
            streams.Where(stream => stream.Kind == StreamKind.Editable)
                .Select((stream, index) => new MemberModel(index, MemberKind.Edit, stream.Name, null, stream.Number, false, false))
                .ToImmutableArray(),
            types.ToImmutableArray(),
            "",
            "",
            false);

        var (read, problem) = ContractSignature.Parse(model.Signature);

        Assert.Null(problem);
        Assert.Equal(model, read);
        Assert.Equal(
            ((Enum.GetValues<StreamKind>().Length - 1) * 2 * (Enum.GetValues<ValueKind>().Length - 3 + types.Length)) + 2 + 1,
            streams.Length);
        Assert.Equal(2, streams.Count(stream => stream.Kind == StreamKind.KeyedList));
        Assert.Single(streams, stream => stream.Type.Kind == ValueKind.Unit);
    }

    // The reader walks the types with a stack of its own, as the model's builder walks them. On a thread with a stack
    // of 128 KiB a long chain of types does not run it out of stack. A stack overflow cannot be caught: if it comes
    // back, the test host dies with "Stack overflow", so look here when it does. A value's lists are no such chain: a
    // type has eight at most, as the tests of that rule say.
    [Theory]
    [MemberData(nameof(Chains))]
    public void A_chain_of_types_too_long_for_the_stack_is_read_from_a_signature(string chain, string link, string line)
    {
        const int Length = 1_500;
        var signature = new StringBuilder("oahu 1 contract Deep\nstream 0 state Top: T0\n");
        for (var i = 0; i < Length; i++)
            signature.AppendFormat(CultureInfo.InvariantCulture, line, i, i + 1).Append('\n');
        signature.Append(CultureInfo.InvariantCulture, $"type T{Length} = record {{End: int}}");
        Assert.NotEmpty(chain);
        Assert.NotEmpty(link);

        var (model, problem) = OnASmallStack(() => ContractSignature.Parse(signature.ToString()));

        Assert.Null(problem);
        Assert.Equal(Length + 1, model!.Types.Length);
        Assert.Equal(signature.ToString(), model.Signature);
    }
}
