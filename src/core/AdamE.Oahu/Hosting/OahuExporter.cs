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
/// is a fault, reported through the loop, and the call returns. One exception does pass through such a call: an end
/// of the app, this loop's or another's, if the app's code that the call runs pumps a run loop and the dispatcher
/// runs it there. A call that ends so runs no delivery turn. Ending a stream never lets one out: it is handed back to
/// its loop, which posts it again.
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends.
        using var region = OahuLoop.EnterRegion();
        if (!TryEnter(out var outermost))
            return;

        try
        {
            ArgumentNullException.ThrowIfNull(sink);
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sink is not null)
                throw new InvalidOperationException("The exporter already has its sink. A screen has one sink.");

            _sink = sink;
        }
        catch (Exception fault) when (!OahuLoop.IsEndOfApp(fault))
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends.
        using var region = OahuLoop.EnterRegion();
        if (!TryEnter(out var outermost))
            return;

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sink is null)
                throw new InvalidOperationException("The exporter has no sink yet. Connect it before subscribing.");
            if (_subscriptions.ContainsKey(stream))
                throw new InvalidOperationException($"Stream {stream} is subscribed already.");

            // Registered before the stream is opened, so that the native side can unsubscribe during the replay.
            var subscription = new Subscription(_loop);
            _subscriptions.Add(stream, subscription);
            var outer = _opening;
            _opening = subscription;
            try
            {
                var opened = OpenStream(stream)
                    ?? throw new InvalidOperationException($"OpenStream returned null for stream {stream}.");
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
        catch (Exception fault) when (!OahuLoop.IsEndOfApp(fault))
        {
            _loop.RaiseFault(fault);
        }
        catch
        {
            // An end of the app is on its way out of the call. No turn is run for a call that ends so: a turn runs
            // the app's code, which could let a second one out in its place.
            outermost = false;
            throw;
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends.
        using var region = OahuLoop.EnterRegion();
        if (!TryEnter(out var outermost))
            return;

        try
        {
            if (_subscriptions.Remove(stream, out var subscription))
                subscription.Stop();
        }
        catch (Exception fault) when (!OahuLoop.IsEndOfApp(fault))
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
        // No release of an ended loop runs inside the operation. Those that waited run when it ends.
        using var region = OahuLoop.EnterRegion();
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
            subscription.Stop();
    }

    /// <summary>Opens the stream a number names, with <see cref="Forward"/> or <see cref="ForwardList"/>.</summary>
    /// <param name="stream">The stream's number in its contract.</param>
    /// <returns>What <see cref="Forward"/> or <see cref="ForwardList"/> returned.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number names no stream: throw <see cref="UnknownStream"/>.</exception>
    protected abstract IDisposable OpenStream(int stream);

    /// <summary>Subscribes to a state, an editable or events, and sends each value it delivers to the sink.</summary>
    /// <remarks>Called from <see cref="OpenStream"/> only.</remarks>
    /// <typeparam name="T">The stream's value type.</typeparam>
    /// <param name="stream">The stream's number, as <see cref="OpenStream"/> received it.</param>
    /// <param name="source">The view model's stream.</param>
    /// <param name="write">Writes one value.</param>
    /// <returns>The subscription, for <see cref="OpenStream"/> to return.</returns>
    protected IDisposable Forward<T>(int stream, IObservable<T> source, Action<OahuWriter, T> write)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(write);
        return source.Subscribe(new ValueObserver<T>(this, Opening(), stream, write));
    }

    /// <summary>Subscribes to a keyed list, and sends each batch it delivers to the sink as one message.</summary>
    /// <remarks>Called from <see cref="OpenStream"/> only.</remarks>
    /// <typeparam name="T">The list's row type.</typeparam>
    /// <param name="stream">The stream's number, as <see cref="OpenStream"/> received it.</param>
    /// <param name="list">The view model's keyed list.</param>
    /// <param name="writeRow">Writes one row.</param>
    /// <returns>The subscription, for <see cref="OpenStream"/> to return.</returns>
    protected IDisposable ForwardList<T>(int stream, IOahuKeyedList<T> list, Action<OahuWriter, T> writeRow)
        where T : IOahuKeyed
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(writeRow);
        return list.Subscribe(new BatchObserver<T>(this, Opening(), stream, writeRow));
    }

    /// <summary>The exception <see cref="OpenStream"/> throws for a number that names no stream.</summary>
    /// <param name="stream">The number.</param>
    /// <returns>The exception to throw.</returns>
    protected static ArgumentOutOfRangeException UnknownStream(int stream) =>
        new(nameof(stream), stream, "The contract has no stream with this number.");

    private Subscription Opening() =>
        _opening ?? throw new InvalidOperationException("Forward and ForwardList are called from OpenStream only.");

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
        // A stream that is not Oahu's own can deliver outside any operation. No release of an ended loop runs
        // until the sink has returned.
        using var region = OahuLoop.EnterRegion();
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
        catch (Exception fault) when (!OahuLoop.IsEndOfApp(fault))
        {
            _loop.RaiseFault(fault);
        }
    }

    private void StreamEnded(int stream, Exception? error) =>
        _loop.RaiseFault(new OahuFaultException(
            error is null
                ? $"Stream {stream} completed. A stream of a contract never completes."
                : $"Stream {stream} failed. A stream of a contract never fails.",
            error ?? new InvalidOperationException("The stream called OnCompleted.")));

    private interface IEncoder<T>
    {
        ReadOnlySpan<byte> Encode(OahuWriter writer, T value);
    }

    // One subscription of the screen to one stream, from before the stream is opened until it is unsubscribed.
    private sealed class Subscription(OahuLoop loop)
    {
        private IDisposable? _opened;

        public bool Stopped { get; private set; }

        // The stream is open. If the native side unsubscribed during the replay, it is closed again at once.
        public void Opened(IDisposable opened)
        {
            if (Stopped)
                Close(opened);
            else
                _opened = opened;
        }

        // Nothing comes out of it, so that every stream of an exporter is ended whatever one of them does.
        public void Stop()
        {
            Stopped = true;
            var opened = _opened;
            _opened = null;
            if (opened is not null)
                Close(opened);
        }

        // Disposes what subscribing to the stream returned. A stream that is not Oahu's own can throw there, which is
        // a fault. If its code pumped the run loop, what comes out can be a loop's end of the app instead: that goes
        // back to its loop, which posts it again.
        private void Close(IDisposable opened)
        {
            try
            {
                opened.Dispose();
            }
            catch (Exception thrown)
            {
                if (!loop.HandBack(thrown))
                    loop.RaiseFault(thrown);
            }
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
