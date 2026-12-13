namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The IDs of the diagnostics the Kotlin emitter gives of its own, from the Kotlin range, <c>OAHU400</c> to
/// <c>OAHU449</c>. <c>OAHU402</c> is kept for a rule the emitter does not check yet.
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
    /// A record's or a union case's data class would have a method of more JVM parameter slots than the 255 a method may
    /// have, as <see cref="KotlinValueTypes.ParameterSlots"/> counts them: it compiles, and its class fails to load.
    /// </summary>
    internal const string TooManyParameterSlots = "OAHU403";

    /// <summary>
    /// A contract or a type has more of something than <see cref="KotlinLimits"/> lets the emitter generate: a model's
    /// streams and members, an enum's entries, a union's cases or its cases' fields. Its class would pass a JVM limit
    /// on a method's code or a class's constants, or come near it, and fail to compile. None of its files is written.
    /// </summary>
    internal const string TooLarge = "OAHU404";
}
