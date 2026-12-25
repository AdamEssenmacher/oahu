using AdamE.Oahu.Testing;
using Xunit;

namespace AdamE.Oahu.AdapterSeam.Tests.Rx;

public sealed class ObservableStateTests
{
    [Fact]
    public void A_derived_state_over_it_keeps_its_value_until_the_subject_sends()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var unrelated = new StateSource<int>(0);
        var calls = 0;
        var doubled = OahuState.Derive(new ObservableState<int>(subject), value =>
        {
            calls++;
            return value * 2;
        });
        var observer = new Recording<int>();
        using var subscription = doubled.Subscribe(observer);
        calls = 0;

        test.Run(() => unrelated.Set(1));
        Assert.Equal(2, doubled.Current);
        Assert.Equal(2, doubled.Current);
        Assert.Equal(0, calls);

        test.Run(() => subject.OnNext(4));
        Assert.Equal(8, doubled.Current);
        Assert.Equal([2, 8], observer.Values);
        Assert.Equal(1, calls);
        test.Finish();
    }

    [Fact]
    public void A_derived_state_over_it_is_delivered_in_the_round_a_derived_state_over_a_source_is()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var source = new StateSource<int>(1);
        var events = new EventSource<string>();
        var log = new List<string>();
        using var a = OahuState.Derive(new ObservableState<int>(subject), value => value * 2)
            .Subscribe(new Recording<int>("rx", log));
        using var b = OahuState.Derive(source, value => value * 2).Subscribe(new Recording<int>("source", log));
        using var c = events.Subscribe(new Recording<string>("event", log));
        log.Clear();

        test.Run(() =>
        {
            subject.OnNext(2);
            events.Publish("first");
            source.Set(2);
            events.Publish("second");
        });

        // Each derived state is delivered where its input changed, ahead of what was published after the change.
        Assert.Equal(["rx:4", "event:first", "event:second", "source:4"], log);
        log.Clear();

        test.Run(() =>
        {
            source.Set(3);
            events.Publish("third");
            subject.OnNext(3);
        });

        Assert.Equal(["source:6", "event:third", "rx:6"], log);
        test.Finish();
    }

    [Fact]
    public void It_subscribes_to_the_subject_only_while_it_is_observed()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<string>("a");
        var state = new ObservableState<string>(subject);
        var upper = OahuState.Derive(state, value => value.ToUpperInvariant());

        Assert.Equal("A", upper.Current);
        Assert.Equal(0, subject.ObserverCount);

        var first = upper.Subscribe(new Recording<string>());
        var second = state.Subscribe(new Recording<string>());
        Assert.Equal(1, subject.ObserverCount);
        first.Dispose();
        Assert.Equal(1, subject.ObserverCount);
        second.Dispose();
        Assert.Equal(0, subject.ObserverCount);

        // Sent while nothing observed it: a read and a new observer see it all the same.
        subject.OnNext("b");
        Assert.Equal("B", upper.Current);
        var late = new Recording<string>();
        using var third = upper.Subscribe(late);
        Assert.Equal(["B"], late.Values);
        test.Finish();
    }

    [Fact]
    public void A_value_sent_on_another_thread_is_a_fault()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var observer = new Recording<int>();
        using var subscription = OahuState.Derive(new ObservableState<int>(subject), value => value + 1).Subscribe(observer);

        var thrown = OtherThread.Catch(() => subject.OnNext(2));

        Assert.IsType<OahuFaultException>(thrown);
        Assert.Throws<OahuFaultException>(test.Finish);
        Assert.Equal([2], observer.Values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_error_of_the_subject_is_a_fault_on_any_thread(bool onAnotherThread)
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var observer = new Recording<int>();
        using var subscription = new ObservableState<int>(subject).Subscribe(observer);
        var error = new FormatException("The subject failed.");

        if (onAnotherThread)
            Assert.Null(OtherThread.Catch(() => subject.OnError(error)));
        else
            subject.OnError(error);

        // The fault is the error itself, on another thread too, and not that the thread was the wrong one.
        Assert.Same(error, Assert.Throws<OahuFaultException>(test.Finish).InnerException);
        Assert.Equal([1], observer.Values);
    }

    [Fact]
    public void An_error_sent_while_no_one_observes_is_a_fault_at_the_next_subscribe()
    {
        using var test = new OahuTestLoop();
        var subject = new BehaviorSubject<int>(1);
        var state = new ObservableState<int>(subject);
        state.Subscribe(new Recording<int>()).Dispose();
        Assert.Equal(0, subject.ObserverCount);
        var error = new FormatException("The subject failed.");

        subject.OnError(error);
        subject.OnNext(2);
        using var subscription = state.Subscribe(new Recording<int>());

        // The subject keeps its error, so the state that listens again is told, and of the error itself.
        Assert.Equal(0, subject.ObserverCount);
        Assert.Equal(1, subject.Value);
        Assert.Same(error, Assert.Throws<OahuFaultException>(test.Finish).InnerException);
    }
}
