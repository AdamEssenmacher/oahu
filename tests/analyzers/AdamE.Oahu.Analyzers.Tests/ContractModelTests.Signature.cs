using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Text;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Analyzers.Tests;

/// <summary>
/// Reading a signature back: each vector's text gives the model the contract gave, less what only the C# generator
/// reads, and nothing but the text a signature is written as is read.
/// </summary>
public sealed partial class ContractModelTests
{
    // A signature with every kind of line, to break one thing at a time.
    private const string Sample = """
        oahu 1 contract Screen
        stream 0 state Person: Person
        stream 1 editable Title: string
        stream 2 list Rows: Row
        stream 3 editable Note: string?
        member 0 method Save()
        member 1 edit Title: stream 1
        member 2 method Find(query: Query)
        member 3 edit Note: stream 3
        type Person = record {First: string, Mood: Mood, Pet: Pet?}
        type Mood = enum {Calm, Busy}
        type Pet = union {Cat {Name: string}, Dog {}}
        type Row = keyed record {Key: string, Tags: list<string?>?}
        type Query = record {Text: string}
        """;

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
        model = model with { ExternAliases = ImmutableArray.Create("Models") };

        // Base has each marked fact with a value that is not empty or false, so reading it back loses each of them.
        Assert.All(MarkedFacts(), fact => Assert.NotEqual(model, Rewrite(model, fact, Emptied)));
        ReadsIntoItsModel(model);
    }

    // Every model the builder accepts is read back from its signature into itself, less what only the C# generator
    // reads: from each contract of the rules' tests, broken or not, and from the contract each of them keeps valid, in
    // source, over its types compiled as an assembly and as a reference assembly, and over them as a referenced
    // project. So a rule the reader holds is one the builder holds too: a contract the builder writes and the reader
    // refuses fails here, as would one that reads back as another.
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
        EquatableArray<string> => default(EquatableArray<string>),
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

    // What is not a signature, the line that says so, and why. Each row changes the sample in one place.
    public static TheoryData<string, string, string, int, string> NotSignatures => new()
    {
        { "no text", Sample, "", 1, "At column 1, a signature starts with `oahu 1 contract ` and the contract's native name." },
        { "another first line", "oahu 1 contract Screen", "ohau 1 contract Screen", 1, "At column 1, a signature starts with `oahu 1 contract ` and the contract's native name." },
        { "a first line without the word contract", "oahu 1 contract Screen", "oahu 1Screen", 1, "At column 7, a signature starts with `oahu 1 contract ` and the contract's native name." },
        { "no version", "oahu 1 contract", "oahu contract", 1, "At column 6, a signature starts with `oahu 1 contract ` and the contract's native name." },
        { "another version", "oahu 1 contract", "oahu 2 contract", 1, "The signature is of version 2, and this reads version 1. Both halves of an app are generated by one version of Oahu." },
        { "a version with a zero before it", "oahu 1 contract", "oahu 01 contract", 1, "The signature is of version 01, and this reads version 1. Both halves of an app are generated by one version of Oahu." },
        { "a contract named in lower case", "contract Screen", "contract screen", 1, "At column 17, `screen` starts with a lower-case letter. The name of a contract, a type or a case starts with an upper-case letter." },
        { "a second space", "stream 0 state", "stream 0  state", 2, "At column 10, a stream is `state`, `editable`, `events` or `list`." },
        { "a line feed after the last line", "{Text: string}", "{Text: string}\n", 15, "At column 1, a line is a stream, a member or a type, and starts with `stream `, `member ` or `type `." },
        { "an empty line", "\nmember 0", "\n\nmember 0", 6, "At column 1, a line is a stream, a member or a type, and starts with `stream `, `member ` or `type `." },
        { "a carriage return before a line feed", "Screen\n", "Screen\r\n", 1, "At column 23, the line ends here." },
        { "a line that is none of the three", "member 0 method Save()", "method 0 Save()", 6, "At column 1, a line is a stream, a member or a type, and starts with `stream `, `member ` or `type `." },
        { "a stream out of sequence", "stream 1 editable", "stream 2 editable", 3, "At column 8, this stream is number 1: they are numbered from 0 in order." },
        { "a stream's number with a zero before it", "stream 1 editable", "stream 01 editable", 3, "At column 8, this stream is number 1: they are numbered from 0 in order." },
        { "a stream with no number", "stream 0 state", "stream state", 2, "At column 8, this stream is number 0: they are numbered from 0 in order." },
        { "a stream of no kind", "stream 0 state", "stream 0 static", 2, "At column 10, a stream is `state`, `editable`, `events` or `list`." },
        { "a stream after a member", "member 1 edit Title: stream 1", "stream 4 state Late: int", 7, "A stream is listed before every member and every type." },
        { "a stream with no type", "Person: Person\n", "Person\n", 2, "At column 22, `: ` comes here." },
        { "a name that is not ASCII", "Title: string", "Titlé: string", 3, "At column 23, `: ` comes here." },
        { "a name that starts with a digit", "state Person", "state 1Person", 2, "At column 16, a name comes here: a letter, then letters, digits and underscores." },
        { "a member out of sequence", "member 2 method", "member 3 method", 8, "At column 8, this member is number 2: they are numbered from 0 in order." },
        { "a member that is neither", "member 0 method Save()", "member 0 call Save()", 6, "At column 10, a member is a `method` or an `edit`." },
        { "a member after a type", "type Mood", "member 4 method Late()\ntype Mood", 11, "A member is listed before every type." },
        { "a method with two parameters", "(query: Query)", "(query: Query, more: int)", 8, "At column 34, `)` comes here." },
        { "a method with no parentheses", "Save()", "Save", 6, "At column 21, `(` comes here." },
        { "an edit of a stream that is not an editable", "edit Title: stream 1", "edit Title: stream 0", 7, "Member 1 edits stream 0, and that is not an editable." },
        { "an edit of a stream the contract has not", "edit Note: stream 3", "edit Note: stream 4", 9, "Member 3 edits stream 4, and that is not an editable." },
        { "an edit of the wrong editable", "edit Title: stream 1", "edit Title: stream 3", 7, "Member 1 edits stream 3. The edits are of the editables in their order, one each, and this is not the next." },
        { "an edit under another name", "edit Title: stream 1", "edit Heading: stream 1", 7, "Member 1 is the edit of Heading, and stream 1 is Title." },
        { "an editable with no edit", "member 3 edit Note: stream 3\n", "", 5, "Stream 3 is an editable, and no member is its edit." },
        { "an edit's stream with a zero before it", "edit Title: stream 1", "edit Title: stream 01", 7, "At column 29, an edit names its stream by its number." },
        { "an edit with no stream", "edit Title: stream 1", "edit Title: stream ", 7, "At column 29, an edit names its stream by its number." },
        { "a type that is used and not listed", "\ntype Query = record {Text: string}", "", 8, "Type Query is used, and no line lists it." },
        { "a case used as a type", "query: Query", "query: Cat", 8, "Type Cat is used, and no line lists it." },
        { "a type listed twice", "type Query = record {Text: string}", "type Query = record {Text: string}\ntype Query = record {Text: string}", 15, "Type Query is listed twice." },
        { "types out of the order they are reached in", "type Mood = enum {Calm, Busy}\ntype Pet = union {Cat {Name: string}, Dog {}}", "type Pet = union {Cat {Name: string}, Dog {}}\ntype Mood = enum {Calm, Busy}", 11, "Type Pet is listed where Mood is first reached. The types are listed in the order they are first reached." },
        { "a type that nothing reaches", "type Query = record {Text: string}", "type Query = record {Text: string}\ntype Spare = enum {A}", 15, "Type Spare is listed, and nothing in the contract reaches it." },
        { "a type named in lower case", "type Mood =", "type mood =", 11, "At column 6, `mood` starts with a lower-case letter. The name of a contract, a type or a case starts with an upper-case letter." },
        { "a case named in lower case", "Dog {}", "dog {}", 12, "At column 39, `dog` starts with a lower-case letter. The name of a contract, a type or a case starts with an upper-case letter." },
        { "a value that is no built-in", "Key: string", "Key: text", 13, "At column 31, `text` is not a value a signature has. A named type's name starts with an upper-case letter." },
        { "a list of nothing", "list<string?>?", "list", 13, "At column 45, `list` is not a value a signature has. A named type's name starts with an upper-case letter." },
        { "a list that is not closed", "list<string?>?", "list<string?", 13, "At column 57, `>` comes here." },
        { "a nullable value that is nullable again", "Pet: Pet?", "Pet: Pet??", 10, "At column 59, `}` comes here." },
        { "a type that is none of the three", "= enum {", "= flags {", 11, "At column 13, a type is `record {`, `union {` or `enum {`, and what it holds, with `keyed ` first if it is a row." },
        { "a keyed enum", "= enum {", "= keyed enum {", 11, "At column 19, `keyed ` is before `record {` or `union {`. A row is a record or a union." },
        { "keyed and nothing a type is", "= keyed record {", "= keyed flags {", 13, "At column 18, `keyed ` is before `record {` or `union {`. A row is a record or a union." },
        { "keyed twice", "= keyed record {", "= keyed keyed record {", 13, "At column 18, `keyed ` is before `record {` or `union {`. A row is a record or a union." },
        { "keyed with two spaces after it", "= keyed record {", "= keyed  record {", 13, "At column 18, `keyed ` is before `record {` or `union {`. A row is a record or a union." },
        { "keyed in upper case", "= keyed record {", "= Keyed record {", 13, "At column 12, a type is `record {`, `union {` or `enum {`, and what it holds, with `keyed ` first if it is a row." },
        { "keyed after the kind", "= keyed record {", "= record keyed {", 13, "At column 12, a type is `record {`, `union {` or `enum {`, and what it holds, with `keyed ` first if it is a row." },
        { "a list of a record that is no row", "= keyed record {", "= record {", 4, "Stream 2 is a list, and its value is not a row. A row is a record or a union whose line says `keyed`." },
        { "a list of a union that is no row", "list Rows: Row", "list Rows: Pet", 4, "Stream 2 is a list, and its value is not a row. A row is a record or a union whose line says `keyed`." },
        { "a list of an enum", "list Rows: Row", "list Rows: Mood", 4, "Stream 2 is a list, and its value is not a row. A row is a record or a union whose line says `keyed`." },
        { "a list of a built-in value", "list Rows: Row", "list Rows: string", 4, "Stream 2 is a list, and its value is not a row. A row is a record or a union whose line says `keyed`." },
        { "a list of a list of rows", "list Rows: Row", "list Rows: list<Row>", 4, "Stream 2 is a list, and its value is not a row. A row is a record or a union whose line says `keyed`." },
        { "unit as a state's value", "stream 0 state Person: Person", "stream 0 state Person: unit", 2, "At column 24, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "a nullable unit of an events stream", "stream 0 state Person: Person", "stream 0 events Person: unit?", 2, "At column 29, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "a list of unit as an events stream's value", "stream 0 state Person: Person", "stream 0 events Person: list<unit>", 2, "At column 30, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "unit as a list's item", "Tags: list<string?>?", "Tags: list<unit>?", 13, "At column 50, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "unit as a method's value", "(query: Query)", "(query: unit)", 8, "At column 29, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "unit as a field", "{Text: string}", "{Text: unit}", 14, "At column 28, `unit` is only ever the whole type of an events stream, and is never nullable. A method with no value has nothing in its parentheses, and a value with no fields is a record with none." },
        { "a list of nullable rows", "list Rows: Row", "list Rows: Row?", 4, "Stream 2 is a list, and its row is nullable. A row is never null: its type is written without `?`." },
        { "a ninth list", "Tags: list<string?>?", "Tags: list<list<list<list<list<list<list<list<list<string>>>>>>>>>", 13, "At column 85, a list is inside 8 others. A value's type has at most 8 lists, one inside another." },
        { "two types whose names differ in case and underscores", "type Query = record {Text: string}", "type Query = record {Text: string, More: Q_UERY}\ntype Q_UERY = enum {A}", 15, "Types Query and Q_UERY have equal names, compared ignoring letter case and underscores. Native code names a type by its name alone." },
        { "a type with the contract's native name", "type Query = record {Text: string}", "type Query = record {Text: string, More: S_creen}\ntype S_creen = enum {A}", 15, "Type S_creen has the contract's native name Screen, compared ignoring letter case and underscores. The contract's native model and its types are in one generated module." },
        { "two streams whose names differ in case and underscores", "stream 0 state Person: Person", "stream 0 state R_OWS: Person", 4, "Stream Rows has the name of stream R_OWS, compared ignoring letter case and underscores. Native code calls and names each by its name alone." },
        { "a method with a stream's name", "member 0 method Save()", "member 0 method TITLE()", 6, "Method TITLE has the name of stream Title, compared ignoring letter case and underscores. Native code calls and names each by its name alone." },
        { "two methods whose names differ in case", "method Find(query: Query)", "method SAVE(query: Query)", 8, "Method SAVE has the name of method Save, compared ignoring letter case and underscores. Native code calls and names each by its name alone." },
        { "a union with no case", "union {Cat {Name: string}, Dog {}}", "union {}", 12, "At column 19, a union has at least one case." },
        { "a case with its union's name", "Cat {Name: string}", "P_ET {Name: string}", 12, "At column 19, case P_ET has the name of its union Pet, compared ignoring letter case and underscores. Native code writes each in its own casing, and could not tell them apart." },
        { "two cases whose names differ in case and underscores", "Dog {}", "C_AT {}", 12, "At column 39, case C_AT has the name of the case Cat, compared ignoring letter case and underscores. Native code writes each in its own casing, and could not tell them apart." },
        { "an enum with no member", "enum {Calm, Busy}", "enum {}", 11, "At column 19, an enum has at least one member." },
        { "two enum members whose names differ in case and underscores", "{Calm, Busy}", "{Calm, C_ALM}", 11, "At column 25, member C_ALM has the name of the member Calm, compared ignoring letter case and underscores. Native code writes each in its own casing." },
        { "two fields whose names differ in case and underscores", "{Text: string}", "{Text: string, T_EXT: int}", 14, "At column 36, field T_EXT has the name of the field Text, compared ignoring letter case and underscores. Native code could not tell them apart." },
        { "two fields of a case whose names differ in case", "Cat {Name: string}", "Cat {Name: string, name: int}", 12, "At column 38, field name has the name of the field Name, compared ignoring letter case and underscores. Native code could not tell them apart." },
        { "a row with no key", "{Key: string, Tags", "{Tags", 13, "Row Row has no field `Key: string`, and Row is a row. A row's key is a field of the row, a string that is never null, on each case of a union that is one." },
        { "a row whose key is not a string", "{Key: string, Tags", "{Key: int, Tags", 13, "Row Row has no field `Key: string`, and Row is a row. A row's key is a field of the row, a string that is never null, on each case of a union that is one." },
        { "a row whose key is nullable", "{Key: string, Tags", "{Key: string?, Tags", 13, "Row Row has no field `Key: string`, and Row is a row. A row's key is a field of the row, a string that is never null, on each case of a union that is one." },
        { "a row whose key is named in another case", "{Key: string, Tags", "{K_EY: string, Tags", 13, "Row Row has no field `Key: string`, and Row is a row. A row's key is a field of the row, a string that is never null, on each case of a union that is one." },
        { "a case of a row with no key", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Tags: int}}", 13, "Case Row.B has no field `Key: string`, and Row is a row. A row's key is a field of the row, a string that is never null, on each case of a union that is one." },
        { "a case of a row with the name of its key", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {K_EY {Key: string}, Card {Key: string}}", 13, "At column 25, case K_EY has the name of the field Key of its union Row, compared ignoring letter case and underscores. Native code writes each in its own casing, and could not tell them apart." },
        { "a row with a field named Id", "Tags: list<string?>?", "I_D: string", 13, "Row Row has the field Row.I_D. A row has no field named Id, compared ignoring letter case and underscores: native code can identify a row by its key under the name id." },
        { "a case of a row with a field named Id", "keyed record {Key: string, Tags: list<string?>?}", "keyed union {A {Key: string}, B {Key: string, id: int}}", 13, "Row Row has the field Row.B.id. A row has no field named Id, compared ignoring letter case and underscores: native code can identify a row by its key under the name id." },
        { "a record that holds itself through records alone", "{Text: string}", "{Text: string, Next: Query}", 14, "Record Query holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "three records that hold each other in a ring", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark}\ntype Mark = record {Back: Query}", 14, "Record Query holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "a record that holds a ring of records it is not in", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Next: Mark}\ntype Mark = record {Back: Note}", 15, "Record Note holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "a record that holds, two ways, a record that holds one holding itself", "{Text: string}", "{Text: string, Cee: Cee, Ex: Ex}\ntype Cee = record {Loop: Loop}\ntype Loop = record {Again: Loop}\ntype Ex = record {Cee: Cee}", 16, "Record Loop holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "two records that hold each other", "{Text: string}", "{Text: string, Next: Note}\ntype Note = record {Back: Query}", 14, "Record Query holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "a record that holds a record that holds itself", "{Text: string}", "{Text: string, Loop: Loop}\ntype Loop = record {Again: Loop}", 15, "Record Loop holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "a union that holds a record that holds itself", "Dog {}}", "Dog {Loop: Loop}}\ntype Loop = record {Again: Loop}", 13, "Record Loop holds itself through record fields alone, with no list, nullable value or union on the way. No value of it could ever be built." },
        { "a union with no case that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Name: string, Next: Pet}}", 12, "Union Pet has no case that can be built: each holds, through fields that are not nullable and not lists, a value that cannot be built. No value of it could ever be sent." },
        { "a union that holds a union with no case that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Bad: Bad}}\ntype Bad = union {Again {Bad: Bad}}", 13, "Union Bad has no case that can be built: each holds, through fields that are not nullable and not lists, a value that cannot be built. No value of it could ever be sent." },
        { "a union that holds itself only through a union that can be built", "union {Cat {Name: string}, Dog {}}", "union {Cat {Way: Way, Bad: Bad}}\ntype Way = union {Back {Pet: Pet}, End {}}\ntype Bad = union {Again {Bad: Bad}}", 14, "Union Bad has no case that can be built: each holds, through fields that are not nullable and not lists, a value that cannot be built. No value of it could ever be sent." },
        { "a list of a record that is no bytes", "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {}", 14, "At column 48, a list's item is Mark, a record that is no bytes on the wire. Every item of a list is at least one byte, so that a list's count is never more than its message's length." },
        { "a list of a record of records that are no bytes", "{Text: string}", "{Text: string, Marks: list<Mark>}\ntype Mark = record {Middle: Middle, Other: Blank}\ntype Middle = record {Blank: Blank}\ntype Blank = record {}", 14, "At column 48, a list's item is Mark, a record that is no bytes on the wire. Every item of a list is at least one byte, so that a list's count is never more than its message's length." },
        { "a list inside a list of a record that is no bytes", "{Text: string}", "{Text: string, Marks: list<list<Mark>?>}\ntype Mark = record {}", 14, "At column 53, a list's item is Mark, a record that is no bytes on the wire. Every item of a list is at least one byte, so that a list's count is never more than its message's length." },
        { "a field with no type", "{Text: string}", "{Text}", 14, "At column 26, `: ` comes here." },
        { "a comma with nothing after it", "{Calm, Busy}", "{Calm, }", 11, "At column 25, a name comes here: a letter, then letters, digits and underscores." },
        { "a record that is not closed", "{Text: string}", "{Text: string", 14, "At column 34, `}` comes here." },
        { "something after a type", "{Text: string}", "{Text: string} ", 14, "At column 35, the line ends here." },
    };

    [Theory]
    [MemberData(nameof(NotSignatures))]
    public void What_is_not_a_signature_is_refused_with_its_line(string what, string from, string to, int line, string message)
    {
        Assert.NotEmpty(what);
        Assert.Contains(from, Sample, StringComparison.Ordinal);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);

        var (model, problem) = ContractSignature.Parse(Sample.Remove(index, from.Length).Insert(index, to));

        Assert.Null(model);
        Assert.Equal(new SignatureProblem(line, message), problem);
    }

    // What is a signature though it is near one that is not: each row changes the sample in one place, and the text is
    // read, and writes back as it is.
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
    public void What_is_near_a_refused_text_is_read_and_writes_back(string what, string from, string to)
    {
        Assert.NotEmpty(what);
        Assert.Contains(from, Sample, StringComparison.Ordinal);
        var index = Sample.IndexOf(from, StringComparison.Ordinal);
        var text = Sample.Remove(index, from.Length).Insert(index, to);

        var (model, problem) = ContractSignature.Parse(text);

        Assert.Null(problem);
        Assert.Equal(text, model!.Signature);
    }

    // A record that holds itself is the cause, and is taken as built when the unions are judged: a union that a case
    // holding it would end is not one that can never be built. The reader refuses the record first, so this is seen
    // over the model alone.
    [Fact]
    public void A_union_that_only_a_record_holding_itself_holds_back_is_not_one_that_can_never_be_built()
    {
        static ValueTypeModel Of(string name) => new(ValueKind.Named, false, Name: name);
        static ImmutableArray<FieldModel> Field(string name) => ImmutableArray.Create(new FieldModel(name, Of(name)));
        NamedTypeModel[] types =
        [
            new(NamedKind.Union, "Choice", ImmutableArray<FieldModel>.Empty,
                ImmutableArray.Create(new CaseModel("Again", Field("Loop"), ""), new CaseModel("Back", Field("Choice"), "")),
                ImmutableArray<string>.Empty, false, "", false),
            new(NamedKind.Record, "Loop", Field("Loop"), ImmutableArray<CaseModel>.Empty, ImmutableArray<string>.Empty, false, "", false),
        ];

        Assert.Equal(["Loop"], ContractValueGraph.HoldingThemselves(types).Select(type => type.Name));
        Assert.Empty(ContractValueGraph.NeverBuilt(types));
        Assert.Equal(["Choice"], ContractValueGraph.NeverBuilt([types[0], types[1] with { Fields = Field("Choice") }]).Select(type => type.Name));
    }

    // The rules across types look at each field a bounded number of times, so a long chain of types costs in
    // proportion to its length. A chain of records or unions ending in one that holds itself is the longest walk:
    // looking for a way back from each type in turn allocates about a gigabyte at this length.
    [Theory]
    [InlineData("record {{Next: {0}}}", "Record")]
    [InlineData("union {{C {{Next: {0}}}}}", "Union")]
    public void A_long_chain_of_types_that_ends_in_one_holding_itself_is_refused_in_proportion_to_its_length(string body, string what)
    {
        const int Length = 2000;
        var signature = "oahu 1 contract Chain\nstream 0 state Start: T0\n" + string.Join("\n", Enumerable.Range(0, Length)
            .Select(at => $"type T{at} = " + string.Format(CultureInfo.InvariantCulture, body, $"T{Math.Min(at + 1, Length - 1)}")));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var (model, problem) = ContractSignature.Parse(signature);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(model);
        Assert.Equal(2 + Length, problem!.Line);
        Assert.StartsWith($"{what} T{Length - 1} ", problem.Message, StringComparison.Ordinal);
        Assert.InRange(allocated, 0, 64L * 1024 * 1024);
    }

    // Each rule of the contract model, by its ID: the row of NotSignatures that shows the reader refusing a text that
    // breaks it, or, for a rule no signature can break, what the rule is about that a signature does not write.
    private static readonly Dictionary<string, (string? Refused, string? NotWritten)> RulesOfASignature = new()
    {
        [ContractRules.NoSetters] = (null, "a record's accessors"),
        [ContractRules.NoDeclaredInit] = (null, "a record's init accessors"),
        [ContractRules.ReadonlyRecordStructs] = (null, "whether a record is a struct, and readonly"),
        [ContractRules.NotGeneric] = (null, "a contract's type parameters"),
        [ContractRules.Accessible] = (null, "a contract's accessibility"),
        [ContractRules.NoNestedTypes] = (null, "where a type is declared"),
        [ContractRules.OneDeclaration] = (null, "a contract's declarations and the interfaces it extends"),
        [ContractRules.StreamsAndMethodsOnly] = ("a line that is none of the three", null),
        [ContractRules.StreamShape] = ("a list of nullable rows", null),
        [ContractRules.NoDefaultImplementations] = (null, "a member's body"),
        [ContractRules.AccessibleMembers] = (null, "a member's accessibility"),
        [ContractRules.MethodReturns] = (null, "what a method returns"),
        [ContractRules.OneValue] = ("a method with two parameters", null),
        [ContractRules.Token] = (null, "a method's cancellation token"),
        [ContractRules.NoParameterModifiers] = (null, "a parameter's modifiers"),
        [ContractRules.NoOptionalParameters] = (null, "a parameter's default value"),
        [ContractRules.NoGenericMethods] = (null, "a method's type parameters"),
        [ContractRules.MemberNames] = ("a method with a stream's name", null),
        [ContractRules.NotAValue] = ("a value that is no built-in", null),
        [ContractRules.CaseAlone] = ("a case used as a type", null),
        [ContractRules.NoValueOutsideEvents] = ("unit as a field", null),
        [ContractRules.TypeNames] = ("a type with the contract's native name", null),
        [ContractRules.NotGenericValues] = (null, "a type's type parameters, and the type it is declared in"),
        [ContractRules.AccessibleValues] = (null, "a type's accessibility"),
        [ContractRules.RecordState] = (null, "a record's body and the properties it declares"),
        [ContractRules.CopyConstructors] = (null, "a record's copy constructor"),
        [ContractRules.DerivedRecords] = (null, "what a record derives from, and what a case passes to its union"),
        [ContractRules.OnePrimaryConstructor] = (null, "a record's constructors and its Deconstruct"),
        [ContractRules.NoRequiredMembers] = (null, "a record's required members"),
        [ContractRules.Unions] = ("a union with no case", null),
        [ContractRules.CaseOrder] = (null, "the declarations a union's cases are in"),
        [ContractRules.Enums] = ("an enum with no member", null),
        [ContractRules.FieldNames] = ("two fields whose names differ in case and underscores", null),
        [ContractRules.Buildable] = ("a union with no case that can be built", null),
        [ContractRules.Cycles] = ("a record that holds itself through records alone", null),
        [ContractRules.ListItems] = ("a list of a record that is no bytes", null),
        [ContractRules.Rows] = ("a row with no key", null),
        [ContractRules.NullableReferenceTypes] = (null, "whether a reference type is oblivious, with no nullable annotation"),
        [ContractRules.AsciiNames] = ("a name that is not ASCII", null),
        [ContractRules.NameStarts] = ("a name that starts with a digit", null),
        [ContractRules.TypeNameCase] = ("a type named in lower case", null),
        [ContractRules.CaseNames] = ("a case with its union's name", null),
        [ContractRules.NativeNames] = (null, "the other contracts of an assembly"),
        [ContractRules.ListDepth] = ("a ninth list", null),
    };

    // Every rule of the contract model that a signature can break, the reader refuses too: a rule added later fails
    // here until it is put in one or the other.
    [Fact]
    public void Every_rule_of_the_model_is_one_the_reader_holds_or_one_no_signature_can_break()
    {
        var rules = typeof(ContractRules).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal);
        var refused = NotSignatures.Select(row => row.Data.Item1).ToHashSet(StringComparer.Ordinal);

        Assert.Equal(rules, RulesOfASignature.Keys.Order(StringComparer.Ordinal));
        foreach (var (rule, (shown, notWritten)) in RulesOfASignature)
        {
            Assert.True(shown is null != notWritten is null, rule);
            if (shown is not null)
                Assert.True(refused.Contains(shown), $"{rule}: no row of NotSignatures is \"{shown}\".");
        }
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
    // and a keyed list's value is each row, never nullable, since only a row can be one. A row's field is its key.
    // `unit` is the whole value of an events stream, the only place it may be.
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
