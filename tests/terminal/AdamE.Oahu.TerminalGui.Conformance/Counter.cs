using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace AdamE.Oahu.TerminalGui.Conformance;

[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }
    IOahuState<bool> IsLoading { get; }

    void Increment();
    Task Load();
}

public sealed class Counter(Func<int, Task<int>> load) : ICounterViewModel
{
    private readonly StateSource<int> _count = new(0);
    private readonly StateSource<bool> _isLoading = new(false);

    public IOahuState<int> Count => _count;
    public IOahuState<bool> IsLoading => _isLoading;

    /// <summary>The thread the code after the await ran on.</summary>
    public int? ResumedOn { get; private set; }

    public void Increment() => _count.Set(_count.Current + 1);

    public void Add(int amount) => _count.Set(_count.Current + amount);

    public async Task Load()
    {
        _isLoading.Set(true);
        var value = await load(_count.Current);
        ResumedOn = Environment.CurrentManagedThreadId;
        _count.Set(value);
        _isLoading.Set(false);
    }
}

/// <summary>A counter's screen as an app writes one: it resolves the mount, observes, and releases both.</summary>
internal sealed class CounterWindow : Window
{
    private readonly OahuScreenLease<ICounterViewModel> _lease;
    private readonly OahuObservations _observations;
    private readonly Label _count = new() { Width = Dim.Fill() };
    private readonly Label _status = new() { Y = 1, Width = Dim.Fill() };

    internal CounterWindow(long mountId, Action<string>? log = null)
    {
        Title = "Counter";
        Log = log ?? (_ => { });
        _lease = OahuScreens.Resolve<ICounterViewModel>(mountId)
            ?? throw new InvalidOperationException("The counter is not mounted.");
        var add = new Button { Y = 3, Text = "_Add" };
        add.Accepting += (_, e) =>
        {
            Model.Increment();
            Log($"add: current {Model.Count.Current}, shown {_count.Text}");
            e.Handled = true;
        };
        var load = new Button { Y = 3, X = Pos.Right(add) + 1, Text = "_Load" };
        load.Accepting += async (_, e) =>
        {
            e.Handled = true;
            // A view awaits a method that returns a task, and an exception from it is the view's to handle.
            await Model.Load();
        };
        Add(_count, _status, add, load);
        _observations = OahuObservations.Attach(Refresh, observe =>
        {
            observe.Observe(Model.Count);
            observe.Observe(Model.IsLoading);
        });
    }

    internal ICounterViewModel Model => _lease.ViewModel;

    internal Action<string> Log { get; }

    internal int Refreshes { get; private set; }

    private void Refresh()
    {
        Refreshes++;
        _count.Text = $"Count: {Model.Count.Current}";
        _status.Text = Model.IsLoading.Current ? "Loading" : "Ready";
        Log($"refresh: {_count.Text}");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Log("view disposing");
            _observations.Dispose();
            _lease.Dispose();
        }

        base.Dispose(disposing);
    }
}
