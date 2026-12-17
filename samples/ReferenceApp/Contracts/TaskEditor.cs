using AdamE.Oahu;

namespace ReferenceApp;

public enum EditPhase { Idle, Editing, Saving, Failed, Saved }

public sealed partial class ProjectTask
{
    private readonly StateSource<string> _title;
    private readonly EditableSource<string> _draftTitle;
    private readonly EditableSource<int> _draftMinutes;
    private readonly StateSource<EditPhase> _phase = new(EditPhase.Idle);

    private static bool CanEdit(EditPhase phase) => phase is EditPhase.Editing or EditPhase.Failed;

    public ProjectTask(string title)
    {
        _title = new(title);
        _draftTitle = new(title, (current, proposed) => CanEdit(_phase.Current) ? proposed : current);
        _draftMinutes = new(60, (current, proposed) =>
            CanEdit(_phase.Current) ? Math.Clamp(proposed, 15, 480) : current);

        var differs = OahuState.Derive(_title, _duration, _draftTitle, _draftMinutes,
            (saved, duration, draft, minutes) => saved != draft || duration.TotalMinutes != minutes);
        HasChanges = OahuState.Derive(_phase, differs,
            (phase, changed) => changed && (CanEdit(phase) || phase == EditPhase.Saving));
        CanSave = OahuState.Derive(_phase, differs, _draftTitle,
            (phase, changed, draft) => CanEdit(phase) && changed && !string.IsNullOrWhiteSpace(draft));
    }

    public IOahuEditable<string> DraftTitle => _draftTitle;
    public IOahuEditable<int> DraftMinutes => _draftMinutes;
    public IOahuState<bool> HasChanges { get; }
    public IOahuState<bool> CanSave { get; }
    public IOahuState<EditPhase> Phase => _phase;

    public void BeginEdit()
    {
        if (_phase.Current is not (EditPhase.Idle or EditPhase.Saved))
            return;

        _phase.Set(EditPhase.Editing);
        CopySavedValues();
    }

    public void Discard()
    {
        if (!CanEdit(_phase.Current))
            return;

        CopySavedValues();
        _phase.Set(EditPhase.Idle);
    }

    public async Task Save(bool simulateFailure, CancellationToken cancellation)
    {
        if (!CanSave.Current)
            return;

        var title = _draftTitle.Current;
        var minutes = _draftMinutes.Current;
        _phase.Set(EditPhase.Saving);

        // Simulate an asynchronous store. Keep the saved task untouched until it accepts the draft.
        try
        {
            await Task.Delay(500, cancellation);
            cancellation.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            _phase.Set(EditPhase.Editing);
            throw;
        }
        if (simulateFailure)
        {
            _phase.Set(EditPhase.Failed);
            return;
        }

        _title.Set(title);
        _duration.Edit(TimeSpan.FromMinutes(minutes));
        _phase.Set(EditPhase.Saved);
    }

    private void CopySavedValues()
    {
        _draftTitle.Edit(_title.Current);
        _draftMinutes.Edit((int)_duration.Current.TotalMinutes);
    }
}
