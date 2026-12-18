namespace AdamE.Oahu.Build.Emitters.Swift;

/// <summary>
/// The IDs of the Swift emitter's own diagnostics, from the range Swift has to itself: 300 to 349. A clash of two
/// generated names is the core's <see cref="EmitRules.NameClash"/>; these are the names Swift itself cannot take.
/// </summary>
internal static class SwiftRules
{
    /// <summary>
    /// The value of the option <c>module</c> that no app module can have for the generated code: not an identifier, a
    /// Swift keyword, or a module generated code names. The core's option check reports it.
    /// </summary>
    internal const string ModuleRefused = "OAHU300";

    /// <summary>A type named like a module generated code names: <c>Swift</c>, <c>Foundation</c> and the others.</summary>
    internal const string TypeHidesModule = "OAHU301";

    /// <summary>A type named <c>Self</c> or <c>Any</c>, Swift keywords, or <c>View</c>, the protocol every screen names.</summary>
    internal const string TypeNameRefused = "OAHU302";

    /// <summary>A record's field, an enum's member, a union's case, a stream or a method whose Swift name is <c>self</c>.</summary>
    internal const string MemberNamedSelf = "OAHU303";

    /// <summary>A case of a keyed union whose Swift name is <c>key</c>, the name of the row's key.</summary>
    internal const string CaseNamedKey = "OAHU304";
}

/// <summary>
/// How the Swift emitter spells a name, and which names it refuses: a member, a label or a parameter in lower camel
/// case, in backticks where Swift needs them; the modules generated code names; and the scopes it declares names in.
/// </summary>
/// <remarks>
/// <para>
/// <b>Keywords.</b> A name that is one of <see cref="Keywords"/> is written in backticks where it is declared (a field,
/// an enum's member, a union's case, a payload's label, an initializer's label), where it stands alone as a value, and
/// after a dot or in a pattern. As a label at a call it is written bare, as Swift warns that it does not need to be
/// escaped there, but for <c>inout</c>, which a call still reads as the keyword. Inside a longer name, as in
/// <c>__default</c>, a keyword is no keyword.
/// </para>
/// <para>
/// <b>Qualification.</b> Generated code writes every name from outside the module with its module, as
/// <c>Swift.String</c>, and every generated type bare, so no contract type hides a name it uses, but one named like a
/// module it names (OAHU301). <c>Self</c> and <c>Any</c> are keywords where a type is written, and <c>View</c> would hide
/// the protocol every screen of the module names (OAHU302): those are refused too.
/// </para>
/// </remarks>
internal static class SwiftNames
{
    /// <summary>The standard library's module, which every file uses and none imports.</summary>
    internal const string SwiftModule = "Swift";

    /// <summary>Foundation, the module of <c>Date</c> and <c>Data</c>.</summary>
    internal const string FoundationModule = "Foundation";

    /// <summary>The Oahu runtime's module, of the reader, the writer and the runtime's value types.</summary>
    internal const string RuntimeModule = "OahuRuntime";

    /// <summary>Observation, the module of the model's <c>Observable</c> conformance and its registrar.</summary>
    internal const string ObservationModule = "Observation";

    /// <summary>The Oahu SwiftUI library's module, of the screen provider's protocol and the screen's handle.</summary>
    internal const string SwiftUILibraryModule = "OahuSwiftUI";

    /// <summary>
    /// The modules generated code, or the app's screens in the same module, name, in ordinal order: a type of one of these names would hide the module, and
    /// <c>Swift.String</c> would then mean a member of the type.
    /// </summary>
    internal static readonly IReadOnlyList<string> Modules = ["Foundation", "OahuRuntime", "OahuSwiftUI", "Observation", "Swift", "SwiftUI"];

