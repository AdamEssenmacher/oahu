using AdamE.Oahu.Hosting;
using Android.OS;
using Android.Util;

namespace AdamE.Oahu.Android;

/// <summary>
/// The dispatcher, failure sink and fault sink of the main thread's loop. Created on the main thread, by
/// <see cref="OahuScreens"/>, and kept for the life of the process.
/// </summary>
internal sealed class AndroidMainThreadHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
{
    internal const string LogTag = "Oahu";

    // The main thread, by its managed ID, so that IsOnThread makes no JNI call and is safe on any thread.
    private readonly int _threadId;
    private readonly Handler _handler;
    private readonly Runner _runner;
    private readonly Action<Exception> _onFailure;
    private readonly Action<Exception> _onFault;
    private readonly Action<Exception> _endProcess;
    private readonly Action<string> _failFast;
    private readonly Func<Java.Lang.IRunnable, bool> _post;

    // How many actions TryPost has taken. For tests.
    private int _posts;

    internal AndroidMainThreadHost(OahuHostOptions? options)
        : this(options, OahuLoop.EndProcess, System.Environment.FailFast)
    {
    }

    /// <summary>
    /// Creates the host on the main thread, with the call that ends the process after a fault, and the fail-fast that
    /// ends it when a fault handler throws.
    /// </summary>
    /// <remarks>
    /// Only a test passes calls that return, or a <paramref name="post"/> in place of the main looper's
    /// <c>Handler.post</c>.
    /// </remarks>
    internal AndroidMainThreadHost(
        OahuHostOptions? options,
        Action<Exception> endProcess,
        Action<string> failFast,
        Func<Java.Lang.IRunnable, bool>? post = null)
    {
        _threadId = System.Environment.CurrentManagedThreadId;
        _handler = new Handler(Looper.MainLooper!);
        _post = post ?? _handler.Post;
        _runner = new Runner(this);
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault ?? LogFault;
        _endProcess = endProcess;
        _failFast = failFast;
    }

    /// <summary>How many actions <see cref="TryPost"/> has taken. Any thread. For tests.</summary>
    internal int Posts => Volatile.Read(ref _posts);

    public bool IsOnThread => System.Environment.CurrentManagedThreadId == _threadId;

    /// <remarks>
    /// The action waits in a queue of the runner's, and the runner, one Java object for the life of the host, is posted
    /// once for each action: each run takes the oldest action. So a post allocates no Java object and no global
    /// reference, as <c>Handler.Post(Action)</c> would, and the actions run in the order they were queued. The queue's
    /// lock is held across <c>Handler.post</c>, so a run cannot take the action before the post is decided: a refused
    /// or throwing post takes this action back off the tail, and it never runs, while each accepted post leaves
    /// exactly one action for exactly one run.
    /// </remarks>
    public bool TryPost(Action action)
    {
        Interlocked.Increment(ref _posts);
        return _runner.Post(action);
    }

    // What the handler throws is a fault, as the core says.
    public void ReportFailure(Exception exception) => _onFailure(exception);

    // If the handler throws, the loop ends the process itself, naming what it threw.
    public void HandleFatalFault(Exception cause)
    {
        _onFault(cause);
        _endProcess(cause);
    }

    // The defaults call no virtual member of the exception, which can be the app's code and could throw, block, or
    // raise another fault inside the failure or fault path, and format no stack trace, whose text reads the UI culture.
    // They write the types of the exception and of its inner exceptions, and the message of an exception of Oahu's
    // own, which Oahu wrote. The fault default leaves the stack out: the process ends at once after it.
    internal static void LogFailure(Exception exception) =>
        Log.Error(LogTag, "An Oahu method failed: " + Describe(exception));

    internal static void LogFault(Exception cause) =>
        Log.Error(LogTag, "An Oahu fault ends the app: " + Describe(cause));

    private const int MaxInnerDepth = 4;
    private const int MaxInnerCount = 16;

    /// <summary>
    /// The most UTF-8 bytes of a description, omission notice included: well under the 4 KB at which Android cuts a log
    /// entry, with room for the tag and the line's prefix.
    /// </summary>
    internal const int DescriptionBudget = 3000;

