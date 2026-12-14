using AdamE.Oahu;

namespace ReferenceApp;

public sealed partial class ProjectTask
{
    private readonly StateSource<string> _title;
    private readonly EditableSource<string> _draftTitle = new("");
    private readonly EditableSource<int> _draftMinutes = new(60, (_, proposed) => Math.Clamp(proposed, 15, 480));
    private readonly StateSource<bool> _editing = new(false);

    private readonly Action _changed;

    public ProjectTask(string title, Action changed)
    {
        _changed = changed;
        _title = new(title);
        var differs = OahuState.Derive(_title, _duration, _draftTitle, _draftMinutes,
            (saved, duration, draft, minutes) => saved != draft || duration.TotalMinutes != minutes);
        HasChanges = OahuState.Derive(_editing, differs, (editing, changed) => editing && changed);
        CanSave = OahuState.Derive(HasChanges, _draftTitle,
            (changed, draft) => changed && !string.IsNullOrWhiteSpace(draft));
    }

    public IOahuEditable<string> DraftTitle => _draftTitle;
    public IOahuEditable<int> DraftMinutes => _draftMinutes;
    public IOahuState<bool> HasChanges { get; }
    public IOahuState<bool> CanSave { get; }

    public void BeginEdit()
    {
        if (_editing.Current)
            return;

        CopySavedValues();
        _editing.Set(true);
    }

    public void Discard()
    {
        _editing.Set(false);
        CopySavedValues();
    }

    public void Save()
    {
        if (!_editing.Current || !CanSave.Current)
            return;

        _editing.Set(false);
        _title.Set(_draftTitle.Current);
        _duration.Edit(TimeSpan.FromMinutes(_draftMinutes.Current));
        _changed();
    }

    private void CopySavedValues()
    {
        _draftTitle.Set(_title.Current);
        _draftMinutes.Set((int)_duration.Current.TotalMinutes);
    }
}
