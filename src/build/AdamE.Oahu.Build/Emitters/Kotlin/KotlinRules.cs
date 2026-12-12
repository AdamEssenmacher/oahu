namespace AdamE.Oahu.Build.Emitters.Kotlin;

/// <summary>
/// The IDs of the diagnostics the Kotlin emitter gives of its own, from the Kotlin range, <c>OAHU400</c> to
/// <c>OAHU449</c>. <c>OAHU400</c> to <c>OAHU402</c> are kept for rules the emitter does not check yet.
/// </summary>
internal static class KotlinRules
{
    /// <summary>
    /// A record's or a union case's data class would have a method of more JVM parameter slots than the 255 a method may
    /// have, as <see cref="KotlinValueTypes.ParameterSlots"/> counts them: it compiles, and its class fails to load.
    /// </summary>
    internal const string TooManyParameterSlots = "OAHU403";
}
