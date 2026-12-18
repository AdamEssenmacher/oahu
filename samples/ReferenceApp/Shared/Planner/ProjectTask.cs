using AdamE.Oahu;

namespace ReferenceApp;

public sealed partial class ProjectTask : ITaskDetailViewModel
{
    private readonly StateSource<bool> _favorite;
    private readonly StateSource<bool> _completed;

    public IOahuState<bool> Completed => _completed;
    public void ToggleCompleted() => Commit(Saved with { Completed = !Saved.Completed });

    public ProjectTask(PlannedTask saved, Action changed)
    {
        Saved = saved;
        _changed = changed;
        var title = saved.Title;
        _title = new(title);
        _favorite = new(saved.Favorite);
        _completed = new(saved.Completed);
        Start = Field(nameof(Start), t => t.Start, (t, value) => t.Reschedule(value, t.Minutes));
        Duration = Field(nameof(Duration), t => TimeSpan.FromMinutes(t.Minutes),
            (t, value) => t.Reschedule(t.Start, (int)Math.Clamp(value.TotalMinutes, 15, 480)));
        End = OahuState.Derive(Start, Duration, (start, duration) => start + duration);
        DueDay = Field(nameof(DueDay), t => t.DueDay, (t, value) => t with { DueDay = value });
        Reminder = Field(nameof(Reminder), t => t.Reminder,
            (t, value) => t with { Reminder = new TimeOnly(value.Hour, value.Minute) });
        _draftTitle = new(title, (current, proposed) => CanEdit(_phase.Current) ? proposed : current);
        _draftMinutes = new(saved.Minutes, (current, proposed) =>
            CanEdit(_phase.Current) ? Math.Clamp(proposed, 15, 480) : current);

        var differs = OahuState.Derive(_title, Duration, _draftTitle, _draftMinutes,
            (saved, duration, draft, minutes) => saved != draft || duration.TotalMinutes != minutes);
        HasChanges = OahuState.Derive(_phase, differs,
            (phase, changed) => changed && (CanEdit(phase) || phase == EditPhase.Saving));
        CanSave = OahuState.Derive(_phase, differs, _draftTitle,
            (phase, changed, draft) => CanEdit(phase) && changed && !string.IsNullOrWhiteSpace(draft));
    }

    public IOahuState<string> Title => _title;
    public IOahuState<bool> IsFavorite => _favorite;

    public void ToggleFavorite()
    {
        Commit(Saved with { Favorite = !Saved.Favorite });
    }
}
