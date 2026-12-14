using AdamE.Oahu;

namespace ReferenceApp;

// The scene owns the registrations. A visit can end while another tab still displays the same task.
internal sealed class Gallery : IGalleryViewModel, IDisposable
{
    private readonly ProjectTask _task = new();
    private readonly OahuMount _counter;
    private readonly OahuMount _detail;

    public Gallery()
    {
        _counter = OahuScreens.Mount<ICounterViewModel>(new Counter());
        try
        {
            _detail = OahuScreens.Mount<ITaskDetailViewModel>(_task);
        }
        catch
        {
            _counter.Dispose();
            throw;
        }

        CounterId = new StateSource<long>(_counter.Id);
        TaskId = new StateSource<long>(_detail.Id);
    }

    public IOahuState<long> CounterId { get; }
    public IOahuState<long> TaskId { get; }
    public IOahuState<string> TaskTitle => _task.Title;
    public IOahuState<bool> IsFavorite => _task.IsFavorite;

    public void Dispose()
    {
        _detail.Dispose();
        _counter.Dispose();
    }
}
