using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>When an <see cref="OahuComponent"/> renders, with real sources on a real loop and a real renderer.</summary>
public sealed class ComponentRenderTests
{
    [Fact]
    public void Sources_that_change_together_give_one_render_with_the_settled_values()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var editable = new EditableSource<string>("a", static (_, proposed) => proposed.Trim());
        var list = new KeyedListSource<Row>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state);
                component.ObserveState(editable);
                component.ObserveList(list);
            },
            Text = () => $"{state.Current} {editable.Current} {string.Join("", list.Items.Select(static row => row.Key))}",
        };
        harness.Show(script);

        state.Set(1);
        editable.Edit(" b ");
        list.Apply([new ListOp<Row>.Insert(0, new Row("x"))]);
        state.Set(2);

        Assert.Equal(["0 a "], script.Renders);
        harness.Pump.RunAll();
        Assert.Equal(["0 a ", "2 b x"], script.Renders);

        list.Apply([new ListOp<Row>.Insert(1, new Row("y"))]);
        harness.Pump.RunAll();
        editable.Set("c");
        harness.Pump.RunAll();
        Assert.Equal(["0 a ", "2 b x", "2 b xy", "2 c xy"], script.Renders);
        AssertNothingWrong(harness);
    }

    // Case 1.
    [Fact]
    public void The_replay_requests_no_render()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(5);
        var script = Observing(state);

        harness.Show(script);
        harness.Pump.RunAll();

        Assert.Equal(["5"], script.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_change_that_is_undone_before_the_delivery_gives_no_render()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = Observing(state);
        harness.Show(script);

        state.Set(1);
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Equal(["0"], script.Renders);
    }

    [Fact]
    public void Each_component_that_observes_a_source_renders_once_and_the_others_do_not()
    {
        using var harness = new ComponentHarness();
        var shared = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        Script[] scripts = [Observing(shared), Observing(shared), Observing(other)];
        harness.Show(scripts);

        shared.Set(1);
        harness.Pump.RunAll();

        Assert.Equal(["0", "1"], scripts[0].Renders);
        Assert.Equal(["0", "1"], scripts[1].Renders);
        Assert.Equal(["0"], scripts[2].Renders);
    }

    [Fact]
    public void A_render_waits_for_the_posted_work_of_its_drain()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var unobserved = 0;
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => $"{state.Current} {unobserved}",
        };
        harness.Show(script);

        state.Set(1);
        harness.Initializer.Host!.TryPost(() => unobserved = 7);
        harness.Pump.RunOne();

        Assert.Equal(["0 0", "1 7"], script.Renders);
    }

    [Fact]
    public void A_notification_outside_a_drain_renders_in_a_later_one()
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        var script = Observing(stub);
        harness.Show(script);

        stub.Observer!.OnNext(1);
        stub.Observer.OnNext(2);

        Assert.Single(script.Renders);
        harness.Pump.RunOne();
        Assert.Equal(2, script.Renders.Count);
    }

    [Fact]
    public void A_change_made_while_rendering_is_delivered_and_rendered_later()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () =>
            {
                var shown = state.Current;
                if (shown == 1)
                    state.Set(2);
                return shown.ToString();
            },
        };
        harness.Show(script);

        state.Set(1);
        harness.Pump.RunOne();
        Assert.Equal(["0", "1"], script.Renders);
        harness.Pump.RunAll();
        Assert.Equal(["0", "1", "2"], script.Renders);
    }

    // Case 8.
    [Fact]
    public void A_render_that_throws_goes_to_Blazor_and_strands_nothing()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var thrown = new ArithmeticException();
        var fails = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => state.Current == 1 ? throw thrown : state.Current.ToString(),
        };
        var after = Observing(state);
        harness.Show(fails, after);
        var posted = false;

        state.Set(1);
        harness.Pump.RunOne();
        harness.Initializer.Host!.TryPost(() => posted = true);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Unhandled));
        Assert.Equal(["0", "1"], after.Renders);
        Assert.True(posted);
        // It still observes, and renders again once it can.
        state.Set(2);
        harness.Pump.RunAll();
        Assert.Equal(["0", "2"], fails.Renders);
        Assert.Equal(["0", "1", "2"], after.Renders);
        Assert.Empty(harness.Pump.Faults);
    }

    // Blazor catches what BuildRenderTree throws itself. What ShouldRender throws leaves StateHasChanged. Case 8.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_ShouldRender_throws_goes_to_the_error_boundary_or_to_Blazor(bool inErrorBoundary)
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var thrown = new ArithmeticException();
        var closed = 0;
        var fails = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            ShouldRender = () => state.Current == 1 ? throw thrown : true,
            OnClosed = () => closed++,
        };
        var after = Observing(state);
        harness.Show(inErrorBoundary, fails, after);

        state.Set(1);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(inErrorBoundary ? harness.Caught : harness.Unhandled));
        Assert.Empty(inErrorBoundary ? harness.Unhandled : harness.Caught);
        // The boundary shows its error in place of the component, so Blazor disposes it.
        Assert.Equal(inErrorBoundary ? 1 : 0, closed);
        Assert.Equal(["0", "1"], after.Renders);
        Assert.Empty(harness.Pump.Faults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_render_the_pool_does_not_take_goes_to_Blazor_and_the_next_one_is_asked_for_again(bool throws)
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        var script = Observing(stub);
        harness.Show(script);
        var refusal = new InvalidOperationException("The pool threw.");

        harness.Pump.Refusal = () => throws ? throw refusal : false;
        stub.Observer!.OnNext(1);

        var unhandled = Assert.IsType<InvalidOperationException>(Assert.Single(harness.Unhandled));
        Assert.Equal(throws, ReferenceEquals(refusal, unhandled));
        harness.Pump.Refusal = null;
        stub.Observer.OnNext(2);
        harness.Pump.RunAll();
        Assert.Equal(2, script.Renders.Count);
    }

    // Case 1, and OnError as an ordinary delivery.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_source_that_fails_is_the_component_error_after_Subscribe_returned(bool duringSubscribe)
    {
        using var harness = new ComponentHarness();
        var error = new ArithmeticException();
        var stub = new StubState
        {
            OnSubscribe = observer =>
            {
                if (duringSubscribe)
                    observer.OnError(error);
                Assert.Empty(harness.Caught);
            },
        };
        harness.Show(inErrorBoundary: true, Observing(stub));
        if (!duringSubscribe)
            stub.Observer!.OnError(error);

        Assert.Empty(harness.Caught);
        harness.Pump.RunAll();

        Assert.Same(error, Assert.Single(harness.Caught));
        Assert.Empty(harness.Unhandled);
        Assert.Equal(1, stub.Unsubscribed);
    }

    [Fact]
    public void A_source_that_completes_changes_nothing()
    {
        using var harness = new ComponentHarness();
        var stub = new StubState { OnSubscribe = static observer => observer.OnCompleted() };
        var script = Observing(stub);
        harness.Show(script);

        stub.Observer!.OnCompleted();
        harness.Pump.RunAll();

        Assert.Single(script.Renders);
        AssertNothingWrong(harness);
    }

    private static Script Observing(IOahuState<int> state) => new()
    {
        OnInitialized = component => component.ObserveState(state),
        Text = () => state.Current.ToString(),
    };

    private static void AssertNothingWrong(ComponentHarness harness)
    {
        Assert.Empty(harness.Unhandled);
        Assert.Empty(harness.Pump.Faults);
    }

    private sealed record Row(string Key) : IOahuKeyed;
}
