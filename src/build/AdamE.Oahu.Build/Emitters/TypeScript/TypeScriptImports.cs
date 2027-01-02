namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The imports of one generated file, gathered as its text is written: the names it takes from the runtime's module,
/// and the generated types it takes from the files beside it. Each generated file is a module of its own, so the only
/// names in its scope are its own declaration, what it imports and the globals.
/// </summary>
/// <remarks>
/// A generated type may have the name of something the file refers to: a contract may declare a record named
/// <c>OahuReader</c> or <c>Promise</c>. So a name of the runtime that a generated name of the file's scope hides is
/// imported under an alias, the name and <c>$</c>, which no contract's name can be, as a contract's names are ASCII
/// letters, digits and underscores; and a global so hidden is written as a property of <c>globalThis</c>, which no
/// generated name hides, as each starts with an upper-case letter.
/// </remarks>
/// <param name="runtime">The runtime's module, as an <c>import</c> names it.</param>
/// <param name="self">The name the file declares, a type's or a model's, which it does not import.</param>
/// <param name="scope">The generated names of the file's scope: what it declares and every generated type it refers to.</param>
internal sealed class TypeScriptImports(string runtime, string self, IReadOnlySet<string> scope)
{
    // Each name taken from the runtime, with whether the file uses it as a value and not only as a type.
    private readonly SortedDictionary<string, bool> _runtime = new(StringComparer.Ordinal);

    // Each generated type taken from a file beside this one, with that file's stem.
    private readonly SortedDictionary<string, string> _generated = new(StringComparer.Ordinal);

    /// <summary>The file's spelling of a type of the runtime, which it imports as a type.</summary>
    internal string Type(string name) => Runtime(name, value: false);

    /// <summary>The file's spelling of a class or a function of the runtime, which it imports as a value.</summary>
    internal string Value(string name) => Runtime(name, value: true);

    /// <summary>The file's spelling of a global, such as <c>Uint8Array</c> or <c>Promise</c>.</summary>
    internal string Global(string name) => scope.Contains(name) ? "globalThis." + name : name;

    /// <summary>
    /// Imports a generated type from the file it is in, with its codec: the type and the constant have one name, and
    /// the file writes that name as it is.
    /// </summary>
    /// <param name="name">The type's name.</param>
    internal string Generated(string name)
    {
        if (name != self)
            _generated[name] = FileStem(name);
        return name;
    }

    /// <summary>The stem of the file a type or a model is written to, with the underscore a stem Windows reserves takes.</summary>
    internal static string FileStem(string name) => new OutputPath([], name, NativeLanguage.TypeScript.Extension).FileStem;

    /// <summary>
    /// The import lines, the runtime's first and then each generated file's in ordinal order of its type's name, each
    /// ending in a line feed.
    /// </summary>
    /// <param name="folder">The path from the file's folder to the generated files', as <c>./</c>.</param>
    internal string Lines(string folder)
    {
        var text = new System.Text.StringBuilder();
        if (_runtime.Count > 0)
        {
            var typesOnly = !_runtime.Values.Any(value => value);
            // The values first, then the types, each in ordinal order.
            var names = _runtime.Where(each => each.Value).Select(each => Spelled(each.Key))
                .Concat(_runtime.Where(each => !each.Value).Select(each => (typesOnly ? "" : "type ") + Spelled(each.Key)))
                .ToList();
            var keyword = typesOnly ? "import type" : "import";
            var line = $"{keyword} {{ {string.Join(", ", names)} }} from \"{runtime}\";";
            if (line.Length <= TypeScriptText.Width)
                text.Append(line).Append('\n');
            else
                text.Append(keyword).Append(" {\n").AppendJoin("", names.Select(name => $"  {name},\n")).Append("} from \"").Append(runtime).Append("\";\n");
        }

        foreach (var (name, stem) in _generated)
            text.Append("import { ").Append(name).Append(" } from \"").Append(folder).Append(stem).Append(".js\";\n");
        return text.ToString();
    }

    private string Runtime(string name, bool value)
    {
        _runtime[name] = value || (_runtime.TryGetValue(name, out var used) && used);
        return Local(name);
    }

    private string Local(string name) => scope.Contains(name) ? name + "$" : name;

    private string Spelled(string name) => scope.Contains(name) ? $"{name} as {name}$" : name;
}