    // The most bytes of one type name and of one message of Oahu's, so that one long generic name cannot fill the budget.
    internal const int MaxNameBytes = 256;
    private const int MaxMessageBytes = 1024;

    // Room kept for the omission notice, which always fits.
    private const int NoticeBytes = 80;

    private const string Cut = "\u2026";

    /// <summary>
    /// The exception's type, the message of an exception of Oahu's own, and the same for its inner exceptions, within
    /// <see cref="DescriptionBudget"/> bytes. Reads no virtual member of an exception.
    /// </summary>
    /// <remarks>
    /// Inner exceptions are listed breadth first, each labelled with its path, such as <c>inner 3.2</c> for the second
    /// inner exception of the third, so that every inner exception of a level is listed before any of the next. At most
    /// <see cref="MaxInnerCount"/> of each exception's inner exceptions and <see cref="MaxInnerDepth"/> levels are
    /// listed. A last line counts the inner exceptions known but not listed, not counting their own.
    /// </remarks>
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
            if (bytes + size > DescriptionBudget - NoticeBytes)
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
    internal static string Bounded(string text, int maxBytes)
    {
        var encoding = System.Text.Encoding.UTF8;
        if (encoding.GetByteCount(text) <= maxBytes)
            return text;

        var room = maxBytes - encoding.GetByteCount(Cut);
        var length = 0;
        var bytes = 0;
        while (length < text.Length)
        {
            var step = char.IsHighSurrogate(text[length]) && length + 1 < text.Length ? 2 : 1;
            var size = encoding.GetByteCount(text.AsSpan(length, step));
            if (bytes + size > room)
                break;
            bytes += size;
            length += step;
        }

        return string.Concat(text.AsSpan(0, length), Cut);
    }

    private static string TypeName(Exception exception)
    {
        var type = exception.GetType();
        return type.FullName ?? type.Name;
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

    // A backstop for a posted action that throws. The loop's actions catch what the code they run throws and raise it
    // as a fault, so this is reached only through a defect of the core's. It is kept because on .NET Android an
    // exception that leaves a Java callback goes on into the JVM as a Java exception, which the host must not let
    // happen. It does what the loop does with a fault: the fault sink has it, and if the sink throws, the process
    // ends with a fail-fast that names the fault's type and what the sink threw. In an app the sink ends the process,
    // so a fault the loop has already handed over never gets here a second time.
    private void EndAfterThrow(Exception fault)
    {
        try
        {
            HandleFatalFault(fault);
        }
        catch (Exception sinkFailure)
        {
            _failFast(
                "An Oahu fault ended the app: " + TypeName(fault) + ". The fault sink threw " + TypeName(sinkFailure) +
                " as it handled it.");
        }
    }

    /// <summary>The one Java runnable the host posts, once for each queued action.</summary>
    internal sealed class Runner(AndroidMainThreadHost host) : Java.Lang.Object, Java.Lang.IRunnable
    {
        // A ring of the queued actions, oldest at _head. Under _lock.
        private readonly Lock _lock = new();
        private Action?[] _actions = new Action?[16];
        private int _head;
        private int _count;

        /// <summary>Queues the action and posts this runnable for it; takes the action back if the post fails.</summary>
        internal bool Post(Action action)
        {
            lock (_lock)
            {
                if (_count == _actions.Length)
                    Grow();
                _actions[(_head + _count) % _actions.Length] = action;
                _count++;

                var accepted = false;
                try
                {
                    accepted = host._post(this);
                }
                finally
                {
                    // Still the tail: no run can take an action while the lock is held.
                    if (!accepted)
                        _actions[(_head + --_count) % _actions.Length] = null;
                }

                return accepted;
            }
        }

        public void Run()
        {
            try
            {
                Action? action;
                lock (_lock)
                {
                    if (_count == 0)
                        return;
                    action = _actions[_head];
                    _actions[_head] = null;
                    _head = (_head + 1) % _actions.Length;
                    _count--;
                }

                action!();
            }
            catch (Exception fault)
            {
                host.EndAfterThrow(fault);
            }
        }

        private void Grow()
        {
            var larger = new Action?[_actions.Length * 2];
            for (var index = 0; index < _count; index++)
                larger[index] = _actions[(_head + index) % _actions.Length];
            _actions = larger;
            _head = 0;
        }
    }
}