    /// <summary>
    /// The words of Swift that are not an identifier unless written in backticks, of those a lower-camel name can be: the
    /// declaration, statement and expression keywords. A contextual word, such as <c>some</c>, <c>type</c> or
    /// <c>none</c>, needs no backticks in any place generated code writes a name.
    /// </summary>
    internal static readonly IReadOnlySet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "as", "associatedtype", "await", "break", "case", "catch", "class", "continue", "default", "defer", "deinit",
        "do", "else", "enum", "extension", "fallthrough", "false", "fileprivate", "for", "func", "guard", "if", "import",
        "in", "init", "inout", "internal", "is", "let", "nil", "operator", "precedencegroup", "private", "protocol",
        "public", "repeat", "rethrows", "return", "self", "static", "struct", "subscript", "super", "switch", "throw",
        "throws", "true", "try", "typealias", "var", "where", "while",
    };

    /// <summary>The type names Swift refuses, each once, in ordinal order: the modules, the two keywords and <c>View</c>.</summary>
    internal static readonly IReadOnlyList<string> RefusedTypes = [.. Modules.Concat(["Any", "Self", "View"]).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The types a generated scope hides, by the scope: inside a keyed record or keyed union, <c>ID</c> is
    /// <c>Identifiable</c>'s associated type. Code there names a contract type of that name through
    /// <see cref="Alias"/>, which the type's own file declares.
    /// </summary>
    internal static readonly IReadOnlySet<string> HiddenInRows = new HashSet<string>(StringComparer.Ordinal) { "ID" };

    /// <summary>
    /// The types a model hides: inside the model's class, <c>Preview</c> is its nested preview handle. Code there names
    /// a contract type of that name through <see cref="Alias"/>, which the type's own file declares.
    /// </summary>
    internal static readonly IReadOnlySet<string> HiddenInModels = new HashSet<string>(StringComparer.Ordinal) { "Preview" };

    /// <summary>
    /// A name of the model's preview handle: a verb, as <c>set</c>, then the stream's or member's name in the contract
    /// with its first letter in upper case, ASCII, as <c>setFileName</c>.
    /// </summary>
    /// <param name="verb">The verb: <c>set</c>, <c>emit</c>, <c>update</c> or <c>on</c>.</param>
    /// <param name="name">The stream's or member's name in the contract.</param>
    internal static string Handle(string verb, string name) =>
        name[0] is >= 'a' and <= 'z' ? verb + (char)(name[0] - 'a' + 'A') + name[1..] : verb + name;

    /// <summary>The name a member, a label or a parameter is declared by, without an escape: the contract's name in lower camel case.</summary>
    /// <param name="name">A field's, an enum member's, a case's or a parameter's name in the contract.</param>
    internal static string Member(string name) => NameTable.LowerCamel(name);

    /// <summary>The name as Swift writes it where it is declared, as a value and after a dot: in backticks when it is a keyword.</summary>
    /// <param name="name">A name in its logical spelling, such as <see cref="Member"/> gives.</param>
    internal static string Escaped(string name) => Keywords.Contains(name) ? $"`{name}`" : name;

    /// <summary>The name as Swift writes it as a label at a call: bare, but <c>inout</c> in backticks.</summary>
    /// <param name="name">A name in its logical spelling.</param>
    internal static string Label(string name) => name == "inout" ? "`inout`" : name;

    /// <summary>The alias by which code inside a scope that hides a contract type names that type.</summary>
    /// <param name="type">The contract type's name.</param>
    internal static string Alias(string type) => "_OahuOuter_" + type;

    /// <summary>
    /// The ID and the message for a type's name Swift refuses, or null for one it takes. The message names a value type
    /// and asks to rename it, or names a contract's model and its contract and asks to rename the interface, the source
    /// of the model's name; the reason between is the same.
    /// </summary>
    /// <param name="type">The type's name.</param>
    /// <param name="contract">The contract's full name when the type is the contract's model, or null for a value type.</param>
    internal static (string Id, string Message)? TypeRefusal(string type, string? contract = null)
    {
        var subject = contract is null ? $"The type '{type}'" : $"The model '{type}' of contract {contract}";
        var fix = contract is null ? "Rename the type." : "Rename the interface.";
        if (Modules.Contains(type))
        {
            return (SwiftRules.TypeHidesModule,
                $"{subject} cannot be generated for Swift: generated code names the module '{type}', and a type of that name hides it. {fix}");
        }

        var why = type switch
        {
            "Self" or "Any" => "is a Swift keyword",
            "View" => "is the SwiftUI protocol every screen names",
            _ => null,
        };
        return why is null ? null : (SwiftRules.TypeNameRefused, $"{subject} cannot be generated for Swift: '{type}' {why}. {fix}");
    }

    /// <summary>
    /// Why the text cannot be the name of the Swift module the files are generated into, or null when it can be: it is
    /// an ASCII letter or an underscore and then ASCII letters, digits and underscores, it is not a Swift keyword, which
    /// takes in <c>_</c>, <c>Any</c> and <c>Self</c>, and it is not one of <see cref="Modules"/>, which generated code,
    /// or the app's screens in the same module, name. A contextual word, such as <c>actor</c> or <c>some</c>, is a module name an import takes.
    /// </summary>
    /// <param name="module">The module's name, as a run gives it.</param>
    internal static string? ModuleProblem(string module)
    {
        if (module.Length == 0 || !(char.IsAsciiLetter(module[0]) || module[0] == '_') || module.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
            Keywords.Contains(module) || module is "Any" or "Self" or "_")
        {
            return "a Swift module name is an ASCII letter or an underscore and then ASCII letters, digits and underscores, and not a Swift keyword";
        }

        return Modules.Contains(module) ? $"generated code, or the app's screens in the same module, name the module {module}, so the generated files cannot be in a module of that name" : null;
    }

    /// <summary>The message for a member whose Swift name is <c>self</c>.</summary>
    /// <param name="kind">What the member is: <c>field</c>, <c>enum member</c> or <c>union case</c>.</param>
    /// <param name="member">The member's name in the contract.</param>
    /// <param name="type">The name of the type it is a member of.</param>
    internal static string NamedSelf(string kind, string member, string type) =>
        $"The {kind} '{member}' of '{type}' cannot be generated for Swift: a member cannot be named 'self'. Rename it.";

    /// <summary>The message for a case of a keyed union whose Swift name is <c>key</c>.</summary>
    /// <param name="case">The case's name in the contract.</param>
    /// <param name="union">The union's name.</param>
    internal static string NamedKey(string @case, string union) =>
        $"The case '{@case}' of the keyed union '{union}' cannot be generated for Swift: 'key' is the row's key. Rename the case.";
}
