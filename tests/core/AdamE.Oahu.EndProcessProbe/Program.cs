using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Windows.Input;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;

// Runs a fault to its real end. The default IOahuFaultSink.HandleFatalFault and OahuLoop.EndProcess end the process
// they are called in, so no test can call them in the test run: the core's tests start this app instead, with the name
// of a scenario, and read what it wrote and how it ended. It uses the public API only, as a host and an app do.
//
// A fault scenario should never return. If the fault does not end the process, it says so and exits with 0. It is
// also published with NativeAOT, and the tests run that build too when they are given it.
var scenario = args.Length == 1 ? args[0] : "";
var dispatcher = new Dispatcher();
using var sinkHasFault = new ManualResetEventSlim();
IOahuFaultSink sink = scenario switch
{
    "the default sink" => new DefaultSink(),
    "a sink that reads the fault's text once" => new ReadingSink(),
    "a sink that throws" => new ThrowingSink(),
    "a background thread as the app returns" => new SlowSink(sinkHasFault),
    _ => new ReportingSink(),
};
using var loop = new OahuLoop(dispatcher, sink, new FailureLog());
if (scenario == "a widened forwarding adapter")
{
    var title = new StateSource<string>("draft");
    IOahuState<object> input = new TitleAdapter(title);
    var calls = 0;
    var derived = OahuState.Derive(input, value =>
    {
        calls++;
        return value;
    });

    // Read twice at each version to observe both the derived value and whether the selector ran again.
    Output.Say($"{derived.Current} {derived.Current} {calls}");
    title.Set("published");
    Output.Say($"{derived.Current} {derived.Current} {calls}");
    return 0;
}

if (scenario == "a connected keyed list")
{
    // A keyed-list source over rows held elsewhere takes delegates only, so it runs as it is after trimming.
    var rows = new List<Row> { new("a") };
    var received = new List<string>();
    Action<Row>? added = null;
    var list = KeyedListSource<Row>.FromConnection(
        () => rows,
        connection =>
        {
            added = row => connection.Apply([new ListOp<Row>.Insert(rows.Count - 1, row)]);
            return new Disconnect(() => added = null);
        });
    var connection = list.Subscribe(new BatchObserver(batch => received.Add(string.Join(" ", batch))));
    rows.Add(new Row("b"));
    added!(rows[^1]);
    dispatcher.RunPosted();
    connection.Dispose();
    received.Add(added is null ? "disconnected" : "connected");
    Output.Say(string.Join(", ", received));
    return 0;
}

if (scenario == "an observable collection")
{
    // A keyed list over a collection and its items' change notifications takes delegates only, so it runs as it is
    // after trimming.
    var first = new Tag("a");
    var tags = new ObservableCollection<Tag> { first };
    var received = new List<string>();
    var list = OahuKeyedList.FromCollection(tags, tag => new Row(tag.Name));
    using (list.Subscribe(new BatchObserver(batch => received.Add(string.Join(" ", batch)))))
    {
        tags.Add(new Tag("b"));
        dispatcher.RunPosted();
        first.Name = "c";
        dispatcher.RunPosted();
    }

    Output.Say(string.Join(", ", received));
    return 0;
}

if (scenario == "a collection of row states")
{
    // A keyed list over a collection whose items give their rows as derived states takes delegates only, so it runs as
    // it is after trimming.
    var first = new Card("a");
    var cards = new ObservableCollection<Card> { first };
    var received = new List<string>();
    var list = OahuKeyedList.FromCollection(cards, card => card.Row);
    using (list.Subscribe(new BatchObserver(batch => received.Add(string.Join(" ", batch)))))
    {
        cards.Add(new Card("b"));
        dispatcher.RunPosted();
        first.Name.Set("c");
        received.Add(string.Join(" ", list.Items));
        dispatcher.RunPosted();
    }

    // Disconnected, a change reaches no batch, and a read maps the states afresh.
    first.Name.Set("d");
    dispatcher.RunPosted();
    received.Add(string.Join(" ", list.Items));
    Output.Say(string.Join(", ", received));
    return 0;
}

if (scenario == "a collection property")
{
    // A keyed list over a collection property that is replaced whole takes delegates only, so it runs as it is after
    // trimming.
    var shelf = new Shelf { Tags = new ObservableCollection<Tag> { new("a") } };
    var received = new List<string>();
    var list = OahuKeyedList.FromCollection(shelf, nameof(Shelf.Tags), () => shelf.Tags, tag => new Row(tag.Name));
    using (list.Subscribe(new BatchObserver(batch => received.Add(string.Join(" ", batch)))))
    {
        shelf.Tags = new List<Tag> { new("a"), new("b") };
        dispatcher.RunPosted();
    }

    Output.Say(string.Join(", ", received));
    return 0;
}

