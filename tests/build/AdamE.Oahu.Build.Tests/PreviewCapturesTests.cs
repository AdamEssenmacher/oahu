using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using AdamE.Oahu.Analyzers.Model;
using Xunit;

namespace AdamE.Oahu.Build.Tests;

/// <summary>
/// The capture files a run reads with <c>--previews</c>: each preview joined to its contract by full name and assembly
/// and checked against its hash, and every capture that cannot be read, or is stale, one OAHU229 naming the file, never
/// a crash.
/// </summary>
public sealed class PreviewCapturesTests : IDisposable
{
    internal const string Signature = """
        oahu 3 contract Tasks
        stream 0 state Title: string
        stream 1 events Done: unit
        stream 2 list Rows: TaskRow
        type TaskRow = keyed record {Key: string}
        """;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("oahu-captures-");

    public void Dispose() => _directory.Delete(recursive: true);

    private static ContractSet Set() => EmitContextTests.Set(("App.ITasks", Signature));

    internal static string Hash(ContractSet set) => ContractSignature.HashText(set.Contracts[0].Stamp.Model.Hash);

    // One preview of the contract of Set, as an exporter writes it: a title of "" ("AA==") and no rows (one clear).
    internal static JsonObject Preview(ContractSet set, string id = "tasks-empty", string name = "Empty", string? hash = null, string assembly = "App") =>
        new()
        {
            ["id"] = id,
            ["title"] = "No tasks",
            ["name"] = name,
            ["source"] = $"App.TaskPreviews.{name}",
            ["contract"] = new JsonObject { ["name"] = "App.ITasks", ["assembly"] = assembly, ["hash"] = hash ?? Hash(set) },
            ["streams"] = new JsonArray(Stream(0, "AA=="), Stream(2, "AQQ=")),
        };

    internal static JsonObject Stream(int number, string value) => new() { ["number"] = number, ["value"] = value };

    internal static string Capture(params JsonObject[] previews) =>
        new JsonObject { ["version"] = 1, ["previews"] = new JsonArray([.. previews]) }.ToJsonString();

