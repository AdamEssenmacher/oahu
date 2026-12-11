namespace AdamE.Oahu.Build;

/// <summary>
/// The IDs of the diagnostics every emitter can give as it plans its output, from the range the native code generator
/// has for them: 230 to 259. Each message starts with the language, as in <c>[swift]</c>.
/// </summary>
internal static class EmitRules
{
    /// <summary>A source file's name, with the underscore a reserved name takes, has a stem of more than 200 characters.</summary>
    internal const string StemTooLong = "OAHU232";

    /// <summary>Two output paths are one on a file system that ignores case, or one path is planned twice.</summary>
    internal const string PathCollision = "OAHU233";

    /// <summary>A part of an output path that no file system the generator writes for takes as one name.</summary>
    internal const string UnusablePath = "OAHU234";
}
