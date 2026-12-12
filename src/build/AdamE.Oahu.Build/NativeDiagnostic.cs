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
/// <remarks>
/// Every message is one line, by construction, whoever makes it: the stamp reader, the contract set, an emitter's
/// context or the owned folder, and whatever it holds, as a path, a value a run gives, a type's name or the message of
/// an exception. Each line break and other control character in it, U+2028 and U+2029 included, is written as an
/// escape, <c>\n</c>, <c>\r</c>, <c>\t</c> or <c>\u</c> and four hexadecimal digits, so the rest of the message is
/// kept and the reader sees what the text held. A backslash is not escaped: the escapes only make the message one line,
/// and are not undone. The assembly's path is written so too, in <see cref="ToString"/> alone.
/// </remarks>
internal sealed record NativeDiagnostic(string Id, NativeSeverity Severity, string Message, string? Assembly)
{
    /// <summary>The origin of a diagnostic that is about no assembly.</summary>
    internal const string Tool = "oahu-native";

    private readonly string _message = OneLine(Message);

    /// <summary>The message, as one line, however it is given: made or set with <c>with</c>.</summary>
    public string Message
    {
        get => _message;
        init => _message = OneLine(value);
    }

    /// <summary>The diagnostic as MSBuild reads one from a tool's output, on one line.</summary>
    public override string ToString() =>
        $"{OneLine(Assembly ?? Tool)} : {(Severity == NativeSeverity.Error ? "error" : "warning")} {Id}: {Message}";

    /// <summary>The text with each line break and other control character written as an escape.</summary>
    internal static string OneLine(string text)
    {
        if (!text.Any(IsBreaking))
            return text;

        var line = new System.Text.StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            _ = c switch
            {
                '\n' => line.Append("\\n"),
                '\r' => line.Append("\\r"),
                '\t' => line.Append("\\t"),
                _ when IsBreaking(c) => line.Append("\\u").Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)),
                _ => line.Append(c),
            };
        }

        return line.ToString();
    }

    /// <summary>Whether a character would break a diagnostic's one line: a control character, U+2028 or U+2029.</summary>
    internal static bool IsBreaking(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}
