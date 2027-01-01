using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// Post exactly one queued Qt invocation per action. A turn posted by an action must wait for
// another pass of the event loop. The lock also excludes posts while the receiver is destroyed.
internal sealed unsafe partial class QtDispatcher(OahuHostOptions? options)
    : SynchronizationContext, IOahuDispatcher, IOahuFailureSink, IOahuFaultSink
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Queue<Action> _pending = new();
    private bool _stopped;

    public bool IsOnThread => Environment.CurrentManagedThreadId == _thread;

    public override SynchronizationContext CreateCopy() => this;

    public override void Post(SendOrPostCallback callback, object? state) => TryPost(() => callback(state));

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (!IsOnThread)
            throw new NotSupportedException("Use Post to dispatch work to the Qt thread.");
        callback(state);
    }

    public bool TryPost(Action action)
    {
        lock (_pending)
        {
            if (_stopped || Wake() == 0)
                return false;
            _pending.Enqueue(action);
            return true;
        }
    }

    internal void Stop()
    {
        lock (_pending)
        {
            _stopped = true;
            _pending.Clear();
        }
    }

    [UnmanagedCallersOnly]
    private static void Dispatch(nint context)
    {
        var self = (QtDispatcher)GCHandle.FromIntPtr(context).Target!;
        try
        {
            Action action;
            lock (self._pending)
            {
                if (self._stopped)
                    return;
                action = self._pending.Dequeue();
            }
            action();
        }
        catch (Exception error)
        {
            self.HandleFatalFault(error);
        }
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

    internal int Run(Action<OahuLoop> start, Action close)
    {
        var previous = Current;
        var handle = GCHandle.Alloc(this);
        try
        {
            var args = Environment.GetCommandLineArgs();
            if (Initialize(args.Length, args, &Dispatch, GCHandle.ToIntPtr(handle)) == 0)
                throw new InvalidOperationException("Qt could not start. Run one Qt application on the process main thread.");
            try
            {
                SetSynchronizationContext(this);
                var loop = new OahuLoop(this, this, this) { OnTrace = options?.OnTrace };
                try
                {
                    start(loop);
                    return Exec();
                }
                finally
                {
                    Stop();
                    // Finish deferred closes even when the last window ended the event loop.
                    loop.Dispose();
                    close();
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
                Shutdown();
            }
        }
        finally
        {
            handle.Free();
        }
    }

    internal const string Library = "oahu-qt";

    [LibraryImport(Library, EntryPoint = "oahu_qt_initialize", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Initialize(int count, string[] args, delegate* unmanaged<nint, void> dispatch, nint context);

    [LibraryImport(Library, EntryPoint = "oahu_qt_post")]
    private static partial int Wake();

    [LibraryImport(Library, EntryPoint = "oahu_qt_exec")]
    private static partial int Exec();

    [LibraryImport(Library, EntryPoint = "oahu_qt_exit")]
    internal static partial void Exit(int code);

    [LibraryImport(Library, EntryPoint = "oahu_qt_shutdown")]
    private static partial void Shutdown();
}
