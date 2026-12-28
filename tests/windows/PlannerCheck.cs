// Linked only by run-reference.ps1. Each phase runs in a separate desktop process.
using AdamE.Oahu;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using WinUITests;

namespace ReferenceApp.WinUI;

public partial class App
{
    partial void StartCheck(PlannerWindow window)
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length != 2 || args[1] is not ("--complete" or "--restart")) return;
        var result = Environment.GetEnvironmentVariable("OAHU_WINUI_RESULT")
            ?? throw new InvalidOperationException("Missing planner check result path.");
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("OAHU_PLANNER"), "N", out _))
            throw new InvalidOperationException("A planner check requires an isolated file.");

        UnhandledException += (_, e) => File.WriteAllText(result, $"FAIL {e.Exception}");
        ((FrameworkElement)window.Content).Loaded += Run;

        async void Run(object sender, RoutedEventArgs eventArgs)
        {
            ((FrameworkElement)sender).Loaded -= Run;
            try
            {
                bool restart = args[1] == "--restart";
                await window.CheckPlanner(restart);
                window.Close();
                if (OahuScreens.OpenScreens.Count != 0) throw new InvalidOperationException("Leaked mounts.");
                File.WriteAllText(result, $"PASS {BuildName} " + (restart
                    ? "restart 120 editor reopen 180 detached filtered favorite composition retry 135" : "fresh 180 completed moved 120 saved"));
            }
            catch (Exception error)
            {
                File.WriteAllText(result, $"FAIL {error}");
                Environment.Exit(1);
            }
        }
    }
}

public sealed partial class PlannerWindow
{
    private static async Task Until(Func<bool> ready, string what)
    {
        for (int i = 0; i < 300; i++)
        {
            if (ready()) return;
            await Task.Delay(30);
        }
        throw new InvalidOperationException($"Timed out waiting for {what}.");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
    }

    private FrameworkElement RowAt(int index) => (FrameworkElement)Tasks.TryGetElement(index);
    private CheckBox DoneAt(int index) => (CheckBox)RowAt(index).FindName("Done");
    private Button TitleAt(int index) => (Button)RowAt(index).FindName("Open");

    private async Task CheckAgenda(bool done)
    {
        int minutes = done ? 120 : 180;
        int proof = done ? 2 : 1;
        await Until(() => Model.OpenMinutes.Current == minutes && MinutesLabel.Text == $"{minutes} min remaining"
            && Rows.Count == 3 && Rows[proof].Task.Key == "studio-proof" && Tasks.TryGetElement(2) != null,
            $"Agenda at {minutes} minutes");
        Shell.UpdateLayout();
        Require(Heading == "Agenda" && Model.Selection.Current == Workspace.Studio, "Studio agenda");
        Require(Rows.Count(row => row.Appointment.Conflict) == (done ? 2 : 3), "shared conflict flags");
        for (int i = 0; i < 3; i++)
        {
            var label = ((TextBlock)RowAt(i).FindName("TaskTitle")).Text;
            Require(label == Rows[i].Task.Title && (i != proof || label == "Check the proof")
                && DoneAt(i).IsChecked == (i == proof && done), $"rendered row {i} showed '{label}'");
        }
    }

    internal async Task CheckPlanner(bool restart)
    {
        await Until(() => Model.Storage.Current == StoragePhase.Ready, "planner load");
        await CheckAgenda(restart);
        if (!restart)
        {
            new CheckBoxAutomationPeer(DoneAt(1)).Toggle();
            await CheckAgenda(true);
            await Until(() => StorageLabel.Text == "Changes saved", "write before exit");
            return;
        }

        long id = Rows[2].Task.MountId;
        using var task = OahuScreens.Resolve<ITaskDetailViewModel>(id)!;
        new ButtonAutomationPeer(TitleAt(2)).Invoke();
        await Until(() => Editor?.IsLoaded == true, "mounted task editor");
        var editor = Editor!;
        Require(ReferenceEquals(task.ViewModel, editor.Model) && editor.Refreshes == 1
            && ((TextBox)editor.FindName("Draft")).Text == "Check the proof", "same mounted detail and replay");
        new ButtonAutomationPeer((Button)editor.FindName("Completion")).Invoke();
        await CheckAgenda(false);
        await Until(() => StorageLabel.Text == "Changes saved", "reopen saved");
        var closedTitle = (TextBox)editor.FindName("Draft");
        editor.Hide();
        await Until(() => Editor == null, "closing editor");
        var refreshes = editor.Refreshes;
        var detail = task.ViewModel;
        Require(detail.Phase.Current == EditPhase.Idle, "draft discarded");
        detail.BeginEdit();
        detail.DraftTitle.Edit("Detached draft");
        detail.DraftMinutes.Edit(90);
        await Task.Yield();
        Require(detail.HasChanges.Current && detail.CanSave.Current && editor.Refreshes == refreshes,
            "closed editor received a draft change");
        Require(closedTitle.Text == "Check the proof", "closed text box received a draft change");
        detail.Discard();
        await Task.Yield();
        Require(editor.Refreshes == refreshes, "closed editor received discard");
        await CheckFavorites();
    }

