using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Sources;
using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// An end of the app is an exception only on its way from the dispatcher that runs it to the run loop. It gets
/// anywhere else when code that Oahu called pumps the run loop. These tests pump it at every such place, for the
/// loop's own end of the app and for an older loop's, and check that it is never lost and never taken for anything
/// else.
/// </summary>
public sealed class EndOfAppPassageTests
{
    /// <summary>Which loop made the end of the app that is pumped.</summary>
    public enum Whose
    {
        /// <summary>The loop in use. It faults, from another thread, at the moment of the pump.</summary>
        ThisLoop,

        /// <summary>An older loop of the thread, which faulted and was disposed with its end of the app posted.</summary>
        AnOlderLoop,
    }

    [Theory]
    [InlineData("a turn", Whose.ThisLoop)]
    [InlineData("a turn", Whose.AnOlderLoop)]
    [InlineData("work", Whose.ThisLoop)]
    [InlineData("work", Whose.AnOlderLoop)]
    [InlineData("the cleanup of a loop disposed from this thread", Whose.ThisLoop)]
    [InlineData("the cleanup of a loop disposed from this thread", Whose.AnOlderLoop)]
    public void What_a_dispatcher_runs_while_it_takes_a_post_is_posted_again(string post, Whose whose)
    {
        using var scene = new Scene(whose);
        var host = scene.Host;
        switch (post)
        {
            case "a turn":
                var source = new StateSource<int>(1);
                using (source.Subscribe(new RecordingObserver<int>()))
                {
                    host.Dispatcher.BeforePost = scene.Pump;
                    source.Set(2);
                    Assert.Equal(2, source.Current);
                }

                break;
            case "work":
                host.Dispatcher.BeforePost = scene.Pump;
                host.Loop.Post(() => { });
                break;
            default:
                // A loop of another thread, with a watch to release, so that disposing it from here posts.
                LoopHarness? elsewhere = null;
                IDisposable? watching = null;
                OtherThread.Run(() =>
                {
                    elsewhere = new LoopHarness();
                    watching = OahuState.Derive(new CustomState(1), value => value)
                        .Subscribe(new RecordingObserver<int>());
                });
                elsewhere!.Dispatcher.BeforePost = scene.Pump;
                elsewhere.Dispose();
                GC.KeepAlive(watching);
                break;
        }

        // The operation returned. The end of the app is back on its own loop's dispatcher.
        scene.AssertPostedAgain();
        scene.AssertReportedOnceAndNothingElse();
    }

