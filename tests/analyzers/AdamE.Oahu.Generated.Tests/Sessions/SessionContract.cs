using System.Globalization;
using System.Text.Json.Nodes;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Conformance;

namespace AdamE.Oahu.Generated.Tests.Sessions;

/// <summary>A stream of a contract, as its signature declares it, with the type of its messages.</summary>
internal sealed record SessionStream(int Number, string Kind, string Name, VectorType Type);

/// <summary>A member of a contract, as its signature declares it, with the type of its argument, or none.</summary>
internal sealed record SessionMember(int Number, string Kind, string Name, VectorType? Type, int? Stream);

/// <summary>
/// A contract as a session file describes it, read from the signature its generated exporter is registered with: its
/// streams and members by number, and its types in the wire format vector file's form, so that the value of a message
/// or an argument is written as a vector's value is.
/// </summary>
/// <remarks>
/// The signature is the contract model's canonical one, which <c>docs/contract-model.md</c> gives. This reads only what
/// the sessions' contract uses of it: a stream, an edit, a method with no value or one that returns void or a Task, and
/// a record, an enum or a union, keyed or not. A keyed list's messages are batches of its rows, so its type is
/// <c>batch&lt;Row&gt;</c>.
/// </remarks>
internal sealed class SessionContract
{
    private readonly Dictionary<string, VectorType> _declared = new(StringComparer.Ordinal);

    private SessionContract(string name, ulong hash, string signature)
    {
        Name = name;
        Hash = hash;
        Signature = signature;
        var lines = signature.Split('\n');

        // Every type first, so a field can name one declared after it; then their fields; then the streams and members.
        var typeLines = lines.Where(line => line.StartsWith("type ", StringComparison.Ordinal)).ToList();
        foreach (var line in typeLines)
            Declare(line);
        foreach (var line in typeLines)
            Fill(line);

        foreach (var line in lines)
        {
            var words = line.Split(' ', 4);
            if (words[0] == "stream")
            {
                var (streamName, type) = Split(words[3], ": ");
                Streams.Add(new SessionStream(
                    Number(words[1]), words[2], streamName,
                    words[2] == "list" ? Parse($"batch<{type}>", whole: true) : Parse(type, whole: true)));
            }
            else if (words[0] == "member" && words[2] == "edit")
            {
                var (memberName, stream) = Split(words[3], ": stream ");
                var edited = Number(stream);
                Members.Add(new SessionMember(Number(words[1]), "edit", memberName, Streams.Single(each => each.Number == edited).Type, edited));
            }
            else if (words[0] == "member")
            {
                // A method that returns a Task has " task" after its parentheses. A session plays both kinds alike.
                var method = words[3].EndsWith(") task", StringComparison.Ordinal) ? words[3][..^" task".Length] : words[3];
                var open = method.IndexOf('(', StringComparison.Ordinal);
                var parameter = method[(open + 1)..^1];
                Members.Add(new SessionMember(
                    Number(words[1]), words[2], method[..open],
                    parameter.Length == 0 ? null : Parse(Split(parameter, ": ").Right, whole: false), null));
            }
        }
    }

    /// <summary>The contract's native name.</summary>
    public string Name { get; }

    /// <summary>The contract's hash, as its exporter has it.</summary>
    public ulong Hash { get; }

    /// <summary>The canonical signature, lines joined by line feeds.</summary>
    public string Signature { get; }

    public List<SessionStream> Streams { get; } = [];

    public List<SessionMember> Members { get; } = [];

    /// <summary>The contract's records, enums and unions, in the signature's order.</summary>
    public List<VectorType> Types { get; } = [];

    /// <summary>The contract of a generated exporter, read from the signature its assembly registers it with.</summary>
    public static SessionContract Of<TContract>(OahuExporter exporter)
        where TContract : class
    {
        var registration = typeof(TContract).Assembly.GetCustomAttributes(inherit: false)
            .OfType<OahuExporterRegistrationAttribute<TContract>>()
            .Single();
        return new SessionContract(exporter.ContractName, exporter.ContractHash, registration.Signature);
    }

