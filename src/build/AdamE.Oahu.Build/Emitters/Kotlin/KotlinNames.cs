namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// How the Kotlin emitter spells a name: a member, a parameter or a field in lower camel case, as every emitter spells
/// one, and in backticks when that spelling is a Kotlin hard keyword; and what a package name may be.
/// </summary>
internal static class KotlinNames
{
    /// <summary>
    /// Kotlin's hard keywords: the words that are never an identifier unless written in backticks. A soft or modifier
    /// keyword, such as <c>value</c>, <c>data</c> or <c>open</c>, is an identifier where generated code writes one.
    /// </summary>
    internal static readonly IReadOnlySet<string> HardKeywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "as", "break", "class", "continue", "do", "else", "false", "for", "fun", "if", "in", "interface", "is", "null",
        "object", "package", "return", "super", "this", "throw", "true", "try", "typealias", "typeof", "val", "var",
        "when", "while",
    };

    /// <summary>
    /// Kotlin's other keywords, its soft and modifier keywords as the compiler's lexer lists them, and its special
    /// identifiers <c>field</c> and <c>it</c>. Each is an identifier where an identifier is all the grammar takes, as a
    /// property's name or after a dot, but in an enum's body, where a member's declaration can start, the parser may take
    /// it for one: <c>init</c> and <c>constructor</c> do not compile as entries. In backticks each always compiles.
    /// </summary>
    internal static readonly IReadOnlySet<string> OtherKeywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "abstract", "actual", "all", "annotation", "by", "catch", "companion", "const", "constructor", "context",
        "contract", "crossinline", "data", "delegate", "dynamic", "enum", "expect", "external", "field", "file", "final",
        "finally", "get", "import", "infix", "init", "inline", "inner", "internal", "it", "lateinit", "noinline", "open",
        "operator", "out", "override", "param", "private", "property", "protected", "public", "receiver", "reified",
        "sealed", "set", "setparam", "suspend", "tailrec", "value", "vararg", "where",
    };

    /// <summary>
    /// The member's name as generated code declares it, without an escape: the contract's name in lower camel case. Its
    /// spelling in code is <see cref="Escaped"/> of it.
    /// </summary>
    /// <param name="name">A field's, stream's, method's or parameter's name in the contract.</param>
    internal static string Member(string name) => NameTable.LowerCamel(name);

    /// <summary>The name as Kotlin code writes it: in backticks when it is a hard keyword, and as it is otherwise.</summary>
    /// <param name="name">A name in its logical spelling, such as <see cref="Member"/> gives.</param>
    internal static string Escaped(string name) => HardKeywords.Contains(name) ? $"`{name}`" : name;

    /// <summary>
    /// The JVM name of a property's getter, as Kotlin names it: a name that starts with <c>is</c> and then anything but a
    /// lower-case ASCII letter is its own getter, as <c>isOpen()</c>; any other is <c>get</c> and the name with its first
    /// letter in upper case, as <c>getTitle()</c>.
    /// </summary>
    /// <param name="name">The property's name, without an escape.</param>
    internal static string Getter(string name) => IsPrefixed(name) ? name : "get" + Capitalized(name);

    /// <summary>
    /// The JVM name of a property's setter, as Kotlin names it: <c>set</c> and, for a name that is its own getter, the
    /// name after <c>is</c>, as <c>setOpen</c>, and for any other the name with its first letter in upper case.
    /// </summary>
    /// <param name="name">The property's name, without an escape.</param>
    internal static string Setter(string name) => "set" + (IsPrefixed(name) ? name[2..] : Capitalized(name));

    private static bool IsPrefixed(string name) => name.Length > 2 && name.StartsWith("is", StringComparison.Ordinal) && name[2] is not (>= 'a' and <= 'z');

    /// <summary>The name with its first letter in upper case.</summary>
    internal static string Capitalized(string name) => char.IsAsciiLetterLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : name;

    /// <summary>
    /// An enum's entry as Kotlin code writes it: in backticks when it is a keyword of any kind, so that no entry depends
    /// on which words the parser of a Kotlin version reads as the start of a declaration in an enum's body.
    /// </summary>
    /// <param name="name">The entry's name, as the contract writes it.</param>
    internal static string Entry(string name) => HardKeywords.Contains(name) || OtherKeywords.Contains(name) ? $"`{name}`" : name;

    /// <summary>
    /// Why the text is not a package the generated files can be in, or null when it is one: names set apart by dots,
    /// each an ASCII letter or underscore and then ASCII letters, digits and underscores, not made only of underscores,
    /// which Kotlin reserves, and not a hard keyword; and not <c>kotlin</c> or <c>java</c> or inside either, which the
    /// Kotlin compiler and the JVM keep for their own classes.
    /// </summary>
    /// <param name="package">The package, as a run gives it.</param>
    internal static string? PackageProblem(string package)
    {
        var segments = package.Split('.');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || !(char.IsAsciiLetter(segment[0]) || segment[0] == '_') ||
                segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || segment.All(c => c == '_') || HardKeywords.Contains(segment))
            {
                return "a Kotlin package is names set apart by dots, each an ASCII letter or an underscore and then ASCII " +
                    "letters, digits and underscores, not made only of underscores, and not a Kotlin keyword";
            }
        }

        return segments[0] is "kotlin" or "java"
            ? $"the package {segments[0]} and the packages inside it are the Kotlin standard library's and the JVM's own"
            : null;
    }
}
