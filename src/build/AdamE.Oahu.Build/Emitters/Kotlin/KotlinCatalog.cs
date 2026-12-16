using System.Globalization;
using System.Text;
using AdamE.Oahu.Analyzers.Model;

namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The source file of one contract's preview catalog, for the run's previews folder: a <c>public enum class</c> named
/// after the model with <c>Previews</c> added, in the model's package, with an entry for each preview captured from the
/// contract's C# fixtures, whose <c>model</c> makes the model on a preview port with the values the fixture's view model
/// had.
/// </summary>
/// <remarks>
/// <para>
/// An entry is the preview's C# method's name, as an enum's entry is written (<see cref="KotlinNames.Entry"/>), with its
/// ID and its title; the entries of one catalog are compared with letter case, as static fields of one class, and none may
/// be a name the enum has, <see cref="Reserved"/>.
/// </para>
/// <para>
/// <c>model</c> builds the model with its <c>preview</c>, seeding each state, editable and keyed list with its captured
/// replay, the base64 of its bytes, which the runtime's <c>OahuCaptured</c> decodes with a read written as the model's
/// own, when it is called; no value is written as a Kotlin literal. The base64 is in pieces of at most
/// <see cref="MostPiece"/> characters, so that no string constant passes the JVM's 65,535 bytes. Then each editable
/// accepts an edit as proposed, and last <c>configure</c> runs, which may seed or answer otherwise. The entry is chosen by
/// identity, with a <c>when</c> of no subject: a <c>when</c> over the enum would compile to a class of its own,
/// <c>$WhenMappings</c>, which <see cref="KotlinClassFiles"/> does not predict. The Preview's functions are called on
/// <c>this</c>, the receiver of <c>preview</c>'s block, so that no name of the file's scopes stands before them.
/// </para>
/// <para>
/// The entries are names in the enum's body, so every name the file writes alone that an entry could hide, the model, a
/// type's codec or what the file imports, is imported under an alias, as <see cref="KotlinImports"/> does a union's
/// cases'.
/// </para>
/// </remarks>
internal static class KotlinCatalog
{
    private const string Indent = "    ";

    /// <summary>The most characters of one piece of a value's base64: one string constant of a class file.</summary>
    internal const int MostPiece = 65_535;

    /// <summary>
    /// The names the enum has, which no entry may have: those every Kotlin enum has, <c>entries</c>, <c>name</c> and
    /// <c>ordinal</c>; its properties <c>id</c> and <c>title</c>; its function <c>model</c>; and <c>configure</c>, the
    /// parameter of <c>model</c>, which would hide an entry of its name there.
    /// </summary>
    internal static readonly IReadOnlyList<string> Reserved = ["configure", "entries", "id", "model", "name", "ordinal", "title"];

    /// <summary>The catalog's name: the model's, with <c>Previews</c> added.</summary>
    internal static string Name(string model) => model + "Previews";

