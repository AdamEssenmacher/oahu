using AdamE.Oahu;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ReferenceApp.WinUI;

public sealed partial class TaskEditor : ContentDialog, IDisposable
{
    private readonly OahuObservations _observations;
    private bool _composing;
    private bool _writing;
    private bool _confirmDiscard;
    internal bool DeleteRequested { get; private set; }
    internal int Refreshes { get; private set; }
    internal ITaskDetailViewModel Model { get; }
    internal string CompletionText => Model.Completed.Current ? "Reopen task" : "Complete task";
    internal string FavoriteText => Model.IsFavorite.Current ? "Remove favorite" : "Add to favorites";

    internal TaskEditor(ITaskDetailViewModel model)
    {
        Model = model;
        InitializeComponent();
        Model.BeginEdit();

        _observations = OahuObservations.Attach(Refresh, view =>
        {
            view.Observe(Model.Completed);
            view.Observe(Model.IsFavorite);
            view.Observe(Model.DraftTitle);
            view.Observe(Model.DraftMinutes);
            view.Observe(Model.CanSave);
            view.Observe(Model.Phase);
            view.Observe(Model.HasChanges);
        });
    }

    private void Refresh()
    {
        Refreshes++;
        Bindings.Update();
        bool saving = Model.Phase.Current == EditPhase.Saving;
        IsPrimaryButtonEnabled = Model.CanSave.Current && !_composing;
        IsEnabled = !saving;
        PrimaryButtonText = Model.Phase.Current == EditPhase.Failed ? "Retry" : "Save";
        Message.Text = Model.Phase.Current switch
        {
            EditPhase.Failed => "Save failed. Your draft is still here.",
            EditPhase.Saving => "Saving…",
            _ when string.IsNullOrWhiteSpace(Model.DraftTitle.Current) => "Enter a title.",
            _ => Model.HasChanges.Current ? "Unsaved changes" : "No changes"
        };
        _writing = true;
        try
        {
            if (!_composing && Draft.Text != Model.DraftTitle.Current) Draft.Text = Model.DraftTitle.Current;
            if (Minutes.Value != Model.DraftMinutes.Current) Minutes.Value = Model.DraftMinutes.Current;
        }
        finally { _writing = false; }
    }

    private void StartComposition(TextBox sender, TextCompositionStartedEventArgs args)
    {
        _composing = true;
        IsPrimaryButtonEnabled = false;
    }

    private void EndComposition(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _composing = false;
        SubmitTitle();
        IsPrimaryButtonEnabled = Model.CanSave.Current;
    }

    private void ChangeTitle(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (!_writing && !_composing && args.IsContentChanging) SubmitTitle();
    }

    private void SubmitTitle()
    {
        var title = Model.DraftTitle;
        if (Draft.Text == title.Current) return;
        title.Edit(Draft.Text);
        if (Draft.Text != title.Current) Draft.Text = title.Current;
        _confirmDiscard = false;
    }

    private void ChangeMinutes(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_writing) return;
        if (double.IsFinite(args.NewValue)) Model.DraftMinutes.Edit((int)args.NewValue);
        if (sender.Value != Model.DraftMinutes.Current) sender.Value = Model.DraftMinutes.Current;
        _confirmDiscard = false;
    }

    private async void Save(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            bool fail = FailNext.IsChecked == true;
            FailNext.IsChecked = false;
            _confirmDiscard = false;
            await Model.Save(fail, CancellationToken.None);
            args.Cancel = Model.Phase.Current != EditPhase.Saved;
        }
        finally { deferral.Complete(); }
    }

    private void CheckDraft(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (Model.Phase.Current == EditPhase.Saving)
            args.Cancel = true;
        else if (!DeleteRequested && Model.HasChanges.Current && !_confirmDiscard)
        {
            args.Cancel = true;
            _confirmDiscard = true;
            Message.Text = "Close again to discard the unsaved draft.";
        }
    }

    private void Delete(object sender, RoutedEventArgs args)
    {
        DeleteRequested = true;
        Hide();
    }

    public void Dispose()
    {
        _observations.Dispose();
        Model.Discard();
    }
}
