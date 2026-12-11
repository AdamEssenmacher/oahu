namespace AdamE.Oahu.Build;

/// <summary>
/// The IDs of the native code generator's own diagnostics. A contract rule keeps the analyzer's <c>OAHU0nn</c> wherever
/// it is found; these are from the ranges the generator has to itself: 200 to 229 for its core.
/// </summary>
internal static class NativeRules
{
    /// <summary>An assembly registers no contract. A warning.</summary>
    internal const string NoContracts = "OAHU200";

    /// <summary>A contract's registration has no signature, as one built with an older AdamE.Oahu has not.</summary>
    internal const string NoSignature = "OAHU201";

    /// <summary>A contract's signature is of another version than the one the build tool reads.</summary>
    internal const string OtherVersion = "OAHU202";

    /// <summary>An assembly, or the signature it records for a contract, cannot be read.</summary>
    internal const string UnreadableAssembly = "OAHU203";

    /// <summary>One assembly registers a contract more than once.</summary>
    internal const string RegisteredTwice = "OAHU207";

    /// <summary>
    /// Two assemblies register one contract, by its full name and the assembly that defines it, with different
    /// signatures, as two builds against different builds of the contract's assembly do, or a copy of an assembly
    /// changed after its build.
    /// </summary>
    internal const string SignaturesDiffer = "OAHU208";
}
