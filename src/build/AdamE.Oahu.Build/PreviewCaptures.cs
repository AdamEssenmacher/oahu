using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build;

/// <summary>The replay one preview captured for one state, editable or keyed list: its stream's number and its bytes.</summary>
/// <param name="Number">The stream's number in its contract.</param>
/// <param name="Bytes">The replay's bytes, as the exporter wrote them.</param>
internal sealed record CapturedStream(int Number, EquatableArray<byte> Bytes);

/// <summary>
/// One preview of a capture file, joined to the contract of the run's set it was captured from.
/// </summary>
/// <param name="Id">The preview's ID, unique in the run.</param>
/// <param name="Title">Its title.</param>
/// <param name="Name">The name of its C# method, which names its case in a catalog.</param>
/// <param name="Source">Its method's full name, as a message names the preview.</param>
/// <param name="Contract">The contract of the set it was captured from.</param>
/// <param name="Streams">Its replays, one for each state, editable and keyed list of the contract, in stream order.</param>
/// <param name="File">The absolute path of the capture file it is in.</param>
internal sealed record CapturedPreview(
    string Id, string Title, string Name, string Source, SetContract Contract, EquatableArray<CapturedStream> Streams, string File);

/// <summary>
/// Reads the capture files of a run, which the build writes from an app's preview fixtures, and joins each preview to
/// a contract of the run's set: the input of each language's preview catalogs.
/// </summary>
/// <remarks>
/// <para>
/// <b>The format</b>, version 1: UTF-8 JSON, an object with <c>version</c>, the number 1, and <c>previews</c>, an array
/// of objects, each with the strings <c>id</c>, <c>title</c>, <c>name</c> and <c>source</c>; <c>contract</c>, an object
/// with the strings <c>name</c>, the contract's full name, <c>assembly</c>, the name of the assembly that defines it, and
/// <c>hash</c>, 16 hexadecimal digits; and <c>streams</c>, an array of objects of a <c>number</c> and a <c>value</c>, the
/// base64 of the stream's replay. Other properties are ignored.
/// </para>
/// <para>
/// Each problem is <see cref="NativeRules.PreviewsInvalid"/>, about the capture file, and every one is reported: a file
/// that cannot be read, that is not JSON or not of the format, or of another version, which gives nothing else of it; a
/// preview whose fields are missing, of the wrong kind or text that is not well-formed Unicode, whose ID is empty or whose method's name cannot name a case,
/// which is ASCII letters, digits and underscores starting with a letter; a value that is not base64, or a stream given
/// twice; a contract the run does not have, or of another hash, which says the capture is stale; a stream that is not one
/// of the contract's states, editables and keyed lists, or one of them left out; and a second preview of an ID, compared
/// ordinally. A preview with a problem is left out of the run's previews. When the set has errors, a preview of a
/// contract it does not have is left out with nothing said: the set may have refused that contract, or not read the
/// assembly that registers it, and its own error is the one problem. A contract the set does not know beside an
/// unrelated error is reported by the run after the error is fixed.
/// </para>
/// </remarks>
internal static class PreviewCaptures
{
    /// <summary>The version of the capture format this tool reads.</summary>
    internal const int Version = 1;

