namespace AdamE.Oahu.Hosting;

/// <summary>Creates and closes an <see cref="OahuScope"/>, for a host.</summary>
/// <remarks>
/// A host creates the owner, hands <see cref="Scope"/> to the code that builds the view model, and gives the owner to
/// the screen as its owned resource, which the screen disposes last when it closes.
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

    /// <summary>The scope this owner closes. It may be read on any thread.</summary>
    public OahuScope Scope { get; }

    /// <summary>Closes the scope, on the UI thread: disposes each resource it holds once, newest first.</summary>
    /// <remarks>
    /// A resource that throws does not stop the rest. Once all are tried, this throws what was thrown: the one
    /// exception as itself, or an <see cref="AggregateException"/> of them in the order they were thrown. An exception
    /// the loop has already reported as a fault is left out, as it is from a screen's teardown failures. A second call
    /// does nothing. A call on another thread is a fault: it is reported to the loop's host, nothing is closed and
    /// nothing is thrown, and a later call on the UI thread still closes the scope.
    /// </remarks>
    public void Dispose() => Scope.Close();
}