if (scenario == "a property and a command")
{
    // The adapters over INotifyPropertyChanged and ICommand take delegates only, so they run as they are after trimming.
    var owner = new Counter();
    var command = new Toggle();
    var received = new List<string>();
    using var count = OahuState.FromProperty(owner, nameof(Counter.Count), () => owner.Count)
        .Subscribe(new Observer(value => received.Add("count " + value)));
    using var can = OahuState.Derive(OahuState.FromCanExecute(command), value => value ? 1 : 0)
        .Subscribe(new Observer(value => received.Add("can " + value)));
    owner.Count = 3;
    command.Enable();
    dispatcher.RunPosted();
    Output.Say(string.Join(", ", received));
    return 0;
}

if (scenario == "an editable property")
{
    // An editable over a property takes delegates only, so it runs as it is after trimming. Its setter clamps.
    var owner = new Counter();
    var editable = OahuEditable.FromProperty(owner, nameof(Counter.Count), () => owner.Count, value => owner.Count = Math.Min(value, 5));
    var received = new List<string>();
    using var count = editable.Subscribe(new Observer(value => received.Add("count " + value)));
    editable.Edit(3);
    dispatcher.RunPosted();
    editable.Edit(9);
    dispatcher.RunPosted();
    Output.Say(string.Join(", ", received));
    return 0;
}

var textLock = new object();
var source = new StateSource<int>(0);
using var subscription = source.Subscribe(new Observer(value =>
{
    if (value == 1)
        throw new InvalidOperationException("The observer broke.");
    if (value == 7)
        throw new FaultNeedingLock(textLock);
    if (value == 9)
    {
        // Its text raises another fault: an observer of another source that throws.
        throw new FaultWithText(() => new StateSource<int>(0).Subscribe(
            new Observer(_ => throw new InvalidOperationException("Raised as the text was read."))));
    }

    if (value == 10)
        throw new FaultReadOnce();
}));

// The app's crash handler. A fault runs no handlers, so it never says anything.
AppDomain.CurrentDomain.UnhandledException += (_, e) => Output.Say("HANDLER " + e.ExceptionObject.GetType().Name);

switch (scenario)
{
    case "a turn":
    case "the default sink":
    case "a sink that throws":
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
    case "a background thread as the app returns":
        // The app's main thread returns while the sink still has the fault. Nothing else keeps the process running.
        new Thread(() => source.Set(2))
        {
            IsBackground = true,
        }.Start();
        sinkHasFault.Wait();
        break;
    case "a fault whose text raises another":
        source.Set(9);
        dispatcher.RunPosted();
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
    case "a sink that reads the fault's text once":
        source.Set(10);
        dispatcher.RunPosted();
        break;
    case "a culture that blocks":
        // Every culture of the app's blocks once the turn is running, as one whose data comes from code that has hung.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new BlockingCulture();
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new BlockingCulture();
        Output.Say("CULTURE SET");
        source.Set(1);
        BlockingCulture.Blocks = true;
        dispatcher.RunPosted();
        break;
    case "a rule broken on a thread whose culture blocks":
        // The thread's cultures block from the moment it breaks the rule: Oahu must hand the sink the fault without
        // asking them anything, as when it records where the rule was broken.
        OnThreads(1, _ =>
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new BlockingCulture();
            Output.Say("WORKER ENTERED");
            BlockingCulture.Blocks = true;
            source.Set(2);
        });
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

            next();
        }
    }
}

internal sealed class TitleAdapter(IOahuState<string> title) : IOahuStateAdapter<string>
{
    public IOahuState<string> BackingState => title;

    public string Current => title.Current;

