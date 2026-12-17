using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// The native side of a test screen: it connects its sink as the screen is created and subscribes every stream in
/// order, checks and applies each message as it arrives, and runs members and edits in a native call with their
/// arguments encoded. No test code runs while a message is applied.
/// </summary>
/// <remarks>
/// A message that does not decode, a batch that breaks a rule, a missing replay, a completion of no waiting call and an
/// argument that cannot be written are faults, which the connection reports to the exporter as a native connection
/// does; from then on, and once the screen has closed, it applies nothing and runs nothing. Closing the screen and a
/// fault return every call still waiting.
/// </remarks>
[RequiresDynamicCode("Creates client streams and the model's proxy of types made at run time.")]
[RequiresUnreferencedCode("Creates client streams and the model's proxy by reflection.")]
internal sealed class TestConnection : IOahuScreenProvider<TestConnection>, IOahuSink
{
    private readonly OahuTestLoop _loop;
    private readonly ScreenContract _contract;
    private readonly ClientStream[] _streams;
    private readonly bool[] _received;
    private readonly List<int> _subscribed = [];
    private readonly Dictionary<long, Waiting> _waiting = [];
    private readonly Action _closed;
    private OahuExporter? _exporter;
    private bool _faulted;
    private long _lastCall;

    public TestConnection(OahuTestLoop loop, ScreenContract contract, Action closed)
    {
        _loop = loop;
        _contract = contract;
        _closed = closed;
        _streams = [.. contract.Streams.Select(stream => (ClientStream)Activator.CreateInstance(stream.Client, this, stream)!)];
        _received = new bool[_streams.Length];
    }

    public bool IsClosed { get; private set; }

    ulong IOahuScreenProvider<TestConnection>.ContractHash => _contract.Model.Hash;

    /// <summary>The model the test reads: a proxy of the contract interface over this connection.</summary>
    public object CreateModel(Type contract)
    {
        var model = DispatchProxy.Create(contract, typeof(ModelProxy));
        ((ModelProxy)model).Connection = this;
        return model;
    }

    TestConnection IOahuScreenProvider<TestConnection>.CreateScreen(OahuExporter exporter)
    {
        _exporter = exporter;
        exporter.Connect(this);
        foreach (var stream in _contract.Model.Streams)
        {
            if (_faulted || _loop.Loop.GetFirstFault() is not null)
                break;

            _subscribed.Add(stream.Number);
            exporter.Subscribe(stream.Number);

            if (stream.Kind != StreamKind.Events && !_received[stream.Number] && !_faulted &&
                _loop.Loop.GetFirstFault() is null)
            {
                Fault(Invariant($"Stream {stream.Number}, {stream.Name}, sent no value when it was subscribed."));
            }
        }

        return this;
    }

    /// <summary>
    /// The native close: unsubscribes the streams, lets go of the exporter, and with it the view model, and returns
    /// waiting calls.
    /// </summary>
    public void Close()
    {
        if (IsClosed)
            return;

        IsClosed = true;
        try
        {
            foreach (var stream in _subscribed)
                _exporter!.Unsubscribe(stream);
        }
        finally
        {
            _exporter = null;
            try
            {
                ReturnAll();
            }
            finally
            {
                _closed();
            }
        }
    }

    /// <summary>The stream a selector of the test's returned, if it is one of this connection's.</summary>
    internal IReceived<T>? Stream<T>(object? stream) =>
        stream is ClientStream client && client.Connection == this ? client as IReceived<T> : null;

    // What the proxy runs for each of the interface's methods.
    internal object? Invoke(MethodInfo method, object?[]? args)
    {
        var binding = _contract.Calls[method];
        if (binding.Stream is { } stream)
            return _streams[stream];

        var member = _contract.Members[binding.Member!.Value];
        var value = member.Codec is null ? null : args![0];
        var token = member.TakesToken ? (CancellationToken)args![^1]! : default;
        return Call(member.Model.Number, value, token);
    }

