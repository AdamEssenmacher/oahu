using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>How an <see cref="OahuComponent"/> registers its sources, and what its disposal does.</summary>
[Collection(ConsoleOutput.Collection)]
public sealed class ComponentLifetimeTests
{
    [Fact]
    public void Observe_creates_the_loop()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        Assert.Null(harness.Initializer.Loop);

        harness.Show(Observing(state));

        Assert.NotNull(harness.Initializer.Loop);
    }

    // On desktop .NET the app's own initializer throws, which shows that Observe calls it.
    [Fact]
    public void Observe_uses_the_initializer_of_OahuScreens_by_default()
    {
        var component = new ScriptedComponent();

        Assert.Throws<PlatformNotSupportedException>(() => component.ObserveState(new StateSource<int>(0)));
    }

    [Fact]
    public void A_source_is_observed_once()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<string>("");
        var thrown = new List<Exception?>();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state);
                thrown.Add(Record.Exception(() => component.ObserveState(state)));
                thrown.Add(Record.Exception(() => component.ObserveState<object>(state)));
                thrown.Add(Record.Exception(() => component.ObserveState<int>(null!)));
            },
        });

        Assert.Contains("OnInitialized", Assert.IsType<InvalidOperationException>(thrown[0]).Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(thrown[1]);
        Assert.IsType<ArgumentNullException>(thrown[2]);
    }

    [Fact]
    public void A_removed_component_is_unsubscribed_before_its_hook_and_renders_no_more()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        var first = new StubState { OnUnsubscribe = () => steps.Add("first") };
        var second = new StubState { OnUnsubscribe = () => steps.Add("second") };
        var state = new StateSource<int>(0);
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(first);
                component.ObserveState(second);
                component.ObserveState(state);
            },
            OnClosed = () => steps.Add("closed"),
        };
        harness.Show(script);

        harness.Remove(script);
        Assert.Equal(["first", "second", "closed"], steps);

        state.Set(1);
        first.Observer!.OnNext(1);
        first.Observer.OnError(new ArithmeticException());
        harness.Pump.RunAll();

        Assert.Single(script.Renders);
        Assert.Empty(harness.Unhandled);
    }

    // The user leaves the page while its view model loads. The component that rendered it, and an error boundary around
    // that, stay.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_component_removed_while_it_loads_observes_nothing_afterwards(bool inErrorBoundary)
    {
        using var harness = new ComponentHarness();
        var loaded = new TaskCompletionSource();
        var state = new StubState();
        var stream = new CountingStream();
        var source = new StateSource<int>(0);
        var heard = 0;
        var observed = false;
        var shows = false;
        var child = new Script
        {
            OnInitializedAsync = async component =>
            {
                await loaded.Task;
                component.ObserveState(state);
                component.ObserveState(state, _ => heard++);
                component.ObserveState(state, _ => Task.FromResult(heard++));
                component.ObserveEvents(stream, _ => heard++);
                component.ObserveEvents(stream, _ => Task.FromResult(heard++));
                component.ObserveList(stream);
                component.ObserveState(source, _ => heard++);
                observed = true;
            },
        };
        harness.Show(inErrorBoundary, new Script { Child = () => shows ? child : null });
        shows = true;
        harness.RenderParent();
        shows = false;
        harness.RenderParent();
        Assert.True(child.Component!.Token.IsCancellationRequested);

        loaded.SetResult();

        Assert.True(observed);
        Assert.Null(state.Observer);
        Assert.Equal(0, stream.Subscribed);
        Assert.Null(harness.Initializer.Loop);

        harness.Initializer.Start(null);
        source.Set(1);
        harness.Pump.RunAll();
        Assert.Equal(0, heard);
        Assert.Empty(harness.Unhandled);
        Assert.Empty(harness.Caught);
    }

    [Fact]
    public void A_closed_component_still_refuses_a_null_source_or_callback()
    {
        using var harness = new ComponentHarness();
        var script = new Script();
        harness.Show(script);
        harness.Remove(script);
        var component = script.Component!;
        var stream = new CountingStream();

        Action[] calls =
        [
            () => component.ObserveState<int>(null!),
            () => component.ObserveState(null!, (int _) => { }),
            () => component.ObserveState(new StubState(), (Action<int>)null!),
            () => component.ObserveState(null!, (int _) => Task.CompletedTask),
            () => component.ObserveState(new StubState(), (Func<int, Task>)null!),
            () => component.ObserveEvents(null!, (int _) => { }),
            () => component.ObserveEvents(stream, (Action<int>)null!),
            () => component.ObserveEvents(null!, (int _) => Task.CompletedTask),
            () => component.ObserveEvents(stream, (Func<int, Task>)null!),
            () => component.ObserveList<Row>(null!),
        ];

        Assert.All(calls, static call => Assert.Throws<ArgumentNullException>(call));
    }

    // Case 7. ShouldRender is the first thing a render asks.
    [Fact]
    public void A_render_pending_at_disposal_does_nothing_and_an_error_goes_to_standard_error()
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        var asked = 0;
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(stub),
            ShouldRender = () => ++asked > 0,
        };
        harness.Show(script);
        stub.Observer!.OnNext(1);
        stub.Observer.OnError(new ArithmeticException());
        asked = 0;
        using var console = new ConsoleOutput();

        // Directly, so that Blazor still has the component and would render it.
        Assert.True(script.Component!.DisposeAsync().IsCompletedSuccessfully);
        harness.Pump.RunAll();

        Assert.Equal(0, asked);
        Assert.Single(script.Renders);
        Assert.Empty(harness.Unhandled);
        Assert.Equal(
            "Blazor was not given an exception of an Oahu component that had closed: System.ArithmeticException" +
            Environment.NewLine,
            console.Error);
    }

    // Case 2.
    [Fact]
    public void Disposal_during_Subscribe_disposes_the_late_handle_and_then_runs_the_hook()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        ScriptedComponent? component = null;
        Task? disposal = null;
        var early = new StubState { OnUnsubscribe = () => steps.Add("early") };
        var late = new StubState
        {
            OnSubscribe = _ =>
            {
                disposal = component!.DisposeAsync();
                Assert.False(disposal.IsCompleted);
                steps.Add("subscribe returns");
            },
            OnUnsubscribe = () =>
            {
                steps.Add("late");
                throw new ArithmeticException();
            },
        };
        harness.Show(new Script
        {
            OnInitialized = created =>
            {
                component = created;
                created.ObserveState(early);
                created.ObserveState(late);
                steps.Add("observe returns");
            },
            OnClosed = () => steps.Add("closed"),
        });

        Assert.Equal(["early", "subscribe returns", "late", "closed", "observe returns"], steps);
        // What the late handle threw is the disposal's outcome, not the caller's of Observe.
        Assert.IsType<ArithmeticException>(disposal!.Exception!.InnerException);
    }

    // Cases 2 and 3 together: no handle comes, and the hook still runs.
    [Fact]
    public void Disposal_during_a_Subscribe_that_throws_runs_the_hook()
    {
        using var harness = new ComponentHarness();
        var closed = 0;
        Task? disposal = null;
        ScriptedComponent? component = null;
        var stub = new StubState
        {
            OnSubscribe = _ =>
            {
                disposal = component!.DisposeAsync();
                throw new ArithmeticException();
            },
        };
        harness.Show(new Script
        {
            OnInitialized = created =>
            {
                component = created;
                Assert.Throws<ArithmeticException>(() => created.ObserveState(stub));
            },
            OnClosed = () => closed++,
        });

        Assert.Equal(1, closed);
        Assert.True(disposal!.IsCompletedSuccessfully);
        Assert.Empty(harness.Unhandled);
    }

    [Fact]
    public void A_component_whose_OnInitialized_threw_is_unsubscribed_and_closed()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        var thrown = new ArithmeticException();
        var stub = new StubState { OnUnsubscribe = () => steps.Add("unsubscribed") };

        harness.Show(inErrorBoundary: true, new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(stub);
                throw thrown;
            },
            OnClosed = () => steps.Add("closed"),
        });

        Assert.Same(thrown, Assert.Single(harness.Caught));
        Assert.Equal(["unsubscribed", "closed"], steps);
        Assert.Empty(harness.Unhandled);
    }

    // Case 3.
    [Fact]
    public void A_Subscribe_that_throws_leaves_nothing_registered()
    {
        using var harness = new ComponentHarness();
        var fails = true;
        var stub = new StubState
        {
            OnSubscribe = observer =>
            {
                if (!fails)
                    return;
                observer.OnError(new NotSupportedException());
                throw new ArithmeticException();
            },
        };
        IObserver<int>? kept = null;
        var script = new Script
        {
            OnInitialized = component =>
            {
                Assert.Throws<ArithmeticException>(() => component.ObserveState(stub));
                kept = stub.Observer;
                fails = false;
                component.ObserveState(stub);
            },
        };
        harness.Show(script);

        kept!.OnNext(1);
        kept.OnError(new NotSupportedException());
        harness.Pump.RunAll();
        Assert.Single(script.Renders);
        Assert.Empty(harness.Unhandled);

        stub.Observer!.OnNext(1);
        harness.Pump.RunAll();
        Assert.Equal(2, script.Renders.Count);
        harness.Remove(script);
        Assert.Equal(1, stub.Unsubscribed);
    }

    // Case 4.
    [Fact]
    public void A_source_can_be_observed_from_inside_a_Subscribe_call()
    {
        using var harness = new ComponentHarness();
        ScriptedComponent? component = null;
        var inner = new StubState();
        StubState? outer = null;
        Exception? again = null;
        outer = new StubState
        {
            OnSubscribe = _ =>
            {
                again = Record.Exception(() => component!.ObserveState(outer!));
                component!.ObserveState(inner);
            },
        };
        var script = new Script
        {
            OnInitialized = created =>
            {
                component = created;
                created.ObserveState(outer);
            },
        };
        harness.Show(script);

        Assert.IsType<InvalidOperationException>(again);
        foreach (var stub in new[] { inner, outer })
        {
            stub.Observer!.OnNext(1);
            harness.Pump.RunAll();
        }

        Assert.Equal(3, script.Renders.Count);
        harness.Remove(script);
        Assert.Equal((1, 1), (inner.Unsubscribed, outer.Unsubscribed));
    }

    // Cases 2 and 4 together: the hook waits for the outermost Subscribe.
    [Fact]
    public void Disposal_during_a_nested_Subscribe_waits_for_both_handles()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        ScriptedComponent? component = null;
        var inner = new StubState
        {
            OnSubscribe = observer => _ = component!.DisposeAsync(),
            OnUnsubscribe = () => steps.Add("inner"),
        };
        var outer = new StubState
        {
            OnSubscribe = _ => component!.ObserveState(inner),
            OnUnsubscribe = () => steps.Add("outer"),
        };
        harness.Show(new Script
        {
            OnInitialized = created =>
            {
                component = created;
                created.ObserveState(outer);
            },
            OnClosed = () => steps.Add("closed"),
        });

        Assert.Equal(["inner", "outer", "closed"], steps);
    }

    // Case 5.
    [Fact]
    public void What_unsubscribing_and_the_hook_throw_leaves_the_disposal_together()
    {
        using var harness = new ComponentHarness();
        Exception[] thrown = [new ArithmeticException(), new NotSupportedException(), new TimeoutException()];
        var first = new StubState { OnUnsubscribe = () => throw thrown[0] };
        var second = new StubState { OnUnsubscribe = () => throw thrown[1] };
        var third = new StubState();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(first);
                component.ObserveState(second);
                component.ObserveState(third);
            },
            OnClosed = () => throw thrown[2],
        };
        harness.Show(script);

        harness.Remove(script);

        Assert.Equal(1, third.Unsubscribed);
        var together = Assert.IsType<AggregateException>(Assert.Single(harness.Unhandled));
        Assert.Equal(thrown, together.InnerExceptions);
    }

    // Case 5.
    [Fact]
    public async Task One_exception_leaves_the_disposal_as_itself()
    {
        using var harness = new ComponentHarness();
        var thrown = new ArithmeticException();
        var closed = 0;
        var stub = new StubState { OnUnsubscribe = () => throw thrown };
        var script = new Script { OnInitialized = component => component.ObserveState(stub), OnClosed = () => closed++ };
        harness.Show(script);

        var left = await Assert.ThrowsAsync<ArithmeticException>(
            () => script.Component!.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        Assert.Same(thrown, left);
        Assert.Equal(1, closed);
    }

    // Case 6.
    [Fact]
    public async Task Repeated_disposal_runs_everything_once_and_waits_for_the_first()
    {
        using var harness = new ComponentHarness();
        var hook = new TaskCompletionSource();
        var closed = 0;
        var stub = new StubState();
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(stub),
            OnClosedAsync = () =>
            {
                closed++;
                return new ValueTask(hook.Task);
            },
        };
        harness.Show(script);

        var first = script.Component!.DisposeAsync();
        var second = script.Component.DisposeAsync();

        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        hook.SetResult();
        await first;
        await second;
        await script.Component.DisposeAsync();
        Assert.Equal((1, 1), (stub.Unsubscribed, closed));
    }

    [Fact]
    public void A_subclass_that_implements_IDisposable_cannot_be_created()
    {
        var thrown = Assert.Throws<InvalidOperationException>(static () => new Disposable());

        Assert.Contains("OnClosed", thrown.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(Disposable), thrown.Message, StringComparison.Ordinal);
    }

    private static Script Observing(IOahuState<int> state) => new()
    {
        OnInitialized = component => component.ObserveState(state),
    };

    private sealed record Row(string Key) : IOahuKeyed;

    // Events and a keyed list that count their subscriptions.
    private sealed class CountingStream : IOahuEvents<int>, IOahuKeyedList<Row>
    {
        internal int Subscribed { get; private set; }

        public IReadOnlyList<Row> Items => [];

        public IDisposable Subscribe(IObserver<int> observer) => Count();

        public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Row>>> observer) => Count();

        private StringReader Count()
        {
            Subscribed++;
            return new StringReader("");
        }
    }

    private sealed class Disposable : OahuComponent, IDisposable
    {
        public void Dispose()
        {
        }
    }
}
