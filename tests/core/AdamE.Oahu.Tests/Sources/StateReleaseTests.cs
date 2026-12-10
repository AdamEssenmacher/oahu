using System.Runtime.CompilerServices;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

/// <summary>
/// <see cref="StateWatch.Release"/> when an exception leaves it. An input's own code that throws does not do that: a
/// derived state catches it and raises a fault. What is left is what nobody expects, such as running out of memory
/// while the list of releases grows, and these tests stand in for it with a state that throws.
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

        var thrown = Record.Exception(subscription.Dispose);

        Assert.Equal("Nothing expects this.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Equal(["thrower releases input 0", "thrower is told its release was left"], log);
        Assert.True(host.Loop.IsFaulted);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            "A derived state stopped watching its inputs, and an exception left that before it was done, such as one " +
            "for running out of memory. The state no longer follows the inputs it had stopped watching, and its value " +
            "can be out of date from now on.",
            fault.Message);

        var observer = new RecordingObserver<int>();
        using var again = derived.Subscribe(observer);
        Assert.Equal([3], observer.Values);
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

    private sealed class Releasing(string name, List<string> log, int inputs) : IOahuReleasing
    {
        public IDisposable?[] Inputs { get; } = new IDisposable?[inputs];

        // The state its first input hands back, to be released next.
        public Releasing? Next { get; init; }

        public bool Throws { get; init; }

        public Action? Releasing0 { get; set; }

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
        }

        public void Released() => log.Add($"{name} is released");

        public void Abandoned() => log.Add($"{name} is told its release was left");
    }
}
