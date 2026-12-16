using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Analyzers.Model;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Testing;

/// <summary>
/// The native side of a test screen, as a generated model and its connection are: it connects its sink as the screen
/// is created and subscribes every stream in order, decodes each message as it arrives, applies messages in the order
/// they arrived, one at a time, and runs members and edits with their arguments encoded.
/// </summary>
/// <remarks>
/// A message that arrives while another is applied, as when an observer runs a member, is applied after it. A completion
/// takes its place among the messages, so a call returns after what the method changed before it ended. A message that
/// does not decode, a batch that breaks a rule, a missing replay and a completion of no waiting call are faults, which
/// the connection reports to the exporter as a native connection does; from then on, and once the screen has closed,
/// it applies nothing and runs nothing. Closing the screen and a fault return every call still waiting.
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
    private readonly Queue<Action> _pending = new();
    private readonly Dictionary<long, Waiting> _waiting = [];
    private readonly Action _closed;
    private OahuExporter? _exporter;
    private int? _subscribing;
    private bool _applying;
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

            _subscribing = stream.Number;
            try
            {
                _subscribed.Add(stream.Number);
                exporter.Subscribe(stream.Number);
            }
            finally
            {
                _subscribing = null;
            }

            if (stream.Kind != StreamKind.Events && !_received[stream.Number] && !_faulted &&
                _loop.Loop.GetFirstFault() is null)
            {
                Fault(Invariant($"Stream {stream.Number}, {stream.Name}, sent no value when it was subscribed."));
            }
        }

        return this;
    }

    /// <summary>The native close: ends each stream's observers, unsubscribes the streams, and returns waiting calls.</summary>
    public void Close()
    {
        if (IsClosed)
            return;

        IsClosed = true;
        _pending.Clear();
        try
        {
            foreach (var stream in _streams)
                stream.End();
            foreach (var stream in _subscribed)
                _exporter!.Unsubscribe(stream);
            ReturnAll();
        }
        finally
        {
            _closed();
        }
    }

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
    /// later pass. After the close or a fault it runs nothing, and a task is complete.
    /// </summary>
    internal Task? Call(int number, object? value, CancellationToken token)
    {
        var member = _contract.Members[number];
        var returnsTask = member.Model.ReturnsTask;
        if (IsClosed || _faulted)
            return returnsTask ? Task.CompletedTask : null;

        byte[] argument;
        try
        {
            argument = member.Codec?.WriteMessage(value) ?? [];
        }
        catch (Exception refused)
        {
            Fault(Invariant($"Member {number}, {member.Model.Name}: its argument could not be written. ") + refused.Message, refused);
            return returnsTask ? Task.CompletedTask : null;
        }

        var exporter = _exporter!;
        if (!returnsTask)
        {
            _loop.RunAsNativeCall(() => exporter.Run(number, argument));
            return null;
        }

        // Waiting before the call, as the native side registers it before it calls the port.
        var call = ++_lastCall;
        var waiting = new Waiting();
        _waiting.Add(call, waiting);
        var completesLater = false;
        _loop.RunAsNativeCall(() => completesLater = !exporter.RunAwaited(number, call, argument));
        if (!completesLater)
            Return(call);
        else if (token.CanBeCanceled && _waiting.ContainsKey(call))
            waiting.Cancellation = token.Register(() => _loop.Post(() => Cancel(call)));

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
        (Action? Apply, string? Refused) decoded;
        try
        {
            decoded = _streams[stream].Decode(message, first);
        }
        catch (Exception malformed)
        {
            Fault(Invariant($"Stream {stream}, {model.Name}: its message could not be read. ") + malformed.Message, malformed);
            return;
        }

        if (decoded.Refused is { } refused)
        {
            Fault(refused);
            return;
        }

        Apply(decoded.Apply!);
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

        Apply(() => Return(call));
    }

    /// <summary>
    /// Gives a new observer its first value in the order of applying: at once unless a message is being applied, and
    /// after it if one is. Once the screen has closed or faulted, at once.
    /// </summary>
    internal void Deliver(Action first)
    {
        if (IsClosed || _faulted)
            first();
        else
            Apply(first);
    }

    // Applies in arrival order, one at a time: what arrives while one is applied waits for it.
    private void Apply(Action apply)
    {
        _pending.Enqueue(apply);
        if (_applying)
            return;

        _applying = true;
        try
        {
            while (!IsClosed && !_faulted && _pending.TryDequeue(out var next))
                next();
        }
        catch
        {
            // What an observer threw leaves the sink, where it is a fault: nothing more is applied.
            _faulted = true;
            _pending.Clear();
            throw;
        }
        finally
        {
            _applying = false;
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
        _pending.Clear();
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
