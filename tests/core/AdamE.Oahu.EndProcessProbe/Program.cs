using System.Runtime.ExceptionServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;

// Runs a fault to its real end. The default IOahuFaultSink.EndApp and OahuLoop.EndProcess end the process they are
// called in, so no test can call them in the test run: the core's tests start this app instead, with the name of a
// scenario, and read what it wrote and how it ended. It uses the public API only, as a host and an app do.
//
// It should never return. If the fault does not end the process, it says so and exits with 0.
var scenario = args.Length == 1 ? args[0] : "";
var loopsThread = Environment.CurrentManagedThreadId;
var dispatcher = new Dispatcher();
IOahuFaultSink sink = scenario == "a sink of its own" ? new FlushingSink() : new ReportOnlySink();
using var loop = new OahuLoop(dispatcher, sink, new FailureLog());
var source = new StateSource<int>(0);
using var subscription = source.Subscribe(new Observer(value =>
{
    if (value == 1)
        throw new InvalidOperationException("The observer broke.");
}));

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
            // Long enough for the other thread's fault to arrive while this one is being recorded.
            Thread.Sleep(500);
            break;
    }
};

switch (scenario)
{
    case "a turn":
    case "a handler that throws":
    case "a handler that faults":
    case "a sink of its own":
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

    public bool TryPost(Action action)
    {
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

// Only the report: the interface's own EndApp ends the process.
internal sealed class ReportOnlySink : IOahuFaultSink
{
    public void ReportFault(Exception exception) => Output.Say("REPORTED " + exception.GetType().Name);
}

// Failures do not come up here: no method is called.
internal sealed class FailureLog : IOahuFailureSink
{
    public void ReportFailure(Exception exception) => Output.Say("FAILED " + exception.GetType().Name);
}

// A host's sink that does something of its own first, then ends the process the same way.
internal sealed class FlushingSink : IOahuFaultSink
{
    public void ReportFault(Exception exception) => Output.Say("REPORTED " + exception.GetType().Name);

    public void EndApp(OahuFaultException end)
    {
        Output.Say("FLUSHED");
        OahuLoop.EndProcess(end);
    }
}
