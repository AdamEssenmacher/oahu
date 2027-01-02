namespace AdamE.Oahu;

/// <summary>A view's use of a mounted screen. Release it on the UI thread after unsubscribing.</summary>
/// <remarks>
/// Obtain a separate lease for each view with <see cref="OahuScreens.Resolve{TContract}"/>. Closing the
/// mount prevents new lookups. Its scope or owned resource stays alive until all leases are released.
/// </remarks>
public sealed class OahuScreenLease<TContract> : IDisposable where TContract : class
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private TContract? _model;
    private Action? _release;

    internal OahuScreenLease(TContract model, Action release)
    {
        _model = model;
        _release = release;
    }

    /// <summary>The contract supplied to the mount, available until this lease is released.</summary>
    /// <exception cref="ObjectDisposedException">This lease was disposed.</exception>
    public TContract ViewModel => _model ?? throw new ObjectDisposedException(nameof(OahuScreenLease<TContract>));

    /// <summary>Releases this use once. The mount itself belongs to its creator.</summary>
    /// <exception cref="InvalidOperationException">The call is not on the thread that resolved the lease.</exception>
    public void Dispose()
    {
        if (_release is not { } release)
            return;
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("Release a screen on its UI thread.");
        _release = null;
        _model = null;
        release();
    }
}
