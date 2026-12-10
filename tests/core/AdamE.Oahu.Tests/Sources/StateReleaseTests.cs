using System.Runtime.CompilerServices;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>
/// <see cref="StateWatch.Release"/> when an exception leaves it. An input's own code that throws does not do that: a
/// derived state catches it and raises a fault. What is left is what nobody expects, such as running out of memory
/// while the list of releases grows, and these tests interrupt either the insertion or the release of an input.
/// </summary>
public sealed class StateReleaseTests
{
    [Fact]
    public void A_release_that_an_exception_leaves_keeps_none_of_its_states_for_the_thread()
    {
        var left = ReleaseAndThrow();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.All(left, reference => Assert.False(reference.IsAlive));
    }

    [Fact]
    public void A_release_inside_another_that_an_exception_leaves_takes_off_its_own_states_and_the_outer_one_finishes()
    {
        var log = new List<string>();
        var inner = new Releasing("inner", log, inputs: 2) { Throws = true };
        var outer = new Releasing("outer", log, inputs: 2);
        outer.Releasing0 = () =>
        {
            // As an input's own Dispose that releases a state of Oahu's, and a derived state that catches what it threw.
            try
            {
                StateWatch.Release(inner, inner.Inputs);
            }
            catch (InvalidOperationException)
            {
                log.Add("outer caught it");
            }
        };

        StateWatch.Release(outer, outer.Inputs);

        // The inner state's second input is not released by the outer release. The inner state is told that its
        // release was left, not that it is over.
        Assert.Equal(
            [
                "outer releases input 0",
                "inner releases input 0",
                "inner is told its release was left",
                "outer caught it",
                "outer releases input 1",
                "outer is released",
            ],
            log);
    }

