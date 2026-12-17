namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>A declaration generated code refers to and does not generate, by its package and simple name.</summary>
/// <param name="Package">The package, such as <c>kotlin</c>.</param>
/// <param name="Name">The simple name, such as <c>String</c>.</param>
internal sealed record KotlinSymbol(string Package, string Name)
{
    internal static readonly KotlinSymbol Boolean = new("kotlin", "Boolean");
    internal static readonly KotlinSymbol Int = new("kotlin", "Int");
    internal static readonly KotlinSymbol Long = new("kotlin", "Long");
    internal static readonly KotlinSymbol Double = new("kotlin", "Double");
    internal static readonly KotlinSymbol String = new("kotlin", "String");
    internal static readonly KotlinSymbol OptIn = new("kotlin", "OptIn");
    internal static readonly KotlinSymbol List = new("kotlin.collections", "List");
    internal static readonly KotlinSymbol JvmField = new("kotlin.jvm", "JvmField");
    internal static readonly KotlinSymbol Math = new("java.lang", "Math");
    internal static readonly KotlinSymbol Instant = new("java.time", "Instant");
    internal static readonly KotlinSymbol Duration = new("java.time", "Duration");
    internal static readonly KotlinSymbol LocalDate = new("java.time", "LocalDate");
    internal static readonly KotlinSymbol LocalTime = new("java.time", "LocalTime");

    private const string Runtime = "com.adamessenmacher.oahu.runtime";
    internal static readonly KotlinSymbol OahuColor = new(Runtime, "OahuColor");
    internal static readonly KotlinSymbol OahuBytes = new(Runtime, "OahuBytes");
    internal static readonly KotlinSymbol OahuGeneratedApi = new(Runtime, "OahuGeneratedApi");
    internal static readonly KotlinSymbol OahuReader = new(Runtime, "OahuReader");
    internal static readonly KotlinSymbol OahuWriter = new(Runtime, "OahuWriter");
    internal static readonly KotlinSymbol OahuConnection = new(Runtime, "OahuConnection");
    internal static readonly KotlinSymbol SubscribeEvents = new(Runtime, "subscribeEvents");
    internal static readonly KotlinSymbol SubscribeKeyedList = new(Runtime, "subscribeKeyedList");
    internal static readonly KotlinSymbol OahuPreviewPort = new(Runtime, "OahuPreviewPort");
    internal static readonly KotlinSymbol OahuCaptured = new(Runtime, "OahuCaptured");
    internal static readonly KotlinSymbol ListOp = new(Runtime, "ListOp");
    internal static readonly KotlinSymbol OahuPort = new("com.adamessenmacher.oahu.abi", "OahuPort");
    internal static readonly KotlinSymbol Unit = new("kotlin", "Unit");
    internal static readonly KotlinSymbol Any = new("kotlin", "Any");
    internal static readonly KotlinSymbol KProperty = new("kotlin.reflect", "KProperty");
    internal static readonly KotlinSymbol Flow = new("kotlinx.coroutines.flow", "Flow");
    internal static readonly KotlinSymbol MutableState = new("androidx.compose.runtime", "MutableState");
    internal static readonly KotlinSymbol MutableStateOf = new("androidx.compose.runtime", "mutableStateOf");
}

/// <summary>
/// The imports of one generated file, and the spelling the file gives each name it refers to.
/// </summary>
/// <remarks>
/// <para>
/// Kotlin finds a simple name first in the scopes the code is in, such as the nested classes of the class around it;
/// then in the file's explicit imports, by name or alias; then among the declarations of the file's own package, in
/// every file of it; and only then in star imports and the packages every file imports, such as <c>kotlin</c> and
/// <c>java.lang</c>. So a contract type named <c>String</c>, generated into the package, would be what <c>String</c>
/// means in every file of it that does not import <c>kotlin.String</c> by name, and the app's own declarations in the
/// package would be too.
/// </para>
/// <para>
/// So a generated file names everything it does not generate by an explicit import: by its simple name when no name
/// the package generates, and no union case in the file, has that spelling; otherwise by an alias, the last part of
/// its package in upper camel case and then its name, such as <c>KotlinString</c>, with underscores added until no
/// name in the file has the spelling. A type the package generates is written by its simple name, which finds it in
/// the package, as no import of the file has its spelling; except in the file of a union with a case of the same
/// spelling, where the case would be found first inside the union's body. There it is imported from the package
/// under an alias the same way, and written by the alias everywhere in the file, as an import under an alias hides
/// the declaration's own name in the whole file. Generated code never writes a package before a name: a field named
/// <c>kotlin</c> or <c>com</c> cannot hide one, and import lines resolve from the root.
/// </para>
/// <para>
/// The rule is for every name written alone, a function such as <c>check</c> or <c>mutableStateOf</c> and an annotation
/// as much as a type: each is declared in the file, imported by name, or generated by the package. A name after a dot,
/// a member or an extension called on a receiver, is resolved on the receiver, and no declaration of the package hides
/// it. The conformance tests scan every checked-in generated file, and every file each emitter test generates, for a
/// name written alone that is none of the three.
/// </para>
/// </remarks>
internal sealed class KotlinImports
{
    private readonly string _package;
    private readonly IReadOnlySet<string> _cases;
    private readonly HashSet<string> _taken;
    private readonly Dictionary<KotlinSymbol, string> _spelled = [];

    /// <param name="package">The file's package.</param>
    /// <param name="generated">Every name the run generates in the package.</param>
    /// <param name="cases">The names of the cases of the union the file declares, or none.</param>
    internal KotlinImports(string package, IReadOnlySet<string> generated, IReadOnlySet<string> cases)
    {
        _package = package;
        _cases = cases;
        _taken = new HashSet<string>(generated, StringComparer.Ordinal);
        _taken.UnionWith(cases);
    }

    /// <summary>The spelling of a declaration the file refers to and does not generate, imported once.</summary>
    internal string External(KotlinSymbol symbol)
    {
        if (_spelled.TryGetValue(symbol, out var spelled))
            return spelled;

        spelled = _taken.Contains(symbol.Name) ? Alias(symbol) : symbol.Name;
        _taken.Add(spelled);
        _spelled.Add(symbol, spelled);
        return spelled;
    }

    /// <summary>
    /// The spelling of a type the package generates: its name, or, in the file of a union with a case of its name, an
    /// alias that imports it from the package.
    /// </summary>
    /// <param name="name">The type's name.</param>
    internal string Generated(string name) => _cases.Contains(name) ? External(new KotlinSymbol(_package, name)) : KotlinNames.Escaped(name);

    /// <summary>The import lines, in ordinal order.</summary>
    internal IEnumerable<string> Lines() =>
        _spelled
            .Select(each => each.Value == each.Key.Name
                ? $"import {each.Key.Package}.{each.Key.Name}"
                : $"import {each.Key.Package}.{each.Key.Name} as {each.Value}")
            .Order(StringComparer.Ordinal);

    // The last part of the symbol's package in upper camel case, then its name, then underscores until it is free.
    private string Alias(KotlinSymbol symbol)
    {
        var last = symbol.Package[(symbol.Package.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
        var alias = string.Concat(last[..1].ToUpperInvariant(), last[1..], symbol.Name);
        while (_taken.Contains(alias))
            alias += "_";
        return alias;
    }
}
