namespace AdamE.Oahu.Build.Emitters.Kotlin;

// Every scope the Kotlin emitter declares names in, as KotlinEmitter declares them and its comment in Emit says why.
// One rule for all: a scope whose names are class files in one folder compares them ignoring letter case, as the disk a
// build writes them to may; any other compares with letter case. A name whose own declaration fails declares nothing
// more, so that one clash is one diagnostic: a type, its codec and members; a union case, its fields; a model, all of
// it; a stream or a method, its JVM names and its parameter; and a model whose members fail, its preview, its screen
// and its provider, as KotlinEmitter's list of what an earlier failure skips says. A model is
// generated only when all its names and every type it uses are, and its provider with it. OAHU230 is a reserved name,
// OAHU231 a clash; each message names the scope, as "the generated name x is, in <scope>, ...".
//
// | Scope, as messages name it          | Holds                                    | Reserved                      | Case   |
// | ------------------------------------ | ---------------------------------------- | ----------------------------- | ------ |
// | package P                            | types, codecs, models, the app's screens | none (1)                      | ignore |
// | union P.U                            | its cases, classes U$C                   | none                          | ignore |
// | record P.T, case P.U.C               | fields, JVM fields of one class          | none (2)                      | with   |
// | enum P.E                             | entries as written, static fields        | entries, name, ordinal        | with   |
// | model P.N                            | stream properties and method functions   | none (2)                      | with   |
// | the JVM methods of P.N               | getters, setters and method names        | the 9 methods of every object | with   |
// | method P.N.m                         | its one value parameter                  | none (2)                      | with   |
// | preview P.N.Preview                  | setX, updateX, onX and emitX             | none (3)                      | with   |
// | package com.adamessenmacher.oahu.screens | screen providers NScreenProvider     | none                          | ignore |
//
// (1) A name of the package that generated code also refers to, such as String or OahuReader, is imported under an
// alias, as KotlinImports says. (2) A hard keyword is written in backticks, KotlinNames.Escaped; an enum entry that is
// any keyword, KotlinNames.Entry. (3) A prefix and a capital never spell a keyword or a method of every object.
//
// The tests that pin each, in KotlinEmitterTests, KotlinModelTests and KotlinScreenProviderTests:
// - package: Two_types_of_one_name_and_other_lines_are_a_clash_of_names, A_type_named_as_another_type_s_codec_is_a_clash_of_names,
//   A_type_named_as_another_type_s_codec_in_other_letter_case_is_a_clash_of_names,
//   A_model_named_as_a_type_in_other_letter_case_is_a_clash_and_not_generated, A_contract_named_as_another_s_screen_is_a_clash,
//   A_type_named_as_its_contract_s_screen_is_a_clash, A_screen_named_as_an_earlier_contract_is_a_clash_with_that_model,
//   A_model_that_fails_reserves_neither_its_screen_nor_its_provider, A_name_the_package_generates_hides_nothing_generated_code_refers_to.
// - union: Two_cases_of_one_name_in_other_letter_case_are_a_clash_of_names, A_case_whose_name_clashes_declares_nothing_more.
// - record and case: Two_fields_of_one_Kotlin_name_are_a_clash_of_names, A_field_named_as_a_hard_keyword_is_escaped,
//   A_field_named_as_a_soft_keyword_or_a_member_of_a_data_class_is_not_escaped.
// - enum: An_enum_entry_named_as_an_enum_s_own_property_is_reserved, An_enum_entry_named_as_a_keyword_is_escaped,
//   An_enum_entry_named_as_an_enum_s_function_or_its_enum_is_written_as_it_is.
// - model: Two_members_of_one_Kotlin_name_are_one_clash, A_member_named_as_a_keyword_is_escaped_only_for_a_hard_one.
// - JVM methods: A_member_named_as_a_method_of_every_JVM_object_is_reserved,
//   A_method_named_as_a_stream_s_JVM_accessor_is_a_clash_of_names, Two_streams_whose_accessors_are_one_JVM_method_are_a_clash_of_names,
//   A_property_s_JVM_accessors_are_named_as_Kotlin_names_them.
// - method: none, as one name cannot clash; its escape is A_member_named_as_a_keyword_is_escaped_only_for_a_hard_one.
// - preview: Two_names_that_are_one_name_of_the_preview_are_a_clash_of_names, A_preview_s_function_is_its_prefix_and_the_contract_s_name.
// - providers: none, as each N is unique in the package ignoring case before its provider is declared, so this scope
//   cannot clash; it is kept so that every class the emitter declares is declared. A provider's imports are aliased
//   past the run's providers: A_contract_named_as_another_s_provider_is_imported_under_an_alias.
//
// Not a scope, and how each is kept:
// - The run's package: refused as OAHU205 when it is no Kotlin package, is kotlin, java, android, androidx or kotlinx
//   or inside one, or has a segment that is a name Windows reserves for a device; and as OAHU401 when it is
//   com.adamessenmacher.oahu or inside it in any letter case (A_package_that_is_or_is_inside_Oahu_s_is_refused,
//   A_package_of_the_Kotlin_library_or_the_JVM_is_refused, A_package_of_a_library_the_generated_files_import_is_refused,
//   A_package_that_is_not_a_Kotlin_package_name_is_refused, A_package_with_a_device_s_name_is_refused).
// - The model's own members, nested classes and locals, which start with an underscore or are Preview and Companion,
//   whose package types of those names are aliased.
// - A provider's imports, aliased past the run's providers (A_contract_named_as_another_s_provider_is_imported_under_an_alias).
// - A source file's path: the core's OAHU232 to OAHU234.
// - A type or a model whose source file or class file is, before its first dot, a name Windows reserves for a device:
//   refused as OAHU402, and none of its files written (A_type_named_for_a_device_is_refused,
//   A_model_named_for_a_device_is_refused, Each_declaration_named_for_a_device_is_refused).
// - A class file's name over 255 characters: OAHU400 (A_case_whose_class_file_name_is_too_long_is_reported), whose
//   prediction each conformance module's ClassFilesTest compares with the class files its build wrote.
// The JVM conformance module compiles and runs every name these scopes accept in the hostile positions of its oahu-names
// and oahu-nested folders, and the Compose module a provider whose model is named as Android's Context.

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

    /// <summary>Oahu's own package, which its runtime, its Compose library and the screen providers are in or inside.</summary>
    internal const string OahuPackage = "com.adamessenmacher.oahu";

    /// <summary>
    /// Why the text is not a package the generated files can be in, with the rule's ID, or null when it is one: names
    /// set apart by dots, each an ASCII letter or underscore and then ASCII letters, digits and underscores, not made only
    /// of underscores, which Kotlin reserves, and not a hard keyword; and not <c>kotlin</c> or <c>java</c> or inside
    /// either, which the Kotlin compiler and the JVM keep for their own classes, nor <c>android</c>, <c>androidx</c> or
    /// <c>kotlinx</c> or inside one, the libraries whose classes generated files import by name, so that a generated
    /// type never has the full name of one, as <see cref="NativeRules.OptionInvalid"/>. These compare with letter case,
    /// as the JVM's packages do, and a class of the run is in the app's output, not the library's;
    /// and not <see cref="OahuPackage"/> or inside it, compared ignoring ASCII letter case, as
    /// <see cref="KotlinRules.PackageInsideOahu"/>. Oahu's packages hold its runtime's, its Compose library's and the
    /// screen providers' classes, whose names generated types would share, and in other letter case they are one folder
    /// on a disk that ignores case. A sibling such as <c>com.adamessenmacher.oahux</c>, and a package around Oahu's,
    /// such as <c>com.adamessenmacher</c>, are other packages. Last, no segment may be a name Windows reserves for a
    /// device, as <see cref="NativeRules.OptionInvalid"/>, so that a package one of the rules above refuses is told as
    /// that rule.
    /// </summary>
    /// <param name="package">The package, as a run gives it.</param>
    internal static (string Id, string Message)? PackageProblem(string package)
    {
        var segments = package.Split('.');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || !(char.IsAsciiLetter(segment[0]) || segment[0] == '_') ||
                segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || segment.All(c => c == '_') || HardKeywords.Contains(segment))
            {
                return (NativeRules.OptionInvalid,
                    "a Kotlin package is names set apart by dots, each an ASCII letter or an underscore and then ASCII " +
                    "letters, digits and underscores, not made only of underscores, and not a Kotlin keyword");
            }
        }

        if (segments[0] is "kotlin" or "java")
            return (NativeRules.OptionInvalid, $"the package {segments[0]} and the packages inside it are the Kotlin standard library's and the JVM's own");

        if (segments[0] is "android" or "androidx" or "kotlinx")
        {
            return (NativeRules.OptionInvalid,
                $"the package {segments[0]} and the packages inside it are Android's, AndroidX's and the Kotlin libraries' own, " +
                "whose classes the generated files import, and a generated class could have one's full name: choose a " +
                "package of the app's own, such as its application ID, com.example.app");
        }

        if (package.Equals(OahuPackage, StringComparison.OrdinalIgnoreCase) || package.StartsWith(OahuPackage + ".", StringComparison.OrdinalIgnoreCase))
        {
            return (KotlinRules.PackageInsideOahu,
                $"the package {OahuPackage} and the packages inside it, in any letter case, are Oahu's own, of its runtime, its " +
                "Compose library and the screen providers it generates: choose a package of the app's own, such as its " +
                "application ID, com.example.app");
        }

        // Each segment is a folder of the generated sources and of the class files a build writes; a device's name would
        // be refused on each file planned in it, as the core's OAHU234, so it is told once, as the option's problem. It
        // is checked last, so that a package another rule refuses, such as one inside Oahu's, is told as that rule.
        if (segments.Select(KotlinClassFiles.DeviceName).FirstOrDefault(device => device is not null) is { } device)
        {
            return (NativeRules.OptionInvalid,
                $"the package has a name {device}, in some letter case, which is a folder of the generated files and of the " +
                "class files a build writes, and Windows reserves it for a device: choose a package of other names, such as " +
                "the app's application ID, com.example.app");
        }

        return null;
    }
}
