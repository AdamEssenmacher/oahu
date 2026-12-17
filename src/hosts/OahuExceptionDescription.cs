namespace AdamE.Oahu;

/// <summary>
/// The text a host's default failure and fault handlers log for an exception: the same on every platform, bounded,
/// and safe to build inside the failure or fault path. Each host project links this file.
/// </summary>
/// <remarks>
/// <para>
/// The description reads no virtual member of the exception or of its inner exceptions, which can be the app's code
/// and could throw, block, or raise another fault, and it formats no stack trace, whose text reads the UI culture. It
/// reads the type, by <see cref="object.GetType"/>, and the non-virtual <see cref="Exception.InnerException"/> and
/// <see cref="AggregateException.InnerExceptions"/>; if reading the inner exceptions throws, the exception has none.
/// The one virtual member it reads is the message of an <see cref="OahuFaultException"/> or a
/// <see cref="Wire.OahuFormatException"/>, sealed types that only Oahu creates, whose message Oahu wrote; if reading it
/// throws, the message is <c>(reading it threw </c><em>type</em><c>)</c>.
/// </para>
/// <para>
/// The first line is the exception's entry: its type's full name, or its name when it has no full name, cut to
/// <see cref="MaxNameBytes"/> UTF-8 bytes, followed for those two types by <c>": "</c> and the message cut to 1,024
/// bytes. A cut text ends with <c>…</c> (U+2026) within its limit and never splits a surrogate pair.
/// </para>
/// <para>
/// Then each inner exception has a line <c>"\n  inner </c><em>path</em><c>: </c><em>entry</em><c>"</c>, where the path
/// is the one-based index at each level joined by dots, such as <c>3.2</c> for the second inner exception of the third.
/// They are listed breadth first: every inner exception of a level before any of the next. At most 16 of each
/// exception's inner exceptions are listed, and at most four levels below the exception. A line is listed only if the
/// description stays within <see cref="Budget"/> less 80 bytes kept for the notice; the first that does not fit ends
/// the list.
/// </para>
/// <para>
/// A last line, <c>"\n  … </c><em>n</em><c> more inner exceptions not listed"</c>, counts the inner exceptions known
/// but not listed: those past the 16th of an exception, those of an exception on the fourth level, and the one that
/// did not fit with those still waiting to be listed, but not the inner exceptions of any that were not listed. So the
/// whole description is at most <see cref="Budget"/> UTF-8 bytes.
/// </para>
/// </remarks>
internal static class OahuExceptionDescription
{
    /// <summary>
    /// The most UTF-8 bytes of a description, omission notice included: well under the 4 KB at which Android cuts a log
    /// entry, with room for the tag and the line's prefix.
    /// </summary>
    internal const int Budget = 3000;

    /// <summary>
    /// The most UTF-8 bytes of one type name, so that one long generic name cannot fill the budget.
    /// </summary>
    internal const int MaxNameBytes = 256;

    private const int MaxMessageBytes = 1024;
    private const int MaxInnerDepth = 4;
    private const int MaxInnerCount = 16;

    // Room kept for the omission notice, which always fits.
    private const int NoticeBytes = 80;

    private const string Cut = "…";

    /// <summary>
    /// The exception's type, the message of an exception of Oahu's own, and the same for its inner exceptions, within
    /// <see cref="Budget"/> bytes. Reads no virtual member of an exception but the message of Oahu's own.
    /// </summary>
    internal static string Describe(Exception exception)
    {
        var text = new System.Text.StringBuilder(Entry(exception));
        var bytes = System.Text.Encoding.UTF8.GetByteCount(text.ToString());
        var omitted = 0;
        var pending = new Queue<(Exception Exception, string Path, int Depth)>();
        Enqueue(pending, exception, "", 0, ref omitted);
        while (pending.TryDequeue(out var item))
        {
            var line = "\n  inner " + item.Path + ": " + Entry(item.Exception);
            var size = System.Text.Encoding.UTF8.GetByteCount(line);
            if (bytes + size > Budget - NoticeBytes)
            {
                omitted += 1 + pending.Count;
                break;
            }

            text.Append(line);
            bytes += size;
            if (item.Depth < MaxInnerDepth)
                Enqueue(pending, item.Exception, item.Path, item.Depth, ref omitted);
            else
                omitted += InnerExceptions(item.Exception).Count;
        }

        if (omitted > 0)
            text.Append("\n  ").Append(Cut).Append(' ').Append(omitted).Append(" more inner exceptions not listed");
        return text.ToString();
    }

    /// <summary>
    /// What a host's default failure handler logs: where the failure came from, then <see cref="Describe"/> of what was
    /// thrown, as <c>TasksViewModel.save failed: System.IO.IOException</c>. The contract alone when it came from no
    /// member, as a screen's close, and <c>An Oahu screen failed</c> when no contract is known. Each name is cut to
    /// <see cref="MaxNameBytes"/> UTF-8 bytes. The exception's message is left out, as <see cref="Describe"/> says: it
    /// can hold the user's data.
    /// </summary>
    internal static string DescribeFailure(Hosting.OahuFailure failure)
    {
        var where = failure.ContractName is { } contract
            ? Bounded(contract, MaxNameBytes) + (failure.MemberName is { } member ? "." + Bounded(member, MaxNameBytes) : "")
            : "An Oahu screen";
        return where + " failed: " + Describe(failure.Exception);
    }

    /// <summary>
    /// The full name of the exception's type, or its name when it has no full name, uncut. Reads no virtual member.
    /// </summary>
    internal static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        return type.FullName ?? type.Name;
    }

    private static void Enqueue(
        Queue<(Exception, string, int)> pending, Exception parent, string path, int depth, ref int omitted)
    {
        var inner = InnerExceptions(parent);
        var listed = Math.Min(inner.Count, MaxInnerCount);
        for (var index = 0; index < listed; index++)
            pending.Enqueue((inner[index], path.Length == 0 ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : path + "." + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), depth + 1));
        omitted += inner.Count - listed;
    }

    // InnerExceptions and InnerException are not virtual.
    private static IReadOnlyList<Exception> InnerExceptions(Exception exception)
    {
        try
        {
            return exception is AggregateException aggregate
                ? aggregate.InnerExceptions
                : exception.InnerException is { } single ? [single] : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    // The type, and for a sealed exception that only Oahu creates, the message Oahu wrote; each bounded.
    private static string Entry(Exception exception)
    {
        var entry = Bounded(TypeName(exception), MaxNameBytes);
        if (exception is OahuFaultException or Wire.OahuFormatException)
            entry += ": " + Bounded(Guarded(() => exception.Message) ?? "", MaxMessageBytes);
        return entry;
    }

    // The text, cut to at most maxBytes UTF-8 bytes with a marker, never inside a surrogate pair.
    private static string Bounded(string text, int maxBytes)
    {
        var encoding = System.Text.Encoding.UTF8;
        if (encoding.GetByteCount(text) <= maxBytes)
            return text;

        var room = maxBytes - encoding.GetByteCount(Cut);
        var length = 0;
        var bytes = 0;
        while (length < text.Length)
        {
            var step = length + 1 < text.Length && char.IsSurrogatePair(text[length], text[length + 1]) ? 2 : 1;
            var size = encoding.GetByteCount(text.AsSpan(length, step));
            if (bytes + size > room)
                break;
            bytes += size;
            length += step;
        }

        return string.Concat(text.AsSpan(0, length), Cut);
    }

    private static string? Guarded(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception unexpected)
        {
            return "(reading it threw " + TypeName(unexpected) + ")";
        }
    }
}