    [Theory]
    [InlineData("a state's observer", Whose.ThisLoop)]
    [InlineData("a state's observer", Whose.AnOlderLoop)]
    [InlineData("an event's observer", Whose.ThisLoop)]
    [InlineData("an event's observer", Whose.AnOlderLoop)]
    [InlineData("a keyed list's observer", Whose.ThisLoop)]
    [InlineData("a keyed list's observer", Whose.AnOlderLoop)]
    [InlineData("a derived state's observer", Whose.ThisLoop)]
    [InlineData("a derived state's observer", Whose.AnOlderLoop)]
    [InlineData("a derived state's function", Whose.ThisLoop)]
    [InlineData("a derived state's function", Whose.AnOlderLoop)]
    [InlineData("the comparison of a value", Whose.ThisLoop)]
    [InlineData("the comparison of a value", Whose.AnOlderLoop)]
    [InlineData("an exporter's sink", Whose.ThisLoop)]
    [InlineData("an exporter's sink", Whose.AnOlderLoop)]
    [InlineData("an exporter's codec", Whose.ThisLoop)]
    [InlineData("an exporter's codec", Whose.AnOlderLoop)]
    [InlineData("posted work", Whose.ThisLoop)]
    [InlineData("posted work", Whose.AnOlderLoop)]
    [InlineData("an entry", Whose.ThisLoop)]
    [InlineData("an entry", Whose.AnOlderLoop)]
    public void What_comes_out_of_the_apps_code_in_a_turn_goes_on_to_the_dispatcher(string site, Whose whose)
    {
        using var scene = new Scene(whose);
        var host = scene.Host;
        var source = new StateSource<int>(1);
        IDisposable? subscription = null;
        Streams? exporter = null;
        void PumpAtTwo(int value)
        {
            if (value == 2)
                scene.Pump();
        }

        switch (site)
        {
            case "a state's observer":
                subscription = source.Subscribe(new RecordingObserver<int>(then: PumpAtTwo));
                source.Set(2);
                break;
            case "an event's observer":
                var events = new EventSource<int>();
                subscription = events.Subscribe(new RecordingObserver<int>(then: PumpAtTwo));
                events.Publish(2);
                break;
            case "a keyed list's observer":
                var list = new KeyedListSource<Row>();
                subscription = list.Subscribe(new RecordingObserver<IReadOnlyList<ListOp<Row>>>(then: batch =>
                {
                    if (batch[0] is ListOp<Row>.Insert)
                        scene.Pump();
                }));
                list.Apply([new ListOp<Row>.Insert(0, new Row("a"))]);
                break;
            case "a derived state's observer":
                subscription = OahuState.Derive(source, value => value)
                    .Subscribe(new RecordingObserver<int>(then: PumpAtTwo));
                source.Set(2);
                break;
            case "a derived state's function":
                subscription = OahuState.Derive(
                    source,
                    value =>
                    {
                        PumpAtTwo(value);
                        return value;
                    }).Subscribe(new RecordingObserver<int>());
                source.Set(2);
                break;
            case "the comparison of a value":
                // The delivery compares the value with the one the observer received last, which is the first.
                var armed = false;
                var touchy = new StateSource<Touchy>(new Touchy(1, () =>
                {
                    if (armed)
                        scene.Pump();
                }));
                subscription = touchy.Subscribe(new RecordingObserver<Touchy>());
                touchy.Set(new Touchy(2));
                armed = true;
                break;
            case "an exporter's sink":
                var receives = 0;
                exporter = new Streams(source);
                exporter.Connect(new CallbackSink(() =>
                {
                    if (++receives == 2)
                        scene.Pump();
                }));
                exporter.Subscribe(0);
                source.Set(2);
                break;
            case "an exporter's codec":
                exporter = new Streams(PumpAtTwo, source);
                exporter.Connect(new CallbackSink(() => { }));
                exporter.Subscribe(0);
                source.Set(2);
                break;
            case "posted work":
                host.Loop.Post(scene.Pump);
                break;
            default:
                host.Loop.Enqueue(new LoggingEntry("pump", [], scene.Pump));
                break;
        }

        // The turn is what the dispatcher runs, so the end of the app comes out of it to the run loop.
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);

