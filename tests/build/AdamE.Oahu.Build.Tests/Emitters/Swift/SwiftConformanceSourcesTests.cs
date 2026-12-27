using System.Reflection;
using AdamE.Oahu.Build.Emitters.Swift;
using AdamE.Oahu.Build.Tests.Emitters.Kotlin;
using Xunit;

namespace AdamE.Oahu.Build.Tests.Emitters.Swift;

/// <summary>
/// The Swift sources that the conformance package <c>tests/swift/EmitterConformance</c> compiles and tests, each the
/// emitter's output for a contract set, kept in an owned folder of the repository: <c>Sources/EmitterVectors/Generated</c>,
/// the value types and codecs of <see cref="KotlinConformanceSourcesTests.Signature"/>'s contract, which uses every
/// record, union and enum of <c>tests/conformance/wire-format/vectors.json</c> and which the package runs that file's
/// vectors through, beside those of <see cref="Names"/> and the model of <see cref="Hostile"/>, which the package plays
/// on a preview port; <c>Sources/Results/Generated</c>, the types and model of <see cref="Lookup"/>, in a module of its
/// own named as one of them; <c>Sources/PreviewModel/Generated</c>, the model of <see cref="SelfNamed"/>, named as
/// the handle it holds, in a module of its own; and <c>Sources/Sessions/Generated</c>, the contract of the recorded
/// sessions of <c>tests/conformance/sessions</c>, from <see cref="SessionsSignature"/>, which the package plays them
/// through. <c>EmitterVectors</c> also holds the contract of <see cref="CatalogConformance"/> and its preview catalog,
/// and the contract of <see cref="NestedInNSObject"/>. Each contract's model and screen provider are in its folder too, as the emitter writes them for every
/// contract. This test checks that each folder is what the emitter writes now. Run it with <c>OAHU_WRITE_SWIFT_VECTORS=1</c> to write the folders instead, then review the
/// change; under CI, where the variable could only hide a difference, it fails instead of writing.
/// </summary>
public sealed class SwiftConformanceSourcesTests
{
    private const string WriteVariable = "OAHU_WRITE_SWIFT_VECTORS";

