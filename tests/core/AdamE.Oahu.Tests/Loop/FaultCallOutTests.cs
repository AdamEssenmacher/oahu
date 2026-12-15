using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// A fault ends the app by a call, made where the fault is raised: nothing is posted and nothing is thrown. These
/// tests raise a fault at every place where Oahu calls code that is not its own, the app's or the host's, and then
/// pump the run loop there, as a modal dialog would. They check that the sink was asked to end the app inside that
/// call, that nothing was posted, and that nothing came out of the pump. The active callback can finish. Later
/// observers and entries in the turn run only when the fault belongs to another loop.
/// </summary>
public sealed class FaultCallOutTests
{
    /// <summary>Where the fault is raised while Oahu is inside the call.</summary>
    public enum Raised
    {
        /// <summary>On the loop in use, on its own thread.</summary>
        OnTheLoopsThread,

        /// <summary>On the loop in use, twice in a row: the second finds a fault already raised.</summary>
        TwiceOnTheLoopsThread,

        /// <summary>On the loop in use, from another thread, while the loop's thread is inside the call.</summary>
        FromAnotherThread,

        /// <summary>On a second loop: an older loop of this thread, which was disposed.</summary>
        OnAnotherLoop,
    }

    public static TheoryData<string, Raised> TurnSites => Cross(
        "a state's observer",
        "an event's observer",
        "a keyed list's observer",
        "a derived state's observer",
        "a derived state's function",
        "an input's current",
        "the comparison of a value",
        "the comparison of a derived value",
        "an exporter's sink",
        "an exporter's codec",
        "posted work",
        "an entry",
        "the failure sink as a task's failure is observed");

    public static TheoryData<string, Raised> OperationSites => Cross(
        "the replay to a state's new observer",
        "the replay to a keyed list's new observer",
        "the replay to a derived state's new observer",
        "a derived state's function in a subscribe",
        "a derived state's function in a read",
        "an input's subscribe",
        "an input's current in a read",
        "an accept function",
        "the comparison of a value in a set",
        "the comparison of a value in a set of an unbound source",
        "the comparison of a derived value in a read",
        "a row's key in an apply",
        "a row's comparison in a reconcile",
        "opening a stream",
        "an exporter's sink in a subscribe",
        "an exporter's codec in a subscribe",
        "a stream's subscribe in an exporter's subscribe",
        "an input's dispose in an unsubscribe",
        "an input's dispose in the rollback of a subscribe",
        "an input's dispose in the rollback of an attach",
        "an input's dispose as a subscribe whose replay threw is taken back",
        "a stream's dispose in an exporter's unsubscribe",
        "a stream's dispose in an exporter's dispose",
        "a stream's dispose when it is unsubscribed during its replay",
        "a method",
        "a method's argument reader",
        "the failure sink",
        "a token's callback in an exporter's dispose",
        "the failure sink as a token's callback fails in an exporter's dispose",
        "an editable's Edit",
        "the dispatcher's TryPost as it takes a turn",
        "the dispatcher's TryPost as it takes posted work",
        "the dispatcher's TryPost as the end of a message handed out posts a turn again",
        "the dispatcher's IsOnThread");

    public static TheoryData<string, Raised> SettlementSites => Cross("an editable's Current in the check of its settlement");

    public static TheoryData<string, Raised> SinkSites => Cross(
        "the sink's HandleFatalFault",
        "the sink's HandleFatalFault as it is told of a call from value code");

    [Theory]
    [MemberData(nameof(TurnSites))]
    public void A_fault_raised_inside_a_turn_reaches_the_sink_and_stops_further_delivery(string site, Raised raised)
    {
        using var scene = new Scene(raised);
        var host = scene.Host;
        var log = new List<string>();
        var otherLoopFaulted = raised == Raised.OnAnotherLoop;
        var source = new StateSource<int>(1);

        // Subscribed behind the observer that faults, where there is one: it keeps only its replay.
        var later = new RecordingObserver<int>();
        var disposables = new List<IDisposable>();
        Action delivered = () => { };
        void AtTwo(int value)
        {
            if (value == 2)
                scene.FaultAndPump();
        }

        switch (site)
        {
            case "a state's observer":
                disposables.Add(source.Subscribe(new RecordingObserver<int>(then: AtTwo)));
                disposables.Add(source.Subscribe(later));
                source.Set(2);
                delivered = () => Assert.Equal(otherLoopFaulted ? [1, 2] : new[] { 1 }, later.Values);
                break;
            case "an event's observer":
                var events = new EventSource<int>();
                disposables.Add(events.Subscribe(new RecordingObserver<int>(then: AtTwo)));
                disposables.Add(events.Subscribe(later));
                events.Publish(2);
                delivered = () => Assert.Equal(otherLoopFaulted ? [2] : Array.Empty<int>(), later.Values);
                break;
            case "a keyed list's observer":
                var list = new KeyedListSource<Row>();
                var laterBatches = new RecordingObserver<IReadOnlyList<ListOp<Row>>>();
                disposables.Add(list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<Row>>>(then: batch =>
                {
                    if (batch[0] is ListOp<Row>.Insert)
                        scene.FaultAndPump();
                })));
                disposables.Add(list.Subscribe(laterBatches));
                list.Apply([new ListOp<Row>.Insert(0, new Row("a"))]);
                delivered = () => Assert.Equal(otherLoopFaulted ? 2 : 1, laterBatches.Values.Count);
                break;
            case "a derived state's observer":
                var derived = OahuState.Derive(source, value => value * 10);
                disposables.Add(derived.Subscribe(new RecordingObserver<int>(then: value => AtTwo(value / 10))));
                disposables.Add(derived.Subscribe(later));
                source.Set(2);
                delivered = () => Assert.Equal(otherLoopFaulted ? [10, 20] : new[] { 10 }, later.Values);
                break;
            case "a derived state's function":
                disposables.Add(OahuState.Derive(
                    source,
                    value =>
                    {
                        AtTwo(value);
                        return value * 10;
                    }).Subscribe(later));
                source.Set(2);
                delivered = () => Assert.Equal(otherLoopFaulted ? [10, 20] : new[] { 10 }, later.Values);
                break;
            case "an input's current":
                var input = new CustomState(1);
                disposables.Add(OahuState.Derive(input, value => value * 10).Subscribe(later));
                input.Reading = scene.FaultAndPump;
                input.Set(2);
                delivered = () => Assert.Equal(otherLoopFaulted ? [10, 20] : new[] { 10 }, later.Values);
                break;
            case "the comparison of a value":
                // The delivery compares the value with the one the observer received last, which is the first.
                var armed = false;
                var touchy = new StateSource<Touchy>(new Touchy(1, () =>
                {
                    if (armed)
                        scene.FaultAndPump();
                }));
                var touched = new RecordingObserver<Touchy>();
                disposables.Add(touchy.Subscribe(touched));
                touchy.Set(new Touchy(2));
                armed = true;
                delivered = () => Assert.Equal(otherLoopFaulted ? 2 : 1, touched.Values.Count);
                break;
            case "the comparison of a derived value":
                // The delivery computes the value again, and compares the result with the one it kept.
                var comparing = false;
                var compared = OahuState.Derive(source, value => new Touchy(value, () =>
                {
                    if (comparing)
                        scene.FaultAndPump();
                }));
                var kept = new RecordingObserver<Touchy>();
                disposables.Add(compared.Subscribe(kept));
                source.Set(2);
                comparing = true;
                delivered = () => Assert.Equal(otherLoopFaulted ? 2 : 1, kept.Values.Count);
                break;
            case "an exporter's sink":
                var receives = 0;
                var receiving = new Streams(source);
                disposables.Add(receiving);
                receiving.Connect(new CallbackSink(() =>
                {
                    if (++receives == 2)
                        scene.FaultAndPump();
                }));
                receiving.Subscribe(0);
                disposables.Add(source.Subscribe(later));
                source.Set(2);
                delivered = () =>
                {
                    Assert.Equal(2, receives);
                    Assert.Equal(otherLoopFaulted ? [1, 2] : new[] { 1 }, later.Values);
                };
                break;
            case "an exporter's codec":
                var sent = 0;
                var encoding = new Streams(AtTwo, source);
                disposables.Add(encoding);
                encoding.Connect(new CallbackSink(() => sent++));
                encoding.Subscribe(0);
                disposables.Add(source.Subscribe(later));
                source.Set(2);
                delivered = () =>
                {
                    // The message the codec wrote is still handed to the screen.
                    Assert.Equal(2, sent);
                    Assert.Equal(otherLoopFaulted ? [1, 2] : new[] { 1 }, later.Values);
                };
                break;
            case "posted work":
                host.Loop.Post(scene.FaultAndPump);
                break;
            case "the failure sink as a task's failure is observed":
                // The task fails on another thread after the call has returned, and its failure is observed through
                // the loop, in work posted to its thread.
                var pending = new TaskCompletionSource();
                var failing = new Streams(source) { TaskMethod = _ => pending.Task };
                disposables.Add(failing);
                failing.Run(2, []);
                OtherThread.Run(() => pending.SetException(new InvalidOperationException("The method broke.")));
                host.Failures.Reporting = _ => scene.FaultAndPump();
                delivered = () => Assert.Equal("The method broke.", Assert.Single(host.Failures.Failures).Message);
                break;
            default:
                host.Loop.Enqueue(new LoggingEntry("faults", log, scene.FaultAndPump));
                break;
        }

