using System.Runtime.ExceptionServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;

// Runs a fault to its real end. The default IOahuFaultSink.HandleFatalFault and OahuLoop.EndProcess end the process
// they are called in, so no test can call them in the test run: the core's tests start this app instead, with the name
// of a scenario, and read what it wrote and how it ended. It uses the public API only, as a host and an app do.
//
// It should never return. If the fault does not end the process, it says so and exits with 0.
var scenario = args.Length == 1 ? args[0] : "";
var loopsThread = Environment.CurrentManagedThreadId;
var dispatcher = new Dispatcher();
var reports = new ReportCount();
IOahuFaultSink sink = scenario == "the default sink" ? new DefaultSink() : new ReportingSink(reports);
using var loop = new OahuLoop(dispatcher, sink, new FailureLog());
var logLock = new object();
var textLock = new object();
var source = new StateSource<int>(0);
using var subscription = source.Subscribe(new Observer(value =>
{
    if (value == 1)
        throw new InvalidOperationException("The observer broke.");
    if (value == 7)
        throw new FaultNeedingLock(textLock);
    if (value == 8)
        throw new FaultNeedingLock(logLock);
    if (value == 9)
    {
        // Its text raises another fault: an observer of another source that throws.
        throw new FaultWithText(() => new StateSource<int>(0).Subscribe(
            new Observer(_ => throw new InvalidOperationException("Raised as the text was read."))));
    }
}));
var handlerStarted = new ManualResetEventSlim();
var mainReturning = new ManualResetEventSlim();

var handlerRuns = 0;
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    var run = Interlocked.Increment(ref handlerRuns);
    var thread = Environment.CurrentManagedThreadId == loopsThread ? "the loop's thread" : "another thread";
    var end = e.ExceptionObject as OahuFaultException;
    Output.Say(
        $"HANDLER {run}|{e.ExceptionObject.GetType().Name}|{end?.InnerException?.GetType().Name}|{thread}|" +
        $"in a turn: {Environment.CurrentManagedThreadId == loopsThread && dispatcher.IsRunning}");
    switch (scenario)
    {
        case "a handler that throws":
            throw new InvalidOperationException("The handler broke.");
        case "a handler that faults":
            // The handler is the app's code, and breaks a rule of the seam itself: its observer throws.
            new StateSource<int>(0).Subscribe(new Observer(_ => throw new InvalidOperationException("The handler's own.")));
            Output.Say("THE HANDLER WENT ON");
            break;
        case "two threads at once":
            // Until the other thread's fault has arrived, while this one is being recorded.
            if (!reports.Second.Wait(TimeSpan.FromSeconds(30)))
                Output.Say("THE OTHER THREAD NEVER REPORTED");
            break;
        case "a background fault as the app exits":
            Output.Say($"HANDLER FOREGROUND: {!Thread.CurrentThread.IsBackground}");
            handlerStarted.Set();
            mainReturning.Wait();
            Output.Say("HANDLER DONE");
            break;
        case "a handler that needs a lock held by the faulting thread":
        case "a handler and the fault's text that need a lock held by the faulting thread":
            var logger = new Thread(() =>
            {
                Output.Say("LOGGER WAITING FOR LOCK");
                lock (logLock)
                    Output.Say("LOGGER FLUSHED");
            });
            logger.Start();
            logger.Join();
            Output.Say("THE HANDLER WENT ON");
            break;
        case "a handler that waits for a thread that faults":
            // A crash reporter that hands work to a thread and waits for it, and that thread faults too.
            var worker = new Thread(() => source.Set(3));
            worker.Start();
            worker.Join();
            Output.Say("THE HANDLER WENT ON");
            break;
    }
};

