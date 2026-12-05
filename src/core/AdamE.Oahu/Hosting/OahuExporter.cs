using System.Globalization;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// The C# half of a screen's seam: it subscribes to a view model's streams for the native side and hands each value,
/// encoded, to the screen's <see cref="IOahuSink"/>.
/// </summary>
/// <remarks>
/// <para>
/// An exporter for a contract derives from it and says only which stream a number names, in
/// <see cref="OpenStream"/>. This class holds the rules.
/// </para>
/// <para>
/// It belongs to the loop of the thread that creates it, and is used on that thread only. No call the native side
/// makes throws: whatever goes wrong in <see cref="Connect"/>, <see cref="Subscribe"/> or <see cref="Unsubscribe"/>
/// is a fault, reported through the loop, and the call returns. A rule the exporter checks itself is reported as an
/// <see cref="OahuFaultException"/> whose message says which rule was broken.
/// </para>
/// <para>
/// Before an outermost call from the native side returns, the exporter runs a delivery turn, so that what the call
/// changed has reached the screen. A call is outermost when no other call across the seam is in progress on the
/// thread, in either direction, for any exporter, and no delivery turn is running. A call the native side makes while
/// it is receiving a message is not outermost: what it changes is delivered later in the turn already running.
/// </para>
/// </remarks>
public abstract class OahuExporter : IDisposable
{
    private const string OffThreadMessage =
        "An exporter was used on a thread other than its loop's. An exporter is used on the UI thread only.";

    private readonly OahuLoop _loop;
    private readonly Dictionary<int, Subscription> _subscriptions = [];
    private readonly Stack<OahuWriter> _writers = new();
    private IOahuSink? _sink;
    private Subscription? _opening;
    private bool _disposed;

    /// <summary>Creates an exporter that belongs to the calling thread's loop.</summary>
    /// <exception cref="InvalidOperationException">The calling thread has no loop.</exception>
    protected OahuExporter()
    {
        _loop = OahuLoop.ForCurrentThread
            ?? throw new InvalidOperationException(
                "An exporter must be created on a thread that has an Oahu loop, and this thread has none.");
    }

    /// <summary>How many streams are subscribed now.</summary>
    internal int SubscribedCount => _subscriptions.Count;

    /// <summary>Gives the exporter its screen's sink. Called once, before any stream is subscribed.</summary>
    /// <remarks>A second call, a null sink and a call after <see cref="Dispose()"/> are faults.</remarks>
    /// <param name="sink">The screen's sink.</param>
    public void Connect(IOahuSink sink)
    {
        if (!TryEnter(out var outermost))
            return;

        try
        {
            // A broken rule is thrown as the fault it is, for the catch below: the type says the rule is Oahu's, and
            // the default end of the app prints the message only of that type.
            if (sink is null)
                throw new OahuFaultException("The exporter was connected with a null sink. A screen has one sink.");
            if (_disposed)
                throw new OahuFaultException("The exporter was connected after it was disposed.");
            if (_sink is not null)
                throw new OahuFaultException("The exporter already has its sink. A screen has one sink.");

            _sink = sink;
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            _loop.ExitNativeCall(outermost);
        }
    }

    /// <summary>Subscribes the screen to a stream.</summary>
    /// <remarks>
    /// <para>
    /// A state, an editable and a keyed list replay during the call, as their streams say: the sink receives the
    /// current value, or the current rows as one batch, before the call returns. Events are not replayed.
    /// </para>
    /// <para>
    /// A stream has at most one subscription. These are faults, and subscribe nothing: a stream that is subscribed
    /// already, a number that names no stream, a call before <see cref="Connect"/> and a call after
    /// <see cref="Dispose()"/>.
    /// </para>
    /// </remarks>
    /// <param name="stream">The stream's number in its contract.</param>
    public void Subscribe(int stream)
    {
        if (!TryEnter(out var outermost))
            return;

        try
        {
            if (_disposed)
                throw new OahuFaultException($"Stream {Number(stream)} was subscribed after the exporter was disposed.");
            if (_sink is null)
                throw new OahuFaultException("The exporter has no sink yet. Connect it before subscribing.");
            if (_subscriptions.ContainsKey(stream))
                throw new OahuFaultException($"Stream {Number(stream)} is subscribed already.");

            // Registered before the stream is opened, so that the native side can unsubscribe during the replay.
            var subscription = new Subscription();
            _subscriptions.Add(stream, subscription);
            var outer = _opening;
            _opening = subscription;
            try
            {
                var opened = OpenStream(stream)
                    ?? throw new OahuFaultException(
                        $"OpenStream returned null for stream {Number(stream)}: the contract has no stream with that " +
                        "number, or the exporter opened nothing for it.");
                subscription.Opened(opened);
            }
            catch
            {
                if (_subscriptions.TryGetValue(stream, out var current) && ReferenceEquals(current, subscription))
                    _subscriptions.Remove(stream);
                subscription.Stop();
                throw;
            }
            finally
            {
                _opening = outer;
            }
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            _loop.ExitNativeCall(outermost);
        }
    }