    private static async Task CheckComposition(TaskEditor editor)
    {
        var box = (TextBox)editor.FindName("Draft");
        var title = editor.Model.DraftTitle;
        await TextInput.Focus(box);
        box.SelectAll();
        TextInput.TypeText("marked", composing: true);
        await Task.Yield();
        Require(!editor.IsPrimaryButtonEnabled && box.Text == "marked" && title.Current == "Prepare beds",
            "save blocked while the input method owns the title");
        title.Edit("External title");
        await Task.Yield();
        Require(!editor.IsPrimaryButtonEnabled && box.Text == "marked", "external update left marked text intact");
        TextInput.TypeText(null, composing: true);
        await Task.Yield();
        Require(editor.IsPrimaryButtonEnabled && box.Text == "External title" && title.Current == box.Text,
            "external title won at commit and save resumed");

        box.SelectAll();
        TextInput.TypeText("Prepare beds", composing: true);
        await Task.Yield();
        Require(!editor.IsPrimaryButtonEnabled && title.Current == "External title", "second composition");
        TextInput.TypeText(null, composing: true);
        await Task.Yield();
        Require(editor.IsPrimaryButtonEnabled && title.Current == "Prepare beds" && box.Text == title.Current,
            "committed title ready to save");
    }

    private async Task CheckFavorites()
    {
        WorkspacePicker.SelectedIndex = (int)Workspace.Home;
        Sections.SelectedIndex = 1;
        Search.Text = "soil";
        await Until(() => Rows.Count == 1 && Rows[0].Task.Key == "home-soil", "filtered Home tasks");
        Shell.UpdateLayout();
        var id = Rows[0].Task.MountId;
        new ButtonAutomationPeer((Button)RowAt(0).FindName("StarTask")).Invoke();
        await Until(() => Rows[0].Task.IsFavorite && StorageLabel.Text == "Changes saved", "favorite");
        Search.Text = "";
        Sections.SelectedIndex = 2;
        Shell.UpdateLayout();
        Require(Rows.Count == 1 && Rows[0].Task.MountId == id, "favorite kept its task mount");
        Search.Text = "no matching favorite";
        await Until(() => Rows.Count == 0, "search hides the favorite");
        Search.Text = "";
        await Until(() => Rows.Count == 1 && Rows[0].Task.Key == "home-soil" && Rows[0].Task.MountId == id
            && Tasks.TryGetElement(0) != null, "clearing search restores the same mounted task");
        new ButtonAutomationPeer(TitleAt(0)).Invoke();
        await Until(() => Editor?.IsLoaded == true, "favorite editor");
        var editor = Editor!;
        Require(editor.Refreshes == 1, "one initial editor refresh");
        editor.ChangeDraft();
        await Until(() => editor.IsPrimaryButtonEnabled, "save enabled");
        Require(editor.Refreshes == 2, "one refresh for both edits and their derived states");
        await CheckComposition(editor);
        editor.ClickSave();
        await Until(() => editor.PrimaryButtonText == "Retry" && editor.IsPrimaryButtonEnabled, "failed save");
        Require(editor.Model.DraftTitle.Current == "Prepare beds" && Rows[0].Task.Title == "Prepare the soil"
            && MinutesLabel.Text == "120 min remaining", "failed save kept the draft separate");
        editor.ClickSave();
        await Until(() => Editor == null && Rows[0].Task.Title == "Prepare beds"
            && MinutesLabel.Text == "135 min remaining" && StorageLabel.Text == "Changes saved", "saved retry");

        WorkspacePicker.SelectedIndex = (int)Workspace.Studio;
        Sections.SelectedIndex = 0;
        await CheckAgenda(false);
    }
}

public sealed partial class TaskEditor
{
    internal void ChangeDraft()
    {
        Draft.Text = "Prepare beds";
        Minutes.Value = 75;
        FailNext.IsChecked = true;
    }

    internal void ClickSave() => new ButtonAutomationPeer((Button)GetTemplateChild("PrimaryButton")).Invoke();
}
