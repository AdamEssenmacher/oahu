using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The source file of one record, union or enum: the type, and a constant of the same name that is its codec, an
/// <c>OahuCodec</c> of the runtime, whose <c>read</c> and <c>write</c> read and write a value as the wire format says.
/// A type and a constant are two meanings of one name in TypeScript, so an import of the name brings both.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// A record is an <c>interface</c> with a <c>readonly</c> property for each field, in order. A row's key is its
/// <c>key</c>, a field as any other.
/// </description></item>
/// <item><description>
/// A union is a type of one object type for each case, told apart by the property <c>kind</c>, whose value is the case's
/// name in lower camel case as a string, with the case's fields beside it: what TypeScript narrows in a <c>switch</c>.
/// A case's field that would be <c>kind</c> is <c>kind_</c>.
/// </description></item>
/// <item><description>
/// An enum is a type of its values' names in lower camel case, as strings. Its codec is an <c>OahuEnumCodec</c>, which
/// also has <c>values</c>, a frozen array of every value in declaration order. The wire carries a value's position,
/// which the codec switches on both ways.
/// </description></item>
/// <item><description>
/// A record's or a union's codec counts one level of nesting with the runtime's <c>nested</c>; an enum's holds nothing
/// and does not. A value that is none of an enum's, or an object whose <c>kind</c> is none of a union's cases, which
/// JavaScript can pass where the type says otherwise, is refused with the writer's <c>refuseValue</c>.
/// </description></item>
/// <item><description>
/// A codec refers to another type's codec only inside its functions, which run after every module has loaded, so two
/// types that hold each other, whose files import each other, load in either order.
/// </description></item>
/// </list>
/// </remarks>
internal static class TypeScriptValueTypes
{
    private const string Indent = "  ";

    /// <summary>The named types a type's fields, or its cases' fields, refer to, the type itself among them if it holds itself.</summary>
    internal static IEnumerable<string> Referenced(NamedTypeModel type) =>
        type.Fields.Concat(type.Cases.SelectMany(@case => @case.Fields)).SelectMany(field => Referenced(field.Type));

    /// <summary>The named type a value's type refers to, through its lists, if any.</summary>
    internal static IEnumerable<string> Referenced(ValueTypeModel type)
    {
        for (var each = type; each is not null; each = each.Item)
        {
            if (each.Kind == ValueKind.Named)
                yield return each.Name!;
        }
    }

    /// <summary>The file's text.</summary>
    /// <param name="runtime">The runtime's module.</param>
    /// <param name="type">The type.</param>
    internal static string Source(string runtime, NamedTypeModel type)
    {
        var imports = new TypeScriptImports(runtime, type.Name, Referenced(type).Append(type.Name).ToHashSet(StringComparer.Ordinal));
        var codec = new TypeScriptCodec(imports);
        var body = new StringBuilder();
        switch (type.Kind)
        {
            case NamedKind.Record:
                Record(body, imports, codec, type);
                break;
            case NamedKind.Union:
                Union(body, imports, codec, type);
                break;
            default:
                Enum(body, imports, type);
                break;
        }

        return TypeScriptText.Header(null).Append(imports.Lines("./")).Append('\n').Append(body).ToString();
    }

