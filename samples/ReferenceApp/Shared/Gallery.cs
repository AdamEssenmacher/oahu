using AdamE.Oahu;

namespace ReferenceApp;

public interface IChildScreens
{
    OahuMount Mount<[AdamE.Oahu.Hosting.OahuContractLookup] T>(T model) where T : class;
}

public sealed partial class Gallery : IGalleryViewModel
{
    private readonly TaskBoard _studio;
    private readonly TaskBoard _home;
    private TaskBoard Current => Selection.Current == Workspace.Studio ? _studio : _home;

    public Gallery(IChildScreens children, string? plannerPath)
    {
        static StateSource<long> Id(OahuMount mount) => new(mount.Id);
        OahuMount MountTask(ITaskDetailViewModel task) => children.Mount(task);

        _store = plannerPath is null ? null : new PlannerStore(plannerPath);

        _studio = new("studio", MountTask, Changed);
        _home = new("home", MountTask, Changed);
        var studioInbox = Id(children.Mount<IInboxViewModel>(new Inbox(_studio.Add)));
        var homeInbox = Id(children.Mount<IInboxViewModel>(new Inbox(_home.Add)));
        InboxId = OahuState.Derive(Selection, choice =>
            choice == Workspace.Studio ? studioInbox.Current : homeInbox.Current);
        DigestId = Id(children.Mount<IDigestViewModel>(new DigestAdapter(_settings)));
        CounterId = Id(children.Mount<ICounterViewModel>(new Counter()));
        OpenMinutes = OahuState.Derive(Selection, _studio.OpenMinutes, _home.OpenMinutes,
            (workspace, studio, home) => workspace == Workspace.Studio ? studio : home);
        CanUndoDelete = OahuState.Derive(Selection, _studio.CanUndoDelete, _home.CanUndoDelete,
            (workspace, studio, home) => workspace == Workspace.Studio ? studio : home);
        Project = OahuState.Derive(Selection, choice => choice == Workspace.Studio ? "Field guide" : "Garden");
        EditingId = Id(children.Mount<IEditingViewModel>(new Editing()));
        ControlsId = Id(children.Mount<IControlsViewModel>(new Controls()));
        LoadsId = Id(children.Mount<ILoadsViewModel>(new Loads()));
        PasswordFormId = Id(children.Mount<IPasswordFormViewModel>(new PasswordForm()));
    }

    public IOahuState<long> InboxId { get; }
    public IOahuState<long> EditingId { get; }
    public IOahuState<long> ControlsId { get; }
    public IOahuState<long> LoadsId { get; }
    public IOahuState<long> PasswordFormId { get; }
    public IOahuState<long> CounterId { get; }
    public IOahuEditable<Workspace> Selection { get; } = new EditableSource<Workspace>(Workspace.Studio);
    public IOahuState<string> Project { get; }
    public IOahuKeyedList<TaskRow> StudioTasks => _studio.Tasks;
    public IOahuKeyedList<TaskRow> HomeTasks => _home.Tasks;
    public void AddTask(string title) => Current.Add(title);
    public void MoveTask(TaskMove move) => Current.Move(move);
    public void ToggleTaskFavorite(string key) => Current.ToggleFavorite(key);
    public IOahuState<bool> CanUndoDelete { get; }
    public void UndoDelete() => Current.UndoDelete();
    public void DeleteTasks(OahuList<string> keys) => Current.Delete(keys);
}
