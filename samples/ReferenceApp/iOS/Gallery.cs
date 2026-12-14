using AdamE.Oahu;

namespace ReferenceApp;

// The scene owns the registrations. A visit can end while another tab still displays the same task.
internal sealed partial class Gallery : IGalleryViewModel, IDisposable
{
    private readonly List<OahuMount> _mounts = [];

    private readonly TaskBoard _studio = new("studio", MountTask);
    private readonly TaskBoard _home = new("home", MountTask);
    private TaskBoard Current => Selection.Current == Workspace.Studio ? _studio : _home;

    private static OahuMount MountTask(ITaskDetailViewModel task) => OahuScreens.Mount<ITaskDetailViewModel>(task);

    public Gallery()
    {
        try
        {
            var studioInbox = Register(OahuScreens.Mount<IInboxViewModel>(new Inbox(_studio.Add)));
            var homeInbox = Register(OahuScreens.Mount<IInboxViewModel>(new Inbox(_home.Add)));
            InboxId = OahuState.Derive(Selection, choice =>
                choice == Workspace.Studio ? studioInbox.Current : homeInbox.Current);
            DigestId = Register(OahuScreens.Mount<IDigestViewModel>(new DigestAdapter(_settings)));
            CounterId = Register(OahuScreens.Mount<ICounterViewModel>(new Counter()));
            _studio.Add("Check the proof", "proof");
            _studio.Add("Review illustrations", "illustrations");
            _studio.Add("Update references", "references");
            _home.Add("Choose seedlings", "seedlings");
            _home.Add("Prepare the soil", "soil");
            CanUndoDelete = OahuState.Derive(Selection, _studio.CanUndoDelete, _home.CanUndoDelete,
                (workspace, studio, home) => workspace == Workspace.Studio ? studio : home);
            Project = OahuState.Derive(Selection, choice => choice == Workspace.Studio ? "Field guide" : "Garden");
            EditingId = Register(OahuScreens.Mount<IEditingViewModel>(new Editing()));
            ControlsId = Register(OahuScreens.Mount<IControlsViewModel>(new Controls()));
            LoadsId = Register(OahuScreens.Mount<ILoadsViewModel>(new Loads()));
            PasswordFormId = Register(OahuScreens.Mount<IPasswordFormViewModel>(new PasswordForm()));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private StateSource<long> Register(OahuMount mount)
    {
        _mounts.Add(mount);
        return new StateSource<long>(mount.Id);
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

    public void Dispose()
    {
        _studio.Dispose();
        _home.Dispose();
        foreach (var mount in _mounts)
            mount.Dispose();
        _mounts.Clear();
    }
}
