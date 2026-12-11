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

    /// <summary>
    /// An output folder the generator will not own: one that holds files and no marker of its own, or another
    /// language's marker, or that a rail keeps it from, as the file system's root is.
    /// </summary>
    internal const string FolderRefused = "OAHU204";

    /// <summary>The file system refuses to write, replace or delete a file or folder of an owned folder.</summary>
    internal const string FileSystemFailure = "OAHU206";

    /// <summary>One assembly registers a contract more than once.</summary>
    internal const string RegisteredTwice = "OAHU207";
}
