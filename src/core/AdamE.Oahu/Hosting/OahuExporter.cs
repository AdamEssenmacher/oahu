using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Wire;

namespace AdamE.Oahu.Hosting;

/// <summary>
/// The C# half of a screen's seam: it subscribes to a view model's streams for the native side and hands each value,
/// encoded, to the screen's <see cref="IOahuSink"/>, and it runs the view model's methods that the screen calls.
/// </summary>
/// <remarks>
/// <para>
/// An exporter for a contract derives from it and says only which contract it is for, by the name and the hash it
/// gives the constructor, which stream a number names, in <see cref="OpenStream"/>, and which method or edit a
/// member's number names and how its argument is read, in <see cref="CallMember"/>. This class holds the rules.
/// </para>
/// <para>
/// It belongs to the loop of the thread that creates it, and what it does is done on that thread only:
/// <see cref="CreateScreen{TScreen}"/>, <see cref="Connect"/>, <see cref="Subscribe"/>, <see cref="Unsubscribe"/>,
/// <see cref="Run"/>, <see cref="RunAwaited"/>, <see cref="Cancel"/>, <see cref="Dispose()"/>, and the values its
/// streams deliver. Which
/// contract it is for is not something it does: <see cref="ContractName"/> and <see cref="ContractHash"/> never change,
/// and may be read on any thread.
/// </para>
/// <para>
/// No call the native side makes throws: whatever goes wrong in <see cref="Connect"/>, <see cref="Subscribe"/>,
/// <see cref="Unsubscribe"/>, <see cref="Run"/>, <see cref="RunAwaited"/> or <see cref="Cancel"/> is a fault,
/// reported through the loop, and the call returns. A rule the exporter checks itself is reported as an
/// <see cref="OahuFaultException"/> whose message says which rule was broken. A method that throws, or whose
/// <see cref="Task"/> fails, is a failure instead: the loop reports it to its <see cref="IOahuFailureSink"/>, and the
/// app goes on.
/// </para>
/// <para>
/// A method's argument reader and a stream's codec may only read. When <c>AdamE.Oahu.VerifyEditSettlement</c>
/// is enabled, the same rule applies to the editable's <see cref="IOahuState{T}.Current"/> getter and the value
/// comparison used to verify settlement.
/// While one runs, every way into an exporter of the loop is a fault and does nothing:
/// <see cref="CreateScreen{TScreen}"/>, <see cref="Connect"/>, <see cref="Subscribe"/>, <see cref="Unsubscribe"/>,
/// <see cref="Run"/>, <see cref="RunAwaited"/>, <see cref="Cancel"/>, <see cref="Dispose()"/>, and a value a stream
/// delivers. The sink is not
/// such code, and neither is a method: the native side may call in while it receives a message, and from a method
/// once its argument has been read.
/// </para>
/// <para>
/// Before an outermost call from the native side returns, the exporter runs a delivery turn, so that what the call
/// changed has reached the screen. A call is outermost when no other call across the seam is in progress on the
/// thread, in either direction, for any exporter, and no delivery turn is running. A call made from a message
/// callback is nested. The running turn delivers its changes, or the enclosing outermost call drains them.
/// If a custom source sends a message outside both a turn and an enclosing call, the next delivery turn
/// delivers the changes. Another native call can drain them before the posted turn runs.
/// </para>
/// <para>
/// After a teardown, what is left of the screen is a husk. A disposed exporter keeps its loop, the source of the
/// screen's token, which is cancelled, and whatever the class derived from it keeps. It keeps nothing else of the
/// screen: not the sink, not a stream's source, not a value that was sent, and not a way to the sink for a method still
/// running that the screen ran with <see cref="RunAwaited"/>. The observer of a subscription that has ended keeps the
/// loop and nothing else, so a stream that is not Oahu's own may keep the observer it was given, and keeps neither the
/// exporter nor a value by it. A loop that has ended keeps its dispatcher, its two sinks and its
/// first fault, and drops what was queued for it where its own thread finds it ended. One case waits for that: a
/// loop that another thread ended keeps what was queued until its own thread next reaches it, and for as long as the
/// loop is held if that thread never does. Another thread ends a loop by raising a fault, or by a post the dispatcher
/// refuses, such as the one that would observe a method's task that ended there. Only the loop's own thread disposes it.
/// </para>
/// </remarks>
public abstract class OahuExporter : IDisposable
{
    private const string OffThreadMessage =
        "An exporter was used on a thread other than its loop's. An exporter is used on the UI thread only.";

    private const string CalledDuringHashReadMessage =
        "A native call reached this exporter while a screen provider's contract hash was being read, so it cannot be " +
        "used for a screen. Create a new exporter.";

    // A host builds the app's C# and native code together from one contract, so hashes that differ mean the native
    // code is stale, or newer, and the cure is a build that generates it again.
    private const string RebuildMessage =
        "The native code was generated from another version of the contract: rebuild the app so that the native code " +
        "is generated and built again.";

    private const string RefusedMessage =
        "A screen provider's contract check refused this exporter, so it cannot be used for a screen. Create a new " +
        "exporter.";

    // The largest buffer, in bytes, of a writer the exporter keeps for the next message. A writer's buffer never
    // shrinks, so one that a message grew past this is let go once that message has been sent: a large message pays
    // for its buffer, and a screen that sent one does not hold its memory for as long as it is open. A writer at or
    // under it is kept, so the next message that fits its buffer allocates no new one. After a writer is let go, the
    // next message makes a new writer, however small that message is, unless the exporter still keeps another, as
    // it does after sends that nested.
    internal const int MaxKeptWriterCapacity = 1024 * 1024;

    private readonly OahuLoop _loop;
    private readonly Dictionary<int, Subscription> _subscriptions = [];
    private readonly Stack<OahuWriter> _writers = new();
    private IOahuSink? _sink;
    private Subscription? _opening;
    private bool _disposed;
    private ScreenCreation _screenCreation;
    private Action? _requestScreenClose;

    // Where the call from the native side is, and the member it runs, so that a method is called from CallMember, and
    // once. The state moves on before the argument is read and the method runs, and a call the native side makes from
    // inside those has its own, then puts this one's back.
    private CallState _call;
    private int _member;

    // The same for the call's id when the native side runs the member awaited, null for a plain run, and whether the
    // method's task was still running when it returned, so that the native side is to be told of its completion.
    private long? _awaitedCall;
    private bool _completesLater;

    // What an awaited method still running holds to reach the sink: made at the first one, emptied by the close.
    private CompletionRoute? _completions;

    // The screen's token, given to each method that takes one and is run plainly, and cancelled when the exporter is
    // disposed. Made at the first such call, so a screen that never makes one allocates nothing.
    private CancellationTokenSource? _closing;

    // The token sources of the calls the native side runs awaited whose methods take a token, by the call's id, for as
    // long as the call can be cancelled. Made at the first such call. Cancel takes one out and cancels it, and the
    // disposal empties it and cancels what was left. The task of such a call still running holds the table too, to
    // take its own out when it ends, whether or not the screen's close has begun: the table holds nothing of the
    // exporter, and is empty after the close.
    private Dictionary<long, Cancellable>? _cancellable;

    // Read once from the test executable's startup configuration (RuntimeHostConfigurationOption).
    private static readonly bool VerifyEditSettlement =
        AppContext.TryGetSwitch("AdamE.Oahu.VerifyEditSettlement", out var enabled) && enabled;

    // One settlement check per edited stream. CommonSource is null once distinct objects have handled its edits, and
    // CommonValueType once edits have used distinct value types.
    private Dictionary<int, PendingEdit>? _settling;

    // A call's token source in the table, and the member the call runs, which names a callback's failure.
    private readonly record struct Cancellable(CancellationTokenSource Source, int Member);

    private readonly record struct PendingEdit(object? CommonSource, Type? CommonValueType, Action<OahuExporter, int, PendingEdit> Check);

