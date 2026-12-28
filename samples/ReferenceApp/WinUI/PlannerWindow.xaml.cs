using System.Collections.ObjectModel;
using AdamE.Oahu;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace ReferenceApp.WinUI;

public sealed record PlannerRow(TaskRow Task, AgendaRow Appointment)
{
    public string Schedule => $"{Appointment.Start.UtcDateTime:MMM d, yyyy  ·  HH:mm} UTC  ·  {Appointment.Minutes} min";
    public Visibility ConflictVisibility => Appointment.Conflict ? Visibility.Visible : Visibility.Collapsed;
    public string ToggleLabel => (Task.Completed ? "Reopen " : "Complete ") + Task.Title;
    public string Star => Task.IsFavorite ? "\uE735" : "\uE734";
    public string FavoriteLabel => Task.IsFavorite ? "Remove from favorites" : "Add to favorites";
}

public sealed partial class PlannerWindow : Window
{
    private readonly OahuMount _gallery;
    private readonly OahuScreenLease<IGalleryViewModel> _lease;
    private OahuObservations? _observations;
    private (IReadOnlyList<TaskRow> Tasks, IReadOnlyList<AgendaRow> Agenda, int Section, string Search) _shown;
    private readonly CancellationTokenSource _lifetime = new();
    private int _total;
    private int _completed;
    private bool _closed;

    internal IGalleryViewModel Model => _lease.ViewModel;
    internal ObservableCollection<PlannerRow> Rows { get; } = [];
    internal TaskEditor? Editor { get; private set; }
    private IOahuKeyedList<TaskRow> ProjectTasks =>
        Model.Selection.Current == Workspace.Studio ? Model.StudioTasks : Model.HomeTasks;
    private IOahuKeyedList<AgendaRow> Agenda =>
        Model.Selection.Current == Workspace.Studio ? Model.StudioAgenda : Model.HomeAgenda;

    internal string Heading => Sections.SelectedIndex switch { 1 => "All tasks", 2 => "Favorites", _ => "Agenda" };
    internal bool Available => Model.Storage.Current is StoragePhase.Ready or StoragePhase.Saving
        or StoragePhase.Saved or StoragePhase.WriteFailed or StoragePhase.Conflict;
    internal string Remaining => Available ? $"{Model.OpenMinutes.Current} min remaining" : "Planner";
    internal string ProgressLabel => Available ? $"{_completed} of {_total} complete" : "";
    internal double PercentDone => _total == 0 ? 0 : 100.0 * _completed / _total;
    internal Visibility EmptyVisibility => Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    internal string EmptyText => !Available ? StorageText : Search.Text.Length != 0 ? "No matching tasks"
        : Sections.SelectedIndex == 2 ? "Star a task to see it here." : "Create a task to get started.";
    internal Visibility UndoVisibility => Model.CanUndoDelete.Current ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility RetryVisibility => Model.Storage.Current is StoragePhase.ReadFailed or StoragePhase.WriteFailed
        ? Visibility.Visible : Visibility.Collapsed;
    internal Visibility RecoverVisibility => Model.Storage.Current == StoragePhase.InvalidPlanner
        ? Visibility.Visible : Visibility.Collapsed;
    internal string StorageText => Model.Storage.Current switch
    {
        StoragePhase.Loading => "Opening planner…",
        StoragePhase.Ready => "Up to date",
        StoragePhase.Saving => "Saving changes…",
        StoragePhase.Saved => "Changes saved",
        StoragePhase.ReadFailed => "Could not read the planner.",
        StoragePhase.WriteFailed => "Could not save changes.",
        StoragePhase.Conflict => "Another window changed the file. Restart to load it. Local changes are unsaved.",
        _ => "The planner file is invalid."
    };

    internal PlannerWindow(string? path)
    {
        _gallery = OahuScreens.Mount<IGalleryViewModel>(scope => new Gallery(new Children(scope), path));
        _lease = OahuScreens.Resolve<IGalleryViewModel>(_gallery.Id)!;
        InitializeComponent();
        Title = $"Oahu Planner ({App.BuildName})";
        Sections.SelectedIndex = 0;
        Shell.Loaded += Open;
        AppWindow.Closing += (_, args) =>
        {
            // Finish pending writes before the last window takes its dispatcher away.
            args.Cancel = Model.Storage.Current == StoragePhase.Saving || Editor != null;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _observations?.Dispose();
            _lifetime.Cancel();
            _lifetime.Dispose();
            _lease.Dispose();
            _gallery.Dispose();
        };
    }

    private async void Open(object sender, RoutedEventArgs args)
    {
        Shell.Loaded -= Open;
        double scale = Shell.XamlRoot.RasterizationScale;
        AppWindow.Resize(new SizeInt32((int)(960 * scale), (int)(660 * scale)));
        _observations = OahuObservations.Attach(Refresh, view =>
        {
            view.Observe(Model.Selection);
            view.Observe(Model.Project);
            view.Observe(Model.OpenMinutes);
            view.Observe(Model.CanUndoDelete);
            view.Observe(Model.StudioTasks);
            view.Observe(Model.StudioAgenda);
            view.Observe(Model.HomeTasks);
            view.Observe(Model.HomeAgenda);
            view.Observe(Model.Storage);
        });
        await Load(false);
    }

