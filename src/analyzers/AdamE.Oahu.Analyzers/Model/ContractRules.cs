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
    internal const string QualifiedNames = "OAHU046";
    internal const string UnseenParts = "OAHU047";
    internal const string ZeroByteConstruction = "OAHU048";
    internal const string MinimumWireDepth = "OAHU049";
}

/// <summary>How contract names compare: ignoring ASCII letter case and underscores.</summary>
internal static class ContractNames
{
    /// <summary>The name with ASCII letters in lower case and underscores removed: equal keys are equal names.</summary>
    internal static string Key(string name)
    {
        var key = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c == '_')
                continue;
            key.Append(c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c);
        }

        return key.ToString();
    }
}
