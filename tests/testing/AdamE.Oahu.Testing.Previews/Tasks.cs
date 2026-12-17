namespace AdamE.Oahu.Testing.Previews;

/// <summary>A screen of tasks: one stream of each kind, and a nullable value.</summary>
[OahuContract]
public interface ITasksViewModel
{
    IOahuState<string?> Note { get; }
    IOahuEditable<string> Draft { get; }
    IOahuEvents<string> Messages { get; }
    IOahuKeyedList<TaskRow> Tasks { get; }
}

/// <summary>A task.</summary>
public sealed record TaskRow(string Key, string Title) : IOahuKeyed;

/// <summary>The view model of <see cref="ITasksViewModel"/>.</summary>
public sealed class TasksViewModel : ITasksViewModel
{
    public TasksViewModel(bool load = false)
    {
        if (load)
            _ = LoadAsync();
    }

    public StateSource<string?> Note { get; } = new(null);
    public EditableSource<string> Draft { get; } = new("");
    public EventSource<string> Messages { get; } = new();
    public KeyedListSource<TaskRow> Tasks { get; } = new();

    IOahuState<string?> ITasksViewModel.Note => Note;
    IOahuEditable<string> ITasksViewModel.Draft => Draft;
    IOahuEvents<string> ITasksViewModel.Messages => Messages;
    IOahuKeyedList<TaskRow> ITasksViewModel.Tasks => Tasks;

    // Sets the note once the code after the await has resumed, as a view model that loads as it is made does. The
    // note says whether it resumed on the thread that made the view model, the loop's.
    private async Task LoadAsync()
    {
        var thread = Environment.CurrentManagedThreadId;
        await Task.Yield();
        Note.Set(Environment.CurrentManagedThreadId == thread ? "Loaded" : "Loaded on another thread");
    }
}

/// <summary>The previews this assembly captures.</summary>
public static class TasksPreviews
{
    [OahuPreview("tasks-seeded", Title = "Two tasks")]
    public static ITasksViewModel Seeded()
    {
        var model = new TasksViewModel();
        model.Note.Set("Due today");
        model.Draft.Set("Buy milk");
        model.Tasks.Reconcile([new TaskRow("a", "Write"), new TaskRow("b", "Test")]);
        return model;
    }

    // Null and empty values, and the loop as a parameter: called outside a run, it runs code itself.
    [OahuPreview]
    public static ITasksViewModel Nothing_yet(OahuTestLoop loop)
    {
        var model = new TasksViewModel();
        loop.Run(() => model.Draft.Set(""));
        return model;
    }

    // A view model that awaits as it is made: the code after the await resumes on the loop before the capture.
    [OahuPreview]
    public static ITasksViewModel Loaded()
    {
        return new TasksViewModel(load: true);
    }
}