    private static void Record(StringBuilder body, TypeScriptImports imports, TypeScriptCodec codec, NamedTypeModel type)
    {
        var name = type.Name;
        TypeScriptText.Doc(body, "", type.IsKeyed
            ? $"The record {name}, a row of a keyed list: its key is what tells it from the other rows."
            : $"The record {name}.");
        if (type.Fields.Length == 0)
        {
            body.Append("export interface ").Append(name).Append(" {}\n");
        }
        else
        {
            body.Append("export interface ").Append(name).Append(" {\n");
            foreach (var field in type.Fields)
                body.Append(Indent).Append("readonly ").Append(TypeScriptNames.Field(field.Name)).Append(": ").Append(codec.Type(field.Type)).Append(";\n");
            body.Append("}\n");
        }

        body.Append('\n');
        TypeScriptText.Doc(body, "", $"The codec of {name}: it reads and writes one as the wire format says.");
        body.Append("export const ").Append(name).Append(": ").Append(imports.Type("OahuCodec")).Append('<').Append(name).Append("> = {\n");
        if (type.Fields.Length == 0)
        {
            body.Append(Indent).Append("read: (reader) => reader.nested((): ").Append(name).Append(" => ({})),\n")
                .Append(Indent).Append("write: (writer) => {\n")
                .Append(Indent + Indent).Append("writer.nested(() => {});\n")
                .Append(Indent).Append("},\n");
        }
        else
        {
            body.Append(Indent).Append("read: (reader) =>\n")
                .Append(Indent + Indent).Append("reader.nested((): ").Append(name).Append(" => ({\n");
            foreach (var field in type.Fields)
                body.Append(Indent + Indent + Indent).Append(TypeScriptNames.Field(field.Name)).Append(": ").Append(codec.Read(field.Type, "reader")).Append(",\n");
            body.Append(Indent + Indent).Append("})),\n")
                .Append(Indent).Append("write: (writer, value) => {\n")
                .Append(Indent + Indent).Append("writer.nested(() => {\n");
            foreach (var field in type.Fields)
                body.Append(Indent + Indent + Indent).Append(codec.Write(field.Type, "writer", "value." + TypeScriptNames.Field(field.Name))).Append(";\n");
            body.Append(Indent + Indent).Append("});\n")
                .Append(Indent).Append("},\n");
        }

        body.Append("};\n");
    }

    private static void Union(StringBuilder body, TypeScriptImports imports, TypeScriptCodec codec, NamedTypeModel type)
    {
        var name = type.Name;
        var count = Number(type.Cases.Length);
        TypeScriptText.Doc(body, "", type.IsKeyed
            ? $"The union {name}, a row of a keyed list: one of its cases, which kind tells apart. Its key is what tells it from the other rows."
            : $"The union {name}: one of its cases, which kind tells apart.");
        body.Append("export type ").Append(name).Append(" =\n");
        for (var at = 0; at < type.Cases.Length; at++)
        {
            var @case = type.Cases[at];
            var parts = @case.Fields
                .Select(field => $"readonly {TypeScriptNames.CaseField(field.Name)}: {codec.Type(field.Type)}")
                .Prepend($"readonly {TypeScriptNames.Kind}: \"{TypeScriptNames.Text(@case.Name)}\"")
                .ToList();
            body.Append(Indent).Append("| ").Append(TypeScriptText.Group(Indent + "| ", "{", parts, ";", "}", Indent + Indent, ";"))
                .Append(at == type.Cases.Length - 1 ? ";\n" : "\n");
        }

        body.Append('\n');
        TypeScriptText.Doc(body, "", $"The codec of {name}: it reads and writes one as the wire format says.");
        var inCase = Indent + Indent + Indent + Indent;
        body.Append("export const ").Append(name).Append(": ").Append(imports.Type("OahuCodec")).Append('<').Append(name).Append("> = {\n")
            .Append(Indent).Append("read: (reader) =>\n")
            .Append(Indent + Indent).Append("reader.nested((): ").Append(name).Append(" => {\n")
            .Append(Indent + Indent + Indent).Append("switch (reader.readIndex(").Append(count).Append(")) {\n");
        for (var at = 0; at < type.Cases.Length; at++)
        {
            var @case = type.Cases[at];
            var parts = @case.Fields
                .Select(field => $"{TypeScriptNames.CaseField(field.Name)}: {codec.Read(field.Type, "reader")}")
                .Prepend($"{TypeScriptNames.Kind}: \"{TypeScriptNames.Text(@case.Name)}\"")
                .ToList();
            // The last case is the default: the reader gives no index past it.
            body.Append(inCase).Append(at == type.Cases.Length - 1 ? "default:\n" : $"case {Number(at)}:\n")
                .Append(inCase + Indent).Append("return ").Append(TypeScriptText.Group(inCase + Indent + "return ", "{", parts, ",", "}", inCase + Indent, ";")).Append(";\n");
        }

        body.Append(Indent + Indent + Indent).Append("}\n")
            .Append(Indent + Indent).Append("}),\n")
            .Append(Indent).Append("write: (writer, value) => {\n")
            .Append(Indent + Indent).Append("writer.nested(() => {\n")
            .Append(Indent + Indent + Indent).Append("switch (value.").Append(TypeScriptNames.Kind).Append(") {\n");
        for (var at = 0; at < type.Cases.Length; at++)
        {
            var @case = type.Cases[at];
            body.Append(inCase).Append("case \"").Append(TypeScriptNames.Text(@case.Name)).Append("\":\n")
                .Append(inCase + Indent).Append("writer.writeIndex(").Append(Number(at)).Append(", ").Append(count).Append(");\n");
            foreach (var field in @case.Fields)
                body.Append(inCase + Indent).Append(codec.Write(field.Type, "writer", "value." + TypeScriptNames.CaseField(field.Name))).Append(";\n");
            body.Append(inCase + Indent).Append("break;\n");
        }

        body.Append(inCase).Append("default:\n")
            .Append(inCase + Indent).Append("writer.refuseValue();\n")
            .Append(Indent + Indent + Indent).Append("}\n")
            .Append(Indent + Indent).Append("});\n")
            .Append(Indent).Append("},\n")
            .Append("};\n");
    }

