using AdamE.Oahu;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

// Runs a fault to its real end in a Terminal.Gui app. A fault ends the process it happens in, so no test can raise
// one in the test run: the conformance tests start this app instead, with the name of a scenario, and read what it
// wrote and how it ended. It uses the host's public API only, as an app does.
//
// The app runs without a terminal: the ansi driver draws to memory when DisableRealDriverIO is set. With a second
// argument, "terminal", it uses the terminal it was started in: tests/terminal/drive.py starts it so in a
// pseudo-terminal and reads what a fault leaves of the terminal.
//
// A fault scenario should never return. If the fault does not end the process, the app says so and exits with 0.
var scenario = args.Length >= 1 ? args[0] : "";
if (args.Length < 2 || args[1] != "terminal")
    Environment.SetEnvironmentVariable("DisableRealDriverIO", "1");

var options = scenario switch
{
    "a fault handler" => new OahuHostOptions { OnFault = cause => Console.Out.WriteLine("REPORTED " + cause.GetType().Name) },

    // A handler that takes its time, as one that writes a crash report does, while the app was drawing.
    "a slow fault handler" => new OahuHostOptions
    {
        OnFault = cause =>
        {
            Console.Out.WriteLine("REPORTING " + cause.GetType().Name);
            Thread.Sleep(700);
            Console.Out.WriteLine("REPORTED");
        },
    },
    _ => null,
};

using (var app = Application.Create())
{
    app.Init("ansi");
    OahuScreens.Run(app, () => new Probe(app, scenario), options);
}

Console.Out.WriteLine("RETURNED");
return 0;

internal sealed record Row(string Key) : IOahuKeyed;

internal sealed class Probe : Window
{
    private readonly StateSource<int> _count = new(0);
    private readonly Scripted _rows = new();
    private readonly IDisposable _observation;
    private readonly OahuListSource<Row> _source;

    internal Probe(IApplication app, string scenario)
    {
        Title = "Fault probe";
        var list = new ListView { Y = 1, Width = Dim.Fill(), Height = Dim.Fill() };
        var ticks = new Label { Width = Dim.Fill(), Text = "Tick 0" };
        Add(ticks, list);
        _source = OahuListSource<Row>.Bind(list, _rows, row => row.Key);
        _observation = _count.Subscribe(new Observer(value =>
        {
            if (value == 1 && scenario is "an observer throws" or "a fault handler")
                throw new ProbeException();
            if (value == 2)
                _rows.Send([new ListOp<Row>.Insert(0, new Row("A")), new ListOp<Row>.Insert(1, new Row("A"))]);
        }));

        // An app that draws in every iteration of the main loop, as one with a clock or a progress bar does. A
        // worker faults when it has drawn ten times, and it would go on drawing while the handler takes its time.
        if (scenario == "a slow fault handler")
        {
            var tick = 0;
            app.AddTimeout(TimeSpan.FromMilliseconds(20), () =>
            {
                ticks.Text = $"Tick {++tick}";
                if (tick == 10)
                    new Thread(() => _count.Set(3)).Start();
                return true;
            });
        }

        // The app is running and has drawn before the scenario starts.
        app.AddTimeout(TimeSpan.FromMilliseconds(100), () =>
        {
            switch (scenario)
            {
                case "an observer throws" or "a fault handler":
                    _count.Set(1);
                    break;
                case "a batch that is not valid":
                    _count.Set(2);
                    break;
                case "a continuation throws":
                    SynchronizationContext.Current!.Post(_ => throw new ProbeException(), null);
                    break;
                case "a worker thread":
                    new Thread(() => _count.Set(3)).Start();
                    break;
                case "a slow fault handler":
                    break;
                default:
                    app.RequestStop();
                    break;
            }

            return false;
        });

        // A fault that did not end the process: stop, so that the app can say it returned.
        app.AddTimeout(TimeSpan.FromSeconds(5), () =>
        {
            app.RequestStop();
            return false;
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _source.Dispose();
            _observation.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class ProbeException : Exception;

internal sealed class Observer(Action<int> receive) : IObserver<int>
{
    public void OnNext(int value) => receive(value);
    public void OnCompleted() { }
    public void OnError(Exception error) => throw error;
}

// A keyed list that sends the batch it is given, valid or not.
internal sealed class Scripted : IOahuKeyedList<Row>
{
    private IObserver<IReadOnlyList<ListOp<Row>>>? _observer;

    public IReadOnlyList<Row> Items => [];

    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Row>>> observer)
    {
        _observer = observer;
        observer.OnNext([new ListOp<Row>.Clear()]);
        return new Unsubscribe(() => _observer = null);
    }

    internal void Send(IReadOnlyList<ListOp<Row>> batch) => _observer?.OnNext(batch);

    private sealed class Unsubscribe(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