    /// <summary>Reads the capture files, and joins their previews to the set's contracts.</summary>
    /// <param name="paths">The capture files' absolute paths.</param>
    /// <param name="set">The run's contracts.</param>
    /// <param name="cancellationToken">Checked before each file.</param>
    /// <returns>
    /// The previews, in ordinal order of their IDs; and the diagnostics, file by file in ordinal order of the path, each
    /// file's in the order of its previews, then each ID given twice.
    /// </returns>
    internal static (ImmutableArray<CapturedPreview> Previews, ImmutableArray<NativeDiagnostic> Diagnostics) Read(
        IEnumerable<string> paths, ContractSet set, CancellationToken cancellationToken = default)
    {
        var diagnostics = ImmutableArray.CreateBuilder<NativeDiagnostic>();
        var read = new List<CapturedPreview>();
        foreach (var path in paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            read.AddRange(ReadFile(path, set, diagnostics));
        }

        var previews = ImmutableArray.CreateBuilder<CapturedPreview>();
        foreach (var group in read.GroupBy(preview => preview.Id, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var first = group.First();
            previews.Add(first);
            foreach (var other in group.Skip(1))
            {
                diagnostics.Add(Error(other.File,
                    $"The preview {other.Source} has the ID \"{Shown(other.Id)}\", as the preview {first.Source} of {first.File} has. " +
                    "Each preview's ID is unique in the app: give one of them another."));
            }
        }

        return (previews.ToImmutable(), diagnostics.ToImmutable());
    }

    private static List<CapturedPreview> ReadFile(string path, ContractSet set, ImmutableArray<NativeDiagnostic>.Builder diagnostics)
    {
        var previews = new List<CapturedPreview>();
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            diagnostics.Add(Error(path, $"The preview capture {path} cannot be read: {EmitContext.Bounded(exception.Message)}"));
            return previews;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException exception)
        {
            diagnostics.Add(Error(path, $"The preview capture {path} is not JSON: {EmitContext.Bounded(exception.Message)} {Rebuild}"));
            return previews;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number)
            {
                diagnostics.Add(Error(path, $"The preview capture {path} is not a capture: it is no object with a version. {Rebuild}"));
                return previews;
            }

            if (!version.TryGetInt32(out var number) || number != Version)
            {
                diagnostics.Add(Error(path,
                    $"The preview capture {path} is of version {Shown(version.GetRawText())}, and this build tool reads version " +
                    $"{Count(Version)}. Build the previews with the AdamE.Oahu.Testing of this AdamE.Oahu.Build's version."));
                return previews;
            }

            if (!root.TryGetProperty("previews", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                diagnostics.Add(Error(path, $"The preview capture {path} has no array of previews. {Rebuild}"));
                return previews;
            }

            var at = 0;
            foreach (var element in list.EnumerateArray())
            {
                if (Preview(path, at++, element, set, diagnostics) is { } preview)
                    previews.Add(preview);
            }
        }

        return previews;
    }

