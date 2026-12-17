using System.Globalization;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Swift;

/// <summary>
/// How generated Swift spells a contract value's type and reads and writes a value of it, in the text of one scope:
/// a record's or union's codec, or a model's codecs for its streams and members. It reads with a local named
/// <c>reader</c> and writes with one named <c>writer</c>, and names its own locals by the position of the field they
/// hold, so that no contract name meets them.
/// </summary>
/// <remarks>
/// Each name from outside the module is written with its module, through the file's <see cref="SwiftWriter"/>, and each
/// generated type bare, but a type the scope hides, which is named through its <see cref="SwiftNames.Alias"/> and
/// recorded in <see cref="Aliased"/>. Lists are read and written with the runtime's list cursors in loops written out,
/// and nullable values with its presence byte.
/// </remarks>
/// <param name="w">The text of the file.</param>
/// <param name="owner">What the scope is, as an exception's message names it, such as the type's or the model's name.</param>
/// <param name="hidden">The contract types the scope hides.</param>
internal sealed class SwiftCodec(SwiftWriter w, string owner, IReadOnlySet<string> hidden)
{
    private readonly SortedSet<string> _aliased = new(StringComparer.Ordinal);

    /// <summary>The text of the file.</summary>
    internal SwiftWriter Writer => w;

    /// <summary>The types whose <see cref="SwiftNames.Alias"/> the text names, in ordinal order.</summary>
    internal IReadOnlyCollection<string> Aliased => _aliased;

    // The local of the field at a position, and of a list inside it at a depth: `_3`, then `_3_1`, `_3_2`. A list's
    // cursor adds `l`, and its item, as the write binds it, `i`.
    internal static string Local(int at, int depth) => depth == 0 ? "_" + Number(at) : $"_{Number(at)}_{Number(depth)}";

    internal static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The type as Swift writes it: built-in values with their module, <c>T?</c> and <c>[T]</c> as sugar, no value as
    /// <c>Swift.Void</c>, and a generated type bare, or through its alias where the scope hides it.
    /// </summary>
    internal string Spell(ValueTypeModel value)
    {
        var spelled = value.Kind switch
        {
            ValueKind.Bool => w.Qualified(SwiftNames.SwiftModule, "Bool"),
            ValueKind.Int => w.Qualified(SwiftNames.SwiftModule, "Int32"),
            ValueKind.Long => w.Qualified(SwiftNames.SwiftModule, "Int64"),
            ValueKind.Double => w.Qualified(SwiftNames.SwiftModule, "Double"),
            ValueKind.String => w.Qualified(SwiftNames.SwiftModule, "String"),
            ValueKind.Instant => w.Qualified(SwiftNames.FoundationModule, "Date"),
            ValueKind.Duration => w.Qualified(SwiftNames.SwiftModule, "Duration"),
            ValueKind.Day => w.Qualified(SwiftNames.RuntimeModule, "OahuDay"),
            ValueKind.Time => w.Qualified(SwiftNames.RuntimeModule, "OahuTime"),
            ValueKind.Color => w.Qualified(SwiftNames.RuntimeModule, "OahuColor"),
            ValueKind.Bytes => w.Qualified(SwiftNames.FoundationModule, "Data"),
            ValueKind.Unit => w.Qualified(SwiftNames.SwiftModule, "Void"),
            ValueKind.List => "[" + Spell(value.Item!) + "]",
            ValueKind.Named => Named(value.Name!),
            _ => throw new InvalidOperationException($"A value of {value.Kind} has no Swift type in {owner}."),
        };
        return value.IsNullable ? spelled + "?" : spelled;
    }

    /// <summary>
    /// A generated type's name as the text writes it: through its alias where the scope hides it, which is then
    /// recorded, so that the alias is declared exactly when some text uses it.
    /// </summary>
    internal string Named(string name)
    {
        if (!hidden.Contains(name))
            return name;
        _aliased.Add(name);
        return SwiftNames.Alias(name);
    }

    // How a value that is not a list and not nullable is read, as an expression.
    private string ReadExpression(ValueTypeModel value) => value.Kind switch
    {
        ValueKind.Bool => "try reader.readBool()",
        ValueKind.Int => "try reader.readInt()",
        ValueKind.Long => "try reader.readLong()",
        ValueKind.Double => "try reader.readDouble()",
        ValueKind.String => "try reader.readString()",
        ValueKind.Instant => "try reader.readInstant()",
        ValueKind.Duration => "try reader.readDuration()",
        ValueKind.Day => "try reader.readDay()",
        ValueKind.Time => "try reader.readTime()",
        ValueKind.Color => "try reader.readColor()",
        ValueKind.Bytes => "try reader.readBytes()",
        ValueKind.Named => $"try {Named(value.Name!)}._read(&reader)",
        _ => throw new InvalidOperationException($"A value of {value.Kind} is not read as an expression in {owner}."),
    };

