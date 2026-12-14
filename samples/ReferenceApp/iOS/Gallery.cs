using AdamE.Oahu;

namespace ReferenceApp;

// The scene owns the registrations. A visit can end while another tab still displays the same task.
internal sealed class Gallery : IGalleryViewModel, IDisposable
{
    private readonly ProjectTask _task = new();
    private readonly List<OahuMount> _mounts = [];

    public Gallery()
    {
        try
        {
            CounterId = Register(OahuScreens.Mount<ICounterViewModel>(new Counter()));
            TaskId = Register(OahuScreens.Mount<ITaskDetailViewModel>(_task));
            EditingId = Register(OahuScreens.Mount<IEditingViewModel>(new Editing()));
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

    public IOahuState<long> EditingId { get; }
    public IOahuState<long> PasswordFormId { get; }
    public IOahuState<long> CounterId { get; }
    public IOahuState<long> TaskId { get; }
    public IOahuState<string> TaskTitle => _task.Title;
    public IOahuState<bool> IsFavorite => _task.IsFavorite;

    public void Dispose()
    {
        foreach (var mount in _mounts)
            mount.Dispose();
        _mounts.Clear();
    }
}
