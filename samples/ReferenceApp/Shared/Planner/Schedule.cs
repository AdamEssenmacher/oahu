using System.ComponentModel;
using AdamE.Oahu;

namespace ReferenceApp;

public sealed partial class ProjectTask : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public PlannedTask Saved { get; private set; }
    private readonly Action _changed;

    public IOahuEditable<DateTimeOffset> Start { get; }
    public IOahuEditable<TimeSpan> Duration { get; }
    public IOahuState<DateTimeOffset> End { get; }
    public IOahuEditable<DateOnly?> DueDay { get; }
    public IOahuEditable<TimeOnly> Reminder { get; }

    public void SetEnd(DateTimeOffset proposed) => Duration.Edit(proposed - Saved.Start);

    private IOahuEditable<T> Field<T>(string name, Func<PlannedTask, T> read,
        Func<PlannedTask, T, PlannedTask> write) =>
        OahuEditable.FromProperty(this, name, () => read(Saved), value => Commit(write(Saved, value)));

    private void Commit(PlannedTask next)
    {
        if (next == Saved) return;
        var previous = Saved;
        Saved = next;
        _title.Set(next.Title);
        _favorite.Set(next.Favorite);
        _completed.Set(next.Completed);
        if (previous.Minutes != next.Minutes) PropertyChanged?.Invoke(this, new(nameof(Duration)));
        if (previous.Start != next.Start) PropertyChanged?.Invoke(this, new(nameof(Start)));
        if (previous.DueDay != next.DueDay) PropertyChanged?.Invoke(this, new(nameof(DueDay)));
        if (previous.Reminder != next.Reminder) PropertyChanged?.Invoke(this, new(nameof(Reminder)));
        _changed();
    }
}