        Assert.Same(scene.Failure, end.InnerException);
        Assert.Equal(0, scene.Ending.Dispatcher.PostedCount);
        scene.AssertReportedOnceAndNothingElse();
        subscription?.Dispose();
        exporter?.Dispose();
    }

    [Theory]
    [InlineData("the replay to a state's new observer", Whose.ThisLoop)]
    [InlineData("the replay to a state's new observer", Whose.AnOlderLoop)]
    [InlineData("the replay to a keyed list's new observer", Whose.ThisLoop)]
    [InlineData("the replay to a keyed list's new observer", Whose.AnOlderLoop)]
    [InlineData("the replay to a derived state's new observer", Whose.ThisLoop)]
    [InlineData("the replay to a derived state's new observer", Whose.AnOlderLoop)]
    [InlineData("a derived state's function in a subscribe", Whose.ThisLoop)]
    [InlineData("a derived state's function in a subscribe", Whose.AnOlderLoop)]
    [InlineData("a derived state's function in a read", Whose.ThisLoop)]
    [InlineData("a derived state's function in a read", Whose.AnOlderLoop)]
    [InlineData("an input's subscribe", Whose.ThisLoop)]
    [InlineData("an input's subscribe", Whose.AnOlderLoop)]
    [InlineData("an accept function", Whose.ThisLoop)]
    [InlineData("an accept function", Whose.AnOlderLoop)]
    [InlineData("the comparison of a value in a set", Whose.ThisLoop)]
    [InlineData("the comparison of a value in a set", Whose.AnOlderLoop)]
    [InlineData("an exporter's sink in a subscribe", Whose.ThisLoop)]
    [InlineData("an exporter's sink in a subscribe", Whose.AnOlderLoop)]
    [InlineData("a stream's subscribe in an exporter's subscribe", Whose.ThisLoop)]
    [InlineData("a stream's subscribe in an exporter's subscribe", Whose.AnOlderLoop)]
    public void What_comes_out_of_the_apps_code_in_an_operation_goes_to_its_caller(string site, Whose whose)
    {
        using var scene = new Scene(whose);
        var source = new StateSource<int>(1);
        using var bound = source.Subscribe(new RecordingObserver<int>());
        Action operation;
        Action? nothingIsLeft = null;
        IDisposable? other = null;
        switch (site)
        {
            case "the replay to a state's new observer":
                operation = () => source.Subscribe(new RecordingObserver<int>(then: _ => scene.Pump()));
                nothingIsLeft = () => Assert.Equal(1, source.ObserverCount);
                break;
            case "the replay to a keyed list's new observer":
                var list = new KeyedListSource<Row>();
                operation = () => list.Subscribe(
                    new RecordingObserver<IReadOnlyList<ListOp<Row>>>(then: _ => scene.Pump()));
                nothingIsLeft = () => Assert.Equal(0, list.ObserverCount);
                break;
            case "the replay to a derived state's new observer":
                var replaying = OahuState.Derive(source, value => value);
                operation = () => replaying.Subscribe(new RecordingObserver<int>(then: _ => scene.Pump()));
                nothingIsLeft = () => Assert.Equal(0, source.WatcherCount);
                break;
            case "a derived state's function in a subscribe":
                var computing = OahuState.Derive(source, scene.PumpAndReturn);
                operation = () => computing.Subscribe(new RecordingObserver<int>());
                nothingIsLeft = () => Assert.Equal(0, source.WatcherCount);
                break;
            case "a derived state's function in a read":
                var read = OahuState.Derive(source, scene.PumpAndReturn);
                operation = () => GC.KeepAlive(read.Current);
                break;
            case "an input's subscribe":
                var attaching = new CustomState(1) { Subscribing = scene.Pump };
                operation = () => OahuState.Derive(attaching, value => value).Subscribe(new RecordingObserver<int>());
                nothingIsLeft = () => Assert.Equal(0, attaching.Observers);
                break;
            case "an accept function":
                var editable = new EditableSource<int>(1, (_, proposed) => scene.PumpAndReturn(proposed));
                other = editable.Subscribe(new RecordingObserver<int>());
                operation = () => editable.Edit(2);
                break;
            case "the comparison of a value in a set":
                var touchy = new StateSource<Touchy>(new Touchy(1, scene.Pump));
                other = touchy.Subscribe(new RecordingObserver<Touchy>());
                operation = () => touchy.Set(new Touchy(2));
                break;
            case "an exporter's sink in a subscribe":
                var exporter = new Streams(source);
                exporter.Connect(new CallbackSink(scene.Pump));
                other = exporter;
                operation = () => exporter.Subscribe(0);
                nothingIsLeft = () => Assert.Equal(0, exporter.SubscribedCount);
                break;
            default:
                var opening = new CustomState(1) { Subscribing = scene.Pump };
                var subscribing = new Streams(opening);
                subscribing.Connect(new CallbackSink(() => { }));
                other = subscribing;
                operation = () => subscribing.Subscribe(0);
                nothingIsLeft = () =>
                {
                    Assert.Equal(0, subscribing.SubscribedCount);
                    Assert.Equal(0, opening.Observers);
                };
                break;
        }

        // The app called the operation, and its own code pumped the run loop inside it.
        var end = Assert.Throws<OahuFaultException>(operation);

        Assert.Same(scene.Failure, end.InnerException);
        Assert.Equal(0, scene.Ending.Dispatcher.PostedCount);
        scene.AssertReportedOnceAndNothingElse();
        nothingIsLeft?.Invoke();
        other?.Dispose();
    }

    [Theory]
    [InlineData("an input's dispose in an unsubscribe", Whose.ThisLoop)]
    [InlineData("an input's dispose in an unsubscribe", Whose.AnOlderLoop)]
    [InlineData("an input's dispose in the rollback of a subscribe", Whose.ThisLoop)]
    [InlineData("an input's dispose in the rollback of a subscribe", Whose.AnOlderLoop)]
    [InlineData("an input's dispose in the rollback of an attach", Whose.ThisLoop)]
    [InlineData("an input's dispose in the rollback of an attach", Whose.AnOlderLoop)]
    [InlineData("a stream's dispose in an exporter's unsubscribe", Whose.ThisLoop)]
    [InlineData("a stream's dispose in an exporter's unsubscribe", Whose.AnOlderLoop)]
    [InlineData("a stream's dispose in an exporter's dispose", Whose.ThisLoop)]
    [InlineData("a stream's dispose in an exporter's dispose", Whose.AnOlderLoop)]
    [InlineData("a stream's dispose when it is unsubscribed during its replay", Whose.ThisLoop)]
    [InlineData("a stream's dispose when it is unsubscribed during its replay", Whose.AnOlderLoop)]
    public void What_comes_out_of_a_subscription_that_Oahu_disposes_is_posted_again(string site, Whose whose)
    {
        using var scene = new Scene(whose);
        var broken = new InvalidOperationException("The app's own failure.");
        Action operation;
        Action nothingIsLeft;
        IDisposable? other = null;
        switch (site)
        {
            case "an input's dispose in an unsubscribe":
                var input = new CustomState(1);
                var watching = OahuState.Derive(input, value => value).Subscribe(new RecordingObserver<int>());
                input.Disposing = scene.Pump;
                operation = watching.Dispose;
                nothingIsLeft = () => Assert.Equal(0, input.Observers);
                break;
            case "an input's dispose in the rollback of a subscribe":
                // The function fails, and the subscribe releases the input it had started to watch.
                var computed = new CustomState(1) { Disposing = scene.Pump };
                var failing = OahuState.Derive(computed, int (_) => throw broken);
                operation = () => Assert.Same(
                    broken,
                    Assert.Throws<InvalidOperationException>(() => failing.Subscribe(new RecordingObserver<int>())));
                nothingIsLeft = () => Assert.Equal(0, computed.Observers);
                break;
            case "an input's dispose in the rollback of an attach":
                // The second input refuses, and the subscribe releases the first.
                var first = new CustomState(1) { Disposing = scene.Pump };
                var refusing = new CustomState(2) { Subscribing = () => throw broken };
                var attaching = OahuState.Derive(first, refusing, (x, y) => x + y);
                operation = () => Assert.Same(
                    broken,
                    Assert.Throws<InvalidOperationException>(() => attaching.Subscribe(new RecordingObserver<int>())));
                nothingIsLeft = () => Assert.Equal(0, first.Observers);
                break;
            case "a stream's dispose in an exporter's unsubscribe":
                var closing = new CustomState(1);
                var unsubscribing = new Streams(closing);
                unsubscribing.Connect(new CallbackSink(() => { }));
                unsubscribing.Subscribe(0);
                closing.Disposing = scene.Pump;
                other = unsubscribing;
                operation = () => unsubscribing.Unsubscribe(0);
                nothingIsLeft = () =>
                {
                    Assert.Equal(0, unsubscribing.SubscribedCount);
                    Assert.Equal(0, closing.Observers);
                };
                break;
            case "a stream's dispose in an exporter's dispose":
                // The first stream's dispose pumps. The second is still ended.
                var one = new CustomState(1);
                var two = new CustomState(2);
                var disposing = new Streams(one, two);
                disposing.Connect(new CallbackSink(() => { }));
                disposing.Subscribe(0);
                disposing.Subscribe(1);
                one.Disposing = scene.Pump;
                operation = disposing.Dispose;
                nothingIsLeft = () =>
                {
                    Assert.Equal(0, one.Observers);
                    Assert.Equal(0, two.Observers);
                };
                break;
            default:
                // The sink unsubscribes as it receives the replay, so the stream is closed as soon as it is open.
                var replayed = new CustomState(1) { Disposing = scene.Pump };
                Streams? replaying = null;
                replaying = new Streams(replayed);
                replaying.Connect(new CallbackSink(() => replaying.Unsubscribe(0)));
                other = replaying;
                operation = () => replaying.Subscribe(0);
                nothingIsLeft = () =>
                {
                    Assert.Equal(0, replaying.SubscribedCount);
                    Assert.Equal(0, replayed.Observers);
                };
                break;
        }

        // The operation is over, with what its own call came to and nothing else. The end of the app is back on its
        // own loop's dispatcher.
        operation();

        nothingIsLeft();
        scene.AssertPostedAgain();
        scene.AssertReportedOnceAndNothingElse();
        other?.Dispose();
    }

    [Theory]
    [InlineData("a subscribe's rollback")]
    [InlineData("the rollback of a replay")]
    [InlineData("the drain of an exporter's call")]
    public void A_second_end_of_the_app_does_not_take_the_place_of_one_on_its_way_out(string cleanup)
    {
        // Two older loops of this thread, each with its end of the app still posted.
        var first = new InvalidOperationException("First.");
        var second = new InvalidOperationException("Second.");
        using var oldest = new LoopHarness();
        oldest.Loop.RaiseFault(first);
        oldest.Dispose();
        using var older = new LoopHarness();
        older.Loop.RaiseFault(second);
        older.Dispose();
        using var host = new LoopHarness();

        OahuFaultException thrown;
        switch (cleanup)
        {
            case "a subscribe's rollback":
                // The function lets the first out. The rollback disposes the input, whose code pumps the second.
                var computed = new CustomState(1) { Disposing = older.Dispatcher.RunNext };
                var failing = OahuState.Derive(computed, value =>
                {
                    oldest.Dispatcher.RunNext();
                    return value;
                });
                thrown = Assert.Throws<OahuFaultException>(() => failing.Subscribe(new RecordingObserver<int>()));
                Assert.Equal(0, computed.Observers);
                break;
            case "the rollback of a replay":
                // The new observer lets the first out as it receives the replay. Taking it off again releases the
                // input, whose code pumps the second.
                var replayed = new CustomState(1) { Disposing = older.Dispatcher.RunNext };
                var replaying = OahuState.Derive(replayed, value => value);
                thrown = Assert.Throws<OahuFaultException>(() => replaying.Subscribe(
                    new RecordingObserver<int>(then: _ => oldest.Dispatcher.RunNext())));
                Assert.Equal(0, replayed.Observers);
                break;
            default:
                // The sink lets the first out during the replay. A drain as the call ends would run a turn, in which
                // an observer pumps the second.
                var source = new StateSource<int>(1);
                var changed = new StateSource<int>(1);
                using (changed.Subscribe(new RecordingObserver<int>(then: value =>
                {
                    if (value == 2)
                        older.Dispatcher.RunNext();
                })))
                {
                    using var exporter = new Streams(source);
                    exporter.Connect(new CallbackSink(() =>
                    {
                        changed.Set(2);
                        oldest.Dispatcher.RunNext();
                    }));
                    thrown = Assert.Throws<OahuFaultException>(() => exporter.Subscribe(0));
                }

                break;
        }

        // The first is what the caller is thrown. The second is on its own loop's dispatcher, and not lost.
        Assert.Same(first, thrown.InnerException);
        Assert.Equal(0, oldest.Dispatcher.PostedCount);
        Assert.Equal(1, older.Dispatcher.PostedCount);
        Assert.Same(second, Assert.Throws<OahuFaultException>(older.Dispatcher.RunNext).InnerException);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("the end of a source's change", Whose.ThisLoop)]
    [InlineData("the end of a source's change", Whose.AnOlderLoop)]
    [InlineData("the creation of the next loop", Whose.ThisLoop)]
    [InlineData("the creation of the next loop", Whose.AnOlderLoop)]
    [InlineData("the disposal of the loop on its thread", Whose.ThisLoop)]
    [InlineData("the disposal of the loop on its thread", Whose.AnOlderLoop)]
    [InlineData("the cleanup that the disposing thread posted", Whose.ThisLoop)]
    [InlineData("the cleanup that the disposing thread posted", Whose.AnOlderLoop)]
    public void What_comes_out_of_an_inputs_code_in_a_release_for_an_ended_loop_is_posted_again(
        string release, Whose whose)
    {
        using var scene = new Scene(whose);
        var host = scene.Host;
        var input = new CustomState(1);
        using var subscription = OahuState.Derive(input, value => value).Subscribe(new RecordingObserver<int>());
        input.Disposing = scene.Pump;
        LoopHarness? next = null;
        try
        {
            switch (release)
            {
                case "the disposal of the loop on its thread":
                    host.Dispose();
                    break;
                case "the cleanup that the disposing thread posted":
                    OtherThread.Run(host.Dispose);
                    host.Dispatcher.RunNext();
                    break;
                default:
                    // The dispatcher refuses the cleanup, so the thread's next operation releases.
                    host.Dispatcher.Mode = PostMode.Refuses;
                    OtherThread.Run(host.Dispose);
                    host.Dispatcher.Mode = PostMode.Queues;
                    if (release == "the end of a source's change")
                        new StateSource<int>(0).Set(1);
                    else
                        next = new LoopHarness();
                    break;
            }

            // The operation returned, with the watch released. The end of the app is back on its own loop's
            // dispatcher.
            Assert.Equal(0, input.Observers);
            scene.AssertPostedAgain();
            scene.AssertReportedOnceAndNothingElse();
        }
        finally
        {
            // Also when the test fails, so that it leaves no loop on the thread for the next one.
            next?.Dispose();
        }
    }

    [Theory]
    [InlineData(Whose.ThisLoop)]
    [InlineData(Whose.AnOlderLoop)]
    public void What_a_fault_sink_runs_while_it_takes_a_report_is_posted_again_and_is_not_the_sink_failing(Whose whose)
    {
        // An older loop's end of the app, or this loop's from an earlier fault.
        var earlier = new InvalidOperationException("Earlier.");
        using var older = new LoopHarness();
        if (whose == Whose.AnOlderLoop)
            older.Loop.RaiseFault(earlier);
        older.Dispose();
        var dispatcher = new FakeDispatcher();
        var sink = new HookSink();
        var lastResorts = new List<OahuFaultException>();
        using var loop = new OahuLoop(dispatcher, sink) { EndOnNewThread = lastResorts.Add };
        if (whose == Whose.ThisLoop)
            loop.RaiseFault(earlier);
        var pumped = whose == Whose.ThisLoop ? dispatcher : older.Dispatcher;

        // The sink pumps the run loop as it takes the report of a later fault.
        var later = new InvalidOperationException("Later.");
        sink.OnReport = () =>
        {
            sink.OnReport = null;
            pumped.RunNext();
        };
        loop.RaiseFault(later);

        // Both ends of the app are posted, each with its own fault and neither as a failure of the sink.
        Assert.Empty(lastResorts);
        Assert.Empty(older.LastResorts);
        var ends = new List<Exception?>();
        while (pumped.PostedCount > 0)
            ends.Add(Assert.Throws<OahuFaultException>(pumped.RunNext).InnerException);
        if (whose == Whose.AnOlderLoop)
        {
            Assert.Equal([earlier], ends);
            Assert.Same(later, Assert.Throws<OahuFaultException>(dispatcher.RunNext).InnerException);
        }
        else
        {
            Assert.Equal([earlier, later], ends);
        }
    }

    [Theory]
    [InlineData(Whose.ThisLoop)]
    [InlineData(Whose.AnOlderLoop)]
    public void What_a_dispatcher_runs_while_it_takes_an_end_of_the_app_is_posted_again_too(Whose whose)
    {
        // An older loop's end of the app, or this loop's from an earlier fault.
        var earlier = new InvalidOperationException("Earlier.");
        using var older = new LoopHarness();
        if (whose == Whose.AnOlderLoop)
            older.Loop.RaiseFault(earlier);
        older.Dispose();
        using var host = new LoopHarness();
        if (whose == Whose.ThisLoop)
            host.Loop.RaiseFault(earlier);
        var pumped = whose == Whose.ThisLoop ? host.Dispatcher : older.Dispatcher;

        // The dispatcher pumps the run loop as it takes the end of the app for a later fault.
        var later = new InvalidOperationException("Later.");
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            pumped.RunNext();
        };
        host.Loop.RaiseFault(later);

        // The earlier end of the app is posted again. The later one was not taken, so the loop ended the process.
        Assert.Equal(1, pumped.PostedCount);
        Assert.Same(earlier, Assert.Throws<OahuFaultException>(pumped.RunNext).InnerException);
        var lastResort = Assert.Single(host.LastResorts);
        Assert.Same(later, Assert.IsType<AggregateException>(lastResort.InnerException).InnerExceptions[0]);
        Assert.Empty(older.LastResorts);
    }

    [Fact]
    public void No_release_runs_while_a_dispatcher_takes_an_end_of_the_app_that_is_posted_again()
    {
        using var host = new LoopHarness();
        var one = new CustomState(1);
        var two = new CustomState(2);
        using var first = OahuState.Derive(one, value => value).Subscribe(new RecordingObserver<int>());
        using var second = OahuState.Derive(two, value => value).Subscribe(new RecordingObserver<int>());
        var bound = new StateSource<int>(0);
        using var boundSubscription = bound.Subscribe(new RecordingObserver<int>());
        host.Loop.RaiseFault(new InvalidOperationException("Something broke."));

        // Whichever input is disposed first pumps the end of the app, with the other still watched. From then on the
        // dispatcher calls back into Oahu while it takes a post.
        var watchedBeforeTheChange = -1;
        var watchedAfterTheChange = -1;
        void PumpOnce()
        {
            one.Disposing = null;
            two.Disposing = null;
            host.Dispatcher.BeforePost = () =>
            {
                host.Dispatcher.BeforePost = null;
                watchedBeforeTheChange = one.Observers + two.Observers;
                bound.Set(bound.Current + 1);
                watchedAfterTheChange = one.Observers + two.Observers;
            };
            host.Dispatcher.RunNext();
        }

        one.Disposing = PumpOnce;
        two.Disposing = PumpOnce;

        // The loop has faulted, so this change releases its watches when it is over.
        bound.Set(5);

        // The change that the dispatcher made while it took the post released nothing. The pass then carried on.
        Assert.Equal(1, watchedBeforeTheChange);
        Assert.Equal(1, watchedAfterTheChange);
        Assert.Equal(0, one.Observers + two.Observers);
    }

    [Fact]
    public void A_release_that_stays_registered_runs_once_when_the_thread_leaves_Oahu()
    {
        using var host = new LoopHarness();
        var runs = 0;
        Action? stays = null;
        stays = () =>
        {
            // It would take itself off in the end, so that a pass that went round for ever fails and does not hang.
            if (++runs > 100)
                host.Loop.RemoveReleaseOnEnd(stays!);
        };
        host.Loop.ReleaseOnEnd(stays);

        host.Dispose();
        Assert.Equal(1, runs);

        // The thread's next operation finds it still registered.
        new StateSource<int>(0).Set(1);
        Assert.Equal(2, runs);
        host.Loop.RemoveReleaseOnEnd(stays);
    }

    [Theory]
    [InlineData(Whose.ThisLoop)]
    [InlineData(Whose.AnOlderLoop)]
    public void What_comes_out_of_any_other_release_for_an_ended_loop_is_posted_again(Whose whose)
    {
        using var scene = new Scene(whose);
        var host = scene.Host;
        Action? release = null;
        release = () =>
        {
            host.Loop.RemoveReleaseOnEnd(release!);
            scene.Pump();
        };
        host.Loop.ReleaseOnEnd(release);

        host.Dispose();

        scene.AssertPostedAgain();
        scene.AssertReportedOnceAndNothingElse();
    }

    [Fact]
    public void An_end_of_the_app_that_cannot_be_posted_again_ends_the_process_and_is_what_the_first_fault_reports()
    {
        using var host = new LoopHarness();
        var input = new CustomState(1);
        using var subscription = OahuState.Derive(input, value => value).Subscribe(new RecordingObserver<int>());
        var failure = new InvalidOperationException("Something broke.");
        host.Loop.RaiseFault(failure);

        // The input's disposer pumps the end of the app, and the dispatcher takes no post after that.
        input.Disposing = () =>
        {
            input.Disposing = null;
            host.Dispatcher.Mode = PostMode.Throws;
            host.Dispatcher.RunNext();
        };
        host.Dispose();

        var lastResort = Assert.Single(host.LastResorts);
        var reported = Assert.IsType<OahuFaultException>(host.Loop.GetFirstFault());
        Assert.Equal(lastResort.Message, reported.Message);
        var both = Assert.IsType<AggregateException>(reported.InnerException);
        Assert.Same(failure, both.InnerExceptions[0]);
        Assert.Equal(2, both.InnerExceptions.Count);
        Assert.True(host.Loop.IsFirstFaultDiagnostic(reported));
    }

    [Fact]
    public void Anything_else_that_comes_out_of_a_release_is_a_fault_and_does_not_come_out_of_the_operation()
    {
        using var host = new LoopHarness();
        var broken = new InvalidOperationException("The release broke.");
        Action? release = null;
        release = () =>
        {
            host.Loop.RemoveReleaseOnEnd(release!);
            throw broken;
        };
        host.Loop.ReleaseOnEnd(release);

        host.Dispose();

        Assert.Same(broken, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void Keeping_an_end_of_the_app_does_not_keep_the_loop_that_made_it()
    {
        var (end, loop) = EndALoop();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(loop.TryGetTarget(out _));
        Assert.True(OahuLoop.IsEndOfApp(end));
    }

    [Fact]
    public void An_end_of_the_app_whose_loop_is_gone_ends_the_process_from_the_loop_it_came_out_in()
    {
        var (end, loop) = EndALoop();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(loop.TryGetTarget(out _));

        // Code that kept the exception throws it while a later loop's dispatcher takes a post. There is no loop to
        // hand it back to, and it is not lost with the post.
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            throw end;
        };
        source.Set(2);

        Assert.Same(end, Assert.Single(host.LastResorts));
        Assert.Empty(host.Sink.Faults);
    }

    // Makes a loop, faults it, runs its end of the app and disposes it. Only the exception is kept.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (OahuFaultException End, WeakReference<OahuLoop> Loop) EndALoop()
    {
        var host = new LoopHarness();
        host.Loop.RaiseFault(new InvalidOperationException("Something broke."));
        var end = Assert.Throws<OahuFaultException>(host.Dispatcher.RunNext);
        host.Dispose();
        return (end, new WeakReference<OahuLoop>(host.Loop));
    }

    public sealed record Row(string Key) : IOahuKeyed;

    // What a test sets up: the loop in use, the older loop if the end of the app is its, and the pump.
    private sealed class Scene : IDisposable
    {
        private bool _pumped;

        public Scene(Whose whose)
        {
            if (whose == Whose.AnOlderLoop)
            {
                Older = new LoopHarness();
                Older.Loop.RaiseFault(Failure);
                Older.Dispose();
            }

            Host = new LoopHarness();
        }

        public Exception Failure { get; } = new InvalidOperationException("Something broke.");

        public LoopHarness Host { get; }

        public LoopHarness? Older { get; }

        /// <summary>The harness of the loop that made the end of the app.</summary>
        public LoopHarness Ending => Older ?? Host;

        /// <summary>
        /// Pumps the run loop, once, as code that Oahu called might: the posted end of the app runs, and comes out
        /// here. If it is the loop in use that ends, the loop faults first, from another thread.
        /// </summary>
        public void Pump()
        {
            if (_pumped)
                return;

            _pumped = true;
            if (Older is null)
                OtherThread.Run(() => Host.Loop.RaiseFault(Failure));
            Ending.Dispatcher.RunPosted();
        }

        public int PumpAndReturn(int value)
        {
            Pump();
            return value;
        }

        /// <summary>The end of the app is on its own loop's dispatcher, once, and comes out of it when it runs.</summary>
        public void AssertPostedAgain()
        {
            Assert.True(_pumped, "Nothing pumped the run loop.");
            Assert.Equal(1, Ending.Dispatcher.PostedCount);
            var end = Assert.Throws<OahuFaultException>(Ending.Dispatcher.RunNext);
            Assert.Same(Failure, end.InnerException);
        }

        /// <summary>The fault was reported once, to its own loop's sink, and no loop took it for anything else.</summary>
        public void AssertReportedOnceAndNothingElse()
        {
            Assert.True(_pumped, "Nothing pumped the run loop.");
            Assert.Same(Failure, Assert.Single(Ending.Sink.Faults));
            Assert.Empty(Host.LastResorts);
            Assert.Empty(Host.FailFasts);
            if (Older is null)
                return;

            Assert.Empty(Host.Sink.Faults);
            Assert.Empty(Older.LastResorts);
            Assert.Empty(Older.FailFasts);
        }

        public void Dispose()
        {
            Host.Dispose();
            Older?.Dispose();
        }
    }

    // An input that is not Oahu's own, which lets a subscription be disposed while it delivers.
    private sealed class CustomState(int value) : IOahuState<int>
    {
        private readonly List<IObserver<int>> _observers = [];

        /// <summary>Runs inside <see cref="Subscribe"/>, before the observer is added.</summary>
        public Action? Subscribing { get; set; }

        /// <summary>Runs inside a subscription's dispose, after the observer is removed.</summary>
        public Action? Disposing { get; set; }

        public int Current => value;

        public int Observers => _observers.Count;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            Subscribing?.Invoke();
            _observers.Add(observer);
            observer.OnNext(value);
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

    // An exporter of the streams it is given, numbered in order.
    private sealed class Streams(Action<int>? writing, params IObservable<int>[] streams) : OahuExporter
    {
        public Streams(params IObservable<int>[] streams)
            : this(null, streams)
        {
        }

        protected override IDisposable OpenStream(int number)
        {
            if (number < 0 || number >= streams.Length)
                throw UnknownStream(number);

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
    }

    private sealed class HookSink : IOahuFaultSink
    {
        public Action? OnReport { get; set; }

        public void ReportFault(Exception exception) => OnReport?.Invoke();
    }
}