    private static CapturedPreview? Preview(string path, int at, JsonElement element, ContractSet set, ImmutableArray<NativeDiagnostic>.Builder diagnostics)
    {
        var where = $"Preview {Count(at)} of the capture {path}";
        if (element.ValueKind != JsonValueKind.Object)
            return Problem($"{where} is not an object.");

        // Each field the format gives: missing or of another kind, or a string that does not decode as Unicode, as an
        // escaped lone surrogate or bytes that are not UTF-8 do not.
        var missing = new List<string>();
        var undecodable = new List<string>();
        string? Take(JsonElement? holder, string property, string named)
        {
            var (kind, text) = holder is { } value ? Text(value, property) : (Field.Missing, null);
            if (kind == Field.Missing)
                missing.Add(named);
            else if (kind == Field.Undecodable)
                undecodable.Add(named);
            return text;
        }

        var id = Take(element, "id", "id");
        var title = Take(element, "title", "title");
        var name = Take(element, "name", "name");
        var source = Take(element, "source", "source");
        var contract = element.TryGetProperty("contract", out var found) && found.ValueKind == JsonValueKind.Object ? found : (JsonElement?)null;
        var contractName = Take(contract, "name", "contract.name");
        var assembly = Take(contract, "assembly", "contract.assembly");
        var hash = Take(contract, "hash", "contract.hash");
        var streams = element.TryGetProperty("streams", out var array) && array.ValueKind == JsonValueKind.Array ? array : (JsonElement?)null;
        if (streams is null)
            missing.Add("streams");
        if (missing.Count > 0 || undecodable.Count > 0)
        {
            var parts = new List<string>();
            if (missing.Count > 0)
                parts.Add($"no {string.Join(", no ", missing)} of the kind the format gives");
            if (undecodable.Count > 0)
                parts.Add($"text that is not well-formed Unicode in {string.Join(", ", undecodable)}");
            return Problem($"{where} has {string.Join(", and ", parts)}. {Rebuild}");
        }

        var named = $"The preview {source} of the capture {path}";
        if (id!.Length == 0)
            return Problem($"{named} has an empty ID.");
        if (name!.Length == 0 || !char.IsAsciiLetter(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            return Problem($"{named} is of a method named \"{Shown(name)}\", and a catalog names its case by the method, which is " +
                "ASCII letters, digits and underscores and starts with a letter: rename the method.");
        }

        if (hash!.Length != 16 || !ulong.TryParse(hash, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var captured))
            return Problem($"{named} has the contract hash \"{Shown(hash)}\", which is not 16 hexadecimal digits. {Rebuild}");

        var replays = new SortedDictionary<int, CapturedStream>();
        var bad = new List<string>();
        foreach (var stream in streams!.Value.EnumerateArray())
        {
            var (kind, value) = stream.ValueKind == JsonValueKind.Object ? Text(stream, "value") : (Field.Missing, null);
            if (kind == Field.Missing || !stream.TryGetProperty("number", out var numberElement) ||
                numberElement.ValueKind != JsonValueKind.Number || !numberElement.TryGetInt32(out var number) || number < 0)
            {
                bad.Add("a stream that is not a number and a value");
                continue;
            }

            // A value that does not decode as Unicode is not base64 either.
            if (value is null || Base64(value) is not { } decoded)
                bad.Add($"stream {Count(number)}, whose value is not base64");
            else if (!replays.TryAdd(number, new CapturedStream(number, decoded.ToImmutableArray())))
                bad.Add($"stream {Count(number)} twice");
        }

        if (bad.Count > 0)
            return Problem($"{named} has {string.Join(", ", bad.Distinct(StringComparer.Ordinal))}. {Rebuild}");

        var joined = set.Contracts.FirstOrDefault(each =>
            string.Equals(each.Stamp.FullName, contractName, StringComparison.Ordinal) && string.Equals(each.Stamp.Assembly, assembly, StringComparison.Ordinal));
        if (joined is null)
        {
            // Every contract the set refuses and every assembly it cannot read is an error of the set, which fails the run:
            // then the contract may be one of them, and nothing is said of it.
            if (set.HasErrors)
                return null;
            return Problem($"{named} is stale: it was captured from contract {contractName}, of assembly {assembly}, which is not one " +
                $"of the run's contracts. {Rebuild}");
        }

        if (joined.Stamp.Model.Hash != captured)
        {
            return Problem($"{named} is stale: it was captured from another version of contract {contractName}, of hash {hash}, " +
                $"and the run's is of hash {ContractSignature.HashText(joined.Stamp.Model.Hash)}. {Rebuild}");
        }

        var current = joined.Stamp.Model.Streams.Where(stream => stream.Kind != StreamKind.Events).Select(stream => stream.Number).ToHashSet();
        var extra = replays.Keys.Where(number => !current.Contains(number)).ToList();
        var left = current.Where(number => !replays.ContainsKey(number)).Order().ToList();
        if (extra.Count > 0 || left.Count > 0)
        {
            var parts = new List<string>();
            if (extra.Count > 0)
                parts.Add($"streams {string.Join(", ", extra.Select(Count))}, which are not states, editables or keyed lists of its contract");
            if (left.Count > 0)
                parts.Add($"no stream {string.Join(", ", left.Select(Count))}");
            return Problem($"{named} has {string.Join(", and ", parts)}. {Rebuild}");
        }

        return new CapturedPreview(id, title!, name, source!, joined, replays.Values.ToImmutableArray(), path);

        CapturedPreview? Problem(string message)
        {
            diagnostics.Add(Error(path, message));
            return null;
        }
    }

    private const string Rebuild = "Build the app again, so that its previews are captured again.";

    private enum Field
    {
        Text,
        Missing,
        Undecodable,
    }

    // A string property's text; or Missing, when it is not there or not a string; or Undecodable, when its escapes or
    // its bytes are not well-formed Unicode, which JsonElement.GetString throws for. A text it gives is well-formed.
    private static (Field Kind, string? Text) Text(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            return (Field.Missing, null);
        try
        {
            return (Field.Text, value.GetString());
        }
        catch (InvalidOperationException)
        {
            return (Field.Undecodable, null);
        }
    }

    // The bytes of base64 in its canonical alphabet with its padding, and nothing else, not white space either; or null.
    private static byte[]? Base64(string text)
    {
        if (text.Length % 4 != 0 || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')))
            return null;
        var padding = text.Length - text.TrimEnd('=').Length;
        if (padding > 2 || text.TrimEnd('=').Contains('=', StringComparison.Ordinal))
            return null;
        var bytes = new byte[text.Length / 4 * 3];
        return Convert.TryFromBase64String(text, bytes, out var written) && Convert.ToBase64String(bytes, 0, written) == text ? bytes[..written] : null;
    }

    // A text from the file as a message shows it: its first 100 characters.
    private static string Shown(string text) => text.Length <= 100 ? text : string.Concat(text.AsSpan(0, 100), "…");

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    private static NativeDiagnostic Error(string path, string message) => new(NativeRules.PreviewsInvalid, NativeSeverity.Error, message, path);
}
