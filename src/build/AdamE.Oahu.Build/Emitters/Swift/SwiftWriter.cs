using System.Text;

namespace AdamE.Oahu.Build.Emitters.Swift;

/// <summary>
/// The text of one generated Swift file as it is written: lines at an indent of four spaces a level, each ended by a
/// line feed alone, with no trailing space and no wrapping; and the modules its text names, which the file imports.
/// </summary>
/// <remarks>
/// Each construct of a file is a method that writes lines, so no text is built from a template. A name from outside the
/// generated module is written with its module through <see cref="Qualified"/>, which records the module: the file then
/// imports exactly the modules it names, but <c>Swift</c>, in ordinal order.
/// </remarks>
internal sealed class SwiftWriter
{
    private const string Indent = "    ";

    private readonly StringBuilder _text = new();
    private readonly SortedSet<string> _imports = new(StringComparer.Ordinal);
    private int _depth;

    /// <summary>The modules the text names, but <c>Swift</c>, in ordinal order.</summary>
    internal IEnumerable<string> Imports => _imports;

    /// <summary>Writes the indent, the text and a line feed.</summary>
    internal void Line(string text) => _text.Append(' ', _depth * Indent.Length).Append(text).Append('\n');

    /// <summary>Writes an empty line: a line feed alone.</summary>
    internal void Line() => _text.Append('\n');

    /// <summary>Writes <c>head {</c>, the body one level in, and <c>}</c>.</summary>
    internal void Block(string head, Action body)
    {
        Line(head + " {");
        In(body);
        Line("}");
    }

    /// <summary>Writes the line, which opens a brace itself, as a closure's <c>{ (…) in</c> does; the body one level in; and <c>}</c>.</summary>
    internal void Braced(string line, Action body)
    {
        Line(line);
        In(body);
        Line("}");
    }

    /// <summary>Writes <c>head {</c>, the body at the same level, as Swift writes the cases of a <c>switch</c>, and <c>}</c>.</summary>
    internal void Switch(string head, Action body)
    {
        Line(head + " {");
        body();
        Line("}");
    }

    /// <summary>Writes the body one level in.</summary>
    internal void In(Action body)
    {
        _depth++;
        body();
        _depth--;
    }

    /// <summary>The name with its module, as <c>Swift.String</c>, and the module recorded to be imported.</summary>
    /// <param name="module">The module that declares the name.</param>
    /// <param name="name">The name.</param>
    internal string Qualified(string module, string name)
    {
        if (module != SwiftNames.SwiftModule)
            _imports.Add(module);
        return module + "." + name;
    }

    /// <summary>The text written, with exactly one line feed at its end.</summary>
    public override string ToString() => _text.ToString().TrimEnd('\n') + "\n";
}