    private async Task Load(bool recover)
    {
        try
        {
            if (recover) await Model.RecoverPlanner(_lifetime.Token);
            else await Model.LoadPlanner(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_closed) { }
    }

    private async void Retry(object sender, RoutedEventArgs args)
    {
        if (Model.Storage.Current == StoragePhase.WriteFailed) await Model.RetryWrite();
        else await Load(false);
    }

    private async void Recover(object sender, RoutedEventArgs args)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Shell.XamlRoot,
            Title = "Recover planner?",
            Content = "Keep a backup of the unreadable file and start with the example tasks.",
            PrimaryButtonText = "Back up and recover",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_closed) await Load(true);
    }

    partial void Refreshed(bool joinedRows);

    private void Refresh()
    {
        if (_closed || !Shell.IsLoaded) return;
        WorkspacePicker.SelectedIndex = (int)Model.Selection.Current;
        var tasks = ProjectTasks.Items;
        var agenda = Agenda.Items;
        // Items are immutable snapshots. A storage update alone needn't join and filter the lists again.
        var inputs = (tasks, agenda, Sections.SelectedIndex, Search.Text);
        bool joinedRows = inputs != _shown;
        if (joinedRows)
        {
            RefreshRows(tasks, agenda);
            _shown = inputs;
        }
        Bindings.Update();
        Refreshed(joinedRows);
    }

    private void RefreshRows(IReadOnlyList<TaskRow> tasks, IReadOnlyList<AgendaRow> agenda)
    {
        _total = tasks.Count;
        _completed = tasks.Count(t => t.Completed);
        // The board owns scheduling and sort order. Join by key to obtain the current task mount.
        var byKey = tasks.ToDictionary(t => t.Key);
        var byTime = agenda.ToDictionary(a => a.Key);
        var keys = Sections.SelectedIndex == 0 ? agenda.Select(a => a.Key) : tasks.Select(t => t.Key);
        int index = 0;
        foreach (var key in keys)
        {
            if (!byKey.TryGetValue(key, out var task) || !byTime.TryGetValue(key, out var appointment)) continue;
            if (Sections.SelectedIndex == 2 && !task.IsFavorite) continue;
            if (!task.Title.Contains(Search.Text, StringComparison.OrdinalIgnoreCase)) continue;
            var row = new PlannerRow(task, appointment);
            if (index == Rows.Count) Rows.Add(row);
            else if (Rows[index] != row) Rows[index] = row;
            index++;
        }
        while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);
    }

    private void ChangeWorkspace(object sender, SelectionChangedEventArgs args)
    {
        if (_closed || WorkspacePicker.SelectedIndex < 0) return;
        var workspace = (Workspace)WorkspacePicker.SelectedIndex;
        if (Model.Selection.Current == workspace) return;
        Model.Selection.Edit(workspace);
        // Selection and its derived values already schedule a grouped refresh.
        if (Search.Text.Length != 0) Search.Text = "";
    }

    private void Filter(object sender, TextChangedEventArgs args) => Refresh();
    private void ChangeSection(object sender, SelectionChangedEventArgs args) => Refresh();

    private async void AddTask(object sender, RoutedEventArgs args)
    {
        var input = new TextBox { Header = "Task title", PlaceholderText = "What needs doing?" };
        var dialog = new ContentDialog
        {
            XamlRoot = Shell.XamlRoot,
            Title = "New task",
            Content = input,
            PrimaryButtonText = "Add",
            IsPrimaryButtonEnabled = false,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed) return;
        Search.Text = "";
        if (Sections.SelectedIndex == 2) Sections.SelectedIndex = 1;
        Model.AddTask(input.Text);
    }

    private static string KeyFor(object sender) => (string)((FrameworkElement)sender).Tag;
    private void Toggle(object sender, RoutedEventArgs args) => Model.ToggleCompleted(KeyFor(sender));
    private void Favorite(object sender, RoutedEventArgs args) => Model.ToggleTaskFavorite(KeyFor(sender));

    private async void EditTask(object sender, RoutedEventArgs args)
    {
        var key = KeyFor(sender);
        var task = ProjectTasks.Items.FirstOrDefault(row => row.Key == key);
        if (Editor != null || task == null ||
            OahuScreens.Resolve<ITaskDetailViewModel>(task.MountId) is not { } lease) return;
        using (lease)
        {
            using var editor = new TaskEditor(lease.ViewModel) { XamlRoot = Shell.XamlRoot };
            Editor = editor;
            try { await editor.ShowAsync(); }
            finally { Editor = null; }
            if (editor.DeleteRequested) Model.DeleteTasks(new[] { task.Key }.ToOahuList());
        }
    }
}
