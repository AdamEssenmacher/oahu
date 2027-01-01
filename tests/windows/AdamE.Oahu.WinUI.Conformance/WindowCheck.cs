using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AdamE.Oahu.WinUI.Conformance;

internal sealed partial class WindowCheck(string result, bool fault)
{
    private readonly Exception _expected = new InvalidOperationException("Deliberate WinUI observer fault.");

    internal static WindowCheck? FromArguments()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length != 2 || args[1] is not ("--check" or "--fault"))
            return null;
        var result = Environment.GetEnvironmentVariable("OAHU_WINUI_RESULT")
            ?? throw new InvalidOperationException("Set OAHU_WINUI_RESULT to the result file.");
        return new WindowCheck(result, args[1] == "--fault");
    }

    internal void Fail(Exception error) => File.WriteAllText(result, $"FAIL {error}");

    internal void OnFault(Exception cause)
    {
        // Only the exact exception thrown by this process's observer counts. The runner also checks process death.
        File.WriteAllText(result, fault && ReferenceEquals(cause, _expected)
            ? $"FAULT {App.BuildName} observer"
            : $"FAIL unexpected fault {cause.GetType().Name}");
    }

    internal void Start(MainWindow first)
    {
        first.View.Loaded += Run;

        async void Run(object sender, RoutedEventArgs args)
        {
            first.View.Loaded -= Run;
            try
            {
                await Task.Yield();
                await CheckCounter(first.View);
                await CheckHistory(first.View);
                await CheckKeyedRows(first.View);
                await CheckLifetime(first);
                await CheckChildren();
                await CheckEditing();
                await CheckTwoWindows(first);
            }
            catch (Exception error)
            {
                Fail(error);
                Environment.Exit(1);
            }
        }
    }

    private async Task CheckCounter(CounterView view)
    {
        Require(view.Deliveries == 1 && view.Displayed == "41", "initial replay");
        var clicked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.Incremented += () => clicked.TrySetResult(
            view.Model.Counter.Count.Current == 42 && view.Deliveries == 1 && view.Displayed == "41");

        using var faultSubscription = fault ? view.Model.Counter.Count.Subscribe(new ThrowOnChange(_expected)) : null;
        new ButtonAutomationPeer(view.IncrementControl).Invoke();
        Require(await clicked.Task, "immediate model change and deferred label");
        await Task.Yield();
        Require(!fault, "the process survived the observer fault");
        Require(view.Deliveries == 2 && view.Displayed == "42", "label after delivery");
    }

    private static async Task CheckHistory(CounterView view)
    {
        var model = view.Model;
        var list = view.List;
        var toggle = new CheckBoxAutomationPeer(view.LockControl);
        toggle.Toggle();
        await Task.Yield();
        Require(view.LockControl.IsChecked == false && !model.Locked.Current, "empty list refuses lock");

        await Task.WhenAll(view.SaveAsync(), view.SaveAsync());
        await Task.Yield();
        Require(view.Notifications == 2 && list.Items.Count == 2, "two equal saves");
        toggle.Toggle();
        await Task.Yield();
        Require(model.Locked.Current && view.LockControl.IsChecked == true, "lock accepted");
        model.Locked.Edit(false);
        await Task.Yield();
        Require(view.LockControl.IsChecked == false, "external unlock");

        list.SelectedIndex = 1;
        var selected = model.Rows.Items[1];
        model.MoveToTop(selected.Key);
        await Task.Yield();
        Require(list.SelectedIndex == 0 && ReferenceEquals(list.SelectedItem, selected), "move preserves selection");

        model.Counter.Increment();
        model.Update(selected.Key);
        model.Remove(model.Rows.Items[1].Key);
        await Task.Yield();
        Require(list.Items.Count == 1 && list.SelectedItem is SavedCount { Value: 43 } row && row.Key == selected.Key,
            "replace and remove in order");
        list.UpdateLayout();
        Require(HasLabel(list.ContainerFromIndex(0), "43"), "compiled row template");
        model.Clear();
        await Task.Yield();
        Require(list.Items.Count == 0 && list.SelectedIndex == -1, "clear selection");
    }

    private static bool HasLabel(DependencyObject? element, string value)
    {
        if (element == null) return false;
        if (element is TextBlock text && text.Text == value) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (HasLabel(VisualTreeHelper.GetChild(element, i), value)) return true;
        return false;
    }

    private static async Task CheckLifetime(MainWindow window)
    {
        var view = window.View;
        var old = view.Model;
        var oldToken = view.Lifetime;
        var pending = view.SaveAsync();
        old.Counter.Increment();
        var model = new CounterSession();
        view.Replace(model);
        await pending;
        await old.SaveAsync(CancellationToken.None);
        await Task.Yield();
        Require(oldToken.IsCancellationRequested && old.Rows.Items.Count == 1, "cancel pending save on replacement");
        Require(view.Displayed == "41" && view.List.Items.Count == 0 && view.Notifications == 0, "old model detached");

        var token = view.Lifetime;
        var deliveries = view.Deliveries;
        var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.Unloaded += (_, _) => unloaded.TrySetResult();
        window.UnloadView();
        await unloaded.Task;
        model.Counter.Increment();
        await model.SaveAsync(CancellationToken.None);
        model.Locked.Edit(true);
        await Task.Yield();
        Require(token.IsCancellationRequested && view.Deliveries == deliveries && view.Notifications == 0
            && view.List.Items.Count == 0 && view.LockControl.IsChecked == false, "unloaded control detached");

        var loaded = WhenLoaded(view);
        window.ReloadView();
        await loaded;
        Require(view.Deliveries == deliveries + 1 && view.Displayed == "42" && view.LockControl.IsChecked == true
            && view.List.Items.Count == 1 && view.Notifications == 0, "reload replays values without events");
        var reset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.ResetControl.Click += (_, _) => reset.TrySetResult();
        new ButtonAutomationPeer(view.ResetControl).Invoke();
        await reset.Task;
        await Task.Yield();
        Require(view.Displayed == "41" && old.Counter.Count.Current == 44, "bound command targets replacement");
        model.Counter.Increment();
        model.Locked.Edit(false);
        await view.SaveAsync();
        await Task.Yield();
        Require(view.Notifications == 1 && view.List.Items.Count == 2, "single subscription after reload");
    }

    private async Task CheckTwoWindows(MainWindow first)
    {
        var view = first.View;
        var second = new MainWindow(view.Model);
        var loaded = WhenLoaded(second.View);
        second.Activate();
        await loaded;
        Require(second.View.Notifications == 0 && second.View.List.Items.Count == 2, "second window replay");
        var token = view.Lifetime;
        var deliveries = view.Deliveries;
        var pending = view.SaveAsync();
        first.Close();
        await pending;
        second.View.Model.Counter.Increment();
        await second.View.SaveAsync();
        await Task.Yield();
        Require(token.IsCancellationRequested && view.Deliveries == deliveries && view.Notifications == 1
            && view.List.Items.Count == 2, "closed window detached");
        Require(second.View.Deliveries == 2 && second.View.Displayed == "43" && second.View.Notifications == 1
            && second.View.List.Items.Count == 3, "remaining window");
        File.WriteAllText(result, $"PASS {App.BuildName} replay click delivery edit list keyed-selection key-reuse events replace unload reload cancel close children trace cleanup text binding selection composition recycle");
        second.Close();
    }

    private static Task WhenLoaded(FrameworkElement view)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.Loaded += (_, _) => ready.TrySetResult();
        return ready.Task;
    }

    private static void Require(bool condition, string check)
    {
        if (!condition)
            throw new InvalidOperationException(check);
    }

    private sealed class ThrowOnChange(Exception error) : IObserver<int>
    {
        public void OnNext(int value)
        {
            if (value == 42)
                throw error;
        }

        public void OnError(Exception cause) => throw cause;
        public void OnCompleted() { }
    }
}
