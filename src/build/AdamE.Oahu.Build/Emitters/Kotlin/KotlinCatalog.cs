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
/// <c>$WhenMappings</c>, which <see cref="KotlinClassFiles"/> does not predict.
/// </para>
/// <para>
/// So that the code grows with the previews by as little as it can, each stream's decoding and seeding is one private
/// function, <c>_streamN</c>, written once, and each entry's is one private function, <c>_entryX</c>, that calls each of
/// them with the entry's base64; <c>model</c> only picks the entry. A method's code then grows a stream by an entry's
/// call, and <c>model</c>'s by a branch an entry. A catalog that would still pass a JVM limit is refused,
/// <see cref="Check"/>.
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
        foreach (var (_, @case) in cases)
            body.Append(Inner + Indent).Append("_case === ").Append(KotlinNames.Entry(@case)).Append(" -> ").Append(EntryFunction(@case)).Append("(this)\n");
        body.Append(Inner).Append("}\n");
        foreach (var stream in model.Streams.Where(stream => stream.Kind == StreamKind.Editable))
            body.Append(Inner).Append("this.on").Append(KotlinNames.Capitalized(stream.Name)).Append(" { _value -> _value }\n");
        body.Append(Inner).Append("configure()\n")
            .Append(Body).Append("}\n")
            .Append(Indent).Append("}\n");

        // Each entry's seeding: a call of each stream's function with the entry's text, and nothing else.
        var streams = model.Streams.Where(stream => stream.Kind != StreamKind.Events).ToList();
        foreach (var (preview, @case) in cases)
        {
            body.Append('\n').Append(Indent).Append("private fun ").Append(EntryFunction(@case)).Append("(_preview: ").Append(self).Append(".Preview) {\n");
            foreach (var stream in streams)
            {
                var bytes = preview.Streams.Single(each => each.Number == stream.Number).Bytes;
                body.Append(Body).Append(StreamFunction(stream)).Append("(_preview, ").Append(Pieces(Convert.ToBase64String([.. bytes]))).Append(")\n");
            }

            body.Append(Indent).Append("}\n");
        }

        // Each stream's function: its decoding, written once in the catalog, and its seeding.
        foreach (var stream in streams)
        {
            var read = stream.Kind == StreamKind.KeyedList ? "rows" : "value";
            body.Append('\n').Append(Indent).Append("private fun ").Append(StreamFunction(stream)).Append("(_preview: ").Append(self).Append(".Preview, vararg _base64: ").Append(text).Append(") {\n")
                .Append(Body).Append("_preview.set").Append(KotlinNames.Capitalized(stream.Name)).Append('(').Append(captured).Append('.').Append(read)
                .Append("(*_base64) { _reader -> ").Append(codec.Read(stream.Type)).Append(" })\n")
                .Append(Indent).Append("}\n");
        }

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

    /// <summary>The most entries a catalog may have, as note (1) of <see cref="Check"/> says.</summary>
    internal const int MaxEntries = 2000;

    /// <summary>The most constants a catalog's class may have, as <see cref="Constants"/> counts them, as note (2) says.</summary>
    internal const int MaxConstants = 58000;

    /// <summary>The most bytes of one entry's function's code, as <see cref="EntryCode"/> counts them, as note (3) says.</summary>
    internal const int MaxEntryCode = 58000;

    /// <summary>
    /// Why the catalog's class would not compile, or <see langword="null"/>: an ID or a title past one constant of a class
    /// file, which a Kotlin string constant cannot be split into, or a catalog past one of the limits below. The emitter
    /// refuses it as <c>OAHU404</c>, as it does a model past a JVM limit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Measured with Kotlin 2.4.0 and JVM target 17, on a catalog of 300 entries of a model of six seeded streams, each
    /// entry of values of its own: the enum's static initialiser was 6,484 bytes, 21.6 an entry; <c>model</c>'s block,
    /// which picks the entry, 4,525, 15.1 an entry; each entry's function 96 to 101 bytes, about 16 a stream; and the class
    /// 6,056 constants, of which 2,107 strings. Each grows linearly, so:
    /// </para>
    /// <para>
    /// (1) The static initialiser would pass 65,535 bytes near 3,030 entries; the limit, 2,000, is 66% of that, and the
    /// initialiser then about 43,200 bytes and <c>model</c>'s block about 30,200. This is extrapolated, not measured to
    /// fail.
    /// </para>
    /// <para>
    /// (2) Each string a catalog writes, an entry's name, an ID, a title or a piece of a value, is two constants, and a
    /// string written twice is two in all; each entry adds about six more, its field and its function, and each stream
    /// about twelve. The count, as <see cref="Constants"/> makes it, gave 6,586 for the class of 6,056; the limit is 58,000, under the 65,535 a class
    /// may have by the more than 7% the count overstates.
    /// </para>
    /// <para>
    /// (3) An entry's function calls each stream's with an array of its pieces, about 16 bytes a call and 7 a piece more;
    /// at the 500 streams a model may have, about 8,000 bytes. The limit stays under the 65,535 of a method.
    /// </para>
    /// </remarks>
    internal static string? Check(ContractModel model, IReadOnlyList<(CapturedPreview Preview, string Case)> cases)
    {
        var name = Name(model.NativeName);
        foreach (var (preview, _) in cases)
        {
            foreach (var (what, value) in new[] { ("ID", preview.Id), ("title", preview.Title) })
            {
                var bytes = KotlinLimits.ModifiedUtf8Length(value);
                if (bytes > KotlinLimits.MaxConstantBytes)
                {
                    return string.Create(
                        CultureInfo.InvariantCulture,
                        $"the preview {preview.Source} has a {what} of {bytes:N0} bytes in a class file's modified UTF-8, more than the " +
                        $"{KotlinLimits.MaxConstantBytes:N0} of one constant, which the preview catalog {name} would hold it as: shorten it");
                }
            }
        }

        if (cases.Count > MaxEntries)
            return Too($"has {cases.Count:N0} previews, more than the {MaxEntries:N0} of a catalog", "split the contract, or keep fewer of its previews");
        var constants = Constants(model, cases);
        if (constants > MaxConstants)
        {
            return Too(
                $"would have about {constants:N0} constants in its class, more than the {MaxConstants:N0} a catalog may have",
                "keep fewer previews, or fewer values that differ between them");
        }

        foreach (var (preview, _) in cases)
        {
            if (EntryCode(model, preview) is var code && code > MaxEntryCode)
                return Too($"has the preview {preview.Source}, whose seeding would be about {code:N0} bytes of code, more than the {MaxEntryCode:N0} of an entry", "make its values smaller");
        }

        return null;

        string Too(FormattableString counted, string remedy) =>
            $"the preview catalog {name} {counted.ToString(CultureInfo.InvariantCulture)}, as its class must fit the JVM's limits with room to spare: {remedy}";
    }

    /// <summary>
    /// The constants of the catalog's class, counted high: two for each string it writes once, an entry's name, which its
    /// static initialiser passes to the enum's constructor, included; six an entry, twelve a stream and 500 of its own.
    /// </summary>
    internal static int Constants(ContractModel model, IReadOnlyList<(CapturedPreview Preview, string Case)> cases)
    {
        var strings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (preview, @case) in cases)
        {
            strings.Add(@case);
            strings.Add(preview.Id);
            strings.Add(preview.Title);
            foreach (var stream in preview.Streams)
                strings.UnionWith(Split(Convert.ToBase64String([.. stream.Bytes])));
        }

        return (2 * strings.Count) + (6 * cases.Count) + (12 * model.Streams.Length) + 500;
    }

    /// <summary>The bytes of an entry's function's code, counted high: 16 a stream and 7 a piece of its values.</summary>
    internal static long EntryCode(ContractModel model, CapturedPreview preview) =>
        16L * preview.Streams.Length + 7L * preview.Streams.Sum(stream => (long)Split(Convert.ToBase64String([.. stream.Bytes])).Count) + 16;

    // An entry's function and a stream's: names of the enum's members, which no contract's name can be, as each starts
    // with an underscore, and of two prefixes, so an entry's and a stream's never meet.
    private static string EntryFunction(string @case) => "_entry" + @case;

    private static string StreamFunction(StreamModel stream) => "_stream" + stream.Number.ToString(CultureInfo.InvariantCulture);

    // The base64 as the string literals of its pieces, set apart by commas.
    private static string Pieces(string base64) => string.Join(", ", Split(base64).Select(Literal));

    // The base64 in pieces of at most MostPiece characters.
    private static List<string> Split(string base64)
    {
        if (base64.Length <= MostPiece)
            return [base64];
        var pieces = new List<string>();
        for (var at = 0; at < base64.Length; at += MostPiece)
            pieces.Add(base64.Substring(at, Math.Min(MostPiece, base64.Length - at)));
        return pieces;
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
