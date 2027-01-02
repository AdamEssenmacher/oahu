namespace AdamE.Oahu.Build.Emitters.TypeScript;

/// <summary>
/// The IDs of the diagnostics the TypeScript emitter gives of its own, from the TypeScript range, <c>OAHU600</c> to
/// <c>OAHU649</c>.
/// </summary>
internal static class TypeScriptRules
{
    /// <summary>
    /// The value of the option <see cref="TypeScriptEmitter.RuntimeOption"/> is not a module an <c>import</c> of every
    /// generated file can name: a bare module specifier, as <see cref="TypeScriptNames.RuntimeProblem"/> says. Reported
    /// by the option's check.
    /// </summary>
    internal const string RuntimeModule = "OAHU600";
}