switch (scenario)
{
    case "a turn":
    case "a handler that throws":
    case "a handler that faults":
    case "the default sink":
        source.Set(1);
        dispatcher.RunPosted();
        break;
    case "an app that marks exceptions handled":
        ExceptionHandling.SetUnhandledExceptionHandler(static _ => true);
        source.Set(1);
        dispatcher.RunPosted();
        break;
    case "another thread":
        OnThreads(1, _ => source.Set(2));
        break;
    case "two threads at once":
        OnThreads(2, number => source.Set(2 + number));
        break;
    case "a background fault as the app exits":
        // The UI thread has stopped taking work, as while the app shuts down, and a background thread faults.
        dispatcher.Refuses = true;
        source.Set(5);
        new Thread(() => source.Set(6)) { IsBackground = true }.Start();
        handlerStarted.Wait();
        Output.Say("MAIN RETURNING");
        mainReturning.Set();
        return 0;
    case "a handler that needs a lock held by the faulting thread":
        OnThreads(1, _ =>
        {
            lock (logLock)
                source.Set(2);
        });
        break;
    case "a handler that waits for a thread that faults":
        source.Set(1);
        dispatcher.RunPosted();
        break;
    case "a fault whose text raises another":
        source.Set(9);
        dispatcher.RunPosted();
        break;
    case "a handler and the fault's text that need a lock held by the faulting thread":
        // The app holds its lock while it runs the turn whose observer faults.
        lock (logLock)
        {
            source.Set(8);
            dispatcher.RunPosted();
        }

        break;
    case "a fault whose text blocks":
        // A thread of the app's holds the lock the fault's text needs, and keeps it.
        using (var taken = new ManualResetEventSlim())
        {
            new Thread(() =>
            {
                lock (textLock)
                {
                    taken.Set();
                    Thread.Sleep(Timeout.Infinite);
                }
            })
            {
                IsBackground = true,
            }.Start();
            taken.Wait();
        }

        Output.Say("TEXT LOCK TAKEN");
        source.Set(7);
        dispatcher.RunPosted();
        break;
    default:
        Output.Say("UNKNOWN SCENARIO");
        break;
}

Output.Say("RETURNED");
return 0;

// Each thread sets the source off its loop's thread, which is a fault, at the same moment.
static void OnThreads(int count, Action<int> act)
{
    using var go = new ManualResetEventSlim();
    var threads = Enumerable.Range(0, count).Select(number => new Thread(() =>
    {
        go.Wait();
        try
        {
            act(number);
        }
        catch (OahuFaultException)
        {
            // Thrown to the caller as well, where the fault did not end the process.
        }

        Output.Say("A THREAD WENT ON");
    })).ToArray();
    foreach (var thread in threads)
        thread.Start();
    go.Set();
    foreach (var thread in threads)
        thread.Join();
}

internal static class Output
{
    public static void Say(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();
    }
}

// The run loop of the thread that creates it: it queues what is posted, and runs it when asked.
internal sealed class Dispatcher : IOahuDispatcher
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Queue<Action> _posted = new();

    public bool IsOnThread => Environment.CurrentManagedThreadId == _thread;

    /// <summary>Whether a posted action is running now.</summary>
    public bool IsRunning { get; private set; }

    /// <summary>When set, it refuses work, as a UI thread does while the app shuts down.</summary>
    public bool Refuses { get; set; }

    public bool TryPost(Action action)
    {
        if (Refuses)
            return false;

        lock (_posted)
            _posted.Enqueue(action);
        return true;
    }

    public void RunPosted()
    {
        while (true)
        {
            Action next;
            lock (_posted)
            {
                if (!_posted.TryDequeue(out next!))
                    return;
            }

            IsRunning = true;
            next();
            IsRunning = false;
        }
    }
}

internal sealed class Observer(Action<int> onNext) : IObserver<int>
{
    public void OnNext(int value) => onNext(value);

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}

// A host's sink that records the fault first, then ends the process the default way. It reads nothing of the fault but
// its type.
// Failures do not come up here: no method is called.
internal sealed class FailureLog : IOahuFailureSink
{
    public void ReportFailure(Exception exception) => Output.Say("FAILED " + exception.GetType().Name);
}

internal sealed class ReportingSink(ReportCount reports) : IOahuFaultSink
{
    public void HandleFatalFault(Exception cause)
    {
        Output.Say("REPORTED " + cause.GetType().Name);
        reports.Add();
        OahuLoop.EndProcess(cause);
    }
}

// A sink that implements nothing: the interface's own HandleFatalFault ends the process.
internal sealed class DefaultSink : IOahuFaultSink;

internal sealed class ReportCount
{
    private int _count;

    // Set once a second fault has been reported.
    public ManualResetEventSlim Second { get; } = new();

    public void Add()
    {
        if (Interlocked.Increment(ref _count) == 2)
            Second.Set();
    }
}

// A fault whose own text runs the app's code, once.
internal sealed class FaultWithText(Action reading) : Exception
{
    private int _reads;

    public override string Message => Read("Read.");

    public override string ToString() => Read("Its text.");

    private string Read(string text)
    {
        if (Interlocked.Increment(ref _reads) == 1)
            reading();
        return text;
    }
}

// A fault whose own text needs a lock of the app's.
internal sealed class FaultNeedingLock(object gate) : Exception
{
    public override string Message
    {
        get
        {
            lock (gate)
                return "Locked.";
        }
    }

    public override string ToString()
    {
        lock (gate)
            return "Locked.";
    }
}
