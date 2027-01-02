using System.Collections.Immutable;

namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The spellings the TypeScript emitter gives a contract's names. A field, a stream, a method and a method's value are
/// in lower camel case, as <see cref="NameTable.LowerCamel"/> says; an enum's value and a union's case are the string
/// of their name in lower camel case; a type and a model keep their names.
/// </summary>
/// <remarks>
/// <para>
/// A name that JavaScript gives a meaning where it is declared takes an underscore after it, as a file's stem Windows
/// reserves does: <c>toString</c> is <c>toString_</c>. The contracts' rules compare names ignoring letter case and
/// underscores, so within one record, one case or one contract no other name has that spelling. What can still clash
/// is a name the emitter derives, such as a <c>Task</c> method's <c>awaitX</c>, which <see cref="NameTable"/> tells.
/// </para>
/// <para>
/// A property of an object, and a member of a class, may be any identifier, a reserved word included: <c>value.class</c>
/// and <c>model.delete()</c> need no escape. A string needs none either, so an enum's value or a union's case is
/// never escaped.
/// </para>
/// </remarks>
internal static class TypeScriptNames
{
    /// <summary>The module a generated file imports the runtime from, unless a run names another.</summary>
    internal const string DefaultRuntime = "@oahu/runtime";

    /// <summary>The property that tells a union's cases apart, whose value is the case's name in lower camel case.</summary>
    internal const string Kind = "kind";

    /// <summary>
    /// The members every JavaScript object has from <c>Object.prototype</c>. A record's field of one of these names
    /// would hide it on the value: a <c>toString</c> that is a number makes the value fail wherever it is turned into
    /// text. A class refuses a field named <c>constructor</c>.
    /// </summary>
    internal static readonly ImmutableArray<string> ObjectMembers =
        ["constructor", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "toLocaleString", "toString", "valueOf"];

    /// <summary>
    /// Beside <see cref="ObjectMembers"/>, the members that change what JavaScript does with a model: one with a
    /// function named <c>then</c> is taken for a promise wherever it is awaited or returned from an asynchronous
    /// function, and <c>JSON.stringify</c> calls a function named <c>toJSON</c>.
    /// </summary>
    internal static readonly ImmutableArray<string> ModelMembers = ["then", "toJSON"];

    /// <summary>
    /// The words no parameter can be named in a module, which is strict code: the reserved words of JavaScript, those
    /// strict code reserves, <c>await</c>, which a module reserves, and <c>arguments</c>, <c>eval</c> and
    /// <c>undefined</c>, which strict code or TypeScript keeps from being declared. Each is in lower case. The words
    /// TypeScript reads only in their places, such as <c>type</c>, <c>string</c> or <c>readonly</c>, name a parameter
    /// as they are.
    /// </summary>
    internal static readonly ImmutableArray<string> ReservedWords =
    [
        "arguments", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else",
        "enum", "eval", "export", "extends", "false", "finally", "for", "function", "if", "implements", "import", "in", "instanceof",
        "interface", "let", "new", "null", "package", "private", "protected", "public", "return", "static", "super", "switch", "this",
        "throw", "true", "try", "typeof", "undefined", "var", "void", "while", "with", "yield",
    ];

    /// <summary>
    /// The names a generated method declares beside its value's parameter: <c>writer</c>, the writer of its argument, and
    /// <c>signal</c>, the second parameter of a <c>Task</c> method's awaited form.
    /// </summary>
    internal static readonly ImmutableArray<string> MethodLocals = ["signal", "writer"];

    /// <summary>A field of a record, as the property of its interface.</summary>
    internal static string Field(string name) => Escaped(NameTable.LowerCamel(name), ObjectMembers, []);

    /// <summary>A field of a union's case, as a property beside <see cref="Kind"/>.</summary>
    internal static string CaseField(string name) => Escaped(NameTable.LowerCamel(name), ObjectMembers, [Kind]);

    /// <summary>A stream or a method, as a member of its model.</summary>
    internal static string Member(string name) => Escaped(NameTable.LowerCamel(name), ObjectMembers, ModelMembers);

    /// <summary>A method's value, as the parameter of its function.</summary>
    internal static string Parameter(string name) => Escaped(NameTable.LowerCamel(name), ReservedWords, MethodLocals);

    /// <summary>An enum's value or a union's case, as the text of its string, which is written in double quotes as it is.</summary>
    internal static string Text(string name) => NameTable.LowerCamel(name);

    /// <summary>
    /// The name of a <c>Task</c> method's awaited form: <c>await</c> and the contract's name with its first letter in
    /// upper case, so <c>Save</c> is <c>awaitSave</c> and <c>URLLoad</c> <c>awaitURLLoad</c>, as the Kotlin emitter
    /// names its suspend form. A prefix and an upper-case letter never spell a name that takes an underscore.
    /// </summary>
    internal static string Awaited(string method) => string.Concat("await", method[..1].ToUpperInvariant(), method.AsSpan(1));

    /// <summary>
    /// Why a value cannot be the runtime's module, or null for one that can: a bare module specifier, which means the
    /// same module from a file in any folder, as <c>@oahu/runtime</c>, <c>oahu-runtime/index.js</c> or a subpath import
    /// such as <c>#oahu</c>. It has only ASCII letters, digits and <c>@ / . _ ~ # -</c>, so it is written in a string
    /// as it is; and it does not start with a dot or a slash, which would name a path relative to each generated file
    /// or to the disk.
    /// </summary>
    internal static (string Id, string Message)? RuntimeProblem(string value)
    {
        const string rule =
            "give the module generated code imports the runtime from as every file names it, such as @oahu/runtime: ASCII letters, " +
            "digits and @ / . _ ~ # - alone, at most 200 characters, and no dot or slash at the start, which would name a path";
        var usable = value.Length is > 0 and <= 200 && value[0] is not ('.' or '/') &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '@' or '/' or '.' or '_' or '~' or '#' or '-');
        return usable ? null : (TypeScriptRules.RuntimeModule, rule);
    }

    private static string Escaped(string name, ImmutableArray<string> reserved, ImmutableArray<string> more) =>
        reserved.Contains(name, StringComparer.Ordinal) || more.Contains(name, StringComparer.Ordinal) ? name + "_" : name;
}
