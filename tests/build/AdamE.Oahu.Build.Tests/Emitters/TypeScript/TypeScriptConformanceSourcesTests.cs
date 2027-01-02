using AdamE.Oahu.Build.Emitters.TypeScript;
using AdamE.Oahu.Build.Tests.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.TypeScript;

/// <summary>
/// The TypeScript sources that the conformance package <c>tests/web/emitter-conformance</c> compiles and tests, each
/// the emitter's output for a contract set, kept in an owned folder of the repository under its <c>generated</c>
/// folder: <c>values</c>, the value types and codecs of <see cref="KotlinConformanceSourcesTests.Signature"/>'s
/// contract, which uses every record, union and enum of <c>tests/conformance/wire-format/vectors.json</c> and which the
/// package runs that file's vectors through; <c>sessions</c>, the contract of the recorded sessions of
/// <c>tests/conformance/sessions</c>, which the package plays them through; <c>names</c>, the types of
/// <see cref="Names"/> and the model of <see cref="Hostile"/>, whose names hide what generated code refers to; and
/// <c>models</c>, the models of <see cref="Models"/>, named as what a model's file refers to. This test checks that
/// each folder is what the emitter writes now. Run it with <c>OAHU_WRITE_TYPESCRIPT_VECTORS=1</c> to write the folders
/// instead, then review the change; under CI, where the variable could only hide a difference, it fails instead of
/// writing.
/// </summary>
public sealed class TypeScriptConformanceSourcesTests
{
    private const string WriteVariable = "OAHU_WRITE_TYPESCRIPT_VECTORS";

    /// <summary>
    /// Names TypeScript takes only as the emitter writes them. Types named as what a generated file refers to: the
    /// globals <c>Promise</c>, <c>Uint8Array</c> and <c>Object</c>, the last an enum, whose codec freezes its values
    /// with the global of its name; the runtime's <c>OahuCodec</c>, <c>OahuEnumCodec</c> and <c>OahuColor</c>; and
    /// <c>String</c> and <c>Array</c>, which hide a global the files do not write. Types that hold themselves and each
    /// other, whose files import each other. Types whose files' stems Windows reserves, <c>Aux</c> and <c>Con</c>,
    /// which another file imports by the stem with its underscore. An enum whose values are every word a module
    /// reserves, a record with a field of each, and a union with a case of each whose field is named as the case; and
    /// fields named as the members every object has, and as the property that tells a union's cases apart.
    /// </summary>
    internal static readonly string Names = """
        oahu 4 contract Names
        stream 0 state Text: String
        stream 1 state Later: Promise
        stream 2 state Blob: Uint8Array
        stream 3 state Code: OahuCodec
        stream 4 state Words: Keyword
        stream 5 state Spellings: Keywords
        stream 6 state Choices: Cases
        stream 7 state Own: Members
        stream 8 state Device: Aux
        stream 9 state Empty: Nothing
        type String = record {Value: string, Text: list<String>?, Items: Array}
        type Array = record {Items: list<int>, Nested: list<list<String?>>?}
        type Promise = record {Value: Object, Next: Promise?, Then: Uint8Array?}
        type Object = enum {Object, Freeze, Values}
        type Uint8Array = union {Bytes {Content: bytes, Maybe: bytes?, Parts: list<bytes>}, Later {Promise: Promise}, None {}}
        type OahuCodec = record {Read: int, Write: OahuEnumCodec, Tint: OahuColor, Fill: color}
        type OahuEnumCodec = enum {Read, Write, Values}
        type OahuColor = union {OahuCodec {Codec: OahuCodec?}, Plain {Fill: color?, All: list<color>}}
        """ + "\n" +
        $"type Keyword = enum {{{string.Join(", ", Words.Select(Upper))}}}\n" +
        $"type Keywords = record {{{string.Join(", ", Words.Select(word => $"{Upper(word)}: int"))}}}\n" +
        $"type Cases = union {{{string.Join(", ", Words.Select(word => $"{Upper(word)} {{{Upper(word)}: int}}"))}}}\n" +
        """
        type Members = union {Kind {Kind: string, Constructor: int, ToString: string, ValueOf: int}, Plain {KIND: int, HasOwnProperty: bool}}
        type Aux = record {Con: Con, Nul: list<Con?>}
        type Con = enum {Prn, Nul}
        type Nothing = record {}
        """;