    /// <summary>
    /// Names Swift takes only as the emitter writes them. Types named as what generated code refers to, which it writes
    /// with their module: the standard library's <c>String</c>, <c>Bool</c>, <c>Int32</c>, <c>Int64</c>,
    /// <c>Double</c>, <c>Duration</c>, <c>Array</c>, <c>Error</c>, <c>Result</c> and the protocols every type
    /// conforms to; Foundation's <c>Date</c> and <c>Data</c>, which a record named <c>Data</c> of bytes holds; the runtime's types; SwiftUI's <c>Color</c>; and <c>Type</c> and
    /// <c>Protocol</c>, which Swift refuses only as members. <c>ID</c>, which a row's scope hides, used by the cases of
    /// a keyed union named <c>Preview</c>. An enum whose members are every Swift keyword but <c>self</c>, a record with
    /// a field of each, and a union with a case of each whose field is named as the case; a case's field named <c>Self</c>,
    /// which a payload label may be; and members named as those Swift gives every generated type.
    /// </summary>
    internal static readonly string Names = """
        oahu 4 contract Names
        stream 0 state Text: String
        stream 1 state Moment: Date
        stream 2 state Outcome: Result
        stream 3 state Tint: Color
        stream 4 state Kinds: Type
        stream 5 list Rows: Preview
        stream 6 state Reading: OahuReader
        stream 7 state Numbers: Numbers
        stream 8 state Conformances: Conformances
        stream 9 state Runtime: Runtime
        stream 10 state Same: Same
        stream 11 state Choice: Choice
        stream 12 state Words: Keyword
        stream 13 state Spellings: Keywords
        stream 14 state Cases: Cases
        stream 15 state Blob: Data
        type String = record {Value: string, Text: list<String>?}
        type Date = record {At: instant, Took: Duration, Span: duration}
        type Duration = enum {Short, Long}
        type Result = union {Error {Code: int}, Failed {Cause: Error, All: Array}, Default {Took: duration, Self: bool}}
        type Error = record {Message: string}
        type Array = record {Items: list<int>, Nested: list<list<Date>?>}
        type Color = record {Fill: color, Border: OahuColor?}
        type OahuColor = enum {Red, Green}
        type Type = record {Type: int, Protocol: Protocol}
        type Protocol = enum {Type, Protocol}
        type Preview = keyed union {Card {Key: string, Owner: ID, Others: list<ID>}, Header {Key: string, Maybe: ID?}}
        type ID = record {Number: long}
        type OahuReader = union {Some {Next: OahuReader?, Writer: OahuWriter}, None {}}
        type OahuWriter = record {Error: OahuFormatError, Refusal: OahuWriteError}
        type OahuFormatError = enum {Truncated}
        type OahuWriteError = enum {Refused}
        type Numbers = record {Flag: Bool, Small: Int32, Big: Int64, Ratio: Double}
        type Bool = enum {Yes, No}
        type Int32 = record {Value: int}
        type Int64 = record {Value: long}
        type Double = record {Value: double}
        type Conformances = record {Equal: Equatable, Hash: Hashable, Send: Sendable, All: CaseIterable, Identity: Identifiable}
        type Equatable = record {Value: bool}
        type Hashable = record {Value: bool}
        type Sendable = record {Value: bool}
        type CaseIterable = enum {One}
        type Identifiable = record {Value: bool}
        type Runtime = record {Rows: list<OahuKeyedRow>, Key: OahuKey, Held: OahuIndirect}
        type OahuKeyedRow = keyed record {Key: string, Id2: int}
        type OahuKey = record {Value: string}
        type OahuIndirect = record {Next: OahuIndirect?}
        type Same = record {HashValue: string, Hash: string, Description: string}
        type Choice = enum {AllCases, HashValue, Default}
        """ + "\n" +
        $"type Keyword = enum {{{string.Join(", ", Keywords.Select(Upper))}}}\n" +
        $"type Keywords = record {{{string.Join(", ", Keywords.Select(word => $"{Upper(word)}: int"))}}}\n" +
        $"type Cases = union {{{string.Join(", ", Keywords.Select(word => $"{Upper(word)} {{{Upper(word)}: int}}"))}}}\n" +
        "type Data = record {Content: bytes, Maybe: bytes?, Parts: list<bytes>}";

    /// <summary>
    /// The name-lookup set, generated into the module <c>Results</c>: a type named as its module, a record
    /// <c>Error</c>, and a union <c>Result</c> with a case <c>Error</c> and a case that holds the record and the
    /// module's type. The package's client builds <c>Result.failed(cause: Error(message: "disk"), all: Results(count: 1))</c>.
    /// </summary>
    internal const string Lookup = """
        oahu 4 contract Lookup
        stream 0 state Outcome: Result
        type Result = union {Error {Code: int}, Failed {Cause: Error, All: Results}}
        type Error = record {Message: string}
        type Results = record {Count: int}
        """;

    /// <summary>
    /// A model of hostile names, in the module of <see cref="Names"/>, whose <c>Preview</c> and <c>ID</c> it uses:
    /// streams named as Swift keywords, as members of the model's own (<c>Connection</c>, <c>Registrar</c>) and as its
    /// handle (<c>Preview</c>); a keyed list and a nullable value of the type <c>Preview</c>, which the model's handle
    /// hides; a method whose parameter is named <c>self</c>; and editables, unit and valued events, and methods with and
    /// without a value, of which one of each returns a <c>Task</c>, so has an <c>async</c> form too, which the package's tests
    /// play on a preview port.
    /// </summary>
    internal const string Hostile = """
        oahu 4 contract Hostile
        stream 0 state Default: Preview?
        stream 1 editable Class: list<string>
        stream 2 events Repeat: unit
        stream 3 list Init: Preview
        stream 4 state Connection: string
        stream 5 editable Operator: int?
        stream 6 events Preview: ID
        stream 7 state Registrar: list<list<ID?>>?
        member 0 edit Class: stream 1
        member 1 edit Operator: stream 5
        member 2 method Return(self: Preview?) task
        member 3 method Close() task
        member 4 method Run(value: list<ID>)
        member 5 method Value(connection: string)
        type Preview = keyed union {Card {Key: string, Owner: ID, Others: list<ID>}, Header {Key: string, Maybe: ID?}}
        type ID = record {Number: long}
        """;