    /// <summary>Ends the screen's subscription to a stream. Nothing more of that stream reaches the sink.</summary>
    /// <remarks>A stream that is not subscribed is left alone, also after <see cref="Dispose()"/>.</remarks>
    /// <param name="stream">The stream's number in its contract.</param>
    public void Unsubscribe(int stream)
    {
        if (!TryEnter(out var outermost))
            return;

        try
        {
            if (_subscriptions.Remove(stream, out var subscription))
                subscription.Stop();
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            _loop.ExitNativeCall(outermost);
        }
    }

    /// <summary>Ends the exporter: every stream still subscribed is unsubscribed, and nothing more reaches the sink.</summary>
    /// <remarks>
    /// The host disposes it after the native screen has closed. Streams that are still subscribed then are ended
    /// quietly. A second call does nothing. A call on another thread is a fault and ends nothing.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
            return;

        try
        {
            _loop.CheckThread(OffThreadMessage);
        }
        catch (OahuFaultException)
        {
            // Reported by the check.
            return;
        }

        GC.SuppressFinalize(this);
        _disposed = true;
        var subscriptions = _subscriptions.Values.ToArray();
        _subscriptions.Clear();
        foreach (var subscription in subscriptions)
        {
            try
            {
                subscription.Stop();
            }
            catch (Exception fault)
            {
                // The others are still ended.
                _loop.RaiseFault(fault);
            }
        }
    }

    /// <summary>Opens the stream a number names, with <see cref="Forward"/> or <see cref="ForwardList"/>.</summary>
    /// <param name="stream">The stream's number in its contract.</param>
    /// <returns>
    /// What <see cref="Forward"/> or <see cref="ForwardList"/> returned, or <see langword="null"/> when the number
    /// names no stream of the contract. <see cref="Subscribe"/> raises the fault for that.
    /// </returns>
    protected abstract IDisposable? OpenStream(int stream);

    /// <summary>Subscribes to a state, an editable or events, and sends each value it delivers to the sink.</summary>
    /// <remarks>
    /// Called from <see cref="OpenStream"/> only. A null <paramref name="source"/> or <paramref name="write"/> is a
    /// fault that names the stream, which <see cref="Subscribe"/> raises: a stream of a contract is never null.
    /// </remarks>
    /// <typeparam name="T">The stream's value type.</typeparam>
    /// <param name="stream">The stream's number, as <see cref="OpenStream"/> received it.</param>
    /// <param name="source">The view model's stream.</param>
    /// <param name="write">Writes one value.</param>
    /// <returns>The subscription, for <see cref="OpenStream"/> to return.</returns>
    protected IDisposable Forward<T>(int stream, IObservable<T> source, Action<OahuWriter, T> write)
    {
        // First, so that outside OpenStream the caller is told that: no call from the native side is in progress there
        // to raise a fault thrown here.
        var subscription = Opening();
        if (source is null)
            throw NoSource(stream, "stream");
        if (write is null)
            throw NoWriter(stream, nameof(Forward));

        return source.Subscribe(new ValueObserver<T>(this, subscription, stream, write));
    }

    /// <summary>Subscribes to a keyed list, and sends each batch it delivers to the sink as one message.</summary>
    /// <remarks>
    /// Called from <see cref="OpenStream"/> only. A null <paramref name="list"/> or <paramref name="writeRow"/> is a
    /// fault that names the stream, which <see cref="Subscribe"/> raises: a stream of a contract is never null.
    /// </remarks>
    /// <typeparam name="T">The list's row type.</typeparam>
    /// <param name="stream">The stream's number, as <see cref="OpenStream"/> received it.</param>
    /// <param name="list">The view model's keyed list.</param>
    /// <param name="writeRow">Writes one row.</param>
    /// <returns>The subscription, for <see cref="OpenStream"/> to return.</returns>
    protected IDisposable ForwardList<T>(int stream, IOahuKeyedList<T> list, Action<OahuWriter, T> writeRow)
        where T : IOahuKeyed
    {
        var subscription = Opening();
        if (list is null)
            throw NoSource(stream, "keyed list");
        if (writeRow is null)
            throw NoWriter(stream, nameof(ForwardList));

        return list.Subscribe(new BatchObserver<T>(this, subscription, stream, writeRow));
    }

    private Subscription Opening() =>
        _opening ?? throw new InvalidOperationException("Forward and ForwardList are called from OpenStream only.");

    // The faults for a null given to Forward or ForwardList. They are thrown inside OpenStream, where Subscribe raises
    // whatever is thrown, and only a fault of Oahu's own type has its message printed when the app ends: the type of
    // an ArgumentNullException alone says neither the rule nor the stream.
    private static OahuFaultException NoSource(int stream, string kind) =>
        new($"Stream {Number(stream)} has no source: the view model's {kind} is null. A stream of a contract is " +
            "never null.");

    private static OahuFaultException NoWriter(int stream, string method) =>
        new($"Stream {Number(stream)} has no writer: the exporter gave {method} a null one.");

    // A number as a fault's message shows it, written without the app's culture. The native side sends the number,
    // so it can be negative, and .NET formats a negative number with the current culture's sign. Reading the culture
    // is the app's code, which can throw or block: it has no place where a fault is being raised.
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Checks the thread and marks the start of a call from the native side. False when the caller is on another
    // thread: the check reported that fault, and the call does nothing.
    private bool TryEnter(out bool outermost)
    {
        try
        {
            _loop.CheckThread(OffThreadMessage);
        }
        catch (OahuFaultException)
        {
            outermost = false;
            return false;
        }

        outermost = _loop.EnterNativeCall();
        return true;
    }

    // Encodes one message and hands it to the sink. Nothing thrown here reaches the stream that delivered the value.
    private void Send<TObserver, T>(Subscription subscription, int stream, TObserver encoder, T value)
        where TObserver : IEncoder<T>
    {
        try
        {
            _loop.CheckThread(OffThreadMessage);
            if (_disposed || subscription.Stopped)
                return;

            // A writer of its own for each message in progress: the sink may subscribe during this one.
            var writer = _writers.TryPop(out var pooled) ? pooled : new OahuWriter();
            try
            {
                var message = encoder.Encode(writer, value);

                // The codec is the contract's code and may have ended the stream or the exporter.
                if (_disposed || subscription.Stopped)
                    return;

                _loop.EnterNativeCall();
                try
                {
                    _sink!.Receive(stream, message);
                }
                finally
                {
                    _loop.ExitNativeCall(drain: false);
                }
            }
            finally
            {
                writer.Reset();
                _writers.Push(writer);
            }
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
    }

    private void StreamEnded(int stream, Exception? error) =>
        _loop.RaiseFault(new OahuFaultException(
            error is null
                ? $"Stream {Number(stream)} completed. A stream of a contract never completes."
                : $"Stream {Number(stream)} failed. A stream of a contract never fails.",
            error ?? new InvalidOperationException("The stream called OnCompleted.")));

    private interface IEncoder<T>
    {
        ReadOnlySpan<byte> Encode(OahuWriter writer, T value);
    }

    // One subscription of the screen to one stream, from before the stream is opened until it is unsubscribed.
    private sealed class Subscription
    {
        private IDisposable? _opened;

        public bool Stopped { get; private set; }

        // The stream is open. If the native side unsubscribed during the replay, it is closed again at once.
        public void Opened(IDisposable opened)
        {
            if (Stopped)
                opened.Dispose();
            else
                _opened = opened;
        }

        public void Stop()
        {
            Stopped = true;
            var opened = _opened;
            _opened = null;
            opened?.Dispose();
        }
    }

    private sealed class ValueObserver<T>(
        OahuExporter exporter, Subscription subscription, int stream, Action<OahuWriter, T> write)
        : IObserver<T>, IEncoder<T>
    {
        public void OnNext(T value) => exporter.Send(subscription, stream, this, value);

        public void OnError(Exception error) => exporter.StreamEnded(stream, error);

        public void OnCompleted() => exporter.StreamEnded(stream, null);

        public ReadOnlySpan<byte> Encode(OahuWriter writer, T value) => writer.WriteMessage(value, write);
    }

    private sealed class BatchObserver<T>(
        OahuExporter exporter, Subscription subscription, int stream, Action<OahuWriter, T> writeRow)
        : IObserver<IReadOnlyList<ListOp<T>>>, IEncoder<IReadOnlyList<ListOp<T>>>
        where T : IOahuKeyed
    {
        public void OnNext(IReadOnlyList<ListOp<T>> value) => exporter.Send(subscription, stream, this, value);

        public void OnError(Exception error) => exporter.StreamEnded(stream, error);

        public void OnCompleted() => exporter.StreamEnded(stream, null);

        public ReadOnlySpan<byte> Encode(OahuWriter writer, IReadOnlyList<ListOp<T>> value)
        {
            writer.Reset();
            writer.WriteBatch(value, writeRow);
            return writer.GetCompletedSpan();
        }
    }
}
