using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;
using CoreFoundation;

namespace AdamE.Oahu.iOS;

/// <summary>
/// The dispatcher, failure sink and fault sink of the main thread's loop. Created on the main thread, by
/// <see cref="OahuScreens"/>, and kept for the life of the process.
/// </summary>
internal sealed unsafe partial class IosMainThreadHost : IOahuDispatcher, IOahuFaultSink, IOahuFailureSink
{
    internal const string LogSubsystem = "com.adamessenmacher.oahu";
    internal const string LogCategory = "host";

    private static readonly CoreFoundation.OSLog s_log = new(LogSubsystem, LogCategory);

    // The main thread, by its managed ID, so that IsOnThread makes no native call and is safe on any thread.
    private readonly int _threadId;
    private readonly ActionRing _ring;

    // The main dispatch queue, and this host as the context of each callback. The handle is never freed: a host
    // lives as long as the process, and only a test creates more than one.
    private readonly IntPtr _mainQueue;
    private readonly IntPtr _context;

    private readonly Action<Exception> _onFailure;
    private readonly Action<Exception> _onFault;
    private readonly Action<Exception> _endProcess;
    private readonly Action<string> _failFast;

    // How many actions TryPost has taken. For tests.
    private int _posts;

    internal IosMainThreadHost(OahuHostOptions? options)
        : this(options, OahuLoop.EndProcess, Environment.FailFast)
    {
    }

    /// <summary>
    /// Creates the host on the main thread, with the call that ends the process after a fault, and the fail-fast that
    /// ends it when a fault handler throws.
    /// </summary>
    /// <remarks>Only a test passes calls that return.</remarks>
    internal IosMainThreadHost(OahuHostOptions? options, Action<Exception> endProcess, Action<string> failFast)
    {
        _threadId = Environment.CurrentManagedThreadId;
        _mainQueue = DispatchQueue.MainQueue.Handle;
        _context = GCHandle.ToIntPtr(GCHandle.Alloc(this));
        _ring = new ActionRing(PostCallback);
        _onFailure = options?.OnFailure ?? LogFailure;
        _onFault = options?.OnFault ?? LogFault;
        _endProcess = endProcess;
        _failFast = failFast;
    }

    /// <summary>How many actions <see cref="TryPost"/> has taken. Any thread. For tests.</summary>
    internal int Posts => Volatile.Read(ref _posts);

    public bool IsOnThread => Environment.CurrentManagedThreadId == _threadId;

    /// <remarks>
    /// The action waits in the host's <see cref="ActionRing"/>, and one <c>dispatch_async_f</c> to the main queue is
    /// made for each action, with this host as its context and a static callback: each callback takes the oldest
    /// action. So a post allocates no block and no managed object, and the actions run in the order they were queued.
    /// The main queue never runs a callback inside the call that queues it.
    /// </remarks>
    public bool TryPost(Action action)
    {
        Interlocked.Increment(ref _posts);
        return _ring.Post(action);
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
    internal static void LogFailure(Exception exception) =>
        s_log.Log(OSLogLevel.Error, "An Oahu method failed: " + Describe(exception));

    internal static void LogFault(Exception cause) =>
        s_log.Log(OSLogLevel.Error, "An Oahu fault ends the app: " + Describe(cause));

    /// <summary>The most characters of a description.</summary>
    internal const int MaxDescription = 256;

    /// <summary>The exception's type, cut to <see cref="MaxDescription"/> characters. Reads no virtual member.</summary>
    // Replaced by the shared description when src/hosts lands.
    internal static string Describe(Exception exception)
    {
        var type = exception.GetType();
        var name = type.FullName ?? type.Name;
        if (name.Length <= MaxDescription)
            return name;
        var length = MaxDescription - 1;
        if (char.IsHighSurrogate(name[length - 1]))
            length--;
        return string.Concat(name.AsSpan(0, length), "…");
    }

    private bool PostCallback()
    {
        dispatch_async_f(_mainQueue, _context, &Run);
        return true;
    }

    // One callback for each queued action. It never runs inside dispatch_async_f.
    [UnmanagedCallersOnly]
    private static void Run(IntPtr context)
    {
        try
        {
            var host = (IosMainThreadHost)GCHandle.FromIntPtr(context).Target!;
            try
            {
                host._ring.Take()?.Invoke();
            }
            catch (Exception fault)
            {
                host.EndAfterThrow(fault);
            }
        }
        catch (Exception unexpected)
        {
            // An exception must not leave a native callback. Reached only if a test's fail-fast throws.
            Environment.FailFast("An Oahu main-thread callback threw " + Describe(unexpected) + ".");
        }
    }

    // A backstop for a posted action that throws. The loop's actions catch what the code they run throws and raise it
    // as a fault, so this is reached only through a defect of the core's. It is kept because an exception that leaves
    // a native callback ends the process without the fault sink seeing it. It does what the loop does with a fault:
    // the fault sink has it, and if the sink throws, the process ends with a fail-fast that names the fault's type
    // and what the sink threw. In an app the sink ends the process, so a fault the loop has already handed over never
    // gets here a second time.
    private void EndAfterThrow(Exception fault)
    {
        try
        {
            HandleFatalFault(fault);
        }
        catch (Exception sinkFailure)
        {
            _failFast(
                "An Oahu fault ended the app: " + Describe(fault) + ". The fault sink threw " + Describe(sinkFailure) +
                " as it handled it.");
        }
    }

    [LibraryImport("/usr/lib/libSystem.dylib")]
    private static partial void dispatch_async_f(IntPtr queue, IntPtr context, delegate* unmanaged<IntPtr, void> work);
}