    [Fact]
    public void A_child_handed_back_before_an_exception_is_abandoned_before_its_parent()
    {
        var log = new List<string>();
        var child = new Releasing("child", log, inputs: 1);
        var parent = new Releasing("parent", log, inputs: 1)
        {
            Next = child,
            AfterHandoff = () => throw new InvalidOperationException("Interrupted handoff."),
        };

        var failure = Assert.Throws<InvalidOperationException>(() => StateWatch.Release(parent, parent.Inputs));

        Assert.Equal("Interrupted handoff.", failure.Message);
        Assert.Equal(
            ["parent releases input 0", "child is told its release was left", "parent is told its release was left"],
            log);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_failed_list_insertion_abandons_the_state_that_was_to_be_inserted(int failAt)
    {
        using var host = new LoopHarness();
        var inner = OahuState.Derive(new StateSource<int>(1), static value => value + 1);
        var outer = OahuState.Derive(inner, static value => value + 1);
        var watch = Assert.IsAssignableFrom<IOahuWatching>(outer.Subscribe(new RecordingObserver<int>()));
        watch.Release(out var root, out var inputs);
        Assert.Same(outer, root);
        Assert.NotNull(inputs);

        var failure = new OutOfMemoryException("Could not grow the release list.");
        var thrown = Record.Exception(() => StateWatch.Release(root!, inputs, (releasing, entry) =>
        {
            if (releasing.Count == failAt)
                throw failure;

            releasing.Add(entry);
        }));

        Assert.Same(failure, thrown);
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(failAt + 1, host.Sink.Faults.Count);
        Assert.All(host.Sink.Faults, fault =>
            Assert.StartsWith("An exception interrupted a derived state", Assert.IsType<OahuFaultException>(fault).Message));
        var observer = new RecordingObserver<int>();
        using var againInner = inner.Subscribe(observer);
        using var againOuter = outer.Subscribe(observer);
        Assert.Equal([2, 3], observer.Values);
    }

    // The faults above do not say which state raised them. This pins which states are told, and in what order: the
    // state that was not inserted first, then those the list holds, innermost first.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_failed_list_insertion_abandons_the_uninserted_state_before_the_states_the_list_holds(int failAt)
    {
        var log = new List<string>();
        var child = new Releasing("child", log, inputs: 1);
        var parent = new Releasing("parent", log, inputs: 1) { Next = child };

        var failure = new OutOfMemoryException("Could not grow the release list.");
        var thrown = Record.Exception(() => StateWatch.Release(parent, parent.Inputs, (releasing, entry) =>
        {
            if (releasing.Count == failAt)
                throw failure;

            releasing.Add(entry);
        }));

        Assert.Same(failure, thrown);
        Assert.Equal(
            failAt == 0
                ? ["parent is told its release was left"]
                : ["parent releases input 0", "child is told its release was left", "parent is told its release was left"],
            log);
    }

    // A release inside another starts with the outer one's entry on the list. A failed insertion takes off only what
    // the inner call added, and the outer release goes on with its next input.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_failed_list_insertion_inside_another_release_leaves_the_outer_release_to_finish(int failAt)
    {
        var log = new List<string>();
        var child = new Releasing("child", log, inputs: 1);
        var parent = new Releasing("parent", log, inputs: 1) { Next = child };
        var outer = new Releasing("outer", log, inputs: 2);
        var failure = new OutOfMemoryException("Could not grow the release list.");
        outer.Releasing0 = () =>
        {
            // As an input's own Dispose that releases a state of Oahu's, and a derived state that catches what it threw.
            try
            {
                StateWatch.Release(parent, parent.Inputs, (releasing, entry) =>
                {
                    // The outer release's entry is first on the list.
                    if (releasing.Count == 1 + failAt)
                        throw failure;

                    releasing.Add(entry);
                });
            }
            catch (OutOfMemoryException caught) when (ReferenceEquals(caught, failure))
            {
                log.Add("outer caught it");
            }
        };

        StateWatch.Release(outer, outer.Inputs);

        List<string> inner = failAt == 0
            ? ["parent is told its release was left"]
            : ["parent releases input 0", "child is told its release was left", "parent is told its release was left"];
        Assert.Equal(
            ["outer releases input 0", .. inner, "outer caught it", "outer releases input 1", "outer is released"],
            log);
    }

    // A derived state that the exception leaves halfway through its release no longer follows the inputs it had
    // released, and nothing else would say so: its loop faults. The state is no longer busy, so it can be subscribed to
    // again.
    [Fact]
    public void A_derived_state_whose_release_an_exception_leaves_faults_its_loop_and_is_no_longer_busy()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var thrower = new Releasing("thrower", log, inputs: 1) { Throws = true };
        var other = new StateSource<int>(2);
        var derived = OahuState.Derive(new HandsBack(thrower), other, static (first, second) => first + second);
        var subscription = derived.Subscribe(new RecordingObserver<int>());
        var observer = new RecordingObserver<int>();
        IDisposable? again = null;
        host.Sink.Handling = () => again = derived.Subscribe(observer);

        var thrown = Record.Exception(() => DisposeSubscription(subscription));

        Assert.Equal("Nothing expects this.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Equal(["thrower releases input 0", "thrower is told its release was left"], log);
        Assert.True(host.Loop.IsFaulted);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains(nameof(DisposeSubscription), host.Sink.TraceWhenReported(fault));
        Assert.Equal(
            "An exception interrupted a derived state while it was releasing its input watches. Observers can miss " +
            "changes to inputs the state has already stopped watching.",
            fault.Message);

        Assert.Equal([3], observer.Values);
        Assert.NotNull(again);
        again.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DisposeSubscription(IDisposable subscription) => subscription.Dispose();

    // A subscribe whose second input refuses rolls back the watch of the first, and an exception leaves that release
    // halfway. The subscribe's caller is given that exception, not the refusal, and the loop faults with the trace of
    // that subscribe. The state is no longer busy: a later subscribe is refused for the input's thread, not as busy.
    [Fact]
    public void A_subscribe_whose_rollback_an_exception_leaves_throws_it_to_the_caller_and_faults_the_loop()
    {
        using var foreign = new ForeignLoop();
        using var host = new LoopHarness();
        var log = new List<string>();
        var thrower = new Releasing("thrower", log, inputs: 1) { Throws = true };
        var derived = OahuState.Derive(new HandsBack(thrower), foreign.Source, static (first, second) => first + second);
        var observer = new RecordingObserver<int>();

        var thrown = Record.Exception(() => SubscribeTo(derived, observer));

        Assert.Equal("Nothing expects this.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Equal(["thrower releases input 0", "thrower is told its release was left"], log);
        Assert.True(host.Loop.IsFaulted);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains(nameof(SubscribeTo), host.Sink.TraceWhenReported(fault));
        Assert.Equal(
            "An exception interrupted a derived state while it was releasing its input watches. Observers can miss " +
            "changes to inputs the state has already stopped watching.",
            fault.Message);
        Assert.Single(foreign.Harness.Sink.Faults);

        // The loop has faulted, so the subscribe only checks the threads of the built-in inputs, as a replay does.
        Assert.Equal(
            "Read a derived state on the thread that owns its bound inputs and subscriptions.",
            Assert.IsType<InvalidOperationException>(Record.Exception(() => derived.Subscribe(observer))).Message);
        Assert.Empty(observer.Values);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IDisposable SubscribeTo(IOahuState<int> state, IObserver<int> observer) => state.Subscribe(observer);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Both_abandoned_states_report_the_fault_and_accept_new_observers_even_if_a_report_throws(bool reportThrows)
    {
        var log = new List<string>();
        var failure = new InvalidOperationException("The release was interrupted.");
        var thrower = new Releasing("thrower", log, inputs: 1) { Releasing0 = () => throw failure };
        // Each state is bound to a different loop on this thread, so each report can be identified by its sink.
        using var first = new LoopHarness();
        var inner = OahuState.Derive(new HandsBack(thrower), static value => value + 1);
        var firstObserver = inner.Subscribe(new RecordingObserver<int>());
        first.Dispose();
        using var second = new LoopHarness();
        var outer = OahuState.Derive(inner, static value => value + 1);
        var subscription = outer.Subscribe(new RecordingObserver<int>());
        firstObserver.Dispose();

        first.Sink.Handling = () => log.Add("inner fault");
        second.Sink.Handling = () => log.Add("outer fault");
        first.Sink.Throws = reportThrows;
        first.Loop.FailFast = _ => throw new TimeoutException("The report could not finish.");

        var thrown = Record.Exception(subscription.Dispose);

        Assert.Same(failure, thrown);
        Assert.Equal(
            ["thrower releases input 0", "thrower is told its release was left", "inner fault", "outer fault"], log);
        Assert.IsType<OahuFaultException>(Assert.Single(first.Sink.Faults));
        Assert.IsType<OahuFaultException>(Assert.Single(second.Sink.Faults));
        var observer = new RecordingObserver<int>();
        using var againInner = inner.Subscribe(observer);
        using var againOuter = outer.Subscribe(observer);
        Assert.Equal([2, 3], observer.Values);
    }

    [Fact]
    public void An_input_disposing_an_abandoned_release_reports_its_exception_and_releases_the_remaining_inputs()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var failure = new InvalidOperationException("The nested release was interrupted.");
        var thrower = new Releasing("thrower", log, inputs: 1) { Releasing0 = () => throw failure };
        var inner = OahuState.Derive(new HandsBack(thrower), static value => value);
        var nested = inner.Subscribe(new RecordingObserver<int>());
        var outer = OahuState.Derive(
            new CallsOnDispose(nested.Dispose),
            new CallsOnDispose(() => log.Add("last input disposed")),
            static (a, b) => a + b);
        var subscription = outer.Subscribe(new RecordingObserver<int>());
        host.Sink.Handling = () => log.Add("fault");

        subscription.Dispose();

        Assert.Collection(host.Sink.Faults,
            fault => Assert.IsType<OahuFaultException>(fault),
            fault => Assert.Same(failure, fault));
        Assert.Equal(
            ["thrower releases input 0", "thrower is told its release was left", "fault", "fault", "last input disposed"],
            log);
    }

    // In a method of its own, so that nothing of it is on the test's stack when the collector runs. The first state
    // hands back the second, as a derived state's input that is a derived state does, and the second throws.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] ReleaseAndThrow()
    {
        var log = new List<string>();
        var second = new Releasing("second", log, inputs: 2) { Throws = true };
        var first = new Releasing("first", log, inputs: 2) { Next = second };

        Assert.Throws<InvalidOperationException>(() => StateWatch.Release(first, first.Inputs));

        // Each is told, innermost first, so that neither stays busy.
        Assert.Equal(
            [
                "first releases input 0",
                "second releases input 0",
                "second is told its release was left",
                "first is told its release was left",
            ],
            log);
        return
        [
            new WeakReference(first),
            new WeakReference(first.Inputs),
            new WeakReference(second),
            new WeakReference(second.Inputs),
        ];
    }

    // A state that is not Oahu's own, whose subscription hands its release a state to release next, as a watch of
    // Oahu's own hands back the state it leaves unused. That state throws, so the exception leaves the release with
    // the derived state over this one in it.
    private sealed class HandsBack(Releasing next) : IOahuState<int>
    {
        public int Current => 1;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            observer.OnNext(Current);
            return new Subscription(next);
        }

        private sealed class Subscription(Releasing next) : IOahuWatching
        {
            public void Dispose()
            {
            }

            public void Release(out IOahuReleasing? state, out IDisposable?[]? inputs)
            {
                state = next;
                inputs = next.Inputs;
            }
        }
    }

    private sealed class CallsOnDispose(Action dispose) : IOahuState<int>
    {
        public int Current => 1;

        public IDisposable Subscribe(IObserver<int> observer)
        {
            observer.OnNext(Current);
            return new Subscription(dispose);
        }

        private sealed class Subscription(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }

    private sealed class Releasing(string name, List<string> log, int inputs) : IOahuReleasing
    {
        public IDisposable?[] Inputs { get; } = new IDisposable?[inputs];

        // The state its first input hands back, to be released next.
        public Releasing? Next { get; init; }

        public bool Throws { get; init; }

        public Action? Releasing0 { get; set; }

        public Action? AfterHandoff { get; init; }

        public void ReleaseInput(
            IDisposable?[] inputs, int index, out IOahuReleasing? next, out IDisposable?[]? nextInputs)
        {
            log.Add($"{name} releases input {index}");
            next = null;
            nextInputs = null;
            if (Throws)
                throw new InvalidOperationException("Nothing expects this.");

            if (index != 0)
                return;

            Releasing0?.Invoke();
            next = Next;
            nextInputs = Next?.Inputs;
            AfterHandoff?.Invoke();
        }

        public void Released() => log.Add($"{name} is released");

        public void Abandoned() => log.Add($"{name} is told its release was left");
    }
}