    /// <summary>
    /// A model of hostile names, named as the runtime's class every model holds, which its file imports under an alias:
    /// streams named as the members every object has, as what makes an object a promise, and as the class's own static
    /// members; a stream of each kind and of every value kind a stream carries, a keyed union's rows and a list of
    /// lists among them; types named as the stores and the port the file imports, and as the global its awaited forms
    /// return; methods whose values are named as the words a module reserves and as the names a method declares itself,
    /// of which some return a <c>Task</c>, so have an awaited form too; and a method named as the model's own way to
    /// close it, which the model leaves to the contract.
    /// </summary>
    internal static readonly string Hostile = """
        oahu 4 contract OahuConnection
        stream 0 state Constructor: int
        stream 1 editable ToString: string
        stream 2 events Then: unit
        stream 3 list ValueOf: OahuKeyedList
        stream 4 state Open: OahuState?
        stream 5 state Contract: string
        stream 6 state ContractHash: string
        stream 7 events Promise: Promise
        stream 8 editable Connection: list<string>
        stream 9 state Model: list<list<OahuPort?>>?
        stream 10 editable Lasts: duration?
        stream 11 events Port: bytes?
        member 0 method Close() task
        member 1 edit ToString: stream 1
        member 2 method Delete(class: Promise?) task
        member 3 edit Connection: stream 8
        member 4 method Call(writer: string)
        member 5 method CallAwaited(signal: int) task
        member 6 method ToJSON(this: list<OahuPort>)
        member 7 method Subscribe(undefined: bytes)
        member 8 edit Lasts: stream 10
        member 9 method New(new: list<duration?>?) task
        member 10 method Await(await: OahuState)
        member 11 method Type(type: color)
        type OahuKeyedList = keyed union {Card {Key: string, Kind: int}, Header {Key: string}}
        type OahuState = record {Value: int, Then: OahuPort}
        type OahuPort = enum {Here, There}
        type Promise = record {Value: Object, Next: Promise?, Then: Uint8Array?}
        type Object = enum {Object, Freeze, Values}
        type Uint8Array = union {Bytes {Content: bytes, Maybe: bytes?, Parts: list<bytes>}, Later {Promise: Promise}, None {}}
        """;

    /// <summary>
    /// Three models named as what a model's own file or the list of the models refers to: the global a <c>Task</c>
    /// method's awaited form returns, and the runtime's types of a provider and of an open screen.
    /// </summary>
    internal static readonly (string FullName, string Signature)[] Models =
    [
        ("Conformance.IPromise", "oahu 4 contract Promise\nstream 0 editable Title: string\nmember 0 edit Title: stream 0\nmember 1 method Save() task\nmember 2 method Rename(title: string) task"),
        ("Conformance.IOahuScreenProvider", "oahu 4 contract OahuScreenProvider\nstream 0 state Count: int\nmember 0 method Add(by: int)"),
        ("Conformance.IOahuScreen", "oahu 4 contract OahuScreen\nstream 0 events Pinged: unit"),
    ];

    // Every word a parameter cannot be named, which a field, a value or a case may be.
    private static IEnumerable<string> Words => TypeScriptNames.ReservedWords.Order(StringComparer.Ordinal);

    private static string Upper(string word) => $"{char.ToUpperInvariant(word[0])}{word[1..]}";

    public static TheoryData<string> Folders => new() { "values", "sessions", "names", "models" };

    internal static ContractSet SetOf(string folder) => folder switch
    {
        "values" => KotlinConformanceSourcesTests.Set(),
        "sessions" => EmitContextTests.Set(("Sessions.ISessionViewModel", KotlinConformanceSourcesTests.Sessions())),
        "names" => EmitContextTests.Set(("Conformance.INames", Names), ("Conformance.IOahuConnection", Hostile)),
        _ => EmitContextTests.Set(Models),
    };

    internal static Emitted Emit(string folder)
    {
        var emitted = EmitContext.Run(new TypeScriptEmitter(), SetOf(folder), new Dictionary<string, string>(), TestContext.Current.CancellationToken);
        Assert.Empty(emitted.Diagnostics);
        return emitted;
    }

    [Theory]
    [MemberData(nameof(Folders))]
    public void The_conformance_package_s_generated_folder_is_what_the_emitter_writes(string name)
    {
        var emitted = Emit(name);
        var folder = Path.Combine(KotlinConformanceSourcesTests.Root, "tests", "web", "emitter-conformance", "generated", name);
        if (Environment.GetEnvironmentVariable(WriteVariable) == "1")
        {
            // CI sets CI; a rewrite there would pass whatever the checked-in folder holds.
            Assert.True(
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")),
                $"{WriteVariable}=1 rewrites the checked-in sources, so it is refused where CI is set. Unset one of them.");
            var written = OwnedFolder.Write(folder, emitted.Language, emitted.Files, [], TestContext.Current.CancellationToken);
            Assert.Empty(written.Diagnostics);
            return;
        }

        var result = OwnedFolder.Check(folder, emitted.Language, emitted.Files, [], TestContext.Current.CancellationToken);
        Assert.True(
            result.IsCurrent,
            $"The folder {folder} is not what the TypeScript emitter writes. Run the tests with {WriteVariable}=1 to write it, " +
            $"then review the change. {string.Join("; ", result.Changes.Select(change => $"{change.Kind} {change.Path}").Concat(result.Diagnostics.Select(diagnostic => diagnostic.ToString())))}");
    }

    // The contract plans a file for each type of the vector file, so every type is one the package runs.
    [Fact]
    public void The_values_folder_has_a_file_for_every_type_of_the_vector_file()
    {
        var types = Assert.Single(SetOf("values").Contracts).Stamp.Model.Types.Select(type => type.Name);

        Assert.Equal(
            types.Append("WireValues").Select(name => TypeScriptImports.FileStem(name) + ".ts").Append("oahu/screens.ts").Order(StringComparer.Ordinal),
            Emit("values").Files.Select(file => file.Path.Relative));
    }
}
