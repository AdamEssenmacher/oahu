using System.Text.Json;
using AdamE.Oahu;

namespace ReferenceApp;

public sealed partial class Gallery
{
    private readonly PlannerStore? _store;
    private readonly StateSource<StoragePhase> _storage = new(StoragePhase.Loading);
    private long _revision;
    private bool _loaded;
    private Task<PlannerDocument>? _read;
    private int _readers;

    public IOahuState<StoragePhase> Storage => _storage;
    public IOahuKeyedList<AgendaRow> StudioAgenda => _studio.Appointments;
    public IOahuKeyedList<AgendaRow> HomeAgenda => _home.Appointments;
    public IOahuState<int> OpenMinutes { get; }
    public void ToggleCompleted(string key) => Current.ToggleCompleted(key);

    public Task LoadPlanner(CancellationToken cancellation) => OpenPlanner(false, cancellation);

    public Task RecoverPlanner(CancellationToken cancellation) =>
        _storage.Current == StoragePhase.InvalidPlanner && _readers == 0
            ? OpenPlanner(true, cancellation) : Task.CompletedTask;

    private async Task OpenPlanner(bool recover, CancellationToken cancellation)
    {
        if (_loaded) return;
        cancellation.ThrowIfCancellationRequested();
        // OpenAsync advances the store's conflict baseline. Overlapping callers must
        // restore that same document even if another activity writes in between.
        _readers++;
        _storage.Set(StoragePhase.Loading);
        PlannerDocument document;
        try
        {
            document = _store is null ? PlannerDocument.Example() : await (_read ??= _store.OpenAsync(recover));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            if (!cancellation.IsCancellationRequested && !_loaded)
                _storage.Set(error is JsonException or InvalidDataException
                    ? StoragePhase.InvalidPlanner : StoragePhase.ReadFailed);
            return;
        }
        finally
        {
            // A cancelled caller cannot abandon the read another caller still needs.
            if (--_readers == 0) _read = null;
        }
        cancellation.ThrowIfCancellationRequested();
        if (_loaded) return;
        _studio.Restore(document.Studio);
        _home.Restore(document.Home);
        RelaunchProbe.Snapshot("board", _home.Snapshot());
        var row = _home.Tasks.Items.FirstOrDefault(t => t.Key == "home-seedlings");
        RelaunchProbe.Write($"source {RelaunchProbe.Title(row?.Title)} favorite={row?.IsFavorite}");
        _loaded = true;
        _storage.Set(StoragePhase.Ready);
    }

    private void Changed() => _ = SaveSnapshot();

    public Task RetryWrite() => _storage.Current == StoragePhase.WriteFailed ? SaveSnapshot() : Task.CompletedTask;

    private async Task SaveSnapshot()
    {
        if (_store is null || !_loaded || _storage.Current == StoragePhase.Conflict) return;
        long revision = ++_revision;
        _storage.Set(StoragePhase.Saving);
        var result = StoragePhase.Saved;
        try
        {
            await _store.SaveAsync(new PlannerDocument(1, _studio.Snapshot(), _home.Snapshot()));
        }
        catch (PlannerStore.ConflictException)
        {
            result = StoragePhase.Conflict;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            result = StoragePhase.WriteFailed;
        }
        // A previous write finishing must never clear a newer pending write or failure.
        if (revision == _revision) _storage.Set(result);
    }
}
