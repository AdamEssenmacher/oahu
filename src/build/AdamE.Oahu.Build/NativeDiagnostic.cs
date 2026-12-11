namespace AdamE.Oahu.Build;

/// <summary>How severe a diagnostic of the native code generator is. Any error fails the run.</summary>
internal enum NativeSeverity
{
    Warning,
    Error,
}

/// <summary>
/// A diagnostic of the native code generator: its ID, one of <see cref="NativeRules"/> or a contract rule's, how severe
/// it is, its message, and the absolute path of the assembly it is about, or null when it is about none.
/// </summary>
internal sealed record NativeDiagnostic(string Id, NativeSeverity Severity, string Message, string? Assembly)
{
    /// <summary>The origin of a diagnostic that is about no assembly.</summary>
    internal const string Tool = "oahu-native";

    /// <summary>The diagnostic as MSBuild reads one from a tool's output.</summary>
    public override string ToString() =>
        $"{Assembly ?? Tool} : {(Severity == NativeSeverity.Error ? "error" : "warning")} {Id}: {Message}";
}