    /// <summary>How a value that is not a list is read, as an expression, nullable or not.</summary>
    internal string ItemExpression(ValueTypeModel value) =>
        value.IsNullable ? $"try reader.readPresence() ? {ReadExpression(value)} : nil" : ReadExpression(value);

    /// <summary>Reads a value into a new local of the name, of the field at a position and at a depth of lists.</summary>
    internal void ReadInto(ValueTypeModel value, string name, int at, int depth)
    {
        if (value.Kind != ValueKind.List)
        {
            w.Line(value.IsNullable ? $"let {name}: {Spell(value)} = {ItemExpression(value)}" : $"let {name} = {ReadExpression(value)}");
            return;
        }

        if (!value.IsNullable)
        {
            ReadList(value, name, at, depth);
            return;
        }

        w.Line($"var {name}: {Spell(value)} = nil");
        w.Block("if try reader.readPresence()", () =>
        {
            ReadList(value with { IsNullable = false }, name + "v", at, depth);
            w.Line($"{name} = {name}v");
        });
    }

    // Reads a list that is not nullable into a new local of the name: its count, then each item in a loop.
    private void ReadList(ValueTypeModel list, string name, int at, int depth)
    {
        var cursor = Local(at, depth) + "l";
        w.Line($"var {name}: {Spell(list)} = []");
        w.Line($"var {cursor} = try reader.readListCount()");
        w.Line($"{name}.reserveCapacity({cursor}.count)");
        w.Block($"while reader.nextItem(&{cursor})", () =>
        {
            var item = list.Item!;
            if (item.Kind != ValueKind.List)
            {
                w.Line($"{name}.append({ItemExpression(item)})");
                return;
            }

            var inner = Local(at, depth + 1);
            ReadInto(item, inner, at, depth + 1);
            w.Line($"{name}.append({inner})");
        });
    }

    /// <summary>
    /// Writes the value of the expression, of the field at a position and at a depth of lists. A nullable value is bound
    /// to the field's local, or to itself when it is a local already.
    /// </summary>
    internal void Write(ValueTypeModel value, string expression, int at, int depth)
    {
        if (!value.IsNullable)
        {
            WritePresent(value, expression, at, depth);
            return;
        }

        var local = depth == 0 ? Local(at, 0) : Local(at, depth - 1) + "i";
        w.Line(local == expression ? $"if let {local} {{" : $"if let {local} = {expression} {{");
        w.In(() =>
        {
            w.Line("writer.writePresence(true)");
            WritePresent(value with { IsNullable = false }, local, at, depth);
        });
        w.Line("} else {");
        w.In(() => w.Line("writer.writePresence(false)"));
        w.Line("}");
    }

    // Writes a value that is not null: a list as its count, then each item in a loop.
    private void WritePresent(ValueTypeModel value, string expression, int at, int depth)
    {
        switch (value.Kind)
        {
            case ValueKind.Bool:
                w.Line($"writer.writeBool({expression})");
                break;
            case ValueKind.Int:
                w.Line($"writer.writeInt({expression})");
                break;
            case ValueKind.Long:
                w.Line($"writer.writeLong({expression})");
                break;
            case ValueKind.Double:
                w.Line($"writer.writeDouble({expression})");
                break;
            case ValueKind.String:
                w.Line($"try writer.writeString({expression})");
                break;
            case ValueKind.Instant:
                w.Line($"try writer.writeInstant({expression})");
                break;
            case ValueKind.Duration:
                w.Line($"try writer.writeDuration({expression})");
                break;
            case ValueKind.Day:
                w.Line($"writer.writeDay({expression})");
                break;
            case ValueKind.Time:
                w.Line($"writer.writeTime({expression})");
                break;
            case ValueKind.Color:
                w.Line($"writer.writeColor({expression})");
                break;
            case ValueKind.Bytes:
                w.Line($"try writer.writeBytes({expression})");
                break;
            case ValueKind.Named:
                w.Line($"try {Named(value.Name!)}._write(&writer, {expression})");
                break;
            case ValueKind.List:
                var cursor = Local(at, depth) + "l";
                var item = Local(at, depth) + "i";
                w.Line($"var {cursor} = try writer.writeListCount({expression})");
                w.Block($"while let {item} = writer.nextItem(&{cursor})", () => Write(value.Item!, item, at, depth + 1));
                break;
            default:
                throw new InvalidOperationException($"A value of {value.Kind} is not written in {owner}.");
        }
    }
}
