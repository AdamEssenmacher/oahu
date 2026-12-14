using AdamE.Oahu;

namespace ReferenceApp;

public enum Workspace
{
    Studio,
    Home
}

public sealed record TaskLink(Workspace Workspace, string Key, long Request);

[OahuContract]
public interface IGalleryViewModel
{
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

    IOahuEditable<string> DraftTitle { get; }
    IOahuEditable<int> DraftMinutes { get; }
    IOahuState<bool> HasChanges { get; }
    IOahuState<bool> CanSave { get; }
    void BeginEdit();
    void Discard();
    IOahuState<EditPhase> Phase { get; }
    Task Save(bool simulateFailure, CancellationToken cancellation);

    IOahuEditable<CalendarDay?> DueDay { get; }
    IOahuEditable<ClockTime> Reminder { get; }
    IOahuEditable<DateTimeOffset> Start { get; }
    IOahuEditable<TimeSpan> Duration { get; }
    IOahuState<DateTimeOffset> End { get; }
    void SetEnd(DateTimeOffset proposed);
}

public sealed partial class ProjectTask : ITaskDetailViewModel
{
    private readonly StateSource<bool> _favorite = new(false);

    public IOahuState<string> Title => _title;
    public IOahuState<bool> IsFavorite => _favorite;

    public void ToggleFavorite()
    {
        _favorite.Set(!_favorite.Current);
        _changed();
    }
}