    public SessionStream Stream(int number) => Streams.Single(stream => stream.Number == number);

    public SessionMember Member(int number) => Members.Single(member => member.Number == number);

    /// <summary>The types in the vector file's form: each one's name and its fields, values or cases.</summary>
    public JsonArray TypesNode() => new([.. Types.Select(TypeNode)]);

    private static JsonNode TypeNode(VectorType type) => type switch
    {
        RecordType record => new JsonObject { ["name"] = record.Text, ["record"] = Fields(record.Fields) },
        EnumType @enum => new JsonObject { ["name"] = @enum.Text, ["enum"] = new JsonArray([.. @enum.Values.Select(value => (JsonNode)value)]) },
        UnionType union => new JsonObject
        {
            ["name"] = union.Text,
            ["union"] = new JsonArray([.. union.Cases.Select(@case => (JsonNode)new JsonObject { ["name"] = @case.Name, ["fields"] = Fields(@case.Fields) })]),
        },
        _ => throw new InvalidOperationException($"{type} is not a declared type."),
    };

    private static JsonArray Fields(IEnumerable<VectorField> fields) =>
        new([.. fields.Select(field => (JsonNode)new JsonObject { ["name"] = field.Name, ["type"] = field.Type.Text })]);

    // `type Name = [keyed ]record {…}`, `enum {…}` or `[keyed ]union {…}`: declares the name.
    private void Declare(string line)
    {
        var (name, shape) = TypeLine(line);
        VectorType type = shape.Kind switch
        {
            "record" => new RecordType(name),
            "union" => new UnionType(name),
            "enum" => new EnumType(name, [.. Items(shape.Body)]),
            _ => throw new InvalidDataException($"The signature line \"{line}\" declares no record, enum or union."),
        };
        _declared.Add(name, type);
        Types.Add(type);
    }

    // The fields of a record, and the cases of a union with their fields.
    private void Fill(string line)
    {
        var (name, shape) = TypeLine(line);
        switch (_declared[name])
        {
            case RecordType record:
                record.Fields.AddRange(FieldList(shape.Body));
                break;
            case UnionType union:
                foreach (var @case in Items(shape.Body))
                {
                    var open = @case.IndexOf(" {", StringComparison.Ordinal);
                    union.Cases.Add(new VectorCase(@case[..open], [.. FieldList(@case[(open + 2)..^1])]));
                }

                break;
        }
    }

    private IEnumerable<VectorField> FieldList(string body) =>
        Items(body).Select(item => Split(item, ": ")).Select(field => new VectorField(field.Left, Parse(field.Right, whole: false)));

    private VectorType Parse(string text, bool whole) => VectorTypeParser.Parse(text, _declared, whole);

    private static (string Name, (string Kind, string Body) Shape) TypeLine(string line)
    {
        var (name, definition) = Split(line["type ".Length..], " = ");
        if (definition.StartsWith("keyed ", StringComparison.Ordinal))
            definition = definition["keyed ".Length..];
        var (kind, body) = Split(definition, " {");
        return (name, (kind, body[..^1]));
    }

    // The items of a list in braces, split at the commas outside braces and angle brackets.
    private static IEnumerable<string> Items(string body)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            depth += body[i] is '{' or '<' ? 1 : body[i] is '}' or '>' ? -1 : 0;
            if (depth == 0 && body[i] == ',')
            {
                yield return body[start..i].Trim();
                start = i + 1;
            }
        }

        if (body.Trim().Length > 0)
            yield return body[start..].Trim();
    }

    private static (string Left, string Right) Split(string text, string separator)
    {
        var at = text.IndexOf(separator, StringComparison.Ordinal);
        return at < 0 ? throw new InvalidDataException($"\"{text}\" has no \"{separator}\".") : (text[..at], text[(at + separator.Length)..]);
    }

    private static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
}
