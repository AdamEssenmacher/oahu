using AdamE.Oahu;

namespace ReferenceApp;

public enum Workspace
{
    Studio,
    Home
}

[OahuContract]
public interface IGalleryViewModel
{
    IOahuState<long> CounterId { get; }
    IOahuState<long> EditingId { get; }
    IOahuState<long> PasswordFormId { get; }
    IOahuEditable<Workspace> Selection { get; }
    IOahuState<string> Project { get; }
    IOahuState<long> TaskId { get; }
    IOahuState<string> TaskTitle { get; }
    IOahuState<bool> IsFavorite { get; }
}

[OahuContract]
public interface ITaskDetailViewModel
{
    IOahuState<string> Title { get; }
    IOahuState<bool> IsFavorite { get; }
    void ToggleFavorite();

    IOahuEditable<CalendarDay?> DueDay { get; }
    IOahuEditable<ClockTime> Reminder { get; }
    IOahuEditable<DateTimeOffset> Start { get; }
    IOahuEditable<TimeSpan> Duration { get; }
    IOahuState<DateTimeOffset> End { get; }
    void SetEnd(DateTimeOffset proposed);
}

public sealed partial class ProjectTask(string title) : ITaskDetailViewModel
{
    private readonly StateSource<bool> _favorite = new(false);

    public IOahuState<string> Title { get; } = new StateSource<string>(title);
    public IOahuState<bool> IsFavorite => _favorite;

    public void ToggleFavorite() => _favorite.Set(!_favorite.Current);
}
