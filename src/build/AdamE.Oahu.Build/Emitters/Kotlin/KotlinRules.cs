namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The IDs of the diagnostics the Kotlin emitter gives of its own, from the Kotlin range, <c>OAHU400</c> to
/// <c>OAHU449</c>.
/// </summary>
internal static class KotlinRules
{
    /// <summary>
    /// A class file the compiler writes for a generated file, as <see cref="KotlinClassFiles"/> names them, has a name
    /// longer than <see cref="KotlinClassFiles.MaxNameLength"/>, though the source file's name fits: a union's case, whose
    /// class is the union's name, <c>$</c> and the case's. A build cannot write it to the folder it compiles into.
    /// </summary>
    internal const string ClassFileNameTooLong = "OAHU400";

    /// <summary>
    /// The run's package is <c>com.adamessenmacher.oahu</c> or inside it, in any letter case: Oahu's own packages, of its
    /// runtime, its Compose library and the screen providers. Reported by the package option's check.
    /// </summary>
    internal const string PackageInsideOahu = "OAHU401";

    /// <summary>
    /// A file the Kotlin emitter would have written for a type or a model, a source file or a class file as
    /// <see cref="KotlinClassFiles"/> names them, is, before its first dot, a name Windows reserves for a device, as
    /// <see cref="KotlinClassFiles.DeviceName"/> finds it: on every system, so that a contract generates the same files
    /// everywhere. Of those files only the class of a record, an enum, a union or a model can be: a source file of such a
    /// name takes an underscore, and every other name ends in a word of the emitter's own. A build on Windows may not be
    /// able to write such a class file to the folder it compiles into: one on Windows Server 2022 could not write
    /// <c>AUX.class</c>, the only such name it reached. None of the declaration's files is written.
    /// </summary>
    internal const string DeviceName = "OAHU402";

    /// <summary>
    /// A record's or a union case's data class would have a method of more JVM parameter slots than the 255 a method may
    /// have, as <see cref="KotlinValueTypes.ParameterSlots"/> counts them: it compiles, and its class fails to load.
    /// </summary>
    internal const string TooManyParameterSlots = "OAHU403";

    /// <summary>
    /// A contract or a type has more of something than <see cref="KotlinLimits"/> lets the emitter generate: a model's
    /// streams and members, an enum's entries, a union's cases or its cases' fields; or a record's or a case's data class
    /// would have a method's descriptor or signature longer than one constant of a class file. Its class would pass a JVM
    /// limit on a method's code, a class's constants or one constant's length, or come near it, and fail to compile. None
    /// of its files is written.
    /// </summary>
    internal const string TooLarge = "OAHU404";
}
