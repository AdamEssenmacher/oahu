using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

internal sealed unsafe class GlibDispatcher(OahuHostOptions? options)
    : SynchronizationContext, IOahuDispatcher, IOahuFailureSink, IOahuFaultSink
{
    [ThreadStatic] private static GlibDispatcher? t_active;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Queue<Action> _pending = new();
    private uint _source;
    private bool _stopped;
    private int? _exitCode;
    private OahuLoop? _loop;

    internal static GlibDispatcher Active => t_active is { _stopped: false } self
        ? self : throw new InvalidOperationException("Use the GTK thread inside OahuScreens.Run.");
    internal HashSet<GtkScreen> Screens { get; } = [];
    internal IReadOnlyList<OahuOpenScreen> OpenScreens => _loop!.OpenScreens;

    public bool IsOnThread => Environment.CurrentManagedThreadId == _thread;

    public override SynchronizationContext CreateCopy() => this;

    public override void Post(SendOrPostCallback callback, object? state) => TryPost(() => callback(state));

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (!IsOnThread)
            throw new NotSupportedException("Use Post to dispatch work to the GTK thread.");
        callback(state);
    }

    public bool TryPost(Action action)
    {
        lock (_pending)
        {
            if (_stopped)
                return false;

            // g_main_context_invoke can run inline. Use one idle source at normal priority
            // and a FIFO shared by all producers, including the UI thread.
            if (_source == 0)
            {
                _source = GLib.AddIdle(0, &Dispatch, 0, 0);
                if (_source == 0)
                    return false;
            }
            _pending.Enqueue(action);
            return true;
        }
    }

    [UnmanagedCallersOnly]
    private static int Dispatch(nint data)
    {
        // Run owns the default context for the entire lifetime of the source.
        var self = t_active!;
        Action action;
        lock (self._pending)
            action = self._pending.Dequeue();
        self.Execute(action);

        // A post made during this callback must wait for another GLib iteration.
        lock (self._pending)
        {
            if (self._pending.Count != 0)
                return 1;
            self._source = 0;
            return 0;
        }
    }

    private void Execute(Action action)
    {
        try { action(); }
        catch (Exception error) { HandleFatalFault(error); }
    }

    internal static void Exit(int code)
    {
        var self = t_active ?? throw new InvalidOperationException("Call Exit on the GTK thread inside OahuScreens.Run.");
        // A callback accepted before shutdown can request exit while Stop drains it.
        if (self._stopped)
            return;
        if (!self.TryPost(() => self._exitCode ??= code))
            throw new InvalidOperationException("GLib could not queue the exit request.");
    }

    internal int Run(Action start)
    {
        var previous = Current;
        var context = GLib.DefaultContext();
        if (GLib.Acquire(context) == 0)
            throw new InvalidOperationException("Another thread owns the default GLib context.");
        try
        {
            t_active = this;
            SetSynchronizationContext(this);
            using var loop = new OahuLoop(this, this, this) { OnTrace = options?.OnTrace };
            _loop = loop;
            start();
            while (_exitCode is null)
                GLib.Iterate(context, mayBlock: 1);
            return _exitCode.Value;
        }
        finally
        {
            try { Stop(); }
            finally
            {
                SetSynchronizationContext(previous);
                t_active = null;
                GLib.Release(context);
            }
        }
    }

    private void Stop()
    {
        lock (_pending)
        {
            _stopped = true;
            if (_source != 0)
            {
                GLib.RemoveSource(_source);
                _source = 0;
            }
        }

        // The loop has ended. Complete any deferred screen closes before draining posts.
        foreach (var screen in Screens.ToArray())
            screen.Dispose();
        _loop = null;

        // Once closed to producers, keep the promise to run every accepted callback
        // exactly once, including work racing the exit request or a startup exception.
        while (_pending.TryDequeue(out var action))
            Execute(action);
    }

    public void ReportFailure(OahuFailure failure)
    {
        if (options?.OnFailure is { } handler)
            handler(failure);
        else
            Console.Error.WriteLine(OahuExceptionDescription.DescribeFailure(failure));
    }

    public void HandleFatalFault(Exception cause)
    {
        try
        {
            if (options?.OnFault is { } handler)
                handler(cause);
            else
                Console.Error.WriteLine("An Oahu fault ends the app: " + OahuExceptionDescription.Describe(cause));
        }
        finally
        {
            OahuLoop.EndProcess(cause);
        }
    }
}
