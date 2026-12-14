using AdamE.Oahu;

namespace ReferenceApp;

// The scene owns the registrations. A visit can end while another tab still displays the same task.
internal sealed class Gallery : IGalleryViewModel, IDisposable
{
    private readonly List<OahuMount> _mounts = [];

    public Gallery()
    {
        try
        {
            CounterId = Register(OahuScreens.Mount<ICounterViewModel>(new Counter()));
            var studio = new ProjectTask("Check the proof");
            var home = new ProjectTask("Choose seedlings");
            var proof = Register(OahuScreens.Mount<ITaskDetailViewModel>(studio));
            var seedlings = Register(OahuScreens.Mount<ITaskDetailViewModel>(home));

            Project = OahuState.Derive(Selection, choice => choice == Workspace.Studio ? "Field guide" : "Garden");
            TaskId = Selected(proof, seedlings);
            TaskTitle = Selected(studio.Title, home.Title);
            IsFavorite = Selected(studio.IsFavorite, home.IsFavorite);
            EditingId = Register(OahuScreens.Mount<IEditingViewModel>(new Editing()));
            ControlsId = Register(OahuScreens.Mount<IControlsViewModel>(new Controls()));
            PasswordFormId = Register(OahuScreens.Mount<IPasswordFormViewModel>(new PasswordForm()));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private IOahuState<T> Selected<T>(IOahuState<T> studio, IOahuState<T> home) =>
        OahuState.Derive(Selection, studio, home, (choice, first, second) =>
            choice == Workspace.Studio ? first : second);

    private StateSource<long> Register(OahuMount mount)
    {
        _mounts.Add(mount);
        return new StateSource<long>(mount.Id);
    }

    public IOahuState<long> EditingId { get; }
    public IOahuState<long> ControlsId { get; }
    public IOahuState<long> PasswordFormId { get; }
    public IOahuState<long> CounterId { get; }
    public IOahuState<long> TaskId { get; }
    public IOahuEditable<Workspace> Selection { get; } = new EditableSource<Workspace>(Workspace.Studio);
    public IOahuState<string> Project { get; }
    public IOahuState<string> TaskTitle { get; }
    public IOahuState<bool> IsFavorite { get; }

    public void Dispose()
    {
        foreach (var mount in _mounts)
            mount.Dispose();
        _mounts.Clear();
    }
}
