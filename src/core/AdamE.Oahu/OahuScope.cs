using System.Runtime.ExceptionServices;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// What a view model's screen holds for it until the screen closes: the child mounts and other resources the view
/// model adds.
/// </summary>
/// <remarks>
/// <para>
/// A host creates the scope with an <see cref="OahuScopeOwner"/>, runs the code that builds the view model with
/// <see cref="OahuScopeOwner.Build{TViewModel}"/>, which hands it the scope, and gives the owner to the screen as its
/// owned resource. The screen closes the scope last, after its exporter. A view model has no way to close its scope.
/// </para>
/// <para>
/// When the scope closes, it disposes the view model first, if it is <see cref="IDisposable"/>, and then each resource
/// it holds once, newest first, those added after the view model was built included. A resource held more than once,
/// such as a view model that added itself, is disposed once, at its newest place. A mount that has closed is forgotten
/// as later resources are added, so a view model retires a child early by disposing its mount.
/// </para>
/// </remarks>
public sealed class OahuScope
{
    private const string AddOffThreadMessage =
        "A resource was added to a scope off its loop's thread. A scope is used only on the thread of the loop it " +
        "belongs to: the UI thread.";

    private const string BuildOffThreadMessage =
        "A scope's view model was built off its loop's thread. A scope is used only on the thread of the loop it " +
        "belongs to: the UI thread.";

    // The held count at which Add first looks for closed mounts to forget. After each look the next is at twice what
    // is left, so Add stays linear in all.
    internal const int FirstPrune = 16;

    private readonly OahuLoop _loop;

    // Oldest first. Null once the close has begun.
    private List<IDisposable>? _held = [];
    private int _pruneAt = FirstPrune;

    // The view model Build returned, if it is disposable. The close disposes it first.
    private IDisposable? _viewModel;

    // Whether Build has returned a view model, or is running its factory.
    private bool _built;
    private bool _building;

    internal OahuScope(OahuLoop loop) => _loop = loop;

    // How many resources the scope holds now.
    internal int HeldCount => _held?.Count ?? 0;

    /// <summary>Holds <paramref name="resource"/> until the scope closes, on the UI thread.</summary>
    /// <typeparam name="T">The resource's type.</typeparam>
    /// <param name="resource">The resource, such as a child screen's <see cref="OahuMount"/>.</param>
    /// <returns><paramref name="resource"/>.</returns>
    /// <remarks>
    /// The scope disposes the resource once when it closes, after the view model, unless it is a mount that has closed
    /// before then, which the scope forgets. A resource added more than once is disposed once, at the place of its
    /// newest addition. Once the close has begun, including inside a held resource's own disposal, this disposes
    /// <paramref name="resource"/> and then throws; if that disposal throws, its exception is thrown instead. A call on
    /// another thread is a fault: it is reported to the loop's host, the caller is thrown an
    /// <see cref="OahuFaultException"/>, and nothing is held.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="resource"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">The scope's close has begun.</exception>
    /// <exception cref="OahuFaultException">The call was made off the UI thread.</exception>
    public T Add<T>(T resource) where T : class, IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        _loop.CheckThread(AddOffThreadMessage);
        if (_held is not { } held)
        {
            resource.Dispose();
            throw new ObjectDisposedException(nameof(OahuScope), "The scope has begun to close and takes no resource.");
        }

        if (held.Count >= _pruneAt)
        {
            held.RemoveAll(static each => each is OahuMount { State: OahuMountState.Closed });
            _pruneAt = Math.Max(FirstPrune, held.Count * 2);
        }

        held.Add(resource);
        return resource;
    }

    // The owner's Build, as OahuScopeOwner.Build describes it.
    internal TViewModel Build<TViewModel>(Func<OahuScope, TViewModel> factory) where TViewModel : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        _loop.CheckThread(BuildOffThreadMessage);
        if (_held is null)
        {
            throw new ObjectDisposedException(
                nameof(OahuScope), "The scope has begun to close and builds no view model.");
        }
        if (_built || _building)
            throw new InvalidOperationException("The scope's view model has been built already. A scope has one.");

        TViewModel? viewModel;
        _building = true;
        try
        {
            viewModel = factory(this);
        }
        finally
        {
            _building = false;
        }

        if (viewModel is null)
            throw new InvalidOperationException("The factory returned no view model.");
        _built = true;
        if (_held is null)
        {
            (viewModel as IDisposable)?.Dispose();
            throw new ObjectDisposedException(
                nameof(OahuScope), "The scope began to close while its view model was built, and keeps none.");
        }

        _viewModel = viewModel as IDisposable;
        return viewModel;
    }

    // The owner's close, as OahuScopeOwner.Dispose describes it.
    internal void Close()
    {
        try
        {
            _loop.CheckThread("A scope was closed off its loop's thread. A scope is closed on the UI thread.");
        }
        catch (OahuFaultException)
        {
            return;
        }

        if (_held is not { } held)
            return;

        _held = null;
        // The view model goes last in the list, so the walk, newest first, disposes it first.
        if (_viewModel is { } viewModel)
            held.Add(viewModel);
        _viewModel = null;
        var disposed = new HashSet<IDisposable>(held.Count, ReferenceEqualityComparer.Instance);
        List<Exception>? failures = null;
        for (var index = held.Count - 1; index >= 0; index--)
        {
            // A resource held more than once is disposed once, at its newest place.
            if (!disposed.Add(held[index]))
                continue;
            try
            {
                held[index].Dispose();
            }
            catch (Exception failure)
            {
                // A fault the loop has reported already is not a failure too, as in a screen's teardown.
                if (!_loop.HasReported(failure))
                    (failures ??= []).Add(failure);
            }
        }

        if (failures is null)
            return;
        if (failures.Count == 1)
            ExceptionDispatchInfo.Throw(failures[0]);
        throw new AggregateException("Closing the scope failed.", failures);
    }
}