    /// <summary>Creates the exporter registered for the selected contract on the calling thread's loop.</summary>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The instance whose streams and members the exporter exposes.</param>
    /// <returns>A fresh exporter owned by the caller.</returns>
    /// <exception cref="ArgumentNullException">The view model is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The contract has no registration or more than one, its registrations cannot be read, its registration creates
    /// no exporter, or the calling thread has no loop.
    /// </exception>
    public static OahuExporter Create<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        var factory = Registration<TContract>.Read() switch
        {
            [var only] => only,
            [] => throw new InvalidOperationException($"No exporter is registered for contract '{typeof(TContract)}'."),
            var several => throw new InvalidOperationException(
                $"{several.Length} exporters are registered for contract '{typeof(TContract)}': " +
                string.Join(", ", several.Select(registration => $"'{registration.GetType()}'")) + "."),
        };
        return factory.CreateExporter(viewModel) ?? throw new InvalidOperationException(
            $"Exporter registration '{factory.GetType()}' for contract '{typeof(TContract)}' created no exporter.");
    }

    // Every registration is read, so that more than one is reported on each call. They are in the order of their
    // type's full name. They are read on the first call rather than in the type's initialization, and kept only once
    // read: a registration that cannot be read, such as one whose constructor throws, is reported naming the contract,
    // on each call, rather than failing the type's initialization, which would stay failed.
    private static class Registration<TContract> where TContract : class
    {
        private static OahuExporterRegistrationAttribute<TContract>[]? s_factories;

        internal static OahuExporterRegistrationAttribute<TContract>[] Read()
        {
            if (Volatile.Read(ref s_factories) is { } factories)
                return factories;

            try
            {
                factories =
                [
                    .. typeof(TContract).Assembly.GetCustomAttributes<OahuExporterRegistrationAttribute<TContract>>()
                        .OrderBy(registration => registration.GetType().FullName, StringComparer.Ordinal),
                ];
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"The exporter registrations for contract '{typeof(TContract)}' could not be read.", exception);
            }

            Volatile.Write(ref s_factories, factories);
            return factories;
        }
    }

    /// <summary>Creates an exporter for a contract, that belongs to the calling thread's loop.</summary>
    /// <remarks>
    /// The name is checked first, so a name that is not one is reported as that on any thread. Any hash is taken.
    /// </remarks>
    /// <param name="contractName">
    /// The contract's native name, which is the generator's to give. The exporter checks its form only: it is not
    /// empty, has only the letters <c>A</c> to <c>Z</c> and <c>a</c> to <c>z</c>, the digits <c>0</c> to <c>9</c> and
    /// the underscore, and starts with a letter from <c>A</c> to <c>Z</c>.
    /// </param>
    /// <param name="contractHash">The contract's hash.</param>
    /// <exception cref="ArgumentNullException"><paramref name="contractName"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="contractName"/> is not a native name.</exception>
    /// <exception cref="InvalidOperationException">The calling thread has no loop.</exception>
    protected OahuExporter(string contractName, ulong contractHash)
    {
        ArgumentNullException.ThrowIfNull(contractName);
        if (!IsNativeName(contractName))
        {
            throw new ArgumentException(
                $"\"{contractName}\" is not a contract's native name. A native name is not empty, has only the " +
                "letters A to Z and a to z, the digits 0 to 9 and the underscore, and starts with a letter from A to Z.",
                nameof(contractName));
        }

        ContractName = contractName;
        ContractHash = contractHash;
        _loop = OahuLoop.ForCurrentThread
            ?? throw new InvalidOperationException(
                "An exporter must be created on a thread that has an Oahu loop, and this thread has none.");
    }

    /// <summary>
    /// The native name of the contract this exporter is for: the name the generator gives the contract, as the
    /// constructor received it.
    /// </summary>
    /// <remarks>It never changes. It may be read on any thread, and after <see cref="Dispose()"/>.</remarks>
    public string ContractName { get; }

    /// <summary>The hash of the contract this exporter is for.</summary>
    /// <remarks>It never changes. It may be read on any thread, and after <see cref="Dispose()"/>.</remarks>
    public ulong ContractHash { get; }

    /// <summary>Reports a terminal fault detected by the native connection, on the calling thread.</summary>
    /// <remarks>
    /// The platform port calls this synchronously, including for a message received off the UI thread.
    /// The loop captures the managed stack while the native caller is still delivering the message
    /// and passes the diagnostic to the host's fatal sink. In an app the sink ends the process here.
    /// </remarks>
    /// <param name="message">The native connection's diagnostic, without application values.</param>
    public void ReportFault(string message) => _loop.RaiseTraced(message ?? "The native screen reported a fault.");

    /// <summary>Reports a terminal platform fault and preserves its original exception for the host's fatal sink.</summary>
    /// <param name="message">The platform port's diagnostic, without application values.</param>
    /// <param name="cause">The exception caught by the port.</param>
    public void ReportFault(string message, Exception cause) =>
        _loop.RaiseTraced(message ?? "The native screen reported a fault.", cause);

    /// <summary>How many streams are subscribed now.</summary>
    internal int SubscribedCount => _subscriptions.Count;

    /// <summary>Checks the screen provider's contract and asks it to create this exporter's screen.</summary>
    /// <remarks>
    /// The managed host calls this on the exporter's loop thread. A mismatch throws to the host before the provider
    /// receives the exporter. While the provider's hash is read, native calls to this exporter do nothing, and one that
    /// arrives refuses creation even if the hashes match.
    /// A refused check, for a mismatch, a getter that throws or a native call during the read, ends the exporter's use
    /// for a screen: something may already hold a port to it, and a later screen of the same exporter would answer that
    /// port. From then on its native calls do nothing and creation throws. The caller still owns the exporter and
    /// disposes it, and creates a new exporter to try again. The getter's exception reaches the caller unchanged.
    /// The Kotlin connection treats a state, editable or keyed-list subscribe that brings no current value as a fault,
    /// so an Android provider that opens one while its hash is read ends the app. An event subscribe expects no
    /// current value, so creation is refused. Once creation begins, the host owns cleanup even if creation throws.
    /// Outermost creation that begins with no change waiting for delivery delivers the changes made during it and checks
    /// editable identity before returning. When <c>AdamE.Oahu.VerifyEditSettlement</c> is enabled, it also verifies the
    /// settled values. If earlier changes are waiting when it begins, it does not deliver on its way out: the turn
    /// already posted delivers them, then the changes made during creation, and a turn makes these checks after creation.
    /// That turn normally runs after creation returns, but a provider that runs a nested UI loop can let it run, and
    /// deliver, during creation. Creating a container or a mount from the screen follows the same rule.
    /// </remarks>
    /// <typeparam name="TScreen">The platform host's screen handle type.</typeparam>
    /// <param name="provider">The host's adapter for the native screen provider.</param>
    /// <returns>The handle the provider created.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is null.</exception>
    /// <exception cref="OahuFaultException">
    /// The call is off the loop thread, or came from value code or the dispatcher's posting callback.
    /// The loop also reports the fault.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The exporter has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The hashes differ, the loop has ended, this exporter already has a sink or is in use for a screen, a native call
    /// reached it during the hash read, an earlier contract check refused it, or the provider returned a null handle.
    /// </exception>
    public TScreen CreateScreen<TScreen>(IOahuScreenProvider<TScreen> provider) where TScreen : class
    {
        _loop.CheckExporterCall(OffThreadMessage);
        return CreateScreenCore(provider);
    }

    private TScreen CreateScreenCore<TScreen>(IOahuScreenProvider<TScreen> provider) where TScreen : class
    {
        ArgumentNullException.ThrowIfNull(provider);

        var drain = _loop.EnterScreenCreation();
        try
        {
            CheckScreenLifetime();
            if (_screenCreation == ScreenCreation.Refused)
                throw new InvalidOperationException(RefusedMessage);
            if (_screenCreation != ScreenCreation.Available)
                throw new InvalidOperationException("This exporter is already in use for a screen.");
            if (_sink is not null)
                throw new InvalidOperationException("This exporter already has a screen's sink.");

            _screenCreation = ScreenCreation.ReadingHash;
            try
            {
                var providerHash = provider.ContractHash;
                if (providerHash != ContractHash)
                {
                    var mismatch = string.Create(CultureInfo.InvariantCulture,
                        $"Contract {ContractName} has exporter hash {ContractHash:x16} and screen provider hash {providerHash:x16}. ") +
                        RebuildMessage;
                    throw new InvalidOperationException(_screenCreation == ScreenCreation.CalledDuringHashRead
                        ? mismatch + " " + CalledDuringHashReadMessage
                        : mismatch);
                }

                if (_screenCreation == ScreenCreation.CalledDuringHashRead)
                    throw new InvalidOperationException(CalledDuringHashReadMessage);

                // Reading the provider's hash can run host code, including a close.
                CheckScreenLifetime();
            }
            catch
            {
                // Something may hold a port to this exporter already, which a later screen of it would answer.
                _screenCreation = ScreenCreation.Refused;
                throw;
            }

            // Once handed the exporter, even a provider that throws can have installed a sink or retained a port.
            _screenCreation = ScreenCreation.Claimed;
            return provider.CreateScreen(this)
                ?? throw new InvalidOperationException("The screen provider returned a null handle.");
        }
        finally
        {
            _loop.ExitNativeCall(drain);
        }
    }

    /// <summary>Creates a checked screen and transfers its lifetime to one owner.</summary>
    /// <remarks>
    /// Uses <see cref="CreateScreen{TScreen}"/> on the UI thread. Ownership transfers on successful return.
    /// From then on, disposing the owner, the exporter, or a mount registered on the owner requests the same ordered
    /// screen close.
    /// If creation fails, the caller still owns the exporter and any resource it supplied. An exporter that the contract
    /// check refused cannot be used for a screen again: the caller disposes it and creates a new one. If the exporter
    /// was disposed during creation, a handle returned by the provider is closed under the usual deferral
    /// rules. If shutdown prevents a deferred close, call <see cref="Dispose()"/> again on the UI thread
    /// after native calls return.
    /// </remarks>
    /// <typeparam name="TScreen">The type of the native screen handle.</typeparam>
    /// <param name="provider">The platform adapter for the native provider.</param>
    /// <param name="closeScreen">Closes the native handle on the UI thread.</param>
    /// <param name="owned">An optional resource the host owns for the view model.</param>
    /// <returns>The screen owner. Dispose it to close the screen.</returns>
    /// <exception cref="ObjectDisposedException">The exporter was disposed before ownership transferred.</exception>
    public OahuScreen<TScreen> CreateOwnedScreen<TScreen>(IOahuScreenProvider<TScreen> provider,
        Action<TScreen> closeScreen, IDisposable? owned = null) where TScreen : class
    {
        _loop.CheckExporterCall(OffThreadMessage);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(closeScreen);
        var screenId = _loop.ScreenOpening(ContractName, out var openingAt);
        TScreen handle;
        try
        {
            handle = CreateScreenCore(provider);
        }
        catch
        {
            _loop.ScreenOpenFailed(ContractName, screenId, openingAt);
            throw;
        }

        // The provider or the final delivery turn can dispose this exporter before handoff.
        var owner = new OahuScreen<TScreen>(_loop, this, handle, closeScreen, _disposed ? null : owned);
        _requestScreenClose = owner.RequestClose;
        if (_disposed)
        {
            // The screen never opened, so its close is not traced.
            _loop.ScreenOpenFailed(ContractName, screenId, openingAt);
            // Only the unreturned handle needs cleanup. A nested close can be retried through this exporter.
            owner.RequestClose();
            throw new ObjectDisposedException(GetType().FullName);
        }

        owner.Opened(ContractName, screenId, openingAt);
        return owner;
    }

    // Native close can pump the dispatcher. The subscriptions stay live until it returns, but the screen
    // can no longer receive messages once its owner has withdrawn the handle.
    internal void BeginScreenClose()
    {
        _screenCreation = ScreenCreation.Closing;
        CloseCompletions();
    }

    // No completion reaches the screen once its close has begun, and a method still running keeps nothing of the
    // screen by its route.
    private void CloseCompletions()
    {
        _completions?.Close();
        _completions = null;
    }

    private void CheckScreenLifetime()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_loop.TakesWork)
            throw new InvalidOperationException("A screen cannot be created after the exporter's loop has ended.");
    }

    /// <summary>Gives the exporter its screen's sink. Called once, before any stream is subscribed.</summary>
    /// <remarks>A second call, a null sink and a call after exporter teardown begins are faults.
    /// While an owned close is deferred, the screen can still make its first connection.</remarks>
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
    /// already, a number that names no stream, a call before <see cref="Connect"/> and a call after exporter
    /// teardown begins. While an owned close is deferred, the screen can still subscribe. If a built-in source or
    /// any built-in input of a derived state belongs to a different loop, the exporter reports a fault naming the
    /// stream before that stream sends a message. The exporter's loop reports it even when the source belongs to a
    /// loop on another thread, and that loop is not faulted.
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
                throw new OahuFaultException($"{StreamText(stream)} was subscribed after the exporter was disposed.");
            if (_sink is null)
                throw new OahuFaultException("The exporter has no sink yet. Connect it before subscribing.");
            if (_subscriptions.ContainsKey(stream))
                throw new OahuFaultException($"{StreamText(stream)} is subscribed already.");

            // Registered before the stream is opened, so that the native side can unsubscribe during the replay.
            var subscription = new Subscription(this);
            _subscriptions.Add(stream, subscription);
            var outer = _opening;
            _opening = subscription;
            try
            {
                var opened = OpenStream(stream)
                    ?? throw new OahuFaultException(
                        $"OpenStream returned null for stream {Number(stream)} of {ContractName}: the contract has no " +
                        "stream with that number, or the exporter opened nothing for it.");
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
    /// exporter teardown begins. While an owned close is deferred, the screen can still run members.
    /// A call before <see cref="Connect"/> runs the method: a method does not need the sink.
    /// </para>
    /// <para>
    /// An edit is run as a method is. Its argument is the value it proposes, read completely before
    /// <see cref="IOahuEditable{T}.Edit"/> is called, and bytes that are not that value are a fault that proposes
    /// nothing. What <see cref="IOahuEditable{T}.Edit"/> throws is a failure, as below. With edit verification
    /// enabled, a settlement mismatch is a fault separate from any failure of the edit. See
    /// <see cref="CallEdit{T}"/> for the checks and their timing.
    /// </para>
    /// <para>
    /// Whatever the method changes before it returns to this call reaches the screen before an outermost call
    /// returns, as for any call the native side makes. A method that throws, or whose <see cref="Task"/> fails or is
    /// cancelled, is a failure, reported to the loop's <see cref="IOahuFailureSink"/> and not thrown here. The one
    /// exception: an <see cref="OperationCanceledException"/> from a method that takes a
    /// <see cref="CancellationToken"/>, once its token has been cancelled, is expected and is not reported. A method run
    /// here is given the screen's token, which <see cref="Dispose()"/> cancels. A <see cref="Task"/> method that
    /// returns null is a fault.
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
    /// <param name="argument">
    /// The method's value or the value an edit proposes, in the wire format, or no bytes for a method that takes none.
    /// </param>
    public void Run(int member, ReadOnlySpan<byte> argument) => RunMember(member, null, argument);

    /// <summary>
    /// Runs a member the screen calls, as <see cref="Run"/> does, and says whether the screen is to be told later that
    /// it has completed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything <see cref="Run"/> does, this does the same way: the argument, the faults, the failures, the drain
    /// before an outermost call returns, and the edits and methods a member's number names. The call's id is the
    /// native side's: the exporter only hands it back, to <see cref="IOahuSink.Complete"/>.
    /// </para>
    /// <para>
    /// Unlike <see cref="Run"/>, it needs the sink, because the completion goes to it: a call before
    /// <see cref="Connect"/> is a fault, reported before the member is invoked, so the member does not run, and the
    /// call returns <see langword="true"/>. Nothing is sent for it after a later <see cref="Connect"/>.
    /// </para>
    /// <para>
    /// It returns <see langword="true"/> when the member's work was over when the call returned: a method that returns
    /// nothing, an edit, a method that threw, a <see cref="Task"/> that had already ended when the method returned,
    /// whatever its outcome, and a call that was a fault. No completion is sent for such a call. An outermost call
    /// returns after its drain, so the screen has then received what the member changed.
    /// </para>
    /// <para>
    /// It returns <see langword="false"/> when the method's <see cref="Task"/> was still running. Then the sink's
    /// <see cref="IOahuSink.Complete"/> is called once with <paramref name="call"/>, unless the screen's close begins or
    /// the loop ends first, in which case it is not called. It is called on the UI thread, in the pass of its run loop
    /// that observes the end of the <see cref="Task"/>, never inside this call or inside another native call. In that
    /// pass the outcome is reported first, as for <see cref="Run"/>; then a delivery turn delivers what is queued,
    /// which holds everything the method changed before its <see cref="Task"/> ended; then the completion is sent. A
    /// <see cref="Task"/> that fails or is cancelled completes the call too, and its failure is reported as for
    /// <see cref="Run"/>. If that report, or that delivery, begins the screen's close, no completion is sent.
    /// </para>
    /// <para>
    /// The one exception is an event source that holds occurrences for its first observer: what it holds, and what it
    /// publishes while it waits to release them, arrive after its release, which can come after the completion, as
    /// <see cref="EventSource{T}(int)"/> says.
    /// </para>
    /// <para>
    /// Until the close, a method still running holds a route to this exporter, by which the completion reaches the
    /// sink. The close empties the route, so after it the method keeps nothing of the screen, as for <see cref="Run"/>.
    /// </para>
    /// <para>
    /// A method that takes a <see cref="CancellationToken"/> is given a token of this call's own, not the screen's.
    /// <see cref="Cancel"/> with <paramref name="call"/> cancels it, until the call can no longer be cancelled: until
    /// the method has thrown, its <see cref="Task"/> had ended when it returned, or the pass that observes the end of
    /// its <see cref="Task"/> has begun. <see cref="Dispose()"/> cancels it too, if it has not been cancelled, after the
    /// screen's token. Cancelling asks: the call still completes when the method's <see cref="Task"/> ends, as above,
    /// and an <see cref="OperationCanceledException"/> it ends with then is not reported, as <see cref="Run"/> says. The
    /// token is never disposed: code the method gave it to may still use it.
    /// </para>
    /// <para>
    /// While such a call can be cancelled, its id names it. An awaited run of a method that takes a token, with the id
    /// of a call that can still be cancelled, is a fault, raised after the argument is read and before the method is
    /// called, so the method does not run, and the call returns <see langword="true"/>. The id may be used again once
    /// the call can no longer be cancelled. A call whose method takes no token, of a method that returns nothing, and of
    /// an edit keeps no id, so its id is not checked against others, and a cancel with it does nothing.
    /// </para>
    /// </remarks>
    /// <param name="member">The member's number in its contract.</param>
    /// <param name="call">The call's id, given by the native side, and handed back to it in the completion.</param>
    /// <param name="argument">
    /// The method's value or the value an edit proposes, in the wire format, or no bytes for a method that takes none.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when no completion follows: the member's work was over when the call returned.
    /// <see langword="false"/> when its <see cref="Task"/> was still running. A completion with
    /// <paramref name="call"/> then follows, unless the screen's close begins or the loop ends first, in which case
    /// none does. That includes a close made during the call itself, as when the method disposes a standalone
    /// exporter. So the native side lets a call it still waits for return when its screen closes.
    /// </returns>
    public bool RunAwaited(int member, long call, ReadOnlySpan<byte> argument) => RunMember(member, call, argument);

    /// <summary>Cancels the token of a call the screen ran with <see cref="RunAwaited"/> that has not completed.</summary>
    /// <remarks>
    /// <para>
    /// A method that takes a <see cref="CancellationToken"/> and is run with <see cref="RunAwaited"/> is given a token
    /// of its call's own, and this cancels it, here, on this thread. What is registered on it runs before this returns,
    /// as <see cref="Dispose()"/> says for the screen's token, and what a callback throws is a failure, reported to the
    /// loop's <see cref="IOahuFailureSink"/> before this returns, under the same rules. A callback may call into an
    /// exporter, as a method may, and may dispose this one. Before an outermost call returns, a delivery turn delivers
    /// what the callbacks changed.
    /// </para>
    /// <para>
    /// Cancelling asks, and ends nothing: the method decides when its <see cref="Task"/> ends, and the completion
    /// follows then, as <see cref="RunAwaited"/> says. An <see cref="OperationCanceledException"/> the method throws or
    /// its <see cref="Task"/> ends with, once its token is cancelled, is expected and is not reported.
    /// </para>
    /// <para>
    /// An id that names no call that can be cancelled is left alone, since a cancel can cross the call's completion on
    /// its way: an id never given, one whose call has completed or whose <see cref="Task"/> had ended when
    /// <see cref="RunAwaited"/> returned, one already cancelled, and the id of a call whose method takes no token, of a
    /// method that returns nothing, or of an edit. So is every id after <see cref="Dispose()"/>, which cancels what is
    /// left, and once the loop has ended. A call on another thread or while code that reads or writes a value is
    /// running is a fault, and cancels nothing.
    /// </para>
    /// </remarks>
    /// <param name="call">The call's id, as the native side gave it to <see cref="RunAwaited"/>.</param>
    public void Cancel(long call)
    {
        if (!TryEnter(out var outermost))
            return;

        try
        {
            // Out of the table before it is cancelled, so that a callback that cancels the call again finds nothing,
            // and a callback that runs the member awaited with the same id is not refused. Nothing is read once the
            // callbacks have run: they may have disposed the exporter.
            if (_loop.TakesWork && _cancellable is { } calls && calls.Remove(call, out var entry))
                CancelAndReport(entry.Source, entry.Member, collect: null);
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

    // Runs a member for Run, with no call id, or for RunAwaited. True when no completion follows.
    private bool RunMember(int member, long? awaitedCall, ReadOnlySpan<byte> argument)
    {
        if (!TryEnter(out var outermost))
            return true;

        var (outerCall, outerMember, outerAwaited, outerLater) = (_call, _member, _awaitedCall, _completesLater);
        _completesLater = false;
        bool completesLater;
        try
        {
            // A broken rule is thrown as the fault it is, for the catch below: the type says the rule is Oahu's, and
            // the default end of the app prints the message only of such a type.
            if (_disposed)
                throw new OahuFaultException($"{MemberText(member)} was run after the exporter was disposed.");

            // The native side awaits through the sink it connected, so an awaited run without one is a broken seam:
            // its completion would have nowhere to go. A plain run needs no sink.
            if (awaitedCall is not null && _sink is null)
            {
                throw new OahuFaultException(
                    $"{MemberText(member)} was run awaited, but the exporter has no sink yet. Connect it before " +
                    "running a member awaited.");
            }

            (_call, _member, _awaitedCall) = (CallState.Expected, member, awaitedCall);
            CallMember(member, argument);
            if (_call == CallState.Expected)
            {
                throw new OahuFaultException(
                    $"CallMember called no method for member {Number(member)} of {ContractName}: the contract has no " +
                    "member with that number, or the exporter called nothing for it.");
            }
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            // What the call it is inside was at: a method may let the screen call again before it returns.
            completesLater = _completesLater;
            (_call, _member, _awaitedCall, _completesLater) = (outerCall, outerMember, outerAwaited, outerLater);
            _loop.ExitNativeCall(outermost);
        }

        return !completesLater;
    }

    /// <summary>Requests teardown through the screen owner, or ends a standalone exporter.</summary>
    /// <remarks>
    /// <para>
    /// After <see cref="CreateOwnedScreen{TScreen}"/> succeeds, this requests the same ordered teardown as
    /// disposing the returned owner. A request inside a native call waits for a later UI pass, except that, once
    /// registration has returned, a mount's unregister callback runs at once; a close requested during registration
    /// calls it when the close runs. The usual rules for native calls still apply until exporter teardown begins, after
    /// native close returns. Cleanup failures reach the failure sink together after teardown. The owner also handles a
    /// repeated request after shutdown if a deferred close still needs to run.
    /// </para>
    /// <para>
    /// For a standalone exporter, the host disposes it after the native screen has closed. Streams that are still subscribed then are ended
    /// quietly. Then the screen's <see cref="CancellationToken"/>, which methods that take one were given, is
    /// cancelled, here, on this thread: what is registered on it runs before this returns, on this thread, unless it
    /// was registered to run in a <see cref="SynchronizationContext"/>, as the next paragraph says. After it, the token
    /// of each call run with <see cref="RunAwaited"/> that can still be cancelled, as <see cref="Cancel"/> says, is
    /// cancelled the same way, in the order of the calls' ids, and what this and the next paragraphs say of the screen's
    /// token holds for each. A call on another
    /// thread, while code that reads or writes a value is running, or from inside the dispatcher's
    /// <see cref="IOahuDispatcher.TryPost"/> on this thread, is a fault and ends nothing, and so is a second call made
    /// there. A second call made where a call is allowed does nothing.
    /// </para>
    /// <para>
    /// A callback registered with <c>useSynchronizationContext</c> runs through that context's
    /// <see cref="SynchronizationContext.Send"/>, while this waits, wherever that <c>Send</c> runs it: the base
    /// <see cref="SynchronizationContext"/> on this thread, another context perhaps on a thread of its own. WinUI's
    /// <c>DispatcherQueueSynchronizationContext</c> does not support <c>Send</c> and throws
    /// <see cref="NotSupportedException"/>, so there such a callback does not run, and this reports that exception as a
    /// failure; .NET calls <c>Send</c> even for a callback registered on this thread. A callback that needs the UI
    /// thread never needs <c>useSynchronizationContext</c>: the token is cancelled on the UI thread, so the default
    /// registration runs it there, and registering with a context can only move it off that thread or, on WinUI, stop
    /// it from running. A callback that must run on another thread, such as one releasing what that thread owns, can
    /// register with that thread's context, if the context supports <c>Send</c>. This is for a callback registered
    /// before this is called. One registered after it, on the token already cancelled, runs at once inside
    /// <see cref="CancellationToken.Register(Action, bool)"/>, on the thread that registers it, and not through any
    /// context; what it throws comes out of <c>Register</c>, and is not reported here.
    /// </para>
    /// <para>
    /// What a callback registered on the token throws is a failure, as it is when a method throws: every callback
    /// still runs, and then what each threw is reported to the loop's <see cref="IOahuFailureSink"/>, as it was
    /// thrown, in the order they threw, before this returns. An <see cref="OperationCanceledException"/> a callback
    /// throws is expected and is not reported. An <see cref="AggregateException"/> a callback throws is one failure,
    /// reported whole, whatever it holds. That includes the one a token source linked to the token throws from its own
    /// cancel when its callbacks throw.
    /// </para>
    /// <para>
    /// When a callback throws, the runtime builds an <see cref="AggregateException"/> of what they threw, and takes its
    /// message from its resources, which reads the thread's UI culture. If the UI culture throws then, what it threw is
    /// reported as the one failure in place of what the callbacks threw, which the runtime never gave out, and this
    /// still throws nothing. If what the culture throws is itself an <see cref="AggregateException"/>, it cannot be told
    /// from the runtime's: what it holds is reported as what the callbacks threw would be, each failure on its own and
    /// no cancellation. An empty one, which the runtime's never is, is reported whole, as the one failure. If what the
    /// culture throws is an <see cref="OperationCanceledException"/>, nothing is reported, as for a cancellation a
    /// callback throws. When no callback throws, the UI culture is not read.
    /// </para>
    /// <para>
    /// A <see cref="Task"/> method still running goes on, and its failure is still reported, unless it is a
    /// cancellation from a method that takes a token.
    /// </para>
    /// <para>
    /// A disposed exporter may be kept. It keeps nothing of the screen by that, as the remarks of the class say.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        // First, as every way in does: a second call is checked as the first was.
        try
        {
            _loop.CheckExporterCall(OffThreadMessage);
        }
        catch (OahuFaultException)
        {
            // Reported by the check.
            return;
        }

        if (_requestScreenClose is { } requestClose)
            requestClose();
        else
            DisposeCore(collect: null);
    }

    // Standalone disposal, with no collect, reports each cancellation failure as it happens, naming the member of a
    // call's own token. A screen owner collects them alongside its other cleanup failures, and reports them as the
    // close's. Subscription faults still follow the loop's fatal path.
    internal void DisposeCore(Action<Exception>? collect)
    {
        // Keep routing through the owner until its native close callback has returned.
        _requestScreenClose = null;
        if (_disposed)
            return;

        GC.SuppressFinalize(this);
        _disposed = true;

        // What is left is a husk: the host or the app may keep a disposed exporter, and it keeps nothing of the screen
        // by it. Not the sink, not the edits whose checks still waited, and not the writers, which hold the bytes of
        // the last messages, and not the route by which a method still running would tell the screen it completed. The
        // streams are ended below, and each lets go of what it forwarded.
        _sink = null;
        CloseCompletions();
        _settling = null;
        _writers.Clear();

        // Taken now, so that the calls' tokens are cancelled below, by this, in order, and not by a Cancel that a
        // callback or a stream's end makes first. The table is emptied, not only let go of: a method still running
        // holds it. A disposed exporter keeps none of them.
        var cancellable = _cancellable?.OrderBy(entry => entry.Key).ToArray();
        _cancellable?.Clear();
        _cancellable = null;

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

        // After the streams, so that nothing a method does as it stops reaches the screen that closed. Then each call's
        // own, in the order of the calls' ids.
        // The screen's token is shared by the methods of every member, so what its callbacks throw names none.
        if (_closing is { } closing)
            CancelAndReport(closing, member: null, collect);

        foreach (var (_, entry) in cancellable ?? [])
            CancelAndReport(entry.Source, entry.Member, collect);
    }

    // Cancels the source of a method's token, and reports what its callbacks threw. It throws nothing: Cancel and the
    // close each go on afterwards. The close's rule for the screen's token is the rule for every token a method is
    // given, so a call's own is cancelled by this too, by the close and by Cancel.
    //
    // A call's source is not linked to the screen's, though the close cancels both: a linked source cancels from a
    // callback on the screen's token, and throws its own callbacks' exceptions to the screen's cancel wrapped in an
    // aggregate of its own, which the close would report whole, as one failure, and it would turn a callback's
    // cancellation, which is expected, into that reported failure. Nor is a call's source ever disposed, as the
    // screen's is not: code the method gave its token to may still use the token, after the call and after the close.
    //
    // A failure goes to collect when it is given, and is otherwise reported naming the member, if there is one. The
    // names never change, so they may be read after the callbacks have disposed the exporter.
    private void CancelAndReport(CancellationTokenSource source, int? member, Action<Exception>? collect)
    {
        try
        {
            source.Cancel();
        }
        catch (AggregateException thrown) when (thrown.InnerExceptions.Count > 0)
        {
            // The wrapper is the cancel's own, around what each callback threw. Every callback has run. A callback is
            // the view model's code, or code it gave the token to, so what it threw is a failure as it was thrown, as
            // it is when a method throws: an aggregate a callback threw is one failure, reported whole, and that
            // includes the one a linked token source throws from its own cancel. A cancellation is expected here as it
            // is there. An aggregate that the UI culture throws as the cancel builds this wrapper comes out here too,
            // and nothing tells it from the wrapper: what it holds is taken for what the callbacks threw. An empty one
            // is not the cancel's, which wraps at least the one callback that threw, so it goes on to the catch below.
            foreach (var failure in thrown.InnerExceptions)
            {
                if (failure is not OperationCanceledException)
                    Report(failure);
            }
        }
        catch (OperationCanceledException)
        {
            // Thrown by the UI culture, as below: a cancellation, which once the token is cancelled is not reported, as
            // it is not when the culture's aggregate holds one, above.
        }
        catch (Exception thrown)
        {
            // The cancel throws nothing else of its own: the token source is never disposed, and every callback has
            // run, since the cancel does not stop at the first that throws. When one throws, a cancellation included,
            // the cancel builds its wrapper, whose message the runtime reads from its resources by the UI culture, and
            // the culture is the app's. What the culture threw as the wrapper was built leaves in the wrapper's place,
            // and the wrapper, with what the callbacks threw, was never made, so which of them threw what cannot be
            // known. What the culture threw is reported as a failure in their place: it is the app's code that threw,
            // and this throws nothing to the host. So is an empty aggregate, which only the culture throws, reported
            // whole. This is the cancel's own rule. A method's task that ends once its token is cancelled reports
            // nothing that replaces its cancellation, since that cancellation is expected, while here a callback
            // threw, which may have been a failure.
            Report(thrown);
        }

        void Report(Exception failure)
        {
            if (collect is not null)
                collect(failure);
            else
                ReportFailure(failure, member);
        }
    }

    /// <summary>
    /// The native name of a member, for a failure or a fault that names it: the name the generator gives the member in
    /// Swift and Kotlin, in lower camel case, and for an edit, its editable's name.
    /// </summary>
    /// <remarks>
    /// The generated exporter overrides it. It is read when something fails or a rule is broken, and when a
    /// <see cref="Task"/> method returns a <see cref="Task"/> still running, which keeps the name and not the exporter
    /// for a failure it reports later. It may be read after <see cref="Dispose()"/>. It must not throw, and it returns
    /// the same name for a number every time.
    /// </remarks>
    /// <param name="member">The member's number in its contract.</param>
    /// <returns>The name, or <see langword="null"/>, which this returns, for the number alone.</returns>
    protected virtual string? MemberName(int member) => null;

    /// <summary>
    /// The native name of a stream, for a fault that names it: the name the generator gives the stream in Swift and
    /// Kotlin, in lower camel case.
    /// </summary>
    /// <remarks>
    /// The generated exporter overrides it. It is read only when a rule is broken. It must not throw.
    /// </remarks>
    /// <param name="stream">The stream's number in its contract.</param>
    /// <returns>The name, or <see langword="null"/>, which this returns, for the number alone.</returns>
    protected virtual string? StreamName(int stream) => null;

    // Reports a failure of a member, by number, or of none, naming the contract and the member.
    private void ReportFailure(Exception failure, int? member) =>
        _loop.ReportFailure(failure, ContractName, member is { } number ? MemberName(number) ?? Number(number) : null);

    // A stream or a member as a fault's message names it: "Stream 3 (Tasks.items)", or, for an exporter that gives no
    // names, "Stream 3 of Tasks". The kind is the word before the number, capitalized at the start of a sentence.
    internal string StreamText(int stream, string kind = "Stream") => Text(kind, stream, StreamName(stream));

    private string MemberText(int member) => Text("Member", member, MemberName(member));

    private string Text(string kind, int number, string? name) =>
        name is null
            ? kind + " " + Number(number) + " of " + ContractName
            : kind + " " + Number(number) + " (" + ContractName + "." + name + ")";

    // The form of a contract's native name, which is the form of the contract interface's own name: ASCII only, so
    // that the name is one in every native language, and an upper-case first letter, as a type's name has. Names in
    // docs/contracts.md gives the rule, OahuContractAttribute's remarks repeat it, and the build package's
    // NativeSourceWriter checks it of each name it writes a file for.
    private static bool IsNativeName(string name)
    {
        if (name.Length == 0 || !char.IsAsciiLetterUpper(name[0]))
            return false;

        foreach (var character in name)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '_')
                return false;
        }

        return true;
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

        var observer = new ValueObserver<T>(subscription, stream, write, isEditable: source is IOahuEditable<T>);
        subscription.Forwards(observer, source);
        return SubscribeSource(source, observer, stream);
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

        var observer = new BatchObserver<T>(subscription, stream, writeRow);
        subscription.Forwards(observer, list);
        return SubscribeSource(list, observer, stream);
    }

    private IDisposable SubscribeSource<T>(IObservable<T> source, IObserver<T> observer, int stream)
    {
        if (source is IOahuExporterSource<T> builtIn)
            return builtIn.SubscribeToExporter(observer, new ExporterStream(_loop, stream, this));

        // A forwarding state adapter is still subscribed through its own Subscribe, which may do work of its own, but
        // the built-in state it forwards to, as a derived state over it would find it, has its loop checked first.
        if (source is IOahuStateAdapter<T> adapter && ForwardedTo(adapter) is { } forwarded)
        {
            forwarded.CheckWatchThread(
                new HashSet<IOahuWatchedState>(ReferenceEqualityComparer.Instance), new ExporterStream(_loop, stream, this));
        }

        return source.Subscribe(observer);
    }

    // The built-in state at the end of an adapter's backing chain, or null. An adapter whose chain cannot be followed,
    // one with a missing backing state, a cycle or a getter that throws, is subscribed to unchecked, as it always was:
    // the check adds no fault of its own.
    private static IOahuWatchedState? ForwardedTo<T>(IOahuStateAdapter<T> adapter)
    {
        try
        {
            return StateWatch.ResolveInput<T>(adapter) as IOahuWatchedState;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs the member a number names: calls one of the view model's methods, with <c>Call</c> or <c>CallTask</c>, or
    /// proposes a value for one of its editables, with <see cref="CallEdit{T}"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It calls one of the three once, and does nothing else with <paramref name="argument"/>. For a number that
    /// names no member of the contract it calls nothing, and <see cref="Run"/> raises the fault for that.
    /// </para>
    /// <para>
    /// A member that is an editable's edit goes through <see cref="CallEdit{T}"/>, which is given the editable and its
    /// number as a stream. It does not go through <c>Call</c> with a method that calls
    /// <see cref="IOahuEditable{T}.Edit"/>: that makes the edit too, and checks nothing. Only
    /// <see cref="CallEdit{T}"/> checks that the editable is the object the stream forwards to the screen. It also
    /// checks settlement when <c>AdamE.Oahu.VerifyEditSettlement</c> is enabled.
    /// </para>
    /// </remarks>
    /// <param name="member">The member's number in its contract.</param>
    /// <param name="argument">The argument, as <see cref="Run"/> received it.</param>
    protected abstract void CallMember(int member, ReadOnlySpan<byte> argument);

    /// <summary>Calls a method that takes no value and returns nothing.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="method"/> is a fault that names the member.
    /// What the method throws is a failure.
    /// </remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method.</param>
    protected void Call(ReadOnlySpan<byte> argument, Action method)
    {
        StartCall(argument, method, nameof(Call));
        try
        {
            method();
        }
        catch (Exception failure)
        {
            ReportFailure(failure, _member);
        }
    }

    /// <summary>Calls a method that takes a value and returns nothing.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="read"/> or <paramref name="method"/> is a
    /// fault that names the member. A value that does not read is a fault, and the method is not called. What the
    /// method throws is a failure.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value.</param>
    protected void Call<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Action<T> method)
    {
        var value = StartCall(argument, read, method, nameof(Call));
        try
        {
            method(value);
        }
        catch (Exception failure)
        {
            ReportFailure(failure, _member);
        }
    }

    /// <summary>Calls a method that takes no value and returns a <see cref="Task"/>.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="method"/> is a fault that names the member.
    /// What the method throws, and a <see cref="Task"/> that fails or is cancelled, is a failure. A <see cref="Task"/>
    /// that is null is a fault.
    /// </remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method.</param>
    protected void CallTask(ReadOnlySpan<byte> argument, Func<Task> method)
    {
        StartCall(argument, method, nameof(CallTask));
        Task? task;
        try
        {
            task = method();
        }
        catch (Exception failure)
        {
            ReportFailure(failure, _member);
            return;
        }

        Observe(task, tokenSource: null, call: null);
    }

    /// <summary>Calls a method that takes a value and returns a <see cref="Task"/>.</summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="read"/> or <paramref name="method"/> is a
    /// fault that names the member. A value that does not read is a fault, and the method is not called. What the
    /// method throws, and a <see cref="Task"/> that fails or is cancelled, is a failure. A <see cref="Task"/> that is
    /// null is a fault.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value.</param>
    protected void CallTask<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Func<T, Task> method)
    {
        var value = StartCall(argument, read, method, nameof(CallTask));
        Task? task;
        try
        {
            task = method(value);
        }
        catch (Exception failure)
        {
            ReportFailure(failure, _member);
            return;
        }

        Observe(task, tokenSource: null, call: null);
    }

    /// <summary>
    /// Calls a method that takes no value, takes a <see cref="CancellationToken"/>, and returns a <see cref="Task"/>.
    /// </summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="method"/> is a fault that names the member.
    /// For <see cref="Run"/> the token is the screen's, which is cancelled when the exporter is disposed. For
    /// <see cref="RunAwaited"/> it is the call's own, which <see cref="Cancel"/> cancels, and the disposal too; an id
    /// that names a call that can still be cancelled is a fault, and the method is not called. What the method throws,
    /// and a <see cref="Task"/> that fails or is cancelled, is a failure, except an
    /// <see cref="OperationCanceledException"/> once the token is cancelled. A <see cref="Task"/> that is null is a
    /// fault.
    /// </remarks>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it: it must have no bytes.</param>
    /// <param name="method">Calls the view model's method with the token.</param>
    protected void CallTask(ReadOnlySpan<byte> argument, Func<CancellationToken, Task> method)
    {
        StartCall(argument, method, nameof(CallTask));
        var (source, call) = MethodToken();
        Task? task;
        try
        {
            task = method(source.Token);
        }
        catch (Exception failure)
        {
            EndCancellable(_cancellable, call, source);
            ReportUnlessCancelled(failure, source);
            return;
        }

        Observe(task, source, call);
    }

    /// <summary>
    /// Calls a method that takes a value, takes a <see cref="CancellationToken"/>, and returns a <see cref="Task"/>.
    /// </summary>
    /// <remarks>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="read"/> or <paramref name="method"/> is a
    /// fault that names the member. A value that does not read is a fault, and the method is not called. For
    /// <see cref="Run"/> the token is the screen's, which is cancelled when the exporter is disposed. For
    /// <see cref="RunAwaited"/> it is the call's own, which <see cref="Cancel"/> cancels, and the disposal too; an id
    /// that names a call that can still be cancelled is a fault, and the method is not called. What the method throws,
    /// and a <see cref="Task"/> that fails or is cancelled, is a failure, except an
    /// <see cref="OperationCanceledException"/> once the token is cancelled. A <see cref="Task"/> that is null is a
    /// fault.
    /// </remarks>
    /// <typeparam name="T">The type of the method's value.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the value. The whole argument must be the value.</param>
    /// <param name="method">Calls the view model's method with the value and the token.</param>
    protected void CallTask<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, Func<T, CancellationToken, Task> method)
    {
        var value = StartCall(argument, read, method, nameof(CallTask));
        var (source, call) = MethodToken();
        Task? task;
        try
        {
            task = method(value, source.Token);
        }
        catch (Exception failure)
        {
            EndCancellable(_cancellable, call, source);
            ReportUnlessCancelled(failure, source);
            return;
        }

        Observe(task, source, call);
    }

    /// <summary>Proposes a value for an editable: the edit the screen makes.</summary>
    /// <remarks>
    /// <para>
    /// Called from <see cref="CallMember"/> only. A null <paramref name="read"/> is a fault that names the member. A
    /// value that does not read is a fault, and nothing is proposed. What <see cref="IOahuEditable{T}.Edit"/> throws
    /// is a failure, as for a method.
    /// </para>
    /// <para>
    /// The edit is of the editable the screen shows. While <paramref name="stream"/> is subscribed, the exporter keeps
    /// the object <see cref="Forward"/> was given for it, and <paramref name="editable"/> must be that object: another
    /// one is a fault, raised before <see cref="IOahuEditable{T}.Edit"/> is called, so nothing is proposed. So is the
    /// same object forwarded as something other than an editable of <typeparamref name="T"/>. The usual cause is a
    /// property of the view model that makes a new editable each time it is read: a stream's property returns the
    /// same object at every read. A built-in <see cref="EditableSource{T}"/>, or an editable made with
    /// <see cref="OahuEditable.FromProperty{T}"/>, must belong to this exporter's loop,
    /// even when the stream has no subscription. A mismatch raises a fault naming the stream on the exporter's
    /// loop before the accept function runs. An unbound source binds on its first edit. When delivery
    /// finishes, every edit of the stream must have used the object of the subscription then in effect, including one
    /// opened during an edit, and the value type that subscription forwards: while a subscription is in effect when
    /// delivery finishes, one object edited as editables of different value types in that delivery is a fault. If the
    /// stream has no subscription then, there is nothing to compare with. Both identity checks apply regardless of the settlement
    /// verification switch. A null <paramref name="editable"/> is a fault that names the stream, as a null stream is
    /// for <see cref="Forward"/>.
    /// </para>
    /// <para>
    /// The editable settles on a value before <see cref="IOahuEditable{T}.Edit"/> returns: the proposal, another
    /// value, or the value it held. When the <c>AdamE.Oahu.VerifyEditSettlement</c> switch is enabled, the exporter
    /// checks that result at the end of a delivery turn if no native call is still active. An outermost native call
    /// that drains checks after its drain, before returning. This includes edits made in the initial replay of an
    /// outermost subscription, even when its callback pumps a turn and the edit is made during that turn.
    /// The check runs before <see cref="IOahuSink.Complete"/> at that point, so an edit made during that call is
    /// checked after its own delivery.
    /// Work the run loop reaches during the check waits until it has ended. The value last sent to
    /// the screen on <paramref name="stream"/> must then be equal to <see cref="IOahuState{T}.Current"/>, as values
    /// are compared for a state. If it is not, the editable settled late or delivered out of order, and that is a
    /// fault. The check also runs after an edit that threw. It is skipped, and reads nothing of the editable's, for a
    /// stream that is not subscribed or has sent nothing yet, once exporter teardown begins, or once the loop ends.
    /// If an edit requests an owned screen's close, teardown waits for native close to return. Verification can
    /// still read <see cref="IOahuState{T}.Current"/> in the meantime. Reading it and comparing the values is
    /// code that only reads: a call into an exporter from it is a fault and does nothing, as from a codec. That code
    /// can still end the loop, and so can another thread while it runs. Once the loop ends, the exporter skips any remaining comparisons.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The editable's value type.</typeparam>
    /// <param name="argument">The argument, as <see cref="CallMember"/> received it.</param>
    /// <param name="read">Reads the proposed value. The whole argument must be the value.</param>
    /// <param name="stream">The editable's number as a stream, which <see cref="OpenStream"/> forwards.</param>
    /// <param name="editable">The view model's editable.</param>
    protected void CallEdit<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read, int stream, IOahuEditable<T> editable)
    {
        // First, so that outside CallMember the caller is told that: no call from the native side is in progress there
        // to raise a fault thrown here. Then what it was given, before the argument is read, as for a method.
        StartCall();
        if (read is null)
            throw NoReader(nameof(CallEdit));
        if (editable is null)
            throw NoSource(stream, "editable");

        var value = ReadArgument(argument, read);

        // Before the edit: one given another object than the stream forwards would change a value the screen does not
        // show, and the check afterwards would compare two unrelated things.
        EditedSender(stream, editable);
        if (editable is IOahuBuiltInEditable source && source.BindForEdit() != _loop)
            throw new OahuFaultException(
                $"{StreamText(stream)} cannot edit {source.Kind} bound to a different loop. " +
                "Create the view model again for the new screen.");

        try
        {
            editable.Edit(value);
        }
        catch (Exception failure)
        {
            ReportFailure(failure, _member);
        }

        // The edit can have disposed the exporter. No check runs then, so none is registered: it would hold the
        // editable until the loop next delivers. A check an earlier edit registered is still the loop's, and holds the
        // exporter. If the loop ended meanwhile, it drops that check now, as it does below for a live exporter, so
        // nothing is kept until the outer call returns.
        if (_disposed)
        {
            _loop.DropWorkIfEnded();
            return;
        }

        // The loop can have ended during the edit, by this edit's code or by another thread, and this edit then adds no
        // check. The first edit since a delivery registers the checks with the loop, which drops them at once if it
        // has ended. A later edit has the loop drop what it holds if it has ended, which drops the checks registered
        // then. Either way the exporter is told, and has no checks left.
        if (_settling is null)
        {
            _settling = [];
            _loop.WhenDelivered(CheckSettlements, DropSettlements, check: true);
        }
        else
        {
            _loop.DropWorkIfEnded();
        }

        if (_settling is null)
            return;

        // A subscription has one source and one value type. Keep each mismatch until delivery finishes.
        object? commonSource = editable;
        Type? commonValueType = typeof(T);
        if (_settling.TryGetValue(stream, out var previous))
        {
            if (!ReferenceEquals(previous.CommonSource, editable))
                commonSource = null;
            if (previous.CommonValueType != typeof(T))
                commonValueType = null;
        }

        _settling[stream] = new PendingEdit(commonSource, commonValueType, static (exporter, number, edit) =>
            exporter.CheckSettled<T>(number, edit));
    }

    // The loop ended before the checks ran. They hold the editables that were edited, and an exporter that is never
    // disposed would keep those for good.
    private void DropSettlements() => _settling = null;

    // Runs the settlement checks of the edits made since the last delivery, which has now reached the screen. A fault ends the remaining checks.
    private void CheckSettlements()
    {
        // None are left when the exporter was disposed since they were given.
        var checks = _settling;
        _settling = null;
        if (checks is null || _disposed || !_loop.TakesWork)
            return;

        foreach (var (stream, edit) in checks)
        {
            // The check before this one can have ended the loop, from its value code or by another thread meanwhile.
            // Nothing is delivered then, so nothing more of the view model's is read.
            if (!_loop.TakesWork)
                return;

            try
            {
                edit.Check(this, stream, edit);
            }
            catch (Exception fault)
            {
                _loop.RaiseFault(fault);
            }
        }
    }

    private void CheckSettled<T>(int stream, PendingEdit edit)
    {
        // Nothing of the view model's runs for a stream that has been sent nothing to compare with. The stream can
        // have been subscribed since the edit, so what it forwards is looked at again.
        var editable = (IOahuEditable<T>?)edit.CommonSource;
        if (EditedSender(stream, editable) is not { } sender)
            return;
        if (edit.CommonValueType is null)
        {
            throw new OahuFaultException(
                $"Edits of {StreamText(stream, "stream")} used different value types during one delivery. " +
                "Every edit must use the value type the stream forwards when delivery finishes.");
        }

        if (!sender.HasSent || !VerifyEditSettlement)
            return;
        Debug.Assert(editable is not null, "A subscribed sender matched this editable.");

        // Current and the comparison are value code: while they run, nothing gets into an exporter, so the stream
        // is still subscribed afterwards. They can still end the loop, and so can another thread. A loop that ends here skips the comparison.
        bool settled;
        using (_loop.EnterValueCode())
        {
            var current = editable.Current;
            if (!_loop.TakesWork)
                return;

            settled = EqualityComparer<T>.Default.Equals(sender.Last, current);
        }

        if (settled || !_loop.TakesWork)
            return;

        throw new OahuFaultException(
            $"The edit of {StreamText(stream, "stream")} returned before its value settled: once what the call changed " +
            "had reached the screen, the editable's Current was not the value last sent to the screen. Edit must " +
            "accept, change or refuse the proposal before it returns, and the editable must deliver its value in " +
            "order: not after an await, a timer or a posted callback, and not an older value after a newer one.");
    }

    // What sends the stream an edit names, for the check of what the edit settled on. Null when nothing is checked:
    // the stream is not subscribed, or is being opened and has forwarded nothing yet. What a subscribed stream forwards
    // must be the editable itself, as an editable of T.
    private ValueObserver<T>? EditedSender<T>(int stream, IOahuEditable<T>? editable)
    {
        if (!_subscriptions.TryGetValue(stream, out var subscription) || subscription.Source is not { } source)
            return null;

        if (editable is null)
        {
            throw new OahuFaultException(
                $"Edits of {StreamText(stream, "stream")} used different objects during one delivery. " +
                "Every edit must use the editable the stream forwards when delivery finishes. A stream's property " +
                "returns the same object each time it is read: the likely cause is a property that makes a new " +
                "editable at each read.");
        }

        if (!ReferenceEquals(source, editable))
        {
            throw new OahuFaultException(
                $"The edit of {StreamText(stream, "stream")} was given a different object from the one the stream forwards " +
                "to the screen. A stream's property returns the same object each time it is read: the likely cause " +
                "is a property that makes a new editable at each read.");
        }

        // The same object, forwarded as something else: a state of another type, or a keyed list.
        if (subscription.Sender is not ValueObserver<T> { IsEditable: true } sender)
        {
            throw new OahuFaultException(
                $"{StreamText(stream)} is not an editable of {typeof(T)}, so it is not the one edited.");
        }

        return sender;
    }

    // Checks that a method is called from CallMember, once, that it was given one, and that a method that takes no
    // value was sent none.
    private void StartCall(ReadOnlySpan<byte> argument, Delegate? method, string helper)
    {
        StartCall();
        if (method is null)
            throw NoMethod(helper);

        try
        {
            new OahuReader(argument).EnsureEnd();
        }
        catch (OahuFormatException notTheValue)
        {
            throw NotTheValue(notTheValue);
        }
    }

    // Checks as above, and that it was given a reader, then reads the whole argument as the method's value.
    private T StartCall<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T>? read, Delegate? method, string helper)
    {
        StartCall();
        if (read is null)
            throw NoReader(helper);
        if (method is null)
            throw NoMethod(helper);

        return ReadArgument(argument, read);
    }

    // Reads the whole argument as the value, for a call that has been started.
    private T ReadArgument<T>(ReadOnlySpan<byte> argument, OahuReadFunc<T> read)
    {
        try
        {
            var reader = new OahuReader(argument);
            T value;

            // The reader is value code: while it runs, nothing gets into an exporter.
            using (_loop.EnterValueCode())
                value = read(ref reader);

            reader.EnsureEnd();
            return value;
        }
        catch (OahuFormatException notTheValue)
        {
            throw NotTheValue(notTheValue);
        }
    }

    // The fault for an argument that does not read. The reader's exception says what is wrong with the bytes and
    // where, and only the exporter knows which member they were for, so the fault says both.
    private OahuFaultException NotTheValue(OahuFormatException notTheValue) =>
        new(
            $"{MemberText(_member)}'s argument is not its value in the wire format: {notTheValue.Message}",
            notTheValue);

    // Inside CallMember, a fault Run raises, and outside it an exception for the code that called. Before anything
    // else is checked, so that outside CallMember the caller is told that.
    private void StartCall()
    {
        switch (_call)
        {
            case CallState.Expected:
                _call = CallState.Made;
                break;
            case CallState.Made:
                // Inside CallMember, so Run raises it: a fault, as any rule the exporter checks.
                throw new OahuFaultException(
                    "CallMember called a second method for one member. It calls Call, CallTask or CallEdit once for each " +
                    "member.");
            default:
                // Outside CallMember there is no call from the native side to end: this goes to the code that called.
                throw new InvalidOperationException("Call, CallTask and CallEdit are called from CallMember only.");
        }
    }

    // The source of the token a method that takes one is given, once its argument has read, and the id that names its
    // call while it can be cancelled. A plain run's is the screen's, made at the first such run, which the dispose
    // cancels, and it has no id. An awaited run's is the call's own, put in the table before the method is called, so
    // that a Cancel the native side makes while the method runs, before it returns its task, finds it.
    private (CancellationTokenSource Source, long? Call) MethodToken()
    {
        if (_awaitedCall is not { } call)
            return (_closing ??= new CancellationTokenSource(), null);

        var calls = _cancellable ??= [];
        if (calls.ContainsKey(call))
        {
            throw new OahuFaultException(
                $"{MemberText(_member)} was run awaited as call {Number(call)}, the id of a call that has not " +
                "completed and can still be cancelled. The native side gives each call an id of its own.");
        }

        var source = new CancellationTokenSource();
        calls.Add(call, new Cancellable(source, _member));
        return (source, call);
    }

    // The call can no longer be cancelled: its method threw, or its task had ended, or the pass that observes its end
    // has begun. Its source leaves the table, unless a Cancel or the close took it out first, and the same id may name
    // another call since then. A call with no id or no source, of a plain run or a method that takes no token, has no
    // entry.
    private static void EndCancellable(
        Dictionary<long, Cancellable>? calls, long? call, CancellationTokenSource? source)
    {
        if (call is { } id && source is not null && calls is not null && calls.TryGetValue(id, out var current)
            && ReferenceEquals(current.Source, source))
        {
            calls.Remove(id);
        }
    }

    // A cancellation is expected once the method's token is cancelled, whatever token it carries: by the close, or for
    // a call run awaited, by a cancel of that call.
    private void ReportUnlessCancelled(Exception failure, CancellationTokenSource source)
    {
        if (failure is OperationCanceledException && source.IsCancellationRequested)
            return;

        ReportFailure(failure, _member);
    }

    // Reports the outcome of a method's task: now if it has ended, or through the loop, on its thread, once it ends.
    // A task still running holds only the loop and its token's source, not the exporter: a method can outlive its
    // screen, and the screen, its sink and its view model are not kept for it. The source is the screen's, or an
    // awaited call's own, which the exporter's table holds while the call can be cancelled, and which holds nothing of
    // the exporter. Nor is the execution context of the call that started it, which holds whatever the app's async
    // locals held then: ContinueWith captures it for as long as the task runs, so the continuation is attached with
    // its flow suppressed, and captures none. Nothing here needs one: the report runs on the loop's thread, as the
    // dispatcher runs it.
    //
    // The end is observed on the thread that ends the task, before the code that ended it goes on, unless the task
    // runs its continuations asynchronously or that thread's stack is too deep, when the runtime runs it on a pool
    // thread. All it does is post the report, which is safe on any thread. So a task that ends on the loop's thread,
    // as one whose method awaits work of the loop's does, has its report queued when the code that ended it returns:
    // a test loop's run that ends it, or the next one, runs the report. An awaiter does not do that: it runs no
    // continuation inline on a thread with a synchronization context of its own, as the loop's thread has, and queues
    // it to the pool, which posts the report some time later.
    //
    // A method the native side runs awaited holds the route as well, which the close empties, so that it then reaches
    // nothing of the screen either. One run as the native close runs, after the close has begun, is given a route that
    // the end of that close, the exporter's disposal, empties: the report waits for the native call to end, so no
    // completion is sent for it. One whose exporter is disposed already, as a standalone exporter is at once when the
    // method disposes it, is given no route: its call still says that the task is running, and no completion follows,
    // as after any close. A route made then would never be emptied, and would keep the disposed exporter. The
    // disposal emptied the table too, so its token's source has no entry to take out.
    //
    // The token's source is given for a method that takes one, and the call's id for one the native side runs awaited
    // with a token of its call's own, the id that names it in the table. A task can end on another thread at any
    // moment, so it is read once whether it has ended, and that one read decides both what the run returns and when
    // the call leaves the table: now, when the run returns true, or as the pass that observes the end begins, when a
    // completion follows. A call whose task has ended, or that is a fault for want of one, leaves it before its
    // outcome is reported, so a failure sink that cancels it finds nothing.
    private void Observe(Task? task, CancellationTokenSource? tokenSource, long? call)
    {
        if (task is null)
        {
            EndCancellable(_cancellable, call, tokenSource);
            throw new OahuFaultException("A Task method returned null instead of a Task.");
        }

        if (task.IsCompleted)
        {
            EndCancellable(_cancellable, call, tokenSource);
            if (Outcome(_loop, task, tokenSource) is { } failure)
                ReportFailure(failure, _member);
            return;
        }

        if (_awaitedCall is not null)
            _completesLater = true;

        // A task that ends after the read above, before the continuation is attached, still runs the continuation, on
        // this thread as it is attached: it posts the report as for a task that ends later, and the report takes the
        // call out of the table.
        //
        // The task names its failure by the member that started it, which a later pass cannot ask the exporter for:
        // the exporter may be closed and gone by then, and a nested call changes the member in progress. So it holds
        // the names, read here, and not the exporter. The member's name is the generated one, a literal, or null and
        // then the number, which is written only if the task fails.
        var origin = new Origin(ContractName, MemberName(_member), _member);
        Action ended;
        if (_awaitedCall is not { } awaited || _disposed)
        {
            ended = new RunningMethod(_loop, task, tokenSource, origin).Ended;
        }
        else
        {
            // The table only for a call that is in it: one whose method takes a token, and was given one of its own.
            var cancellable = call is null ? null : _cancellable;
            var route = _completions ??= new CompletionRoute(this);
            ended = new AwaitedMethod(_loop, task, tokenSource, origin, cancellable, route, awaited).Ended;
        }

        // Only Ended runs in the continuation, and it does not throw, so the continuation's task never faults, and is
        // never cancelled: nothing is left unobserved.
        if (ExecutionContext.IsFlowSuppressed())
        {
            AttachEnded(task, ended);
            return;
        }

        using (ExecutionContext.SuppressFlow())
            AttachEnded(task, ended);
    }

    private static void AttachEnded(Task task, Action ended) => task.ContinueWith(
        static (_, ended) => ((Action)ended!)(),
        ended,
        CancellationToken.None,
        TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.DenyChildAttach,
        TaskScheduler.Default);

    // On the loop's thread. A failed task reports the first of its exceptions that is not a fault this loop already
    // reported, which the method let go, and once the method's token is cancelled, for a method that takes one, not a
    // cancellation either: a real failure is not hidden behind them. One whose exceptions are all such reports
    // nothing. Otherwise that first exception is what awaiting the task throws. A cancelled task reports what awaiting
    // it throws, unless the token is cancelled. Whether it is cancelled is read here, as the end is observed: by the
    // close, or for a call run awaited, by a cancel of that call, before now.
    //
    // It returns the failure to report, or null for none, and the caller reports it with the member's name.
    private static Exception? Outcome(OahuLoop loop, Task task, CancellationTokenSource? tokenSource)
    {
        if (task.IsCompletedSuccessfully)
            return null;

        var cancelled = tokenSource is { IsCancellationRequested: true };
        if (task.IsCanceled)
        {
            // What awaiting it throws, which is a cancellation, never a fault. Once the token is cancelled, the
            // cancellation is expected, the task is not awaited, and nothing is reported. The cancel of the token has a
            // rule of its own for what the culture throws as it builds the token's wrapper.
            return cancelled ? null : Cancellation(task);
        }

        // Faulted. What awaiting it throws is its first exception, and nothing is built to throw it. Task.Exception
        // builds an AggregateException, whose message reads the UI culture, so the rest are looked at only when the
        // first is passed over: a faulted task whose first exception is an ordinary failure has it reported whatever
        // the app's UI culture does.
        var first = Thrown(task);
        if (!PassedOver(loop, first, cancelled))
            return first;

        // No public API gives the rest without building the AggregateException. If the UI culture throws as it is
        // built, the search stops: what is after the first is not reported, and neither is what the culture threw,
        // which is no failure of the method's.
        ReadOnlyCollection<Exception> exceptions;
        try
        {
            exceptions = task.Exception!.InnerExceptions;
        }
        catch (Exception)
        {
            return null;
        }

        for (var i = 1; i < exceptions.Count; i++)
        {
            if (!PassedOver(loop, exceptions[i], cancelled))
                return exceptions[i];
        }

        return null;
    }

    // What awaiting a cancelled task throws. For a task that holds no exception of its own, as Task.FromCanceled
    // makes, the runtime builds a TaskCanceledException, and its message reads the UI culture: if the culture throws,
    // a cancellation with its own message is reported in its place, with what the culture threw inside, and with no
    // task and no token: the only constructor that takes the task reads the culture, and no public API gives the
    // task's token. A culture that throws an OperationCanceledException cannot be told from the task's own
    // cancellation, and is reported as it is: no public API asks a cancelled task whether it holds an exception of its
    // own, and awaiting it again to find out rewrites the stack trace of the one it holds.
    private static Exception Cancellation(Task task)
    {
        var thrown = Thrown(task);
        return thrown is OperationCanceledException ? thrown : new TaskCanceledException("A task was canceled.", thrown);
    }

    // A fault this loop already reported, which the method let go, and a cancellation once the method's token is
    // cancelled.
    private static bool PassedOver(OahuLoop loop, Exception thrown, bool cancelled) =>
        loop.HasReported(thrown) || (cancelled && thrown is OperationCanceledException);

    // What awaiting a task that has ended and not succeeded throws.
    private static Exception Thrown(Task task)
    {
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (Exception thrown)
        {
            return thrown;
        }

        throw new UnreachableException();
    }

    private Subscription Opening() =>
        _opening ?? throw new InvalidOperationException("Forward and ForwardList are called from OpenStream only.");

    // The faults for a null given to Forward or ForwardList. They are thrown inside OpenStream, where Subscribe raises
    // whatever is thrown, and only a fault of Oahu's own type has its message printed when the app ends: the type of
    // an ArgumentNullException alone says neither the rule nor the stream.
    private OahuFaultException NoSource(int stream, string kind) =>
        new($"{StreamText(stream)} has no source: the view model's {kind} is null. A stream of a contract is " +
            "never null.");

    private OahuFaultException NoWriter(int stream, string method) =>
        new($"{StreamText(stream)} has no writer: the exporter gave {method} a null one.");

    // The faults for a null given to Call or CallTask, for the same reason. They are thrown inside CallMember, where
    // Run raises them.
    private OahuFaultException NoMethod(string helper) =>
        new($"{MemberText(_member)} has no method: the exporter gave {helper} a null one.");

    private OahuFaultException NoReader(string helper) =>
        new($"{MemberText(_member)} has no argument reader: the exporter gave {helper} a null one.");

    // A number as a fault's message shows it, written without the app's culture. The native side sends the number,
    // so it can be negative, and .NET formats a negative number with the current culture's sign. Reading the culture
    // is the app's code, which can throw or block: it has no place where a fault is being raised.
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    // Checks the caller and marks the start of a call from the native side. False when the caller is on another
    // thread, or is code that reads or writes a value: the check reported that fault, and the call does nothing.
    private bool TryEnter(out bool outermost)
    {
        try
        {
            _loop.CheckExporterCall(OffThreadMessage);
        }
        catch (OahuFaultException)
        {
            outermost = false;
            return false;
        }

        // The managed creation call reports premature use after the getter returns. No exception crosses
        // the native callback. A refused exporter drops such calls for good.
        if (_screenCreation is ScreenCreation.ReadingHash or ScreenCreation.CalledDuringHashRead or ScreenCreation.Refused)
        {
            if (_screenCreation == ScreenCreation.ReadingHash)
                _screenCreation = ScreenCreation.CalledDuringHashRead;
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
            // A value delivered while value code runs was delivered by that code, or by something it let in.
            _loop.CheckExporterCall(OffThreadMessage);
            if (_disposed || _screenCreation == ScreenCreation.Closing || subscription.Stopped)
                return;

            // A writer of its own for each message in progress: the sink may subscribe during this one.
            var writer = _writers.TryPop(out var pooled) ? pooled : new OahuWriter();

            // The message is one native call from before the codec runs until the sink returns. The codec is value
            // code: while it runs, nothing gets into an exporter. Its end releases nothing, so no code of the app
            // runs between it and the sink, and the stream is still subscribed when the sink receives the message.
            // The sink is not value code: it may call in as it receives. What waited meanwhile is released by the end
            // of the call, once the sink has returned.
            _loop.EnterNativeCall();
            try
            {
                ReadOnlySpan<byte> message;
                using (_loop.EnterValueCode())
                    message = encoder.Encode(writer, value);

                encoder.Sending(value);
                _sink!.Receive(stream, message);
            }
            catch (Exception fault)
            {
                // Raised while the message is still in progress, so that its end finds the loop faulted and drops what
                // waited. Raised after it, the end would first give the dispatcher a post for that work, and a
                // dispatcher's TryPost is code of the app: it could have more reach the screen before the app ends.
                _loop.RaiseFault(fault);
            }
            finally
            {
                // The writer goes back first: the end of the call can call the dispatcher, which is code of the app.
                // Not to an exporter the sink disposed as it received: a disposed exporter keeps no writer. Nor when
                // this message grew its buffer past the largest the exporter keeps.
                if (!_disposed && writer.Capacity <= MaxKeptWriterCapacity)
                {
                    writer.Reset();
                    _writers.Push(writer);
                }

                _loop.ExitNativeCall(drain: false);
            }
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
    }

    // Tells the screen that a member it ran awaited has completed. On the loop's thread, as the last phase of the
    // delivery of the pass that observed the method's task end, so after what that pass delivered. It throws nothing,
    // as an action given to WhenDelivered must not. The message is one native call, as Send's is: the sink may call
    // in as it is told, and what that queues waits for the run to end.
    private void Complete(long call)
    {
        // A close that began in the report or the delivery has emptied the route, so this is not reached after it. The
        // loop can have ended in either, by a dispatcher that refused work, which does not fault it: no completion is
        // sent then. The sink is here: a route is made only by an awaited run, which needs the sink, of an exporter not
        // yet disposed, and only the disposal takes the sink away, as it empties the route.
        if (!_loop.TakesWork)
            return;

        _loop.EnterNativeCall();
        try
        {
            _sink!.Complete(call);
        }
        catch (Exception fault)
        {
            _loop.RaiseFault(fault);
        }
        finally
        {
            _loop.ExitNativeCall(drain: false);
        }
    }

    // Where a method's task came from: the contract's name, the member's name if the exporter gives one, and the
    // member's number, written as the name only when the task fails and the exporter gave none.
    private readonly record struct Origin(string ContractName, string? MemberName, int Member)
    {
        public void Report(OahuLoop loop, Task task, CancellationTokenSource? tokenSource)
        {
            if (Outcome(loop, task, tokenSource) is { } failure)
                loop.ReportFailure(failure, ContractName, MemberName ?? Number(Member));
        }
    }

    // What a method's task holds until it ends: the loop, its token's source and the names of where it came from, and
    // nothing of the screen.
    private sealed class RunningMethod(OahuLoop loop, Task task, CancellationTokenSource? tokenSource, Origin origin)
    {
        // On the thread that ended the task, or that attached this to a task that had just ended, or a pool thread.
        public void Ended() => loop.Post(Report);

        private void Report() => origin.Report(loop, task, tokenSource);
    }

    // What the task of a method the native side runs awaited holds until it ends: what a running method holds, the
    // exporter's route, the call's id and, for a method that takes a token, the exporter's table of the calls that can
    // be cancelled. Nothing of the screen once the close has emptied the route and the table.
    private sealed class AwaitedMethod(
        OahuLoop loop,
        Task task,
        CancellationTokenSource? tokenSource,
        Origin origin,
        Dictionary<long, Cancellable>? cancellable,
        CompletionRoute route,
        long call)
    {
        // On the thread that ended the task, or that attached this to a task that had just ended, or a pool thread.
        public void Ended() => loop.Post(Report);

        // In a run of its own, posted work: the outcome first, as for a plain run, then the completion as the last
        // phase of this run's delivery, after the turn that follows this work has delivered what is queued. What the
        // method changed before its task ended is queued by now, or was delivered already. A loop that has ended, or
        // that the report ends, drops the completion. Before all that, the call can no longer be cancelled, so a cancel
        // that the failure's report or the delivery makes finds nothing. A loop that has ended never runs this, and
        // the call's source stays in the table until the close empties it.
        private void Report()
        {
            EndCancellable(cancellable, call, tokenSource);
            origin.Report(loop, task, tokenSource);
            loop.WhenDelivered(Complete, Dropped);
        }

        private void Complete() => route.Complete(call);

        // The route and the table are the exporter's, and the close empties them: nothing is held for the loop to let
        // go of.
        private static void Dropped()
        {
        }
    }

    // The way from an awaited method still running to the exporter, which the close cuts. One for each exporter, made
    // at the first such method.
    private sealed class CompletionRoute(OahuExporter exporter)
    {
        private OahuExporter? _exporter = exporter;

        public void Close() => _exporter = null;

        public void Complete(long call) => _exporter?.Complete(call);
    }

    private enum ScreenCreation
    {
        Available,
        ReadingHash,
        CalledDuringHashRead,
        Refused,
        Claimed,
        Closing,
    }

    // Where a call from the native side is, for the methods CallMember calls.
    private enum CallState
    {
        // No member is being run.
        None,

        // Run is in CallMember, which has called no method yet.
        Expected,

        // CallMember has called its method. The method may be running still.
        Made,
    }

    private interface IEncoder<T>
    {
        ReadOnlySpan<byte> Encode(OahuWriter writer, T value);

        // The value is about to reach the screen.
        void Sending(T value);
    }

    // What sends a stream's values: the observer the stream was given.
    private interface ISender
    {
        // The subscription has ended. The observer lets go of what it held for it.
        void Release();
    }

    // One subscription of the screen to one stream, from before the stream is opened until it is unsubscribed.
    //
    // It holds what the stream's observer needs of the screen, and the observer holds only the subscription. A stream
    // that is not Oahu's own may keep the observer it was given, so once the subscription has ended nothing of the
    // screen is reached by it: not the exporter, and through it the sink, not what the stream forwards, and not a
    // value that was sent. The loop is still reached, for a stream that goes on using the observer is still checked.
    private sealed class Subscription(OahuExporter exporter)
    {
        private readonly OahuLoop _loop = exporter._loop;
        private readonly string _contractName = exporter.ContractName;
        private OahuExporter? _exporter = exporter;
        private IDisposable? _opened;

        public bool Stopped => _exporter is null;

        // What sends the stream's values, once Forward or ForwardList has made it.
        public ISender? Sender { get; private set; }

        // What the stream forwards, as Forward or ForwardList was given it: an edit of the stream must be given the
        // same object. Kept for as long as the stream is subscribed, and no longer.
        public object? Source { get; private set; }

        // Forward or ForwardList has made the observer. A subscription that ended while its stream was being opened
        // keeps neither, and the observer is told at once.
        public void Forwards(ISender sender, object source)
        {
            if (Stopped)
            {
                sender.Release();
                return;
            }

            Sender = sender;
            Source = source;
        }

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
            _exporter = null;
            Source = null;
            Sender?.Release();
            var opened = _opened;
            _opened = null;
            opened?.Dispose();
        }

        // A value the stream delivered. Once the subscription has ended it goes nowhere, and the delivery is still
        // checked as any is: one on another thread, or made by code that only reads, is a fault.
        public void Send<TEncoder, T>(int stream, TEncoder encoder, T value)
            where TEncoder : IEncoder<T>
        {
            if (_exporter is { } exporter)
            {
                exporter.Send(this, stream, encoder, value);
                return;
            }

            try
            {
                _loop.CheckExporterCall(OffThreadMessage);
            }
            catch (Exception fault)
            {
                _loop.RaiseFault(fault);
            }
        }

        // The stream completed or failed, which a stream of a contract never does, whether it is subscribed or not.
        // Once it has ended, the subscription holds the contract's name, not the exporter, so the stream's name is
        // not known.
        public void Ended(int stream, Exception? error)
        {
            var text = _exporter?.StreamText(stream) ?? $"Stream {Number(stream)} of {_contractName}";
            _loop.RaiseFault(new OahuFaultException(
                error is null
                    ? $"{text} completed. A stream of a contract never completes."
                    : $"{text} failed. A stream of a contract never fails.",
                error ?? new InvalidOperationException("The stream called OnCompleted.")));
        }
    }

    private sealed class ValueObserver<T>(Subscription subscription, int stream, Action<OahuWriter, T> write, bool isEditable)
        : IObserver<T>, IEncoder<T>, ISender
    {
        private Action<OahuWriter, T>? _write = write;

        // Whether this stream was forwarded as an editable of T, checked before every edit.
        public bool IsEditable => isEditable;

        public bool HasSent { get; private set; }

        public T Last { get; private set; } = default!;

        public void OnNext(T value) => subscription.Send(stream, this, value);

        public void OnError(Exception error) => subscription.Ended(stream, error);

        public void OnCompleted() => subscription.Ended(stream, null);

        // Only while the stream is subscribed: the exporter sends nothing for a subscription that has ended.
        public ReadOnlySpan<byte> Encode(OahuWriter writer, T value) => writer.WriteMessage(value, _write!);

        public void Sending(T value)
        {
            if (!VerifyEditSettlement || !IsEditable)
                return;

            Last = value;
            HasSent = true;
        }

        // Nothing reads it again: an edit's check finds the sender of a subscribed stream only.
        public void Release()
        {
            _write = null;
            Last = default!;
        }
    }

    private sealed class BatchObserver<T>(Subscription subscription, int stream, Action<OahuWriter, T> writeRow)
        : IObserver<IReadOnlyList<ListOp<T>>>, IEncoder<IReadOnlyList<ListOp<T>>>, ISender
        where T : IOahuKeyed
    {
        private Action<OahuWriter, T>? _writeRow = writeRow;

        public void OnNext(IReadOnlyList<ListOp<T>> value) => subscription.Send(stream, this, value);

        public void OnError(Exception error) => subscription.Ended(stream, error);

        public void OnCompleted() => subscription.Ended(stream, null);

        public void Sending(IReadOnlyList<ListOp<T>> value)
        {
        }

        // Only while the stream is subscribed, as for a value.
        public ReadOnlySpan<byte> Encode(OahuWriter writer, IReadOnlyList<ListOp<T>> value)
        {
            writer.Reset();
            writer.WriteBatch(value, _writeRow!);
            return writer.GetCompletedSpan();
        }

        public void Release() => _writeRow = null;
    }
}