    /// <summary>The file's text.</summary>
    /// <param name="package">The package the run generates into.</param>
    /// <param name="generated">Every name the run generates in the package.</param>
    /// <param name="model">The contract.</param>
    /// <param name="cases">Each preview with its entry's name, in ordinal order of the preview's ID.</param>
    internal static string Source(string package, IReadOnlySet<string> generated, ContractModel model, IReadOnlyList<(CapturedPreview Preview, string Case)> cases)
    {
        var imports = new KotlinImports(package, generated, cases.Select(each => each.Case).ToHashSet(StringComparer.Ordinal));
        var codec = new KotlinValueTypes.Codec(imports, model.NativeName, reader: "_reader", writer: "_writer", item: "_item", helpers: "_");
        var self = imports.Generated(model.NativeName);
        var text = imports.External(KotlinSymbol.String);
        var captured = imports.External(KotlinSymbol.OahuCaptured);
        var name = Name(model.NativeName);
        const string Body = Indent + Indent;
        const string Inner = Body + Indent;

        var body = new StringBuilder()
            .Append("/**\n")
            .Append(" * The previews of the model ").Append(model.NativeName).Append(", captured from the C# preview fixtures of its contract: each\n")
            .Append(" * entry's model() builds the model on a preview port, with the values the fixture's view model had.\n")
            .Append(" */\n")
            .Append("public enum class ").Append(name).Append("(public val id: ").Append(text).Append(", public val title: ").Append(text).Append(") {\n");
        foreach (var (preview, @case) in cases)
            body.Append(Indent).Append(KotlinNames.Entry(@case)).Append('(').Append(Literal(preview.Id)).Append(", ").Append(Literal(preview.Title)).Append("),\n");
        body.Append(Indent).Append(";\n\n")
            .Append(Indent).Append("/**\n")
            .Append(Indent).Append(" * The model over a new OahuPreviewPort, with the preview's values, on the thread that calls it, which is its UI\n")
            .Append(Indent).Append(" * thread. Each editable accepts an edit as proposed; then configure may seed, answer and keep the Preview.\n")
            .Append(Indent).Append(" */\n")
            .Append(Indent).Append("public fun model(configure: ").Append(self).Append(".Preview.() -> ").Append(imports.External(KotlinSymbol.Unit))
            .Append(" = {}): ").Append(self).Append(" {\n")
            .Append(Body).Append("val _case = this\n")
            .Append(Body).Append("return ").Append(self).Append(".preview {\n")
            .Append(Inner).Append("when {\n");
        var streams = model.Streams.Where(stream => stream.Kind != StreamKind.Events).ToList();
        foreach (var (preview, @case) in cases)
        {
            body.Append(Inner + Indent).Append("_case === ").Append(KotlinNames.Entry(@case)).Append(" -> {\n");
            foreach (var stream in streams)
            {
                var bytes = preview.Streams.Single(each => each.Number == stream.Number).Bytes;
                var pieces = Pieces(Convert.ToBase64String([.. bytes]));
                var read = stream.Kind == StreamKind.KeyedList ? "rows" : "value";
                body.Append(Inner + Indent + Indent).Append("this.set").Append(KotlinNames.Capitalized(stream.Name)).Append('(').Append(captured).Append('.').Append(read)
                    .Append('(').Append(pieces).Append(") { _reader -> ").Append(codec.Read(stream.Type)).Append(" })\n");
            }

            body.Append(Inner + Indent).Append("}\n");
        }

        body.Append(Inner).Append("}\n");
        foreach (var stream in model.Streams.Where(stream => stream.Kind == StreamKind.Editable))
            body.Append(Inner).Append("this.on").Append(KotlinNames.Capitalized(stream.Name)).Append(" { _value -> _value }\n");
        body.Append(Inner).Append("configure()\n")
            .Append(Body).Append("}\n")
            .Append(Indent).Append("}\n");
        codec.Helpers(body, Indent, writes: false);
        body.Append("}\n");

        var file = new StringBuilder().Append("// Generated by Oahu from a contract's signature and the previews captured from its C# fixtures. Do not edit.\n")
            .Append("@file:").Append(imports.External(KotlinSymbol.OptIn)).Append('(').Append(imports.External(KotlinSymbol.OahuGeneratedApi)).Append("::class)\n")
            .Append('\n')
            .Append("package ").Append(package).Append('\n')
            .Append('\n');
        foreach (var line in imports.Lines())
            file.Append(line).Append('\n');
        return file.Append('\n').Append(body).ToString();
    }

    // The base64 as the string literals of its pieces, set apart by commas.
    private static string Pieces(string base64)
    {
        if (base64.Length <= MostPiece)
            return Literal(base64);
        var pieces = new List<string>();
        for (var at = 0; at < base64.Length; at += MostPiece)
            pieces.Add(Literal(base64.Substring(at, Math.Min(MostPiece, base64.Length - at))));
        return string.Join(", ", pieces);
    }

    /// <summary>
    /// The text as a Kotlin string literal: printable ASCII as it is, but for the backslash, the double quote and the
    /// dollar sign, which are escaped, and every other UTF-16 unit as <c>\uXXXX</c>, so the literal is one line of ASCII.
    /// </summary>
    internal static string Literal(string value)
    {
        var literal = new StringBuilder("\"");
        foreach (var c in value)
        {
            _ = c switch
            {
                '\\' => literal.Append("\\\\"),
                '"' => literal.Append("\\\""),
                '$' => literal.Append("\\$"),
                >= ' ' and < '\u007F' => literal.Append(c),
                _ => literal.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)),
            };
        }

        return literal.Append('"').ToString();
    }
}