    private static void Enum(StringBuilder body, TypeScriptImports imports, NamedTypeModel type)
    {
        var name = type.Name;
        var count = Number(type.Members.Length);
        var values = type.Members.Select(member => $"\"{TypeScriptNames.Text(member)}\"").ToList();
        TypeScriptText.Doc(body, "", $"The enum {name}: one of its values' names, as a string.");
        var union = string.Join(" | ", values);
        if ($"export type {name} = {union};".Length <= TypeScriptText.Width)
            body.Append("export type ").Append(name).Append(" = ").Append(union).Append(";\n");
        else
            body.Append("export type ").Append(name).Append(" =\n").AppendJoin("\n", values.Select(value => $"{Indent}| {value}")).Append(";\n");

        body.Append('\n');
        TypeScriptText.Doc(body, "", $"The codec of {name}, with every value in the order the contract declares them.");
        var freeze = $"{imports.Global("Object")}.freeze<{name}[]>(";
        var inCase = Indent + Indent + Indent;
        body.Append("export const ").Append(name).Append(": ").Append(imports.Type("OahuEnumCodec")).Append('<').Append(name).Append("> = {\n")
            .Append(Indent).Append("values: ").Append(freeze)
            .Append(TypeScriptText.Group($"{Indent}values: {freeze}", "[", values, ",", "]", Indent, "),", spaced: false)).Append("),\n")
            .Append(Indent).Append("read: (reader) => {\n")
            .Append(Indent + Indent).Append("switch (reader.readIndex(").Append(count).Append(")) {\n");
        for (var at = 0; at < values.Count; at++)
        {
            // The last value is the default: the reader gives no index past it.
            body.Append(inCase).Append(at == values.Count - 1 ? "default:\n" : $"case {Number(at)}:\n")
                .Append(inCase + Indent).Append("return ").Append(values[at]).Append(";\n");
        }

        body.Append(Indent + Indent).Append("}\n")
            .Append(Indent).Append("},\n")
            .Append(Indent).Append("write: (writer, value) => {\n")
            .Append(Indent + Indent).Append("switch (value) {\n");
        for (var at = 0; at < values.Count; at++)
        {
            body.Append(inCase).Append("case ").Append(values[at]).Append(":\n")
                .Append(inCase + Indent).Append("writer.writeIndex(").Append(Number(at)).Append(", ").Append(count).Append(");\n")
                .Append(inCase + Indent).Append("break;\n");
        }

        body.Append(inCase).Append("default:\n")
            .Append(inCase + Indent).Append("writer.refuseValue();\n")
            .Append(Indent + Indent).Append("}\n")
            .Append(Indent).Append("},\n")
            .Append("};\n");
    }

    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);
}
