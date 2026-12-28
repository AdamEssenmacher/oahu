using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Change = AdamE.Oahu.ListOp<AdamE.Oahu.WinUI.Conformance.SavedCount>;

namespace AdamE.Oahu.WinUI.Conformance;

public sealed partial class CounterView : UserControl
{
    private readonly List<IDisposable> _subscriptions = [];
    private CancellationTokenSource? _lifetime;
    private bool _closed;

    internal CounterSession Model { get; private set; }
    internal ObservableCollection<SavedCount> Rows { get; } = [];
    internal bool CanChange => !Model.Locked.Current;
    internal string Displayed => CountText.Text;
    internal Button IncrementControl => IncrementButton;
    internal Button ResetControl => ResetButton;
    internal ListView List => History;
    internal CheckBox LockControl => LockBox;
    internal CancellationToken Lifetime => _lifetime!.Token;
    internal int Deliveries { get; private set; }
    internal int Notifications { get; private set; }
    internal event Action? Incremented;

    internal CounterView(CounterSession model)
    {
        Model = model;
        InitializeComponent();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    internal void Replace(CounterSession model)
    {
        if (ReferenceEquals(Model, model)) return;
        Detach();
        Model = model;
        Notifications = 0;
        Notice.Text = "";
        if (IsLoaded) Attach();
    }

    internal void Close()
    {
        _closed = true;
        Detach();
    }

    private void Attach()
    {
        if (_closed || _lifetime != null) return;
        _lifetime = new CancellationTokenSource();
        _subscriptions.Add(Model.Counter.Count.Subscribe(new Observer<int>(_ =>
        {
            Deliveries++;
            Bindings.Update();
        })));
        _subscriptions.Add(Model.Locked.Subscribe(new Observer<bool>(_ => Bindings.Update())));
        _subscriptions.Add(Model.Rows.Subscribe(new Observer<IReadOnlyList<Change>>(Apply)));
        _subscriptions.Add(Model.Saved.Subscribe(new Observer<int>(value =>
        {
            Notifications++;
            Notice.Text = $"Saved {value} · Total saves {Notifications}";
        })));
    }

    private void Detach()
    {
        if (_lifetime is not { } lifetime) return;
        _lifetime = null;
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _subscriptions.Clear();
        using (lifetime)
            lifetime.Cancel();
    }

    private void Apply(IReadOnlyList<Change> batch)
    {
        // WinUI can drop the selection during a move. A removal ends that identity.
        var selected = (History.SelectedItem as SavedCount)?.Key;
        foreach (var change in batch)
        {
            switch (change)
            {
                case Change.Insert(var index, var item):
                    Rows.Insert(index, item);
                    break;
                case Change.Move(var from, var to):
                    Rows.Move(from, to);
                    break;
                case Change.Replace(var index, var item):
                    Rows[index] = item;
                    break;
                case Change.Remove(var index):
                    if (Rows[index].Key == selected) selected = null;
                    Rows.RemoveAt(index);
                    break;
                case Change.Clear:
                    selected = null;
                    Rows.Clear();
                    break;
            }
        }
        if (selected != null)
            History.SelectedItem = Rows.First(row => row.Key == selected);
    }

    private void IncrementClicked(object sender, RoutedEventArgs args)
    {
        Model.Counter.Increment();
        Incremented?.Invoke();
    }

    private void LockClicked(object sender, RoutedEventArgs args)
    {
        Model.Locked.Edit(LockBox.IsChecked == true);
        // A refusal leaves Current unchanged, so there may be no notification.
        Bindings.Update();
    }

    private async void SaveClicked(object sender, RoutedEventArgs args) => await SaveAsync();

    internal async Task SaveAsync()
    {
        if (_lifetime is null) return;
        var token = _lifetime.Token;
        try
        {
            await Model.SaveAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void MoveClicked(object sender, RoutedEventArgs args)
    {
        if (History.SelectedItem is SavedCount row) Model.MoveToTop(row.Key);
    }

    private void UpdateClicked(object sender, RoutedEventArgs args)
    {
        if (History.SelectedItem is SavedCount row) Model.Update(row.Key);
    }

    private void RemoveClicked(object sender, RoutedEventArgs args)
    {
        if (History.SelectedItem is SavedCount row) Model.Remove(row.Key);
    }

    private sealed class Observer<T>(Action<T> receive) : IObserver<T>
    {
        public void OnNext(T value) => receive(value);
        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }
}