    public IDisposable Subscribe(IObserver<string> observer) => title.Subscribe(observer);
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

// Failures do not come up here: no method is called.
internal sealed class FailureLog : IOahuFailureSink
{
    public void ReportFailure(OahuFailure failure) => Output.Say("FAILED " + failure.Exception.GetType().Name);
}

// A host's sink that records the fault first, then ends the process the default way. It reads nothing of the fault but
// its type.
internal sealed class ReportingSink : IOahuFaultSink
{
    public void HandleFatalFault(Exception cause)
    {
        Output.Say("REPORTED " + cause.GetType().Name);
        OahuLoop.EndProcess(cause);
    }
}

// A host's sink that is still writing its log when the app's main thread returns, and ends the process after that.
internal sealed class SlowSink(ManualResetEventSlim hasFault) : IOahuFaultSink
{
    public void HandleFatalFault(Exception cause)
    {
        Output.Say("REPORTED " + cause.GetType().Name);
        hasFault.Set();

        // Long enough for the main thread to return, and for the runtime to end the process if nothing held it.
        Thread.Sleep(TimeSpan.FromSeconds(1));
        OahuLoop.EndProcess(cause);
    }
}

// A sink that implements nothing: the interface's own HandleFatalFault ends the process.
internal sealed class DefaultSink : IOahuFaultSink;

// A host's sink that writes the fault's message to its log first, then ends the process the default way.
internal sealed class ReadingSink : IOahuFaultSink
{
    public void HandleFatalFault(Exception cause)
    {
        Output.Say("REPORTED " + cause.GetType().Name + ": " + cause.Message);
        OahuLoop.EndProcess(cause);
    }
}

// A sink that breaks its rule: it throws.
internal sealed class ThrowingSink : IOahuFaultSink
{
    public void HandleFatalFault(Exception cause)
    {
        Output.Say("REPORTED " + cause.GetType().Name);
        throw new InvalidOperationException("The crash reporter is gone.");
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

// A fault whose message can be read once: every later read blocks.
internal sealed class FaultReadOnce : Exception
{
    private int _reads;

    public override string Message
    {
        get
        {
            if (Interlocked.Increment(ref _reads) > 1)
                Thread.Sleep(Timeout.Infinite);
            return "Read once.";
        }
    }

    public override string ToString() => Message;
}

// A culture whose formats, calendar and name block while Blocks is set.
internal sealed class BlockingCulture() : CultureInfo("")
{
    public static volatile bool Blocks;

    public override NumberFormatInfo NumberFormat
    {
        get => Block(base.NumberFormat);
        set => base.NumberFormat = value;
    }

    public override DateTimeFormatInfo DateTimeFormat
    {
        get => Block(base.DateTimeFormat);
        set => base.DateTimeFormat = value;
    }

    public override TextInfo TextInfo => Block(base.TextInfo);

    public override CompareInfo CompareInfo => Block(base.CompareInfo);

    public override Calendar Calendar => Block(base.Calendar);

    public override string Name => Block(base.Name);

    public override string DisplayName => Block(base.DisplayName);

    public override string EnglishName => Block(base.EnglishName);

    public override string NativeName => Block(base.NativeName);

    private static T Block<T>(T value)
    {
        if (Blocks)
            Thread.Sleep(Timeout.Infinite);
        return value;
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

// A row of a keyed list.
internal sealed record Row(string Key) : IOahuKeyed
{
    public override string ToString() => Key;
}

internal sealed class Disconnect(Action action) : IDisposable
{
    public void Dispose() => action();
}

internal sealed class BatchObserver(Action<IReadOnlyList<ListOp<Row>>> onNext) : IObserver<IReadOnlyList<ListOp<Row>>>
{
    public void OnNext(IReadOnlyList<ListOp<Row>> value) => onNext(value);

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}

// An item view model whose name tells of its changes.
internal sealed class Tag(string name) : INotifyPropertyChanged
{
    private string _name = name;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }
}

// An item view model that holds its name in a state source, and gives its row as a state derived from it.
internal sealed class Card
{
    public Card(string name)
    {
        Name = new StateSource<string>(name);
        Row = OahuState.Derive(Name, value => new Row(value));
    }

    public StateSource<string> Name { get; }

    public IOahuState<Row> Row { get; }
}

// A view model that replaces its collection whole.
internal sealed class Shelf : INotifyPropertyChanged
{
    private IReadOnlyList<Tag>? _tags;

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<Tag>? Tags
    {
        get => _tags;
        set
        {
            _tags = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tags)));
        }
    }
}

// A property with a change notification, as an app's view model has one.
internal sealed class Counter : INotifyPropertyChanged
{
    private int _count;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count
    {
        get => _count;
        set
        {
            _count = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }
    }
}

// A command that can execute once it is enabled.
internal sealed class Toggle : ICommand
{
    private bool _enabled;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _enabled;

    public void Execute(object? parameter)
    {
    }

    public void Enable()
    {
        _enabled = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
