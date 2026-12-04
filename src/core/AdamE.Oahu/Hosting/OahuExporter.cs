using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// The C# half of a screen's seam: it subscribes to a view model's streams for the native side and hands each value,
/// encoded, to the screen's <see cref="IOahuSink"/>, and it runs the view model's methods that the screen calls.
/// </summary>
/// <remarks>
/// <para>
/// An exporter for a contract derives from it and says only which stream a number names, in
/// <see cref="OpenStream"/>, and which method or edit a member's number names and how its argument is read, in
/// <see cref="CallMember"/>. This class holds the rules.
/// </para>
/// <para>
/// It belongs to the loop of the thread that creates it, and is used on that thread only. No call the native side
/// makes throws: whatever goes wrong in <see cref="Connect"/>, <see cref="Subscribe"/>, <see cref="Unsubscribe"/>
/// or <see cref="Run"/> is a fault, reported through the loop, and the call returns. A method that throws, or whose
/// <see cref="Task"/> fails, is a failure instead: the loop reports it to its <see cref="IOahuFailureSink"/>, and the
/// app goes on.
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

    // True from the start of CallMember until it calls a method, so that a method is called from there, and once. It is
    // cleared before the argument is read and the method runs, so a call the native side makes from inside those finds
    // it clear, as the outer call leaves it.
    private bool _calling;

    // The screen's token, given to each method that takes one, and cancelled when the exporter is disposed. Made at
    // the first such call, so a screen that never makes one allocates nothing.
    private CancellationTokenSource? _closing;

    // The settlement checks of the edits made since the last delivery, by stream: a later edit of a stream replaces
    // the check of an earlier one. The loop runs them once that delivery has reached the screen.
    private Dictionary<int, Action>? _settling;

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
            ArgumentNullException.ThrowIfNull(sink);
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sink is not null)
                throw new InvalidOperationException("The exporter already has its sink. A screen has one sink.");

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
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sink is null)
                throw new InvalidOperationException("The exporter has no sink yet. Connect it before subscribing.");
            if (_subscriptions.ContainsKey(stream))
                throw new InvalidOperationException($"Stream {stream} is subscribed already.");

            // Registered before the stream is opened, so that the native side can unsubscribe during the replay.
            var subscription = new Subscription();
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

    /// <summary>Runs a member the screen calls: one of the view model's methods, or an editable's edit.</summary>
    /// <remarks>
    /// <para>
    /// The argument is read completely before the method is called, so the native side may release its bytes when the
    /// call returns. A method that takes no value has an empty argument. These are faults, and call nothing: bytes
    /// that are not the method's argument in the wire format, a number that names no member, and a call after
    /// <see cref="Dispose()"/>. A call before <see cref="Connect"/> runs the method: a method does not need the sink.
    /// </para>
    /// <para>
    /// Whatever the method changes before it returns to this call reaches the screen before an outermost call
    /// returns, as for any call the native side makes. A method that throws, or whose <see cref="Task"/> fails or is
    /// cancelled, is a failure, reported to the loop's <see cref="IOahuFailureSink"/> and not thrown here. The one
    /// exception: an <see cref="OperationCanceledException"/> from a method that takes the screen's
    /// <see cref="CancellationToken"/>, once <see cref="Dispose()"/> has cancelled the token, is expected and is not
    /// reported. A <see cref="Task"/> method that returns null is a fault.
    /// </para>
    /// <para>
    /// The exporter does not wait for a <see cref="Task"/>: the screen can call again while an earlier call waits at
    /// an <see langword="await"/>. When the <see cref="Task"/> ends after this call has returned, its outcome is
    /// observed in a later pass of the run loop, through the loop. A loop that has ended by then drops that, and a
    /// failure is not reported: its exception is left unobserved, for the runtime's
    /// <see cref="TaskScheduler.UnobservedTaskException"/>.
    /// </para>
    /// </remarks>
    /// <param name="member">The member's number in its contract.</param>
    /// <param name="argument">The method's value in the wire format, or no bytes for a method that takes none.</param>
    public void Run(int member, ReadOnlySpan<byte> argument)
    {
        if (!TryEnter(out var outermost))
            return;

        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _calling = true;
            CallMember(member, argument);
            if (_calling)
                throw new InvalidOperationException($"CallMember called no method for member {member}.");
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            _calling = false;
            _loop.ExitNativeCall(outermost);
        }
    }

    /// <summary>Ends the exporter: every stream still subscribed is unsubscribed, and nothing more reaches the sink.</summary>
    /// <remarks>
    /// <para>
    /// The host disposes it after the native screen has closed. Streams that are still subscribed then are ended
    /// quietly. Then the screen's <see cref="CancellationToken"/>, which methods that take one were given, is
    /// cancelled, here, on this thread: what is registered on it runs before this returns, and what it throws is a
    /// fault. A second call does nothing. A call on another thread is a fault and ends nothing.
    /// </para>
    /// <para>
    /// A <see cref="Task"/> method still running goes on, and its failure is still reported, unless it is a
    /// cancellation from a method that takes the token.
    /// </para>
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

        // After the streams, so that nothing a method does as it stops reaches the screen that closed.
        try
        {
            _closing?.Cancel();
        }
        catch (Exception fault)
        {
            // An AggregateException of what the token's callbacks threw. Every callback has run.
            _loop.RaiseFault(fault);
        }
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
        var subscription = Opening();
        var observer = new ValueObserver<T>(this, subscription, stream, write, keepsLast: source is IOahuEditable<T>);
        subscription.Sender = observer;
        return source.Subscribe(observer);
    }

    /// <summary>Subscribes to a keyed list, and sends each batch it delivers to the sink as one message.</summary>
    /// <remarks>
    /// <para>Called from <see cref="OpenStream"/> only.</para>
    /// <para>
    /// For a list that is not a <see cref="KeyedListSource{T}"/>, the exporter keeps the rows it has sent, starting from
    /// none, and checks each batch against them before writing it, as <see cref="KeyedListSource{T}"/> checks a batch it
    /// applies. A batch that would not apply on the native side is a fault, and nothing of it is sent. The batch is read
    /// once, and what is read is what is checked and written. A batch the list delivers while one is being read,
    /// checked or written, from the list's code or a row's, is a fault too, and nothing of it is sent. Each fault has the
    /// stack of the code that delivered the batch. A <see cref="KeyedListSource{T}"/> given here is not checked again:
    /// it checked its batches as it applied them. A list that passes this observer on to one is checked like any other,
    /// as nothing keeps it from delivering batches of its own too.
    /// </para>
    /// </remarks>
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
        var subscription = Opening();

        // The source is sealed, and only it is given the observer, so every batch the observer receives is its own.
        var observer = new BatchObserver<T>(this, subscription, stream, writeRow, checks: list is not KeyedListSource<T>);
        subscription.Sender = observer;
        return list.Subscribe(observer);
    }

    /// <summary>The exception <see cref="OpenStream"/> throws for a number that names no stream.</summary>
    /// <param name="stream">The number.</param>
    /// <returns>The exception to throw.</returns>
    protected static ArgumentOutOfRangeException UnknownStream(int stream) =>
        new(nameof(stream), stream, "The contract has no stream with this number.");

    /// <summary>Calls the method a member's number names, with <c>Call</c> or <c>CallTask</c>.</summary>
    /// <remarks>It calls one of them once, and does nothing else with <paramref name="argument"/>.</remarks>
    /// <param name="member">The member's number in its contract.</param>
    /// <param name="argument">The argument, as <see cref="Run"/> received it.</param>
    /// <exception cref="ArgumentOutOfRangeException">The number names no member: throw <see cref="UnknownMember"/>.</exception>
    protected abstract void CallMember(int member, ReadOnlySpan<byte> argument);

    /// <summary>Calls a method that takes no value and returns nothing.</summary>
    /// <remarks>Called from <see cref="CallMember"/> only. What the method throws is a failure.</remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method.</param>
    protected void Call(ReadOnlySpan<byte> argument, Action method)
    {
        ArgumentNullException.ThrowIfNull(method);
        StartCall(argument);
        try
        {
            method();
        }
        catch (Exception failure)
        {
            _loop.ReportFailure(failure);
        }
    }

    /// <summary>Calls a method that takes a value and returns nothing.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A value that does not read is a fault, and the method is not called.
    /// What the method throws is a failure.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value.</param>
    protected void Call<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Action<T> method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var value = StartCall(argument, read);
        try
        {
            method(value);
        }
        catch (Exception failure)
        {
            _loop.ReportFailure(failure);
        }
    }

    /// <summary>Calls a method that takes no value and returns a <see cref="Task"/>.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. What the method throws, and a <see cref="Task"/> that fails or is
    /// cancelled, is a failure. A <see cref="Task"/> that is null is a fault.
    /// </remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method.</param>
    protected void CallTask(ReadOnlySpan<byte> argument, Func<Task> method)
    {
        ArgumentNullException.ThrowIfNull(method);
        StartCall(argument);
        Task? task;
        try
        {
            task = method();
        }
        catch (Exception failure)
        {
            _loop.ReportFailure(failure);
            return;
        }

        Observe(task, closing: null);
    }

    /// <summary>Calls a method that takes a value and returns a <see cref="Task"/>.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A value that does not read is a fault, and the method is not called.
    /// What the method throws, and a <see cref="Task"/> that fails or is cancelled, is a failure. A
    /// <see cref="Task"/> that is null is a fault.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value.</param>
    protected void CallTask<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Func<T, Task> method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var value = StartCall(argument, read);
        Task? task;
        try
        {
            task = method(value);
        }
        catch (Exception failure)
        {
            _loop.ReportFailure(failure);
            return;
        }

        Observe(task, closing: null);
    }

    /// <summary>
    /// Calls a method that takes no value, takes the screen's <see cref="CancellationToken"/>, and returns a
    /// <see cref="Task"/>.
    /// </summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. The token is cancelled when the exporter is disposed. What the method
    /// throws, and a <see cref="Task"/> that fails or is cancelled, is a failure, except an
    /// <see cref="OperationCanceledException"/> once the token is cancelled. A <see cref="Task"/> that is null is a
    /// fault.
    /// </remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method with the token.</param>
    protected void CallTask(ReadOnlySpan<byte> argument, Func<CancellationToken, Task> method)
    {
        ArgumentNullException.ThrowIfNull(method);
        var closing = Closing();
        StartCall(argument);
        Task? task;
        try
        {
            task = method(closing.Token);
        }
        catch (Exception failure)
        {
            ReportUnlessClosed(failure, closing);
            return;
        }

        Observe(task, closing);
    }

    /// <summary>
    /// Calls a method that takes a value, takes the screen's <see cref="CancellationToken"/>, and returns a
    /// <see cref="Task"/>.
    /// </summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A value that does not read is a fault, and the method is not called.
    /// The token is cancelled when the exporter is disposed. What the method throws, and a <see cref="Task"/> that
    /// fails or is cancelled, is a failure, except an <see cref="OperationCanceledException"/> once the token is
    /// cancelled. A <see cref="Task"/> that is null is a fault.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value and the token.</param>
    protected void CallTask<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Func<T, CancellationToken, Task> method)
    {
        ArgumentNullException.ThrowIfNull(method);

        // Before the value is read: a reader that closes the screen cancels the token the method is given.
        var closing = Closing();
        var value = StartCall(argument, read);
        Task? task;
        try
        {
            task = method(value, closing.Token);
        }
        catch (Exception failure)
        {
            ReportUnlessClosed(failure, closing);
            return;
        }

        Observe(task, closing);
    }

    /// <summary>Proposes a value for an editable: the edit the screen makes.</summary>
    /// <remarks>
    /// <para>
    /// Called from <see cref="CallMember"/> only. A value that does not read is a fault, and nothing is proposed. What
    /// <see cref="IOahuEditable{T}.Edit"/> throws is a failure, as for a method.
    /// </para>
    /// <para>
    /// The editable settles on a value before <see cref="IOahuEditable{T}.Edit"/> returns: the proposal, another
    /// value, or the value it held. The exporter checks that, as far as it can see it, once what is being delivered
    /// has reached the screen: at the end of the outermost call from the native side, after its drain, or for an edit
    /// the screen makes while it receives a message, at the end of the delivery turn running. The check is the last
    /// part of that delivery, so work the run loop reaches during it waits until it has ended. The value last sent to
    /// the screen on <paramref name="stream"/> must then be equal to <see cref="IOahuState{T}.Current"/>, as values
    /// are compared for a state. If it is not, the editable settled late or delivered out of order, and that is a
    /// fault. The check also runs after an edit that threw. It is skipped, and reads nothing of the editable's, for a
    /// stream that is not subscribed or has sent nothing yet, after <see cref="Dispose()"/>, and once the loop has
    /// ended, as nothing is delivered then. If reading <see cref="IOahuState{T}.Current"/> or comparing the values
    /// unsubscribes the stream, disposes the exporter or ends the loop, nothing is reported.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The editable's value type.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the proposed value. The whole argument must be the value.</param>
    /// <param name="stream">The editable's number as a stream, which <see cref="OpenStream"/> forwards.</param>
    /// <param name="editable">The view model's editable.</param>
    protected void CallEdit<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, int stream, IOahuEditable<T> editable)
    {
        ArgumentNullException.ThrowIfNull(editable);
        var value = StartCall(argument, read);
        try
        {
            editable.Edit(value);
        }
        catch (Exception failure)
        {
            _loop.ReportFailure(failure);
        }

        var settling = _settling;
        if (settling is null)
        {
            _settling = settling = [];
            _loop.WhenDelivered(CheckSettlements);
        }

        settling[stream] = () => CheckSettled(stream, editable);
    }

    /// <summary>The exception <see cref="CallMember"/> throws for a number that names no member.</summary>
    /// <param name="member">The number.</param>
    /// <returns>The exception to throw.</returns>
    protected static ArgumentOutOfRangeException UnknownMember(int member) =>
        new(nameof(member), member, "The contract has no member with this number.");

    // Runs the settlement checks of the edits made since the last delivery, which has now reached the screen. What one
    // throws is a fault, and the others still run.
    private void CheckSettlements()
    {
        var checks = _settling!;
        _settling = null;
        if (_disposed || !_loop.TakesWork)
            return;

        foreach (var check in checks.Values)
        {
            try
            {
                check();
            }
            catch (Exception fault)
            {
                _loop.RaiseFault(fault);
            }
        }
    }

    private void CheckSettled<T>(int stream, IOahuEditable<T> editable)
    {
        // Nothing of the view model's runs for a stream that has been sent nothing to compare with.
        if (!_subscriptions.TryGetValue(stream, out var subscription) || subscription.Sender is null)
            return;

        if (subscription.Sender is not ValueObserver<T> { KeepsLast: true } sender)
            throw new InvalidOperationException($"Stream {stream} is not an editable of {typeof(T)}, so it is not the one edited.");

        if (!sender.HasSent)
            return;

        // Current and the comparison are the view model's code, which may end the subscription, the exporter or the
        // loop. Then nothing is reported: the screen no longer shows what the check compares with.
        var settled = EqualityComparer<T>.Default.Equals(sender.Last, editable.Current);
        if (settled || !IsLive(subscription))
            return;

        throw new InvalidOperationException(
            $"The edit of stream {stream} returned before its value settled: once what the call changed had " +
            "reached the screen, the editable's Current was not the value last sent to the screen. Edit must " +
            "accept, change or refuse the proposal before it returns, and the editable must deliver its value in " +
            "order: not after an await, a timer or a posted callback, and not an older value after a newer one.");
    }

    // Whether a settlement check on the subscription still has something to report on: the subscription and the loop
    // are both still live. Unsubscribing stops the subscription, and so does disposing the exporter, so a stream
    // subscribed again has a new one.
    private bool IsLive(Subscription subscription) => !subscription.Stopped && _loop.TakesWork;

    // Checks that a method is called from CallMember, once, and that a method that takes no value was sent none.
    private void StartCall(ReadOnlySpan<byte> argument)
    {
        StartCall();
        new OahuReader(argument).EnsureEnd();
    }

    // Checks as above, then reads the whole argument as the method's value.
    private T StartCall<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        StartCall();
        var reader = new OahuReader(argument);
        var value = read(ref reader);
        reader.EnsureEnd();
        return value;
    }

    private void StartCall()
    {
        if (!_calling)
            throw new InvalidOperationException("Call and CallTask are called from CallMember only, and once for each member.");
        _calling = false;
    }

    // The source of the screen's token, made at the first call that takes it. The dispose cancels it.
    private CancellationTokenSource Closing() => _closing ??= new CancellationTokenSource();

    // A cancellation is expected once the screen's token is cancelled, whatever token it carries.
    private void ReportUnlessClosed(Exception failure, CancellationTokenSource closing)
    {
        if (failure is OperationCanceledException && closing.IsCancellationRequested)
            return;

        _loop.ReportFailure(failure);
    }

    // Reports the outcome of a method's task: now if it has ended, or through the loop, on its thread, once it ends.
    // A task still running holds only the loop and the screen's token source, not the exporter: a method can outlive its
    // screen, and the screen, its sink and its view model are not kept for it.
    private void Observe(Task? task, CancellationTokenSource? closing)
    {
        if (task is null)
            throw new InvalidOperationException("A Task method returned null instead of a Task.");

        if (task.IsCompleted)
        {
            ReportOutcome(_loop, task, closing);
            return;
        }

        task.ContinueWith(
            static (ended, state) =>
            {
                var (loop, closing) = ((OahuLoop, CancellationTokenSource?))state!;
                loop.Post(() => ReportOutcome(loop, ended, closing));
            },
            (_loop, closing),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // On the loop's thread. What awaiting the task throws is the failure. Once the screen's token is cancelled, for a
    // method that takes it, a cancellation is not, and neither is a task that failed with cancellations only: the
    // first exception that is not one is reported instead, so that a real failure is not hidden behind them.
    private static void ReportOutcome(OahuLoop loop, Task task, CancellationTokenSource? closing)
    {
        if (task.IsCompletedSuccessfully)
            return;

        Exception? failure = null;
        if (closing is { IsCancellationRequested: true })
        {
            if (task.IsFaulted)
            {
                foreach (var thrown in task.Exception!.InnerExceptions)
                {
                    if (thrown is not OperationCanceledException)
                    {
                        failure = thrown;
                        break;
                    }
                }
            }
        }
        else
        {
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (Exception thrown)
            {
                failure = thrown;
            }
        }

        if (failure is not null)
            loop.ReportFailure(failure);
    }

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

                encoder.Sending(value);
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
                ? $"Stream {stream} completed. A stream of a contract never completes."
                : $"Stream {stream} failed. A stream of a contract never fails.",
            error ?? new InvalidOperationException("The stream called OnCompleted.")));

    private interface IEncoder<T>
    {
        ReadOnlySpan<byte> Encode(OahuWriter writer, T value);

        // The value is about to reach the screen.
        void Sending(T value);
    }

    // One subscription of the screen to one stream, from before the stream is opened until it is unsubscribed.
    private sealed class Subscription
    {
        private IDisposable? _opened;

        public bool Stopped { get; private set; }

        // What sends the stream's values, once Forward or ForwardList has made it.
        public object? Sender { get; set; }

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
        OahuExporter exporter, Subscription subscription, int stream, Action<OahuWriter, T> write, bool keepsLast)
        : IObserver<T>, IEncoder<T>
    {
        // Whether it keeps the value last sent: for an editable, whose edits are checked against it.
        public bool KeepsLast => keepsLast;

        public bool HasSent { get; private set; }

        public T Last { get; private set; } = default!;

        public void OnNext(T value) => exporter.Send(subscription, stream, this, value);

        public void OnError(Exception error) => exporter.StreamEnded(stream, error);

        public void OnCompleted() => exporter.StreamEnded(stream, null);

        public ReadOnlySpan<byte> Encode(OahuWriter writer, T value) => writer.WriteMessage(value, write);

        public void Sending(T value)
        {
            if (!keepsLast)
                return;

            Last = value;
            HasSent = true;
        }
    }

    // Sends a keyed list's batches. For a list that is not a KeyedListSource<T> subscribed to directly, it keeps the
    // rows it has sent, and checks each batch against them before it is written, as Oahu's own source checks a batch when
    // it is applied: a batch that would not apply on the native side is a fault here, with the C# stack of the code that
    // delivered it, and nothing of it is sent. A source's own batches were checked as they were applied, so nothing is
    // checked or kept for them.
    private sealed class BatchObserver<T>(
        OahuExporter exporter, Subscription subscription, int stream, Action<OahuWriter, T> writeRow, bool checks)
        : IObserver<IReadOnlyList<ListOp<T>>>, IEncoder<IReadOnlyList<ListOp<T>>>
        where T : IOahuKeyed
    {
        // The rows sent, and their keys; and the rows the batch being sent leaves, once it is checked.
        private ImmutableList<T> _rows = ImmutableList<T>.Empty;
        private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
        private (ImmutableList<T> Rows, ImmutableHashSet<string> Keys) _checked;

        // Set while a batch is read, checked and written, which runs the list's code and its rows'. A batch delivered
        // then would be checked against rows the one in progress is about to change.
        private bool _reading;

        public void OnNext(IReadOnlyList<ListOp<T>> value) => exporter.Send(subscription, stream, this, value);

        public void OnError(Exception error) => exporter.StreamEnded(stream, error);

        public void OnCompleted() => exporter.StreamEnded(stream, null);

        // Nothing runs between the end of Encode and this, so the rows kept advance once for each batch, before the
        // sink has it.
        public void Sending(IReadOnlyList<ListOp<T>> value)
        {
            if (checks)
                (_rows, _keys) = _checked;
        }

        public ReadOnlySpan<byte> Encode(OahuWriter writer, IReadOnlyList<ListOp<T>> value)
        {
            writer.Reset();
            if (!checks)
            {
                writer.WriteBatch(value, writeRow);
                return writer.GetCompletedSpan();
            }

            // Raised with the stack of the delivery, which names the code that delivered the batch: a fault caught in
            // Send would have only the frames from here to there.
            if (_reading)
            {
                throw ExceptionDispatchInfo.SetCurrentStackTrace(new OahuFaultException(
                    $"Stream {stream} is a keyed list that is not Oahu's own, and it delivered a batch while the batch " +
                    "before it was being read, checked or written: the list's code, or a row's, delivered to the list. " +
                    "Nothing of this batch was sent."));
            }

            _reading = true;
            try
            {
                // Read once, so that what is checked is what is written: reading the batch runs the list's own code.
                var batch = ImmutableArray.CreateRange(value);
                try
                {
                    _checked = KeyedListSource<T>.Check(batch, _rows, _keys);
                }
                catch (ArgumentException notValid)
                {
                    throw ExceptionDispatchInfo.SetCurrentStackTrace(new OahuFaultException(
                        $"Stream {stream} is a keyed list that is not Oahu's own, and it delivered a batch that does not " +
                        "apply to the rows it delivered before, so the native list would refuse it. Nothing of it was " +
                        "sent. The inner exception says which operation is not valid.",
                        notValid));
                }

                writer.WriteBatch(batch, writeRow);
                return writer.GetCompletedSpan();
            }
            finally
            {
                _reading = false;
            }
        }
    }
}
