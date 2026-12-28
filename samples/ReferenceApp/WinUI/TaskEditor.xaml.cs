using AdamE.Oahu;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ReferenceApp.WinUI;

public sealed partial class TaskEditor : ContentDialog, IDisposable
{
    private readonly OahuObservations _observations;
    private readonly OahuTextBox _title;
    private bool _writingMinutes;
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

        try
        {
            _title = OahuTextBox.Bind(Draft, Model.DraftTitle);
            _title.CompositionChanged += (_, _) => UpdateSave();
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
        catch
        {
            _title?.Dispose();
            Model.Discard();
            throw;
        }
    }

    private void Refresh()
    {
        Refreshes++;
        Bindings.Update();
        bool saving = Model.Phase.Current == EditPhase.Saving;
        UpdateSave();
        IsEnabled = !saving;
        PrimaryButtonText = Model.Phase.Current == EditPhase.Failed ? "Retry" : "Save";
        Message.Text = Model.Phase.Current switch
        {
            EditPhase.Failed => "Save failed. Your draft is still here.",
            EditPhase.Saving => "Saving…",
            _ when string.IsNullOrWhiteSpace(Model.DraftTitle.Current) => "Enter a title.",
            _ => Model.HasChanges.Current ? "Unsaved changes" : "No changes"
        };
        _writingMinutes = true;
        try
        {
            if (Minutes.Value != Model.DraftMinutes.Current) Minutes.Value = Model.DraftMinutes.Current;
        }
        finally { _writingMinutes = false; }
    }

    private void UpdateSave() => IsPrimaryButtonEnabled = Model.CanSave.Current && !_title.IsComposing;

    private void DraftChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (args.IsContentChanging) _confirmDiscard = false;
    }

    private void ChangeMinutes(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_writingMinutes) return;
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
        _title.Dispose();
        _observations.Dispose();
        Model.Discard();
    }
}
