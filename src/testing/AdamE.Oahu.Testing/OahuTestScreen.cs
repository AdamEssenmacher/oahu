using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A real screen of a view model, opened by <see cref="OahuTestLoop.Open{TContract}"/>, with a stand-in for the native
/// side, and the <see cref="Model"/> that side sees.
/// </summary>
/// <remarks>
/// <para>
/// The screen is the core's own: the exporter registered for the contract, an owned screen, its close and its teardown
/// order. The stand-in subscribes every stream as the screen is created and keeps what crosses: every value the test
/// reads from <see cref="Model"/> or <see cref="Received{T}"/> was decoded from the bytes the exporter sent, and every
/// argument the test passes is encoded inside the native call that runs the member.
/// </para>
/// <para>
/// It is not a native runtime: it has no event buffering, change tracking or UI timing of its own. Those are tested by
/// the native runtimes' own tests.
/// </para>
/// </remarks>
/// <typeparam name="TContract">The contract interface.</typeparam>
public sealed class OahuTestScreen<TContract> : IDisposable
    where TContract : class
{
    private readonly OahuTestLoop _loop;
    private readonly OahuScreen<TestConnection> _screen;
    private readonly TestConnection _connection;

    internal OahuTestScreen(OahuTestLoop loop, OahuScreen<TestConnection> screen, TestConnection connection, TContract model)
    {
        _loop = loop;
        _screen = screen;
        _connection = connection;
        Model = model;
    }

    /// <summary>What the native side sees, in the contract's own types.</summary>
    /// <remarks>
    /// <para>
    /// A state, an editable and a keyed list hold the value or rows that crossed last, from the replay on, so a state's
    /// <see cref="IOahuState{T}.Current"/> has its value as soon as the screen is open. Each message is checked and
    /// applied as it arrives. A keyed list's batch is checked against the rows as a native runtime checks it, and is
    /// applied whole, or refused whole as a fault of the loop's. A message that cannot be read is a fault too. The
    /// streams take no observers: <c>Subscribe</c> throws a <see cref="NotSupportedException"/>. Read what crossed with
    /// <see cref="Received{T}"/>.
    /// </para>
    /// <para>
    /// An edit and a method run their member through the exporter in a native call, as
    /// <see cref="OahuTestLoop.RunAsNativeCall(Action)"/> runs code, so outside a run each is a run of its own. An edit
    /// returns once its settled value has crossed. A method that returns a <see cref="Task"/> is run awaited: its task
    /// ends, and never fails, once the call has completed, after what the method changed before it ended has crossed,
    /// or once the screen closes. Its <see cref="CancellationToken"/>, if it takes one, cancels the call in a later pass
    /// of the test loop, and the task still ends when the call does. Give such a call to
    /// <see cref="OahuTestLoop.Run(Func{Task})"/>, which waits for it.
    /// </para>
    /// <para>
    /// What an edit or a method changed crosses as the outermost native call ends. So one made inside
    /// <see cref="OahuTestLoop.RunAsNativeCall(Action)"/>, or from code the core is already running, can return, and a
    /// task already be complete, before its changes have crossed. Read the model once that outer call has returned.
    /// </para>
    /// <para>
    /// After the close, the model keeps the last values that crossed. A member called then runs nothing, and a method
    /// that returns a <see cref="Task"/> returns one already complete.
    /// </para>
    /// </remarks>
    public TContract Model { get; }

    /// <summary>Everything that crossed on a stream of <see cref="Model"/> since the screen opened, in order.</summary>
    /// <remarks>
    /// For a state or an editable, each value from the replay on; for events, each occurrence; for a keyed list, each
    /// batch from the replay on. The list is a copy, taken now, and it can still be read after the close.
    /// </remarks>
    /// <typeparam name="T">The stream's values, or a keyed list's batches.</typeparam>
    /// <param name="stream">Selects the stream from the model, as in <c>model =&gt; model.Status</c>.</param>
    /// <returns>What crossed on the stream.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentException">The selector returns something other than a stream of this screen's model.</exception>
    public IReadOnlyList<T> Received<T>(Func<TContract, IObservable<T>> stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return _connection.Stream<T>(stream(Model))?.Received() ?? throw new ArgumentException(
            "The selector must return a stream of this screen's Model, as in model => model.Status.", nameof(stream));
    }

    /// <summary>Whether the screen has closed: its native close has run.</summary>
    public bool IsClosed => _connection.IsClosed;

    /// <summary>Closes the screen as a host does: the native side, then the exporter, then the owned resource.</summary>
    /// <remarks>
    /// Call it on the test loop's thread. Inside a native call the close waits for a later pass of the test loop, as
    /// any screen's does; if the test loop ends first, its end closes the screen. The close cancels the screen's token
    /// and each awaited call's token, and returns every call still waiting. A second call does nothing.
    /// </remarks>
    public void Close() => _loop.CloseScreen(_screen, _connection);

    /// <summary>Closes the screen, as <see cref="Close"/> does.</summary>
    public void Dispose() => Close();
}
