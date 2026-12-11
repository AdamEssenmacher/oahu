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
    /// language's marker, or a marker of a format it does not read, or that a rail keeps it from, as the file system's
    /// root is.
    /// </summary>
    internal const string FolderRefused = "OAHU204";

    /// <summary>
    /// A run gives an emitter an option it does not take, does not give one it requires, or gives one a value it does
    /// not take, when the emitter's own range has no ID for that.
    /// </summary>
    internal const string OptionInvalid = "OAHU205";

    /// <summary>The file system refuses to write, replace or delete a file or folder of an owned folder.</summary>
    internal const string FileSystemFailure = "OAHU206";

    /// <summary>One assembly registers a contract more than once.</summary>
    internal const string RegisteredTwice = "OAHU207";

    /// <summary>
    /// Two assemblies register one contract, by its full name and the assembly that defines it, with different
    /// signatures, as two builds against different builds of the contract's assembly do, or a copy of an assembly
    /// changed after its build.
    /// </summary>
    internal const string SignaturesDiffer = "OAHU208";

    /// <summary>
    /// A planned file's path in an owned folder, or a folder on it, holds something the generator did not write: a
    /// user's file or folder, or a link. An error, and nothing is written.
    /// </summary>
    internal const string PathTaken = "OAHU209";

    /// <summary>
    /// An emitter failed: it threw, or misused the seam, which is a bug of the emitter and not of a contract. Its files
    /// are dropped.
    /// </summary>
    internal const string EmitterFailed = "OAHU211";

    /// <summary>An owned folder holds files or links the generator did not write, which it leaves. A warning.</summary>
    internal const string UnexpectedEntries = "OAHU210";
}
