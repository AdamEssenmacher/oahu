using AdamE.Oahu;

namespace ReferenceApp;

public enum Workspace
{
    Studio,
    Home
}

public sealed record TaskLink(Workspace Workspace, string Key, long Request);

public enum StoragePhase { Loading, Ready, Saving, Saved, ReadFailed, WriteFailed, Conflict, InvalidPlanner }

public sealed record AgendaRow(string Key, string Title, DateTimeOffset Start, int Minutes,
    bool Completed, bool Conflict) : IOahuKeyed;

[OahuContract]
public interface IGalleryViewModel
{
    IOahuState<StoragePhase> Storage { get; }
    Task LoadPlanner(CancellationToken cancellation);
    Task RecoverPlanner(CancellationToken cancellation);
    Task RetryWrite();
    IOahuKeyedList<AgendaRow> StudioAgenda { get; }
    IOahuKeyedList<AgendaRow> HomeAgenda { get; }
    IOahuState<int> OpenMinutes { get; }
    void ToggleCompleted(string key);

    IOahuState<TaskLink?> PendingLink { get; }
    void ConsumeLink(long request);

    IOahuState<long> DigestId { get; }
    IOahuState<string> PreviousDevices { get; }
    void ApplyPreset();
    void UpdatePreviousDevices();
    void UpdateCurrentDevices();

    IOahuState<long> InboxId { get; }
    IOahuState<long> CounterId { get; }
    IOahuState<long> EditingId { get; }
    IOahuState<long> ControlsId { get; }
    IOahuState<long> LoadsId { get; }
    IOahuState<long> PasswordFormId { get; }
    IOahuEditable<Workspace> Selection { get; }
    IOahuState<string> Project { get; }
    IOahuKeyedList<TaskRow> StudioTasks { get; }
    IOahuKeyedList<TaskRow> HomeTasks { get; }
    void AddTask(string title);
    void MoveTask(TaskMove move);
    void ToggleTaskFavorite(string key);
    IOahuState<bool> CanUndoDelete { get; }
    void UndoDelete();
    void DeleteTasks(OahuList<string> keys);
}

[OahuContract]
public interface ITaskDetailViewModel
{
    IOahuState<string> Title { get; }
    IOahuState<bool> IsFavorite { get; }
    void ToggleFavorite();
    IOahuState<bool> Completed { get; }
    void ToggleCompleted();

    IOahuEditable<string> DraftTitle { get; }
    IOahuEditable<int> DraftMinutes { get; }
    IOahuState<bool> HasChanges { get; }
    IOahuState<bool> CanSave { get; }
    void BeginEdit();
    void Discard();
    IOahuState<EditPhase> Phase { get; }
    Task Save(bool simulateFailure, CancellationToken cancellation);

    IOahuEditable<DateOnly?> DueDay { get; }
    IOahuEditable<TimeOnly> Reminder { get; }
    IOahuEditable<DateTimeOffset> Start { get; }
    IOahuEditable<TimeSpan> Duration { get; }
    IOahuState<DateTimeOffset> End { get; }
    void SetEnd(DateTimeOffset proposed);
}
