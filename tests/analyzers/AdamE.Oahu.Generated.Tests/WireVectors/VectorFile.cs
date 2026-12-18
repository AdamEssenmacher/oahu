using System.Collections;
using System.Globalization;
using System.Text.Json;

namespace AdamE.Oahu.Generated.Tests.WireVectors;

/// <summary>One vector of the wire format's vector file.</summary>
internal sealed record Vector(string Name, string Type, string Kind, JsonElement? Value, string? Hex, string? Writes, string? Reason)
{
    /// <summary>Whether the vector's type is a keyed list's batch.</summary>
    public bool IsBatch => Type.StartsWith("batch<", StringComparison.Ordinal);
}

/// <summary>
/// The wire format's vectors, tests/conformance/wire-format/vectors.json, and the C# value of a vector's JSON value.
/// The file's README says what each field holds and how a value is written.
/// </summary>
internal sealed class VectorFile
{
    private readonly Dictionary<string, JsonElement> _types = new(StringComparer.Ordinal);

    private VectorFile()
    {
        // The file's values nest up to 256 levels.
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "WireFormat", "vectors.json"));
        var root = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1024 }).RootElement;
        foreach (var type in root.GetProperty("types").EnumerateArray())
            _types.Add(type.GetProperty("name").GetString()!, type);

        Vectors =
        [
            .. root.GetProperty("vectors").EnumerateArray().Select(entry => new Vector(
                entry.GetProperty("name").GetString()!,
                entry.GetProperty("type").GetString()!,
                entry.GetProperty("kind").GetString()!,
                entry.TryGetProperty("value", out var value) ? value : null,
                entry.TryGetProperty("hex", out var hex) ? hex.GetString() : null,
                entry.TryGetProperty("writes", out var writes) ? writes.GetString() : null,
                entry.TryGetProperty("reason", out var reason) ? reason.GetString() : null)),
        ];
    }

    /// <summary>The file, read once.</summary>
    public static VectorFile Current { get; } = new();

    /// <summary>Every vector, in the file's order.</summary>
    public IReadOnlyList<Vector> Vectors { get; }

    /// <summary>The C# value of a JSON value of a type expression, as the C# type the contract gives it.</summary>
    public object? Build(string type, JsonElement json, Type clr)
    {
        if (type.EndsWith('?'))
        {
            return json.ValueKind == JsonValueKind.Null
                ? null
                : Build(type[..^1], json, Nullable.GetUnderlyingType(clr) ?? clr);
        }

        if (type.StartsWith("list<", StringComparison.Ordinal))
        {
            var item = clr.GetGenericArguments()[0];
            var items = Array.CreateInstance(item, json.GetArrayLength());
            var index = 0;
            foreach (var element in json.EnumerateArray())
                items.SetValue(Build(type["list<".Length..^1], element, item), index++);
            return typeof(OahuList).GetMethod(nameof(OahuList.CreateRange))!.MakeGenericMethod(item).Invoke(null, [items]);
        }

        switch (type)
        {
            case "bool":
                return json.GetBoolean();
            case "int":
                return json.GetInt32();
            case "long":
                return Long(json);
            case "double":
                return BitConverter.UInt64BitsToDouble(ulong.Parse(json.GetString()!, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            case "string":
                // A string with a lone surrogate is an array of its code units.
                return json.ValueKind == JsonValueKind.String
                    ? json.GetString()
                    : new string([.. json.EnumerateArray().Select(unit => (char)unit.GetInt32())]);
            case "instant":
                return DateTimeOffset.FromUnixTimeMilliseconds(Long(json));
            case "duration":
                return new TimeSpan(Long(json));
            case "day":
                return DateOnly.FromDayNumber(DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber + json.GetInt32());
            case "time":
                return new TimeOnly(Long(json));
            case "bytes":
                return OahuBytes.Create(Convert.FromHexString(json.GetString()!));
            case "color":
                return new OahuColor(
                    json.GetProperty("red").GetByte(), json.GetProperty("green").GetByte(), json.GetProperty("blue").GetByte(), json.GetProperty("alpha").GetByte());
            case "unit":
                return OahuUnit.Value;
        }

        var declared = _types[type];
        if (declared.TryGetProperty("enum", out _))
            return Enum.Parse(clr, json.GetString()!);

        if (declared.TryGetProperty("record", out var fields))
            return Construct(clr, fields, json);

        // A union's value is an object with one key, its case's name.
        var chosen = json.EnumerateObject().Single();
        var @case = declared.GetProperty("union").EnumerateArray().Single(candidate => candidate.GetProperty("name").GetString() == chosen.Name);
        return Construct(clr.GetNestedType(chosen.Name)!, @case.GetProperty("fields"), chosen.Value);
    }

    /// <summary>The batch of a JSON array of operations, as an <c>IReadOnlyList&lt;ListOp&lt;TRow&gt;&gt;</c>.</summary>
    public object BuildBatch(string type, JsonElement json, Type row)
    {
        var rowType = type["batch<".Length..^1];
        var batch = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(typeof(ListOp<>).MakeGenericType(row)))!;
        foreach (var operation in json.EnumerateArray())
        {
            var named = operation.EnumerateObject().Single();
            var fields = named.Value;
            batch.Add(named.Name switch
            {
                "insert" => Operation("Insert", fields.GetProperty("index").GetInt32(), Build(rowType, fields.GetProperty("item"), row)),
                "remove" => Operation("Remove", fields.GetProperty("index").GetInt32()),
                "move" => Operation("Move", fields.GetProperty("from").GetInt32(), fields.GetProperty("to").GetInt32()),
                "replace" => Operation("Replace", fields.GetProperty("index").GetInt32(), Build(rowType, fields.GetProperty("item"), row)),
                "clear" => Operation("Clear"),
                _ => throw new InvalidDataException($"The operation {named.Name} is not one a batch has."),
            });
        }

        return batch;

        object Operation(string name, params object?[] arguments) =>
            Activator.CreateInstance(typeof(ListOp<>).GetNestedType(name)!.MakeGenericType(row), arguments)!;
    }

    // A record or a case from its fields, through the constructor that takes them all.
    private object Construct(Type clr, JsonElement fields, JsonElement json)
    {
        var count = fields.GetArrayLength();
        if (count == 0)
            return Activator.CreateInstance(clr)!;

        var constructor = clr.GetConstructors().Single(candidate => candidate.GetParameters().Length == count);
        var parameters = constructor.GetParameters();
        var arguments = new object?[count];
        var index = 0;
        foreach (var field in fields.EnumerateArray())
        {
            var name = field.GetProperty("name").GetString()!;
            Xunit.Assert.Equal(name, parameters[index].Name);
            arguments[index] = Build(field.GetProperty("type").GetString()!, json.GetProperty(name), parameters[index].ParameterType);
            index++;
        }

        return constructor.Invoke(arguments);
    }

    /// <summary>
    /// Whether a type expression holds a bytes value: names <c>bytes</c>, as <c>bytes?</c> and <c>list&lt;bytes&gt;</c>
    /// do, or names a declared type whose fields reach one, such as <c>Attachment</c> and <c>Payload</c>.
    /// </summary>
    /// <remarks>
    /// A contract cannot hold a bytes value yet, so the vectors of these types are left out. The next pull request,
    /// which lets a contract hold one, deletes this method and its calls.
    /// </remarks>
    public bool InvolvesBytes(string type)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Reaches(type);

        bool Reaches(string expression) =>
            expression.Split(['<', '>', '?'], StringSplitOptions.RemoveEmptyEntries).Any(name =>
                name == "bytes" ||
                (_types.TryGetValue(name, out var declared) && seen.Add(name) && FieldTypes(declared).Any(Reaches)));

        static IEnumerable<string> FieldTypes(JsonElement declared) =>
            declared.TryGetProperty("record", out var fields) ? TypesOf(fields)
            : declared.TryGetProperty("union", out var cases)
                ? cases.EnumerateArray().SelectMany(@case => TypesOf(@case.GetProperty("fields")))
            : [];

        static IEnumerable<string> TypesOf(JsonElement fields) =>
            fields.EnumerateArray().Select(field => field.GetProperty("type").GetString()!);
    }

    private static long Long(JsonElement json) => long.Parse(json.GetString()!, CultureInfo.InvariantCulture);
}