    private string File(string text, string name = "previews.json")
    {
        var path = Path.Combine(_directory.FullName, name);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private static (ImmutableArray<CapturedPreview> Previews, string[] Messages) Read(ContractSet set, params string[] paths)
    {
        var (previews, diagnostics) = PreviewCaptures.Read(paths, set, TestContext.Current.CancellationToken);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal(NativeRules.PreviewsInvalid, diagnostic.Id);
            Assert.Equal(NativeSeverity.Error, diagnostic.Severity);
            Assert.DoesNotContain('\n', diagnostic.ToString());
        });
        return (previews, [.. diagnostics.Select(diagnostic => diagnostic.Message)]);
    }

    [Fact]
    public void A_capture_is_its_previews_joined_to_their_contract_with_each_stream_s_bytes()
    {
        var set = Set();
        var path = File(Capture(Preview(set, "tasks-b", "B"), Preview(set, "tasks-a", "A")));

        var (previews, messages) = Read(set, path);

        Assert.Empty(messages);
        Assert.Equal(["tasks-a", "tasks-b"], previews.Select(preview => preview.Id));
        var first = previews[0];
        Assert.Same(set.Contracts[0], first.Contract);
        Assert.Equal(("No tasks", "A", "App.TaskPreviews.A", path), (first.Title, first.Name, first.Source, first.File));
        Assert.Equal([(0, new byte[] { 0 }), (2, new byte[] { 1, 4 })], first.Streams.Select(stream => (stream.Number, stream.Bytes.ToArray())));
    }

    [Theory]
    [InlineData("{", "is not JSON")]
    [InlineData("[]", "is not a capture: it is no object with a version")]
    [InlineData("""{"version":2,"previews":[]}""", "is of version 2, and this build tool reads version 1. Build the previews with the AdamE.Oahu.Testing of this AdamE.Oahu.Build's version.")]
    [InlineData("""{"version":1}""", "has no array of previews")]
    public void A_capture_that_cannot_be_read_is_one_diagnostic_naming_it(string text, string says)
    {
        var path = File(text);

        var (previews, messages) = Read(Set(), path);

        Assert.Empty(previews);
        var message = Assert.Single(messages);
        Assert.Contains(path, message, StringComparison.Ordinal);
        Assert.Contains(says, message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_capture_that_is_not_there_is_a_diagnostic()
    {
        var (_, messages) = Read(Set(), Path.Combine(_directory.FullName, "missing.json"));

        Assert.Contains("missing.json", Assert.Single(messages), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("AA=", "stream 0, whose value is not base64")]
    [InlineData("A A==", "stream 0, whose value is not base64")]
    [InlineData("AB==", "stream 0, whose value is not base64")]
    public void A_value_that_is_not_canonical_base64_is_a_diagnostic(string value, string says)
    {
        var set = Set();
        var preview = Preview(set);
        preview["streams"] = new JsonArray(Stream(0, value), Stream(2, "AQQ="));

        var (previews, messages) = Read(set, File(Capture(preview)));

        Assert.Empty(previews);
        Assert.Contains(says, Assert.Single(messages), StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_of_another_version_of_its_contract_is_stale_and_says_both_hashes()
    {
        var set = Set();

        var path = File(Capture(Preview(set, hash: "0123456789abcdef")));

        var (previews, messages) = Read(set, path);

        Assert.Empty(previews);
        Assert.Equal(
            $"The preview App.TaskPreviews.Empty of the capture {path} is stale: it was captured from another version of contract App.ITasks, " +
            $"of hash 0123456789abcdef, and the run's is of hash {Hash(set)}. Build the app again, so that its previews are captured again.",
            Assert.Single(messages));
    }

    [Fact]
    public void A_preview_of_a_contract_the_run_does_not_have_is_stale()
    {
        var set = Set();

        var (_, messages) = Read(set, File(Capture(Preview(set, assembly: "Other"))));

        Assert.Contains("is stale: it was captured from contract App.ITasks, of assembly Other, which is not one of the run's contracts.", Assert.Single(messages), StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_without_a_stream_its_contract_seeds_or_with_an_events_stream_is_a_diagnostic()
    {
        var set = Set();
        var preview = Preview(set);
        preview["streams"] = new JsonArray(Stream(0, "AA=="), Stream(1, "AA=="));

        var (_, messages) = Read(set, File(Capture(preview)));

        Assert.Contains("has streams 1, which are not states, editables or keyed lists of its contract, and no stream 2.", Assert.Single(messages), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_previews_of_one_id_across_captures_are_a_diagnostic_naming_both()
    {
        var set = Set();
        var first = File(Capture(Preview(set, "tasks", "A")), "a.json");
        var second = File(Capture(Preview(set, "tasks", "B")), "b.json");

        var (previews, messages) = Read(set, second, first);

        Assert.Equal(
            $"The preview App.TaskPreviews.B has the ID \"tasks\", as the preview App.TaskPreviews.A of {first} has. Each preview's ID is unique in the app: give one of them another.",
            Assert.Single(messages));
        Assert.Equal("A", Assert.Single(previews).Name);
    }

    [Theory]
    [InlineData("1Seeded")]
    [InlineData("Seed-ed")]
    [InlineData("")]
    public void A_method_name_no_case_can_be_is_a_diagnostic(string name)
    {
        var set = Set();

        var (_, messages) = Read(set, File(Capture(Preview(set, name: name))));

        Assert.Contains("rename the method", Assert.Single(messages), StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_missing_its_fields_says_which()
    {
        var set = Set();
        var preview = Preview(set);
        preview.Remove("title");
        preview.Remove("streams");

        var (_, messages) = Read(set, File(Capture(preview)));

        Assert.Contains("has no title, no streams of the kind the format gives.", Assert.Single(messages), StringComparison.Ordinal);
    }

    // A field of the wrong kind, or a string whose escapes or bytes are not well-formed Unicode, is one diagnostic
    // naming the capture, and the other previews, of this file and of the next, are still read.
    [Theory]
    [InlineData("id", "number", "has no id of the kind the format gives")]
    [InlineData("title", "number", "has no title of the kind the format gives")]
    [InlineData("name", "number", "has no name of the kind the format gives")]
    [InlineData("source", "number", "has no source of the kind the format gives")]
    [InlineData("contract", "number", "has no contract.name, no contract.assembly, no contract.hash of the kind the format gives")]
    [InlineData("contract.name", "number", "has no contract.name of the kind the format gives")]
    [InlineData("contract.assembly", "number", "has no contract.assembly of the kind the format gives")]
    [InlineData("contract.hash", "number", "has no contract.hash of the kind the format gives")]
    [InlineData("streams", "number", "has no streams of the kind the format gives")]
    [InlineData("id", "surrogate", "has text that is not well-formed Unicode in id")]
    [InlineData("title", "surrogate", "has text that is not well-formed Unicode in title")]
    [InlineData("name", "surrogate", "has text that is not well-formed Unicode in name")]
    [InlineData("source", "surrogate", "has text that is not well-formed Unicode in source")]
    [InlineData("contract.name", "surrogate", "has text that is not well-formed Unicode in contract.name")]
    [InlineData("contract.assembly", "surrogate", "has text that is not well-formed Unicode in contract.assembly")]
    [InlineData("contract.hash", "surrogate", "has text that is not well-formed Unicode in contract.hash")]
    [InlineData("title", "bytes", "has text that is not well-formed Unicode in title")]
    [InlineData("stream.number", "string", "has a stream that is not a number and a value")]
    [InlineData("stream.value", "number", "has a stream that is not a number and a value")]
    [InlineData("stream.value", "surrogate", "has stream 0, whose value is not base64")]
    [InlineData("stream.value", "bytes", "has stream 0, whose value is not base64")]
    public void A_field_of_the_wrong_kind_or_not_well_formed_is_OAHU229_and_the_rest_is_read(string field, string mistake, string says)
    {
        var set = Set();
        var broken = Preview(set, "tasks-broken", "Broken");
        var (holder, property) = field switch
        {
            "stream.number" => ((JsonObject)broken["streams"]![0]!, "number"),
            "stream.value" => ((JsonObject)broken["streams"]![0]!, "value"),
            _ when field.StartsWith("contract.", StringComparison.Ordinal) => ((JsonObject)broken["contract"]!, field["contract.".Length..]),
            _ => (broken, field),
        };
        holder[property] = mistake switch
        {
            "number" => 7,
            "string" => "0",
            _ => "MISTAKE",
        };
        var text = Capture(Preview(set, "tasks-a", "A"), broken, Preview(set, "tasks-c", "C"));
        var bytes = Encoding.UTF8.GetBytes(text.Replace("\"MISTAKE\"", mistake == "surrogate" ? "\"x\\uD800\"" : "\"x\uFFFF\"", StringComparison.Ordinal));
        if (mistake == "bytes")
            bytes = [.. bytes.SelectMany<byte, byte>(each => each == 0xEF ? [0xFF] : [each])];
        var first = Path.Combine(_directory.FullName, "a.json");
        System.IO.File.WriteAllBytes(first, bytes);
        var second = File(Capture(Preview(set, "tasks-d", "D")), "b.json");

        var (previews, messages) = Read(set, first, second);

        Assert.Equal(["tasks-a", "tasks-c", "tasks-d"], previews.Select(preview => preview.Id));
        var message = Assert.Single(messages);
        Assert.Contains(first, message, StringComparison.Ordinal);
        Assert.Contains(says, message, StringComparison.Ordinal);
    }

    // A contract the set refused, by its own rules or as another's clash, has its own error: its previews are left out,
    // and none of them is called stale. One the set does not have is still stale beside it.
    [Fact]
    public void A_preview_of_a_contract_the_set_refused_is_left_out_with_nothing_said()
    {
        var set = ContractSet.Read(
            ["App.dll"],
            path => new AssemblyStamps(
                path,
                Guid.Empty,
                ImmutableArray.Create(new StampedContract("App.ITasks", "App", Signature, EmitContextTests.Parsed(Signature))),
                ImmutableArray<NativeDiagnostic>.Empty,
                ImmutableArray.Create(("App.IRefused", "App"))),
            TestContext.Current.CancellationToken);
        var refused = Preview(set, "refused", "Refused");
        ((JsonObject)refused["contract"]!)["name"] = "App.IRefused";
        var unknown = Preview(set, "unknown", "Unknown");
        ((JsonObject)unknown["contract"]!)["name"] = "App.IUnknown";

        var (previews, messages) = Read(set, File(Capture(Preview(set), refused, unknown)));

        Assert.Equal(["tasks-empty"], previews.Select(preview => preview.Id));
        Assert.Contains("is stale: it was captured from contract App.IUnknown, of assembly App, which is not one of the run's contracts.", Assert.Single(messages), StringComparison.Ordinal);
    }

    // An assembly or an attribute the set could not read may register any contract: a preview of a contract the set
    // does not have may be of one of them, and nothing is said of it.
    [Fact]
    public void A_preview_of_a_contract_the_set_does_not_have_says_nothing_when_an_assembly_could_not_be_read()
    {
        var set = ContractSet.Read(
            ["App.dll", "Broken.dll"],
            path => path.EndsWith("Broken.dll", StringComparison.Ordinal)
                ? new AssemblyStamps(
                    path, null, ImmutableArray<StampedContract>.Empty,
                    ImmutableArray.Create(new NativeDiagnostic(NativeRules.UnreadableAssembly, NativeSeverity.Error, "The assembly cannot be read.", path)), Unnamed: true)
                : new AssemblyStamps(
                    path, Guid.Empty, ImmutableArray.Create(new StampedContract("App.ITasks", "App", Signature, EmitContextTests.Parsed(Signature))),
                    ImmutableArray<NativeDiagnostic>.Empty),
            TestContext.Current.CancellationToken);
        var unknown = Preview(set, "unknown", "Unknown");
        ((JsonObject)unknown["contract"]!)["name"] = "App.IUnknown";

        var (previews, messages) = Read(set, File(Capture(Preview(set), unknown)));

        Assert.True(set.Unnamed);
        Assert.Equal(["tasks-empty"], previews.Select(preview => preview.Id));
        Assert.Empty(messages);
    }

    // A capture OahuPreviews.Capture writes of the testing package's fixtures assembly, read back: each field as its
    // fixture gave it, joined to the contract the assembly registers by its full metadata name, that of a contract
    // nested in a class included, and checked against the hash the stamp reader reads.
    [Fact]
    public void A_capture_of_a_fixtures_assembly_reads_back_each_field()
    {
        var assembly = typeof(AdamE.Oahu.Testing.Previews.TasksPreviews).Assembly;
        var path = Path.Combine(_directory.FullName, "capture.json");
        using (var output = System.IO.File.Create(path))
            AdamE.Oahu.Testing.OahuPreviews.Capture(assembly, output);
        var set = ContractSet.Read([assembly.Location], TestContext.Current.CancellationToken);

        var (previews, messages) = Read(set, path);

        Assert.Empty(messages);
        Assert.Equal(["TasksViewModel.Loaded", "TasksViewModel.Nothing_yet", "badge-new", "tasks-seeded"], previews.Select(preview => preview.Id));
        Assert.All(previews, preview => Assert.Equal(path, preview.File));
        var badge = previews[2];
        Assert.Equal(("A new badge", "New_badge", "AdamE.Oahu.Testing.Previews.BadgePreviews.New_badge"), (badge.Title, badge.Name, badge.Source));
        Assert.Same(set.Contracts.Single(contract => contract.Stamp.FullName == "AdamE.Oahu.Testing.Previews.Panels+IBadgeViewModel"), badge.Contract);
        Assert.Equal("AdamE.Oahu.Testing.Previews", badge.Contract.Stamp.Assembly);
        Assert.Equal([(0, Text("New"))], badge.Streams.Select(stream => (stream.Number, stream.Bytes.ToArray())));
        var seeded = previews[3];
        Assert.Equal(("Two tasks", "Seeded", "AdamE.Oahu.Testing.Previews.TasksPreviews.Seeded"), (seeded.Title, seeded.Name, seeded.Source));
        Assert.Same(set.Contracts.Single(contract => contract.Stamp.FullName == "AdamE.Oahu.Testing.Previews.ITasksViewModel"), seeded.Contract);
        // A nullable string is its presence byte and the string; a string its length and UTF-8 bytes; a keyed list one
        // batch of a clear, tag 4, and an insert, tag 0, of each row at its index.
        byte[] rows = [3, 4, 0, 0, .. Text("a"), .. Text("Write"), 0, 1, .. Text("b"), .. Text("Test")];
        Assert.Equal(
            [(0, [1, .. Text("Due today")]), (1, Text("Buy milk")), (3, rows)],
            seeded.Streams.Select(stream => (stream.Number, stream.Bytes.ToArray())));

        static byte[] Text(string value) => [(byte)Encoding.UTF8.GetByteCount(value), .. Encoding.UTF8.GetBytes(value)];
    }
}
