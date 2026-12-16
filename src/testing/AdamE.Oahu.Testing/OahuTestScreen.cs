using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// A real screen of a view model, opened by <see cref="OahuTestLoop.Open{TContract}"/>, with a stand-in for the native
/// side, and the <see cref="Model"/> that side sees.
/// </summary>
/// <remarks>
/// <para>
/// The screen is the core's own: the exporter registered for the contract, an owned screen, its close and its teardown
/// order. The stand-in subscribes every stream as the screen is created, as a generated model does, and holds what
/// crosses: every value the test reads from <see cref="Model"/> was decoded from the bytes the exporter sent, and every
/// argument the test passes is encoded before the member runs.
/// </para>
/// <para>
/// After the close, the model keeps the last values that crossed. A member called then runs nothing, and a method
/// that returns a <see cref="Task"/> returns one already complete. Each observer was ended with
/// <see cref="IObserver{T}.OnCompleted"/> at the close, and one that subscribes later is given a state's value or a
/// keyed list's rows and then ended.
/// </para>
/// </remarks>
/// <typeparam name="TContract">The contract interface.</typeparam>
public sealed class OahuTestScreen<TContract> : IDisposable
    where TContract : class
{
    private readonly OahuScreen<TestConnection> _screen;
    private readonly TestConnection _connection;

    internal OahuTestScreen(OahuScreen<TestConnection> screen, TestConnection connection, TContract model)
    {
        _screen = screen;
        _connection = connection;
        Model = model;
    }

    /// <summary>What the native side sees, in the contract's own types.</summary>
    /// <remarks>
    /// <para>
    /// A state, an editable and a keyed list hold the value or rows that crossed last, from the replay on, so a state's
    /// <see cref="IOahuState{T}.Current"/> has its value as soon as the screen is open. Subscribing to one gives the
    /// observer that value, or the rows as a clear and an insert of each, and then each later one, once each and in
    /// order: at once, or, while another message is being applied, after it. Events give each occurrence that crosses
    /// while the observer is subscribed, and replay nothing. A delivery goes to the observers subscribed when it
    /// starts, and disposing a subscription stops delivery to it at once, as for the core's sources. The streams are
    /// not sources of the core's and bind to no loop.
    /// </para>
    /// <para>
    /// Messages are applied in the order they cross, one at a time: what crosses while an observer is being called, as
    /// when it calls a member, is applied after that observer's message. A keyed list's batch is checked against the
    /// rows as a native runtime checks it, and is applied whole, or refused whole as a fault of the loop's. A message
    /// that cannot be read is a fault too.
    /// </para>
    /// <para>
    /// An edit and a method run their member through the exporter in a native call, with their argument encoded, as
    /// <see cref="OahuTestLoop.RunAsNativeCall(Action)"/> runs code. An edit returns once its settled value has crossed,
    /// unless it was made while another message was being applied, when the settled value is applied after that one. A
    /// method that returns a <see cref="Task"/> is run awaited: its task ends, and never fails, once the call has
    /// completed, after what the method changed before it ended has crossed, or once the screen closes. Its
    /// <see cref="CancellationToken"/>, if it takes one, cancels the call in a later pass of the test loop, and the
    /// task still ends when the call does. Give such a call to <see cref="OahuTestLoop.Run(Func{Task})"/>, which waits
    /// for it.
    /// </para>
    /// </remarks>
    public TContract Model { get; }

    /// <summary>Whether the screen has closed: its native close has run.</summary>
    public bool IsClosed => _connection.IsClosed;

    /// <summary>Closes the screen as a host does: the native side, then the exporter, then the owned resource.</summary>
    /// <remarks>
    /// Call it on the test loop's thread. Inside a native call the close waits for a later pass of the test loop, as
    /// any screen's does. The close cancels the screen's token and each awaited call's token, and returns every call
    /// still waiting. A second call does nothing.
    /// </remarks>
    public void Close() => _screen.Dispose();

    /// <summary>Closes the screen, as <see cref="Close"/> does.</summary>
    public void Dispose() => Close();
}