    /// <summary>A contract whose model is named <c>Preview</c>, as the handle nested in it, which names the model through its alias.</summary>
    internal const string SelfNamed = """
        oahu 4 contract Preview
        stream 0 editable Title: string
        stream 1 editable Subtitle: string?
        member 0 edit Title: stream 0
        member 1 edit Subtitle: stream 1
        member 2 method Rename(title: string)
        """;

    /// <summary>
    /// A contract whose model is named as the type Foundation nests in <c>NSObject</c>, which hides the model inside
    /// the class of its screen provider, an <c>NSObject</c>.
    /// </summary>
    internal const string NestedInNSObject = """
        oahu 4 contract KeyValueObservingPublisher
        stream 0 state Count: int
        """;

    // Every Swift keyword a member may be: all but self, which OAHU303 refuses.
    private static IEnumerable<string> Keywords => SwiftNames.Keywords.Where(keyword => keyword != "self").Order(StringComparer.Ordinal);

    private static string Upper(string word) => $"{char.ToUpperInvariant(word[0])}{word[1..]}";

    public static TheoryData<string> Targets => new() { "EmitterVectors", "Results", "PreviewModel", "Sessions" };

    /// <summary>
    /// The signature of the recorded sessions' contract, as the session file <c>SessionViewModel.lifecycle.json</c>
    /// records it: the recorder reads it from the generated C# exporter, so the Swift the package plays the sessions
    /// through is generated from the one signature the sessions were recorded with.
    /// </summary>
    internal static string SessionsSignature()
    {
        // Another project's test writes the session files, so this one only reads them, in either mode.
        var path = Path.Combine(Root, "tests", "conformance", "sessions", "SessionViewModel.lifecycle.json");
        Assert.True(
            File.Exists(path),
            $"{path} is missing. Write it first with OAHU_WRITE_SESSIONS=1 and the tests of AdamE.Oahu.Generated.Tests, then review it.");
        var file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        return string.Join("\n", file["signature"]!.AsArray().Select(line => line!.GetValue<string>()));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void The_conformance_package_s_generated_folder_is_what_the_emitter_writes(string target)
    {
        var set = target switch
        {
            "EmitterVectors" => EmitContextTests.Set(
                ("Conformance.IWireValues", KotlinConformanceSourcesTests.Signature()), ("Conformance.INames", Names), ("Conformance.IHostile", Hostile),
                (CatalogConformance.FullName, CatalogConformance.Signature), ("Conformance.IKeyValueObservingPublisher", NestedInNSObject)),
            "Results" => EmitContextTests.Set(("Conformance.ILookup", Lookup)),
            "PreviewModel" => EmitContextTests.Set(("Conformance.IPreview", SelfNamed)),
            _ => EmitContextTests.Set(("Sessions.ISessionViewModel", SessionsSignature())),
        };
        var previews = target == "EmitterVectors" ? CatalogConformance.Previews(set) : [];
        var emitted = EmitContext.Run(new SwiftEmitter(), set, new Dictionary<string, string> { ["module"] = target }, TestContext.Current.CancellationToken, previews);
        Assert.Empty(emitted.Diagnostics);

        var folder = Path.Combine(Root, "tests", "swift", "EmitterConformance", "Sources", target, "Generated");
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
            $"The folder {folder} is not what the Swift emitter writes. Run the tests with {WriteVariable}=1 to write it, " +
            $"then review the change. {string.Join("; ", result.Changes.Select(change => $"{change.Kind} {change.Path}").Concat(result.Diagnostics.Select(diagnostic => diagnostic.ToString())))}");
    }

    private static string Root { get; } =
        typeof(SwiftConformanceSourcesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;
}
