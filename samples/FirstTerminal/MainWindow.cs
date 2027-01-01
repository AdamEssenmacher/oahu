using AdamE.Oahu;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace FirstTerminal;

public sealed class MainWindow : Window
{
    private readonly OahuScreenLease<ICounterViewModel> _counter;
    private readonly OahuScreenLease<ITaskListViewModel> _tasks;
    private readonly OahuObservations _observations;
    private readonly OahuTextField _draft;
    private readonly OahuListSource<TaskRow> _rows;

    public MainWindow(long counterId, long tasksId)
    {
        Title = "First terminal (Esc to quit)";
        _counter = OahuScreens.Resolve<ICounterViewModel>(counterId)
            ?? throw new InvalidOperationException("The counter is not mounted.");
        _tasks = OahuScreens.Resolve<ITaskListViewModel>(tasksId)
            ?? throw new InvalidOperationException("The tasks are not mounted.");
        var counter = _counter.ViewModel;
        var tasks = _tasks.ViewModel;

        var count = new Label { Width = Dim.Fill() };
        var increment = new Button { Y = 1, Text = "_Increment" };
        increment.Accepting += (_, e) =>
        {
            counter.Increment();
            e.Handled = true;
        };
        var reset = new Button { Y = 1, X = Pos.Right(increment) + 1, Text = "_Reset" };
        reset.Accepting += (_, e) =>
        {
            counter.Reset();
            e.Handled = true;
        };

        var field = new TextField { Y = 3, Width = 32 };
        var add = new Button { Y = 3, X = Pos.Right(field) + 1, Text = "_Add" };
        add.Accepting += (_, e) =>
        {
            tasks.Add();
            e.Handled = true;
        };
        var clear = new Button { Y = 3, X = Pos.Right(add) + 1, Text = "_Clear done" };
        clear.Accepting += (_, e) =>
        {
            tasks.ClearDone();
            e.Handled = true;
        };
        var list = new ListView { Y = 5, Width = Dim.Fill(), Height = Dim.Fill() };
        list.Accepting += (_, e) =>
        {
            if (list.SelectedItem is { } index)
                tasks.Toggle(_rows!.Rows[index].Key);
            e.Handled = true;
        };
        Add(count, increment, reset, field, add, clear, list);

        // The field proposes each change, and shows what the view model settled on.
        _draft = OahuTextField.Bind(field, tasks.Draft);

        // Each batch of the keyed list becomes one change of the list view.
        _rows = OahuListSource<TaskRow>.Bind(list, tasks.Tasks, row => $"[{(row.Done ? 'x' : ' ')}] {row.Title}");

        // One refresh for the states that changed in a turn.
        _observations = OahuObservations.Attach(
            () =>
            {
                count.Text = $"Count: {counter.Count.Current}";
                add.Enabled = tasks.CanAdd.Current;
            },
            view =>
            {
                view.Observe(counter.Count);
                view.Observe(tasks.CanAdd);
            });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _observations.Dispose();
            _rows.Dispose();
            _draft.Dispose();
            _tasks.Dispose();
            _counter.Dispose();
        }

        base.Dispose(disposing);
    }
}