        // Queued behind what faults, so it is part of the same turn.
        host.Loop.Enqueue(new LoggingEntry("after", log));

        host.Dispatcher.RunNext();

        scene.AssertTheAppEndedInTheCall();
        Assert.False(host.Loop.IsTurnRunning);
        Assert.Equal(otherLoopFaulted, log.Contains("after"));
        delivered();
        foreach (var disposable in disposables)
            disposable.Dispose();
    }

    [Theory]
    [MemberData(nameof(OperationSites))]
    [MemberData(nameof(SettlementSites), Traits = ["EditSettlement", "RequiresVerification"])]
    public void A_fault_raised_inside_what_an_operation_calls_ends_the_app_there_and_the_operation_finishes(
        string site, Raised raised)
    {
        using var scene = new Scene(raised);
        var host = scene.Host;
        var source = new StateSource<int>(1);
        using var bound = source.Subscribe(new RecordingObserver<int>());
        var broken = new InvalidOperationException("The app's own failure.");
        var received = 0;
        Action operation;
        Action finished;
        IDisposable? other = null;

        // A fault the operation raised on the loop in use before the call that faults, where it raises one.
        Exception? before = null;

        // What an observer has received once the loop's thread has run what is posted: a change made after the fault
        // is delivered only if the loop in use is not the one that faulted.
        int[] Then(int[] before, int next) => scene.LoopGoesOn ? [.. before, next] : before;

        switch (site)
        {
            case "the replay to a state's new observer":
                {
                    var observer = new RecordingObserver<int>(then: _ => scene.FaultAndPump());
                    IDisposable? subscription = null;
                    operation = () => subscription = source.Subscribe(observer);
                    finished = () =>
                    {
                        Assert.Equal([1], observer.Values);
                        source.Set(2);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([1], 2), observer.Values);
                        subscription!.Dispose();
                    };
                    break;
                }

            case "the replay to a keyed list's new observer":
                {
                    var list = new KeyedListSource<Row>();
                    var observer = new RecordingObserver<IReadOnlyList<ListOp<Row>>>(then: _ => scene.FaultAndPump());
                    IDisposable? subscription = null;
                    operation = () => subscription = list.Subscribe(observer);
                    finished = () =>
                    {
                        Assert.Single(observer.Values);
                        Assert.Equal(1, list.ObserverCount);
                        list.Apply([new ListOp<Row>.Insert(0, new Row("a"))]);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(scene.LoopGoesOn ? 2 : 1, observer.Values.Count);
                        subscription!.Dispose();
                        Assert.Equal(0, list.ObserverCount);
                    };
                    break;
                }

            case "the replay to a derived state's new observer":
                {
                    var derived = OahuState.Derive(source, value => value * 10);
                    var observer = new RecordingObserver<int>(then: _ => scene.FaultAndPump());
                    IDisposable? subscription = null;
                    operation = () => subscription = derived.Subscribe(observer);
                    finished = () =>
                    {
                        Assert.Equal([10], observer.Values);
                        Assert.Equal(1, source.WatcherCount);
                        source.Set(2);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([10], 20), observer.Values);
                        subscription!.Dispose();
                        Assert.Equal(0, source.WatcherCount);
                    };
                    break;
                }

            case "a derived state's function in a subscribe":
                {
                    var derived = OahuState.Derive(source, value => scene.FaultAndPumpThen(value * 10));
                    var observer = new RecordingObserver<int>();
                    IDisposable? subscription = null;
                    operation = () => subscription = derived.Subscribe(observer);
                    finished = () =>
                    {
                        Assert.Equal([10], observer.Values);
                        Assert.Equal(1, source.WatcherCount);
                        subscription!.Dispose();
                        Assert.Equal(0, source.WatcherCount);
                    };
                    break;
                }

            case "a derived state's function in a read":
                {
                    var derived = OahuState.Derive(source, value => scene.FaultAndPumpThen(value * 10));
                    var read = 0;
                    operation = () => read = derived.Current;
                    finished = () => Assert.Equal(10, read);
                    break;
                }

            case "an input's subscribe":
                {
                    var input = new CustomState(1) { Subscribing = scene.FaultAndPump };
                    var derived = OahuState.Derive(input, value => value * 10);
                    var observer = new RecordingObserver<int>();
                    IDisposable? subscription = null;
                    operation = () => subscription = derived.Subscribe(observer);
                    finished = () =>
                    {
                        Assert.Equal([10], observer.Values);
                        Assert.Equal(1, input.Observers);
                        subscription!.Dispose();
                        Assert.Equal(0, input.Observers);
                    };
                    break;
                }

            case "an input's current in a read":
                {
                    var input = new CustomState(1) { Reading = scene.FaultAndPump };
                    var derived = OahuState.Derive(input, value => value * 10);
                    var read = 0;
                    operation = () => read = derived.Current;
                    finished = () => Assert.Equal(10, read);
                    break;
                }

            case "an accept function":
                {
                    var editable = new EditableSource<int>(1, (_, proposed) => scene.FaultAndPumpThen(proposed));
                    var observer = new RecordingObserver<int>();
                    other = editable.Subscribe(observer);
                    operation = () => editable.Edit(2);
                    finished = () =>
                    {
                        Assert.Equal(2, editable.Current);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([1], 2), observer.Values);
                    };
                    break;
                }

            case "the comparison of a value in a set":
                {
                    var touchy = new StateSource<Touchy>(new Touchy(1, scene.FaultAndPump));
                    var observer = new RecordingObserver<Touchy>();
                    other = touchy.Subscribe(observer);
                    operation = () => touchy.Set(new Touchy(2));
                    finished = () =>
                    {
                        Assert.Equal(2, touchy.Current.Number);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(scene.LoopGoesOn ? 2 : 1, observer.Values.Count);
                    };
                    break;
                }

            case "the comparison of a value in a set of an unbound source":
                {
                    // The comparison runs under the source's binding lock, and so do the fault and the pump.
                    var unbound = new StateSource<Touchy>(new Touchy(1, scene.FaultAndPump));
                    operation = () => unbound.Set(new Touchy(2));
                    finished = () =>
                    {
                        Assert.Equal(2, unbound.Current.Number);

                        // The set bound the source to this thread's loop, and left its lock free.
                        var observer = new RecordingObserver<Touchy>();
                        using var subscription = unbound.Subscribe(observer);
                        Assert.Equal(2, Assert.Single(observer.Values).Number);
                        Assert.NotNull(OtherThread.Catch(() => unbound.Set(new Touchy(3))));
                    };
                    break;
                }

            case "the comparison of a derived value in a read":
                {
                    var armed = false;
                    var derived = OahuState.Derive(source, value => new Touchy(value, () =>
                    {
                        if (armed)
                            scene.FaultAndPump();
                    }));
                    Assert.Equal(1, derived.Current.Number);
                    source.Set(2);
                    armed = true;
                    Touchy? read = null;
                    operation = () => read = derived.Current;
                    finished = () =>
                    {
                        Assert.Equal(2, read!.Number);
                        Assert.Same(read, derived.Current);
                    };
                    break;
                }

            case "a row's key in an apply":
                {
                    var list = new KeyedListSource<HookRow>();
                    var observer = new RecordingObserver<IReadOnlyList<ListOp<HookRow>>>();
                    other = list.Subscribe(observer);
                    operation = () => list.Apply([new ListOp<HookRow>.Insert(0, new HookRow("a", scene.FaultAndPump))]);
                    finished = () =>
                    {
                        Assert.Single(list.Items);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(scene.LoopGoesOn ? 2 : 1, observer.Values.Count);

                        // The source is not left busy.
                        list.Apply([new ListOp<HookRow>.Insert(1, new HookRow("b"))]);
                        Assert.Equal(2, list.Items.Count);
                    };
                    break;
                }

            case "a row's comparison in a reconcile":
                {
                    var list = new KeyedListSource<TouchyRow>();
                    list.Apply([new ListOp<TouchyRow>.Insert(0, new TouchyRow("a", 1, scene.FaultAndPump))]);
                    var observer = new RecordingObserver<IReadOnlyList<ListOp<TouchyRow>>>();
                    other = list.Subscribe(observer);
                    operation = () => list.Reconcile([new TouchyRow("a", 2)]);
                    finished = () =>
                    {
                        Assert.Equal(2, Assert.Single(list.Items).Number);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(scene.LoopGoesOn ? 2 : 1, observer.Values.Count);
                        list.Reconcile([]);
                        Assert.Empty(list.Items);
                    };
                    break;
                }

            case "opening a stream":
                {
                    var exporter = new Streams(source) { Opening = scene.FaultAndPump };
                    exporter.Connect(new CallbackSink(() => received++));
                    other = exporter;
                    operation = () => exporter.Subscribe(0);
                    finished = () => AssertSubscribed(exporter);
                    break;
                }

            case "an exporter's sink in a subscribe":
                {
                    var exporter = new Streams(source);
                    exporter.Connect(new CallbackSink(() =>
                    {
                        received++;
                        scene.FaultAndPump();
                    }));
                    other = exporter;
                    operation = () => exporter.Subscribe(0);
                    finished = () => AssertSubscribed(exporter);
                    break;
                }

            case "an exporter's codec in a subscribe":
                {
                    var exporter = new Streams(_ => scene.FaultAndPump(), source);
                    exporter.Connect(new CallbackSink(() => received++));
                    other = exporter;
                    operation = () => exporter.Subscribe(0);
                    finished = () => AssertSubscribed(exporter);
                    break;
                }

            case "a stream's subscribe in an exporter's subscribe":
                {
                    var stream = new CustomState(1) { Subscribing = scene.FaultAndPump };
                    var exporter = new Streams(stream);
                    exporter.Connect(new CallbackSink(() => received++));
                    other = exporter;
                    operation = () => exporter.Subscribe(0);
                    finished = () =>
                    {
                        Assert.Equal(1, exporter.SubscribedCount);
                        Assert.Equal(1, stream.Observers);
                        Assert.Equal(1, received);
                        exporter.Unsubscribe(0);
                        Assert.Equal(0, stream.Observers);
                    };
                    break;
                }

            case "an input's dispose in an unsubscribe":
                {
                    var first = new CustomState(1);
                    var second = new CustomState(2);
                    var derived = OahuState.Derive(first, second, (x, y) => x + y);
                    var subscription = derived.Subscribe(new RecordingObserver<int>());
                    first.Disposing = scene.FaultAndPump;
                    operation = subscription.Dispose;
                    finished = () =>
                    {
                        // The input after the one whose code faulted is released too, and the state is not left busy.
                        Assert.Equal(0, first.Observers);
                        Assert.Equal(0, second.Observers);
                        var again = new RecordingObserver<int>();
                        using var resubscribed = derived.Subscribe(again);
                        Assert.Equal([3], again.Values);
                        Assert.Equal(scene.LoopGoesOn ? 1 : 0, second.Observers);
                    };
                    break;
                }

            case "an input's dispose in the rollback of a subscribe":
                {
                    // The function fails, and the subscribe releases the input it had started to watch.
                    var input = new CustomState(1) { Disposing = scene.FaultAndPump };
                    var failing = OahuState.Derive(input, int (_) => throw broken);
                    operation = () => Assert.Same(
                        broken,
                        Assert.Throws<InvalidOperationException>(() => failing.Subscribe(new RecordingObserver<int>())));
                    finished = () =>
                    {
                        Assert.Equal(0, input.Observers);

                        // The state is not left busy: a second subscribe fails with the function's exception again.
                        Assert.Same(
                            broken,
                            Assert.Throws<InvalidOperationException>(() => failing.Subscribe(new RecordingObserver<int>())));
                        Assert.Equal(0, input.Observers);
                    };
                    break;
                }

            case "an input's dispose in the rollback of an attach":
                {
                    // The second input refuses, and the subscribe releases the first.
                    var first = new CustomState(1) { Disposing = scene.FaultAndPump };
                    var refusing = new CustomState(2) { Subscribing = () => throw broken };
                    var attaching = OahuState.Derive(first, refusing, (x, y) => x + y);
                    operation = () => Assert.Same(
                        broken,
                        Assert.Throws<InvalidOperationException>(() => attaching.Subscribe(new RecordingObserver<int>())));
                    finished = () =>
                    {
                        Assert.Equal(0, first.Observers);
                        Assert.Equal(0, refusing.Observers);
                        refusing.Subscribing = null;
                        var again = new RecordingObserver<int>();
                        using var resubscribed = attaching.Subscribe(again);
                        Assert.Equal([3], again.Values);
                    };
                    break;
                }

            case "an input's dispose as a subscribe whose replay threw is taken back":
                {
                    // The turn has no delivery left for the replay, and an exception leaves the fault for that: only
                    // want of memory can, which the test stands in for as the others do, with a sink that throws and an
                    // end of the process that throws. So the subscribe throws that, and releases the input it had
                    // started to watch, whose dispose raises the fault.
                    var input = new CustomState(1);
                    var derived = OahuState.Derive(input, value => value + 1);
                    var burst = new EventSource<int>();
                    var deliveries = 0;
                    Exception? thrown = null;
                    var last = new RecordingObserver<int>(then: _ =>
                    {
                        if (++deliveries < 1_000_000)
                            return;

                        input.Disposing = scene.FaultAndPump;
                        var endProcess = host.Loop.FailFast;
                        host.Loop.FailFast = _ => throw new TimeoutException("Nothing expects this.");
                        scene.Handling = () =>
                        {
                            scene.Handling = null;
                            throw new InvalidOperationException("The crash reporter is gone.");
                        };
                        thrown = Record.Exception(() => derived.Subscribe(new RecordingObserver<int>()));
                        host.Loop.FailFast = endProcess;
                    });
                    for (var i = 0; i < 1_000; i++)
                        burst.Subscribe(last);
                    for (var i = 0; i < 1_000; i++)
                        burst.Publish(i);

                    operation = () =>
                    {
                        host.Dispatcher.RunNext();
                        before = host.Sink.Faults.First(
                            fault => fault.Message.Contains("observer deliveries", StringComparison.Ordinal));
                    };
                    finished = () =>
                    {
                        Assert.Equal(1_000_000, deliveries);
                        Assert.IsType<TimeoutException>(thrown);
                        Assert.Equal(0, input.Observers);

                        // The state is not left busy, and nothing of the subscribe that threw is left in it. The
                        // loop in use has faulted on the limit whichever loop the call faulted, so the input is not
                        // watched again.
                        var again = new RecordingObserver<int>();
                        using var resubscribed = derived.Subscribe(again);
                        Assert.Equal([2], again.Values);
                        Assert.Equal(0, input.Observers);
                    };
                    break;
                }

            case "a stream's dispose in an exporter's unsubscribe":
                {
                    var stream = new CustomState(1);
                    var exporter = new Streams(stream);
                    exporter.Connect(new CallbackSink(() => received++));
                    exporter.Subscribe(0);
                    stream.Disposing = scene.FaultAndPump;
                    other = exporter;
                    operation = () => exporter.Unsubscribe(0);
                    finished = () =>
                    {
                        Assert.Equal(0, exporter.SubscribedCount);
                        Assert.Equal(0, stream.Observers);
                    };
                    break;
                }

            case "a stream's dispose in an exporter's dispose":
                {
                    // The first stream's dispose faults. The second is still ended.
                    var one = new CustomState(1);
                    var two = new CustomState(2);
                    var exporter = new Streams(one, two);
                    exporter.Connect(new CallbackSink(() => received++));
                    exporter.Subscribe(0);
                    exporter.Subscribe(1);
                    one.Disposing = scene.FaultAndPump;
                    operation = exporter.Dispose;
                    finished = () =>
                    {
                        Assert.Equal(0, exporter.SubscribedCount);
                        Assert.Equal(0, one.Observers);
                        Assert.Equal(0, two.Observers);
                    };
                    break;
                }

            case "a stream's dispose when it is unsubscribed during its replay":
                {
                    // The sink unsubscribes as it receives the replay, so the stream is closed as soon as it is open.
                    var stream = new CustomState(1) { Disposing = scene.FaultAndPump };
                    Streams? exporter = null;
                    exporter = new Streams(stream);
                    exporter.Connect(new CallbackSink(() => exporter.Unsubscribe(0)));
                    other = exporter;
                    operation = () => exporter.Subscribe(0);
                    finished = () =>
                    {
                        Assert.Equal(0, exporter.SubscribedCount);
                        Assert.Equal(0, stream.Observers);
                    };
                    break;
                }

            case "a method":
                {
                    var exporter = new Streams(source) { Method = scene.FaultAndPump };
                    other = exporter;
                    operation = () => exporter.Run(0, []);
                    finished = () =>
                    {
                        Assert.Equal(1, exporter.Ran);
                        Assert.Empty(host.Failures.Failures);
                    };
                    break;
                }

            case "a method's argument reader":
                {
                    var exporter = new Streams(source) { Reading = scene.FaultAndPump };
                    other = exporter;
                    operation = () => exporter.Run(1, [4]);
                    finished = () =>
                    {
                        // The value read, and the method called with it.
                        Assert.Equal(1, exporter.Ran);
                        Assert.Empty(host.Failures.Failures);
                    };
                    break;
                }

            case "the failure sink":
                {
                    var failure = new InvalidOperationException("The method broke.");
                    var exporter = new Streams(source) { Method = () => throw failure };
                    host.Failures.Reporting = _ => scene.FaultAndPump();
                    other = exporter;
                    operation = () => exporter.Run(0, []);
                    finished = () => Assert.Same(failure, Assert.Single(host.Failures.Failures));
                    break;
                }

            case "a token's callback in an exporter's dispose":
                {
                    var exporter = new Streams(source)
                    {
                        TaskMethod = token =>
                        {
                            token.Register(scene.FaultAndPump);
                            return new TaskCompletionSource().Task;
                        },
                    };
                    exporter.Connect(new CallbackSink(() => received++));
                    exporter.Subscribe(0);
                    exporter.Run(2, []);
                    operation = exporter.Dispose;
                    finished = () =>
                    {
                        Assert.Equal(0, exporter.SubscribedCount);
                        Assert.Empty(host.Failures.Failures);
                    };
                    break;
                }

            case "an editable's Edit":
            case "an editable's Current in the check of its settlement":
                {
                    var editable = new EditableState(1);
                    var exporter = new Streams(editable) { Editable = editable };
                    exporter.Connect(new CallbackSink(() => received++));
                    exporter.Subscribe(0);
                    if (site == "an editable's Edit")
                        editable.Editing = scene.FaultAndPump;
                    else
                        editable.Edited = () => editable.Reading = scene.FaultAndPump;
                    other = exporter;
                    operation = () => exporter.Run(3, [4]);
                    finished = () =>
                    {
                        // Proposed, settled and delivered, inside the call.
                        Assert.Equal(2, editable.Current);
                        Assert.Equal(2, received);
                        Assert.Empty(host.Failures.Failures);
                    };
                    break;
                }

            case "the failure sink as a token's callback fails in an exporter's dispose":
                {
                    var first = new InvalidOperationException("A callback broke.");
                    var second = new InvalidOperationException("Another callback broke.");
                    var exporter = new Streams(source)
                    {
                        TaskMethod = token =>
                        {
                            token.Register(() => throw first);
                            token.Register(() => throw second);
                            return new TaskCompletionSource().Task;
                        },
                    };
                    exporter.Connect(new CallbackSink(() => received++));
                    exporter.Subscribe(0);
                    exporter.Run(2, []);

                    // The sink is told of the first failure, raises a fault and pumps; it is still told of the other.
                    var told = 0;
                    host.Failures.Reporting = _ =>
                    {
                        if (told++ == 0)
                            scene.FaultAndPump();
                    };
                    operation = exporter.Dispose;
                    finished = () =>
                    {
                        Assert.Equal(0, exporter.SubscribedCount);
                        Assert.Equal([second, first], host.Failures.Failures);
                    };
                    break;
                }

            case "the dispatcher's TryPost as it takes a turn":
                {
                    var observer = new RecordingObserver<int>();
                    other = source.Subscribe(observer);
                    host.Dispatcher.BeforePost = scene.FaultAndPump;
                    operation = () => source.Set(2);
                    finished = () =>
                    {
                        host.Dispatcher.BeforePost = null;
                        Assert.Equal(2, source.Current);

                        // The post was taken, so the loop did not stop.
                        Assert.False(host.Loop.IsStopped);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([1], 2), observer.Values);
                    };
                    break;
                }

            case "the dispatcher's TryPost as the end of a message handed out posts a turn again":
                {
                    var observer = new RecordingObserver<int>();
                    other = source.Subscribe(observer);
                    source.Set(2);
                    operation = () =>
                    {
                        // A message handed out, as an exporter brackets one: its codec is value code.
                        host.Loop.EnterNativeCall();
                        using (host.Loop.EnterValueCode())
                        {
                            // The posted turn arrives and waits. The end of the value code posts nothing: the end
                            // of the message posts a turn again.
                            host.Dispatcher.RunPosted();
                        }

                        host.Dispatcher.BeforePost = scene.FaultAndPump;
                        host.Loop.ExitNativeCall(drain: false);
                    };
                    finished = () =>
                    {
                        host.Dispatcher.BeforePost = null;
                        Assert.False(host.Loop.IsStopped);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([1], 2), observer.Values);
                    };
                    break;
                }

            case "the dispatcher's TryPost as it takes posted work":
                {
                    var ran = false;
                    host.Dispatcher.BeforePost = scene.FaultAndPump;
                    operation = () => host.Loop.Post(() => ran = true);
                    finished = () =>
                    {
                        host.Dispatcher.BeforePost = null;
                        Assert.False(host.Loop.IsStopped);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(scene.LoopGoesOn, ran);
                    };
                    break;
                }

            default:
                {
                    var observer = new RecordingObserver<int>();
                    other = source.Subscribe(observer);
                    host.Dispatcher.CheckingThread = scene.FaultAndPump;
                    operation = () => source.Set(2);
                    finished = () =>
                    {
                        host.Dispatcher.CheckingThread = null;
                        Assert.Equal(2, source.Current);
                        host.Dispatcher.RunPosted();
                        Assert.Equal(Then([1], 2), observer.Values);
                    };
                    break;
                }
        }

        // The app called the operation, and code that Oahu called inside it raised the fault and pumped the run loop.
        operation();

        if (before is null)
            scene.AssertTheAppEndedInTheCall();
        else
            scene.AssertRaisedInside(before);
        finished();
        other?.Dispose();

        // The stream is subscribed, with its replay received, and goes on forwarding if its loop does.
        void AssertSubscribed(Streams exporter)
        {
            Assert.Equal(1, exporter.SubscribedCount);
            Assert.Equal(1, received);
            source.Set(2);
            host.Dispatcher.RunPosted();
            Assert.Equal(scene.LoopGoesOn ? 2 : 1, received);
            exporter.Unsubscribe(0);
            Assert.Equal(0, exporter.SubscribedCount);
        }
    }

    [Theory]
    [MemberData(nameof(SinkSites))]
    public void A_fault_raised_inside_what_the_handling_of_a_fault_calls_ends_the_app_there_too(string site, Raised raised)
    {
        using var scene = new Scene(raised);
        var host = scene.Host;
        Exception first;
        Exception? escaped;
        scene.Handling = scene.FaultAndPump;

        if (site == "the sink's HandleFatalFault")
        {
            first = new InvalidOperationException("The first fault.");
            escaped = Record.Exception(() => host.Loop.RaiseFault(first));
        }
        else
        {
            // A codec that unsubscribes its stream as it writes the replay: the call is refused, and the sink is told
            // of that while the codec is still running, so whatever its pump reaches finds value code running.
            Assert.Equal("the sink's HandleFatalFault as it is told of a call from value code", site);
            var sent = 0;
            Streams? exporter = null;
            exporter = new Streams(_ => exporter!.Unsubscribe(0), new StateSource<int>(1));
            using var closing = exporter;
            exporter.Connect(new CallbackSink(() => sent++));
            escaped = Record.Exception(() => exporter.Subscribe(0));

            // The refused call did nothing, and the codec's message was handed over.
            first = host.Sink.Faults.First(fault => fault.Message.StartsWith("An exporter was used while", StringComparison.Ordinal));
            Assert.Equal(1, exporter.SubscribedCount);
            Assert.Equal(1, sent);
        }

        Assert.Null(escaped);
        var inner = scene.AssertRaisedInside(first);

        // The first fault reached the sink first, on this thread. What the host's code raised inside the sink is another
        // fault, handed over in turn, and not a failure of the sink.
        Assert.Equal(Environment.CurrentManagedThreadId, host.Sink.ThreadOf(first));
        if (!scene.LoopGoesOn)
            Assert.Equal([first, .. inner], host.Sink.Faults);

        // The loop's first fault is still the one being handled.
        Assert.Same(first, host.Loop.GetFirstFault()!.InnerException);
    }

    [Fact]
    public void A_dispatcher_that_pumps_the_run_loop_as_it_takes_a_post_finds_no_end_of_the_app_there()
    {
        // An older loop of the thread faulted and was disposed. Its sink was asked to end the app then, and nothing
        // of it is left on its dispatcher for a later pump to run.
        var older = new LoopHarness();
        var failure = new InvalidOperationException("Something broke.");
        older.Loop.RaiseFault(failure);
        older.Dispose();
        Assert.Same(failure, Assert.Single(older.Sink.Faults));
        Assert.Equal(0, older.Dispatcher.PostedCount);

        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);

        // The replacement's dispatcher pumps the older one as it takes the post of a delivery turn.
        host.Dispatcher.BeforePost = older.Dispatcher.RunPosted;
        source.Set(1);

        // The post is not taken for a refusal, and the delivery arrives.
        Assert.False(host.Loop.IsStopped);
        Assert.Equal(0, host.Dispatcher.Refusals);
        host.Dispatcher.RunPosted();
        Assert.Equal([0, 1], observer.Values);
        Assert.Empty(host.Sink.Faults);
        Assert.Single(older.Sink.Faults);
    }

    [Fact]
    public void The_loop_reads_nothing_of_a_faults_own_so_none_of_its_code_can_pump_the_run_loop()
    {
        // Loop A faulted and was disposed. Its sink was asked to end the app then.
        var a = new LoopHarness();
        var first = new InvalidOperationException("Something broke.");
        a.Loop.RaiseFault(first);
        a.Dispose();
        Assert.Equal(0, a.Dispatcher.PostedCount);

        // Loop B raises a fault whose Message and ToString would pump the run loop of the thread.
        using var b = new LoopHarness();
        var read = 0;
        var second = new HookMessageException(() =>
        {
            read++;
            a.Dispatcher.RunPosted();
        });
        b.Loop.RaiseFault(second);
        var diagnostic = b.Loop.GetFirstFault()!;

        // The loop handed the fault over, and named it, without reading it.
        Assert.Equal(0, read);
        Assert.Same(first, Assert.Single(a.Sink.Faults));
        Assert.Same(second, Assert.Single(b.Sink.Faults));
        Assert.Equal("An Oahu fault ended the app: " + typeof(HookMessageException).FullName + ".", diagnostic.Message);
        Assert.Same(second, diagnostic.InnerException);
        Assert.Empty(b.FailFasts);
    }

    public static TheoryData<string> CaughtSites =>
    [
        "a state's observer",
        "the replay to a state's new observer",
        "the comparison of a value",
        "posted work",
        "an entry",
        "an exporter's sink",
        "opening a stream",
        "a stream's dispose in an exporter's unsubscribe",
        "a stream's dispose in an exporter's dispose",
        "an input's dispose in an unsubscribe",
    ];

    [Theory]
    [MemberData(nameof(CaughtSites))]
    public void An_end_of_the_app_that_a_sink_posts_as_a_throw_is_a_new_fault_wherever_Oahu_catches_what_it_called(string site)
    {
        // A sink must end the app by a call that ends the process there. This one breaks that rule the way a host
        // would that left the ending to its run loop: it posts an action that throws the end of the app, and returns.
        // A pump then runs that action inside code that Oahu called. What comes out of that code is what any exception
        // from it is, a fault: reported, and ended again. It is never swallowed and never taken for something else.
        using var host = new LoopHarness();
        var failure = new InvalidOperationException("Something broke.");
        var log = new List<string>();
        var source = new StateSource<int>(1);
        var later = new RecordingObserver<int>();
        var disposables = new List<IDisposable>();
        var ran = false;
        ThrownEnd? thrown = null;
        void FaultAndRunWhatTheSinkPosted()
        {
            if (ran)
                return;

            ran = true;
            host.Sink.Handling = () =>
            {
                host.Sink.Handling = null;
                var end = new ThrownEnd(host.Sink.Faults[^1]);
                thrown = end;
                host.Dispatcher.TryPost(() => throw end);
            };
            host.Loop.RaiseFault(failure);
            host.Dispatcher.RunPosted();
        }

        Action act = host.Dispatcher.RunNext;
        Action finished = () => { };
        switch (site)
        {
            case "a state's observer":
                disposables.Add(source.Subscribe(new RecordingObserver<int>(then: value =>
                {
                    if (value == 2)
                        FaultAndRunWhatTheSinkPosted();
                })));
                disposables.Add(source.Subscribe(later));
                source.Set(2);
                finished = () => Assert.Equal([1], later.Values);
                break;
            case "the replay to a state's new observer":
                var replayed = new RecordingObserver<int>(then: _ => FaultAndRunWhatTheSinkPosted());
                act = () => disposables.Add(source.Subscribe(replayed));

                // The subscribe returned its subscription: nothing is thrown to the caller.
                finished = () => Assert.Single(disposables);
                break;
            case "the comparison of a value":
                var armed = false;
                var touchy = new StateSource<Touchy>(new Touchy(1, () =>
                {
                    if (armed)
                        FaultAndRunWhatTheSinkPosted();
                }));
                var touched = new RecordingObserver<Touchy>();
                var behind = new RecordingObserver<Touchy>();
                disposables.Add(touchy.Subscribe(touched));
                disposables.Add(touchy.Subscribe(behind));
                touchy.Set(new Touchy(2));
                armed = true;
                finished = () =>
                {
                    // The observer whose comparison threw did not receive the value. The one behind it is skipped.
                    Assert.Single(touched.Values);
                    Assert.Single(behind.Values);
                };
                break;
            case "posted work":
                host.Loop.Post(FaultAndRunWhatTheSinkPosted);
                break;
            case "an entry":
                host.Loop.Enqueue(new LoggingEntry("faults", log, FaultAndRunWhatTheSinkPosted));
                break;
            case "an exporter's sink":
                var receives = 0;
                var receiving = new Streams(source);
                disposables.Add(receiving);
                receiving.Connect(new CallbackSink(() =>
                {
                    if (++receives == 2)
                        FaultAndRunWhatTheSinkPosted();
                }));
                receiving.Subscribe(0);
                disposables.Add(source.Subscribe(later));
                source.Set(2);
                finished = () => Assert.Equal([1], later.Values);
                break;
            case "opening a stream":
                var opening = new Streams(source) { Opening = FaultAndRunWhatTheSinkPosted };
                disposables.Add(opening);
                opening.Connect(new CallbackSink(() => { }));
                act = () => opening.Subscribe(0);

                // A stream that could not be opened is not subscribed.
                finished = () => Assert.Equal(0, opening.SubscribedCount);
                break;
            case "a stream's dispose in an exporter's unsubscribe":
                var closing = new CustomState(1);
                var unsubscribing = new Streams(closing);
                disposables.Add(unsubscribing);
                unsubscribing.Connect(new CallbackSink(() => { }));
                unsubscribing.Subscribe(0);
                closing.Disposing = FaultAndRunWhatTheSinkPosted;
                act = () => unsubscribing.Unsubscribe(0);
                finished = () =>
                {
                    Assert.Equal(0, unsubscribing.SubscribedCount);
                    Assert.Equal(0, closing.Observers);
                };
                break;
            case "a stream's dispose in an exporter's dispose":
                var one = new CustomState(1);
                var two = new CustomState(2);
                var disposing = new Streams(one, two);
                disposing.Connect(new CallbackSink(() => { }));
                disposing.Subscribe(0);
                disposing.Subscribe(1);
                one.Disposing = FaultAndRunWhatTheSinkPosted;
                act = disposing.Dispose;
                finished = () =>
                {
                    Assert.Equal(0, one.Observers);
                    Assert.Equal(0, two.Observers);
                };
                break;
            default:
                var first = new CustomState(1);
                var second = new CustomState(2);
                var watching = OahuState.Derive(first, second, (x, y) => x + y).Subscribe(new RecordingObserver<int>());
                first.Disposing = FaultAndRunWhatTheSinkPosted;
                act = watching.Dispose;
                finished = () =>
                {
                    Assert.Equal(0, first.Observers);
                    Assert.Equal(0, second.Observers);
                };
                break;
        }

        host.Loop.Enqueue(new LoggingEntry("after", log));

        var escaped = Record.Exception(act);

        Assert.Null(escaped);
        Assert.True(ran, "The call never ran.");
        Assert.Same(failure, thrown!.InnerException);
        Assert.Equal([failure, thrown], host.Sink.Faults);
        Assert.Empty(host.FailFasts);
        Assert.False(host.Loop.IsTurnRunning);
        if (ReferenceEquals(act.Target, host.Dispatcher))
            Assert.DoesNotContain("after", log);
        finished();
        foreach (var disposable in disposables)
            disposable.Dispose();
    }

    [Fact]
    public void An_end_of_the_app_that_a_sink_posts_as_a_throw_goes_to_the_caller_of_an_operation_whose_own_code_ran_it()
    {
        // The same broken sink. Where the app called an operation and its own code, here an accept function, pumped
        // the run loop, what comes out is that operation's outcome, as any exception from that code is.
        using var host = new LoopHarness();
        var failure = new InvalidOperationException("Something broke.");
        host.Sink.Handling = () =>
        {
            host.Sink.Handling = null;
            var end = new ThrownEnd(host.Sink.Faults[^1]);
            host.Dispatcher.TryPost(() => throw end);
        };
        var editable = new EditableSource<int>(1, (_, proposed) =>
        {
            host.Loop.RaiseFault(failure);
            host.Dispatcher.RunPosted();
            return proposed;
        });
        using var subscription = editable.Subscribe(new RecordingObserver<int>());

        var thrown = Assert.Throws<ThrownEnd>(() => editable.Edit(2));

        Assert.Same(failure, thrown.InnerException);
        Assert.Same(failure, Assert.Single(host.Sink.Faults));
        Assert.Equal(1, editable.Current);
    }

    [Fact]
    public void An_end_of_the_app_that_a_sink_posts_as_a_throw_is_lost_where_the_loop_takes_it_for_a_refusal()
    {
        // Why the rule is a call and not a posted throw. The loop takes what a dispatcher's TryPost throws for a
        // refusal. A sink that ends the app by a call leaves nothing for it to meet. A posted throw that it runs is
        // consumed there, and with it the only thing that would have ended the app.
        var older = new LoopHarness();
        older.Sink.Handling = () =>
        {
            var end = new ThrownEnd(older.Sink.Faults[^1]);
            older.Dispatcher.TryPost(() => throw end);
        };
        older.Loop.RaiseFault(new InvalidOperationException("Something broke."));
        older.Dispose();
        Assert.Equal(1, older.Dispatcher.PostedCount);

        // The dispatcher of the loop in use pumps the run loop as it takes the post of a delivery turn.
        using var host = new LoopHarness();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        host.Dispatcher.BeforePost = older.Dispatcher.RunPosted;
        source.Set(1);

        Assert.True(host.Loop.IsStopped);
        Assert.Empty(host.Sink.Faults);

        // The posted throw is gone. Nothing reported it, and nothing ended the app in its place.
        Assert.Equal(0, older.Dispatcher.PostedCount);
        Assert.Single(older.Sink.Faults);
        Assert.Empty(older.FailFasts);
        Assert.Empty(host.FailFasts);
    }

    private static TheoryData<string, Raised> Cross(params string[] sites)
    {
        var data = new TheoryData<string, Raised>();
        foreach (var site in sites)
        {
            foreach (var raised in Enum.GetValues<Raised>())
                data.Add(site, raised);
        }

        return data;
    }

    public sealed record Row(string Key) : IOahuKeyed;

    // What a test sets up: the loop in use, the older loop if that is the one that faults, and the call that raises
    // the fault and pumps the run loop.
    private sealed class Scene : IDisposable
    {
        private readonly Raised _raised;
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private bool _ran;
        private volatile bool _inside;
        private int _endedOutside;
        private int _postedByTheFault;
        private Exception? _cameOutOfThePump;

        public Scene(Raised raised)
        {
            _raised = raised;
            if (raised == Raised.OnAnotherLoop)
            {
                Older = new LoopHarness();
                Older.Dispose();
                Older.Sink.Handling = Asked;
            }

            Host = new LoopHarness();
            Host.Sink.Handling = Asked;
        }

        public Exception Failure { get; } = new InvalidOperationException("Something broke.");

        public Exception Before { get; } = new InvalidOperationException("Something broke before.");

        public LoopHarness Host { get; }

        public LoopHarness? Older { get; }

        /// <summary>The harness of the loop the fault is raised on.</summary>
        public LoopHarness Faulting => Older ?? Host;

        /// <summary>Whether the loop in use is not the one that faults, so that it goes on delivering.</summary>
        public bool LoopGoesOn => Older is not null;

        /// <summary>Runs inside the sink's HandleFatalFault, for a test that raises the fault from there.</summary>
        public Action? Handling { get; set; }

        /// <summary>The faults the call raises, in order.</summary>
        private Exception[] Raises => _raised == Raised.TwiceOnTheLoopsThread ? [Before, Failure] : [Failure];

        /// <summary>
        /// What the code that Oahu called does, once: it raises the fault, then pumps the run loop of the thread, as
        /// a modal dialog would.
        /// </summary>
        public void FaultAndPump()
        {
            if (_ran)
                return;

            _ran = true;
            var posted = Posted();
            _inside = true;
            try
            {
                switch (_raised)
                {
                    case Raised.FromAnotherThread:
                        OtherThread.Run(() => Host.Loop.RaiseFault(Failure));
                        break;
                    case Raised.TwiceOnTheLoopsThread:
                        Host.Loop.RaiseFault(Before);
                        Host.Loop.RaiseFault(Failure);
                        break;
                    default:
                        Faulting.Loop.RaiseFault(Failure);
                        break;
                }

                _postedByTheFault = Posted() - posted;
                _cameOutOfThePump = Record.Exception(Pump);
            }
            finally
            {
                _inside = false;
            }
        }

        public int FaultAndPumpThen(int value)
        {
            FaultAndPump();
            return value;
        }

        /// <summary>
        /// The sink was asked to end the app for each fault, inside the call that raised it and on the thread that
        /// raised it. Nothing was posted for it, nothing came out of the pump, and no loop took it for anything else.
        /// </summary>
        public void AssertTheAppEndedInTheCall()
        {
            Assert.True(_ran, "The call never ran.");
            Assert.Equal(Raises, Faulting.Sink.Faults);
            Assert.Equal(0, _endedOutside);
            AssertNothingElse();
            Assert.Equal(!LoopGoesOn, Host.Loop.IsFaulted);
            if (Older is not null)
            {
                Assert.Empty(Host.Sink.Faults);
            }
        }

        /// <summary>
        /// As <see cref="AssertTheAppEndedInTheCall"/>, for a fault raised inside the handling of
        /// <paramref name="first"/>, which the test raised on the loop in use. Returns the faults raised inside.
        /// </summary>
        public Exception[] AssertRaisedInside(Exception first)
        {
            Assert.True(_ran, "The call never ran.");
            var all = Faulting.Sink.Faults;
            Assert.Equal(Raises, all.Where(fault => !ReferenceEquals(fault, first)));
            Assert.Equal(Raises.Length + (LoopGoesOn ? 0 : 1), all.Count);
            Assert.Contains(first, Host.Sink.Faults);

            // Only the first fault was handed over outside the call that raised the others.
            Assert.Equal(1, _endedOutside);
            AssertNothingElse();
            Assert.True(Host.Loop.IsFaulted);
            return Raises;
        }

        public void Dispose()
        {
            Host.Dispose();
            Older?.Dispose();
        }

        private void AssertNothingElse()
        {
            foreach (var fault in Raises)
            {
                var asked = Faulting.Sink.ThreadOf(fault);
                if (_raised == Raised.FromAnotherThread)
                    Assert.NotEqual(_thread, asked);
                else
                    Assert.Equal(_thread, asked);
            }

            Assert.Equal(0, _postedByTheFault);
            Assert.Null(_cameOutOfThePump);
            Assert.Empty(Host.FailFasts);
            if (Older is not null)
            {
                Assert.Empty(Older.FailFasts);
            }

            // Nothing that is still posted throws, either.
            Assert.Null(Record.Exception(Pump));
        }

        private void Asked()
        {
            if (!_inside)
                Interlocked.Increment(ref _endedOutside);
            Handling?.Invoke();
        }

        private int Posted() => Host.Dispatcher.PostedCount + (Older?.Dispatcher.PostedCount ?? 0);

        private void Pump()
        {
            Older?.Dispatcher.RunPosted();
            Host.Dispatcher.RunPosted();
        }
    }

    // A state that is not Oahu's own, whose code runs what the test gives it.
    private sealed class CustomState(int value) : IOahuState<int>
    {
        private readonly List<IObserver<int>> _observers = [];
        private int _value = value;

        /// <summary>Runs inside <see cref="Subscribe"/>, before the observer is added.</summary>
        public Action? Subscribing { get; set; }

        /// <summary>Runs inside a subscription's dispose, after the observer is removed.</summary>
        public Action? Disposing { get; set; }

        /// <summary>Runs inside <see cref="Current"/>.</summary>
        public Action? Reading { get; set; }

        public int Current
        {
            get
            {
                Reading?.Invoke();
                return _value;
            }
        }

        public int Observers => _observers.Count;

        public void Set(int value)
        {
            _value = value;
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
        }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            Subscribing?.Invoke();
            _observers.Add(observer);
            observer.OnNext(_value);
            return new Subscription(this, observer);
        }

        private sealed class Subscription(CustomState state, IObserver<int> observer) : IDisposable
        {
            public void Dispose()
            {
                state._observers.Remove(observer);
                state.Disposing?.Invoke();
            }
        }
    }

    // An editable that is not Oahu's own, which delivers an edit at once, and whose code runs what the test gives it.
    private sealed class EditableState(int value) : IOahuEditable<int>
    {
        private readonly List<IObserver<int>> _observers = [];
        private int _value = value;

        /// <summary>Runs inside <see cref="Edit"/>, before the value changes.</summary>
        public Action? Editing { get; set; }

        /// <summary>Runs at the end of <see cref="Edit"/>.</summary>
        public Action? Edited { get; set; }

        /// <summary>Runs inside <see cref="Current"/>.</summary>
        public Action? Reading { get; set; }

        public int Current
        {
            get
            {
                Reading?.Invoke();
                return _value;
            }
        }

        public void Edit(int value)
        {
            Editing?.Invoke();
            _value = value;
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
            Edited?.Invoke();
        }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observers.Add(observer);
            observer.OnNext(_value);
            return new Subscription(this, observer);
        }

        private sealed class Subscription(EditableState state, IObserver<int> observer) : IDisposable
        {
            public void Dispose() => state._observers.Remove(observer);
        }
    }

    // A value whose comparison runs what the test gives it.
    private sealed class Touchy(int number, Action? comparing = null) : IEquatable<Touchy>
    {
        public int Number { get; } = number;

        public bool Equals(Touchy? other)
        {
            comparing?.Invoke();
            return other is not null && Number == other.Number;
        }

        public override bool Equals(object? obj) => Equals(obj as Touchy);

        public override int GetHashCode() => Number;
    }

    // A row whose key runs what the test gives it.
    private sealed class HookRow(string key, Action? reading = null) : IOahuKeyed
    {
        public string Key
        {
            get
            {
                reading?.Invoke();
                return key;
            }
        }
    }

    // A row whose comparison runs what the test gives it.
    private sealed class TouchyRow(string key, int number, Action? comparing = null) : IOahuKeyed, IEquatable<TouchyRow>
    {
        public string Key { get; } = key;

        public int Number { get; } = number;

        public bool Equals(TouchyRow? other)
        {
            comparing?.Invoke();
            return other is not null && Key == other.Key && Number == other.Number;
        }

        public override bool Equals(object? obj) => Equals(obj as TouchyRow);

        public override int GetHashCode() => Number;
    }

    // A fault whose message and text run what the test gives it.
    private sealed class HookMessageException(Action reading) : Exception
    {
        public override string Message
        {
            get
            {
                reading();
                return "First.";
            }
        }

        public override string ToString()
        {
            reading();
            return "First.";
        }
    }

    // An exporter of the streams it is given, numbered in order.
    private sealed class Streams(Action<int>? writing, params IObservable<int>[] streams)
        : OahuExporter("Streams", 0x53545245414D5331UL)
    {
        public Streams(params IObservable<int>[] streams)
            : this(null, streams)
        {
        }

        /// <summary>Runs inside <see cref="OpenStream"/>, before the stream is subscribed to.</summary>
        public Action? Opening { get; set; }

        /// <summary>The method that member 0 calls, and member 1 with the value it reads.</summary>
        public Action? Method { get; set; }

        /// <summary>Runs inside the reading of member 1's value.</summary>
        public Action? Reading { get; set; }

        /// <summary>The method that member 2 calls, with the screen's token.</summary>
        public Func<CancellationToken, Task>? TaskMethod { get; set; }

        /// <summary>The editable that member 3 edits: stream 0.</summary>
        public IOahuEditable<int>? Editable { get; set; }

        /// <summary>How many times a method ran.</summary>
        public int Ran { get; private set; }

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case 0:
                    Call(argument, Invoke);
                    break;
                case 1:
                    Call(
                        argument,
                        (ref OahuReader reader) =>
                        {
                            Reading?.Invoke();
                            return reader.ReadInt();
                        },
                        _ => Invoke());
                    break;
                case 2:
                    CallTask(argument, token =>
                    {
                        Ran++;
                        return TaskMethod!(token);
                    });
                    break;
                case 3:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), 0, Editable!);
                    break;
                default:
                    // No member has this number: nothing is called, and Run raises the fault.
                    break;
            }
        }

        private void Invoke()
        {
            Ran++;
            Method?.Invoke();
        }

        protected override IDisposable? OpenStream(int number)
        {
            if (number < 0 || number >= streams.Length)
                return null;

            Opening?.Invoke();
            return Forward(number, streams[number], (writer, value) =>
            {
                writing?.Invoke(value);
                writer.WriteInt(value);
            });
        }
    }

    private sealed class CallbackSink(Action onReceive) : IOahuSink
    {
        public void Receive(int stream, ReadOnlySpan<byte> message) => onReceive();

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}
