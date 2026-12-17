using System;
using System.Collections.Generic;
using System.Linq;

namespace AdamE.Oahu.Analyzers.Model;

/// <summary>
/// The rules the contract model checks as it reads a contract, each the ID of the analyzer's diagnostic for it. The
/// contracts page states each rule.
/// </summary>
internal static class ContractRules
{
    internal const string NoSetters = "OAHU001";
    internal const string NoDeclaredInit = "OAHU002";
    internal const string ReadonlyRecordStructs = "OAHU003";
    internal const string NotGeneric = "OAHU004";
    internal const string Accessible = "OAHU005";
    internal const string NoNestedTypes = "OAHU006";
    internal const string OneDeclaration = "OAHU007";
    internal const string StreamsAndMethodsOnly = "OAHU008";
    internal const string StreamShape = "OAHU009";
    internal const string NoDefaultImplementations = "OAHU010";
    internal const string AccessibleMembers = "OAHU011";
    internal const string MethodReturns = "OAHU012";
    internal const string OneValue = "OAHU013";
    internal const string Token = "OAHU014";
    internal const string NoParameterModifiers = "OAHU015";
    internal const string NoOptionalParameters = "OAHU016";
    internal const string NoGenericMethods = "OAHU017";
    internal const string MemberNames = "OAHU018";
    internal const string NotAValue = "OAHU019";
    internal const string CaseAlone = "OAHU020";
    internal const string NoValueOutsideEvents = "OAHU021";
    internal const string TypeNames = "OAHU022";
    internal const string NotGenericValues = "OAHU023";
    internal const string AccessibleValues = "OAHU024";
    internal const string RecordState = "OAHU025";
    internal const string CopyConstructors = "OAHU026";
    internal const string DerivedRecords = "OAHU027";
    internal const string OnePrimaryConstructor = "OAHU028";
    internal const string NoRequiredMembers = "OAHU029";
    internal const string Unions = "OAHU030";
    internal const string CaseOrder = "OAHU031";
    internal const string Enums = "OAHU032";
    internal const string FieldNames = "OAHU033";
    internal const string Buildable = "OAHU034";
    internal const string Cycles = "OAHU035";
    internal const string ListItems = "OAHU036";
    internal const string Rows = "OAHU037";
    internal const string NullableReferenceTypes = "OAHU038";
    internal const string AsciiNames = "OAHU039";
    internal const string NameStarts = "OAHU040";
    internal const string TypeNameCase = "OAHU041";
    internal const string CaseNames = "OAHU042";
    internal const string NativeNames = "OAHU043";
    internal const string ListDepth = "OAHU044";
    internal const string ReferencedTypes = "OAHU045";
    internal const string QualifiedNames = "OAHU046";
    internal const string UnseenParts = "OAHU047";
    internal const string ZeroByteConstruction = "OAHU048";
    internal const string MinimumWireDepth = "OAHU050";
    internal const string UnseenContract = "OAHU051";
    internal const string ExporterName = "OAHU053";
}

/// <summary>
/// How contract names compare: ignoring ASCII letter case and underscores. Only a name a contract may have is compared:
/// one that starts with an ASCII letter and has only ASCII letters, digits and underscores. A name CheckName refuses
/// by what it is made of, as a missing name, one that starts with an underscore or one with another character, is
/// refused on its own; what native code would make of it is not known, so it is compared with no other name.
/// </summary>
internal static class ContractNames
{
    /// <summary>
    /// The name with ASCII letters in lower case and underscores removed, so that equal keys are equal names, or null for
    /// a name a contract may not have, which is compared with none.
    /// </summary>
    internal static string? Key(string name)
    {
        if (name.Length == 0 || name[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z'))
            return null;

        var key = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                return null;
            if (c != '_')
                key.Append(c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c);
        }

        return key.ToString();
    }

    /// <summary>The items of each name, in their order, leaving out each item whose name has no key.</summary>
    internal static IEnumerable<IGrouping<string, T>> Group<T>(IEnumerable<T> items, Func<T, string> name) =>
        items.Select(item => (Key: Key(name(item)), Item: item))
            .Where(each => each.Key is not null)
            .GroupBy(each => each.Key!, each => each.Item, StringComparer.Ordinal);

    /// <summary>
    /// The name in lower camel case, as every native emitter spells a member, a parameter or a local value, and as the
    /// generated exporter names a member or a stream in a failure or a fault: the leading run of upper-case letters is
    /// lower-cased, all of it when a digit, an underscore or the end follows it, and all but its last letter when a
    /// lower-case letter follows a run of more than one. <c>Save</c> is <c>save</c>, <c>ID</c> <c>id</c>,
    /// <c>URLString</c> <c>urlString</c>, <c>URL2Path</c> <c>url2Path</c> and <c>IPv4Address</c> <c>iPv4Address</c>. A
    /// name that starts with a lower-case letter or an underscore is as it is.
    /// </summary>
    /// <param name="name">An ASCII name.</param>
    internal static string LowerCamel(string name)
    {
        var run = 0;
        while (run < name.Length && name[run] is >= 'A' and <= 'Z')
            run++;
        if (run == 0)
            return name;

        var lowered = run > 1 && run < name.Length && name[run] is >= 'a' and <= 'z' ? run - 1 : run;
        return name.Substring(0, lowered).ToLowerInvariant() + name.Substring(lowered);
    }

    /// <summary>Whether two names are one name, compared ignoring letter case and underscores. A name with no key is none.</summary>
    internal static bool SameKey(string name, string other) => Key(name) is { } key && key == Key(other);

    /// <summary>Whether two names are one name, as C# binds them. A missing name is none, and matches no name.</summary>
    internal static bool Same(string name, string other) => name.Length > 0 && string.Equals(name, other, StringComparison.Ordinal);
}