    /// <summary>
    /// Runs a member in a native call, with its argument encoded. A method that returns a task is run awaited, and its
    /// task ends when the call completes or the screen closes; its token, if the method takes one, cancels the call in a
    /// later pass. After the close or a fault it runs nothing, and a task is complete. An argument that cannot be
    /// written is a fault raised in the native call, so outside a run the call throws it.
    /// </summary>
    internal Task? Call(int number, object? value, CancellationToken token)
    {
        var member = _contract.Members[number];
        if (IsClosed || _faulted)
            return member.Model.ReturnsTask ? Task.CompletedTask : null;

        var exporter = _exporter!;
        if (!member.Model.ReturnsTask)
        {
            _loop.RunAsNativeCall(() =>
            {
                if (Encode(member, value) is { } argument)
                    exporter.Run(number, argument);
            });
            return null;
        }

        long? waitingCall = null;
        var waiting = new Waiting();
        var completesLater = false;
        try
        {
            // RunAsNativeCall refuses a call on another thread, so nothing of this connection changes before it runs
            // this. The call waits before it is made, as the native side registers it before it calls the port. The
            // token is watched in here: outside a run, queued work runs before RunAsNativeCall returns, and a method
            // that always has some would never be cancelled.
            _loop.RunAsNativeCall(() =>
            {
                var call = ++_lastCall;
                _waiting.Add(call, waiting);
                waitingCall = call;
                completesLater = Encode(member, value) is { } argument && !exporter.RunAwaited(number, call, argument);
                if (completesLater && token.CanBeCanceled && _waiting.ContainsKey(call))
                    waiting.Cancellation = token.Register(() => _loop.Post(() => Cancel(call)));
            });
        }
        catch
        {
            if (waitingCall is { } made)
                Return(made);
            throw;
        }

        if (!completesLater)
            Return(waitingCall!.Value);

        return waiting.Completion.Task;
    }

    void IOahuSink.Receive(int stream, ReadOnlySpan<byte> message)
    {
        if (IsClosed || _faulted)
            return;

        if ((uint)stream >= (uint)_streams.Length || !_subscribed.Contains(stream))
        {
            Fault(Invariant($"A message arrived for stream {stream}, which is not open."));
            return;
        }

        var model = _contract.Streams[stream].Model;
        var first = !_received[stream];
        _received[stream] = true;
        string? refused;
        try
        {
            refused = _streams[stream].Receive(message, first);
        }
        catch (Exception malformed)
        {
            Fault(Invariant($"Stream {stream}, {model.Name}: its message could not be read. ") + malformed.Message, malformed);
            return;
        }

        if (refused is not null)
            Fault(refused);
    }

    void IOahuSink.Complete(long call)
    {
        if (IsClosed || _faulted)
            return;

        if (!_waiting.ContainsKey(call))
        {
            Fault(Invariant($"A completion arrived for call {call}, which is not waiting."));
            return;
        }

        Return(call);
    }

    // The argument's message, or null once its refusal is reported as a fault.
    private byte[]? Encode(MemberBinding member, object? value)
    {
        try
        {
            return member.Codec?.WriteMessage(value) ?? [];
        }
        catch (Exception refused)
        {
            Fault(Invariant($"Member {member.Model.Number}, {member.Model.Name}: its argument could not be written. ") +
                refused.Message, refused);
            return null;
        }
    }

    // A cancel in a later pass, once, for a call that is still waiting on an open screen.
    private void Cancel(long call)
    {
        if (!IsClosed && !_faulted && _waiting.ContainsKey(call))
            _exporter!.Cancel(call);
    }

    private void Return(long call)
    {
        if (_waiting.Remove(call, out var waiting))
            waiting.Return();
    }

    private void ReturnAll()
    {
        var calls = _waiting.Values.ToList();
        _waiting.Clear();
        foreach (var waiting in calls)
            waiting.Return();
    }

    private void Fault(string message, Exception? cause = null)
    {
        if (_faulted)
            return;

        _faulted = true;
        ReturnAll();
        if (cause is null)
            _exporter!.ReportFault(message);
        else
            _exporter!.ReportFault(message, cause);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed class Waiting
    {
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenRegistration Cancellation { get; set; }

        public void Return()
        {
            Cancellation.Dispose();
            Completion.TrySetResult();
        }
    }
}

/// <summary>The model a test screen gives: each call of the contract interface goes to its connection.</summary>
[RequiresDynamicCode("Is created as a proxy of a contract interface at run time.")]
[RequiresUnreferencedCode("Is created as a proxy of a contract interface by reflection.")]
internal class ModelProxy : DispatchProxy
{
    internal TestConnection Connection { get; set; } = null!;

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Connection.Invoke(targetMethod!, args);
}
