namespace AdamE.Oahu.Hosting;

/// <summary>Creates and closes an <see cref="OahuScope"/>, for a host.</summary>
/// <remarks>
/// A host creates the owner, runs the code that builds the view model with <see cref="Build{TViewModel}"/>, and gives
/// the owner to the screen as its owned resource, which the screen disposes last when it closes. If the build fails,
/// the host disposes the owner.
/// </remarks>
public sealed class OahuScopeOwner : IDisposable
{
    /// <summary>Creates an owner whose scope belongs to the calling thread's loop.</summary>
    /// <exception cref="InvalidOperationException">The calling thread has no loop.</exception>
    public OahuScopeOwner()
    {
        var loop = OahuLoop.ForCurrentThread
            ?? throw new InvalidOperationException(
                "A scope must be created on a thread that has an Oahu loop, and this thread has none.");
        Scope = new OahuScope(loop);
    }

    // The scope this owner closes. A host reaches it only through Build, so the view model is always the scope's.
    internal OahuScope Scope { get; }

    /// <summary>
    /// Runs <paramref name="factory"/> with this owner's scope on the UI thread, and returns the view model it builds,
    /// which belongs to the scope from then on if it is <see cref="IDisposable"/>.
    /// </summary>
    /// <typeparam name="TViewModel">The view model's type.</typeparam>
    /// <param name="factory">Builds the view model, which adds what its screen holds to the scope.</param>
    /// <returns>The view model.</returns>
    /// <remarks>
    /// <para>
    /// The close disposes a disposable view model first, before every resource the scope holds, whenever each was
    /// added. A view model that the factory or the view model itself also added to the scope is disposed once.
    /// </para>
    /// <para>
    /// An owner runs one factory. A later call, or one from inside the factory, throws and runs no factory, whatever
    /// the first factory returned or threw. If the factory throws, its exception leaves as itself, and the scope stays
    /// open with what the factory added: the host disposes the owner, and decides where what the close throws goes. If
    /// the close begins while the factory runs, this disposes the view model the factory returns, if it is
    /// <see cref="IDisposable"/> and the close has not disposed it, and then throws; if that disposal throws, its
    /// exception is thrown instead. A call on another thread is a fault: it is reported to the
    /// loop's host, the caller is thrown an <see cref="OahuFaultException"/>, and no factory runs.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The factory returned null; or this owner has run a factory already, or is running it.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The scope's close began before the call or while the factory ran.
    /// </exception>
    /// <exception cref="OahuFaultException">The call was made off the UI thread.</exception>
    public TViewModel Build<TViewModel>(Func<OahuScope, TViewModel> factory) where TViewModel : class =>
        Scope.Build(factory);

    /// <summary>
    /// Closes the scope, on the UI thread: disposes the view model first, if it is <see cref="IDisposable"/>, and then
    /// each resource the scope holds once, newest first.
    /// </summary>
    /// <remarks>
    /// The order holds for every resource, one added after the view model was built included. A resource held more than
    /// once, such as a view model that also added itself, is disposed once. A resource that throws does not stop the
    /// rest. Once all are tried, this throws what was thrown: the one exception as itself, or an
    /// <see cref="AggregateException"/> of them in the order they were thrown. An exception the loop has already
    /// reported as a fault is left out, as it is from a screen's teardown failures. A second call does nothing. A call
    /// on another thread is a fault: it is reported to the loop's host, nothing is closed and nothing is thrown, and a
    /// later call on the UI thread still closes the scope.
    /// </remarks>
    public void Dispose() => Scope.Close();
}
