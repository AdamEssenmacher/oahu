using System.Runtime.CompilerServices;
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

    // The scripted component overrides OnAfterRender without calling the base, here as in every test.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_that_was_rendered_and_is_then_undone_is_rendered_again(bool byParent)
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = Observing(state);
        harness.Show(script);

        state.Set(1);
        if (byParent)
            harness.RenderParent();
        else
            script.Component!.Render();
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Equal(["0", "1", "0"], script.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_change_that_the_first_render_showed_and_is_then_undone_is_rendered_again()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state);
                state.Set(1);
            },
            Text = () => state.Current.ToString(),
        };
        harness.Show(script);

        state.Set(0);
        harness.Pump.RunAll();

        Assert.Equal(["1", "0"], script.Renders);
    }

    [Fact]
    public void A_change_that_the_render_after_a_delivery_showed_and_is_then_undone_is_rendered_again()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        var changed = false;
        var changes = new Script
        {
            OnInitialized = component => component.ObserveState(other),
            Text = () =>
            {
                if (other.Current == 1 && !changed)
                {
                    changed = true;
                    state.Set(1);
                }

                return "";
            },
        };
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state);
                component.ObserveState(other);
            },
            Text = () => state.Current.ToString(),
        };
        harness.Show(changes, script);

        other.Set(1);
        harness.Pump.RunOne();
        Assert.Equal(["0", "1"], script.Renders);
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Equal(["0", "1", "0"], script.Renders);
    }

    [Fact]
    public void A_render_while_a_drain_runs_its_posted_work_is_followed_by_one_at_its_end()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = Observing(state);
        harness.Show(script);

        // All in one delivery turn, so nothing is posted while it runs, and the state then has nothing to deliver.
        var events = new EventSource<int>();
        using var subscription = events.Subscribe(new Observer(() =>
        {
            state.Set(1);
            script.Component!.Render();
            state.Set(0);
        }));
        events.Publish(0);
        harness.Pump.RunOne();

        Assert.Equal(["0", "1", "0"], script.Renders);
        Assert.Equal(1, harness.Pump.Scheduled);
    }

    [Fact]
    public void A_render_with_no_posted_work_is_not_followed_by_another()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = Observing(state);
        harness.Show(script);

        harness.RenderParent();
        script.Component!.Render();
        Assert.Equal(0, harness.Pump.Scheduled);
        state.Set(1);
        harness.Pump.RunAll();

        Assert.Equal(["0", "0", "0", "1"], script.Renders);
        Assert.Equal(1, harness.Pump.Scheduled);
    }

    [Fact]
    public void Two_renders_before_the_drain_still_give_the_one_that_corrects_them()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var script = Observing(state);
        harness.Show(script);

        state.Set(1);
        harness.RenderParent();
        harness.RenderParent();
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Equal(["0", "1", "1", "0"], script.Renders);
    }

    [Fact]
    public void Work_posted_in_every_drain_adds_no_render()
    {
        using var harness = new ComponentHarness();
        var script = Observing(new StateSource<int>(0));
        harness.Show(script);
        var host = harness.Initializer.Host!;
        void PostAgain() => host.TryPost(PostAgain);

        PostAgain();
        harness.RenderParent();
        for (var drains = 1; drains <= 5; drains++)
            harness.Pump.RunOne();

        Assert.Equal(["0", "0"], script.Renders);
    }

    // The child does it again each time its parent renders, so a parent that rendered for it would never stop.
    [Fact]
    public void An_event_that_a_child_publishes_as_the_parent_renders_it_does_not_render_the_parent()
    {
        using var harness = new ComponentHarness();
        harness.Initializer.Start(null);
        var events = new EventSource<int>();
        var heard = 0;
        using var subscription = events.Subscribe(new Observer(() => heard++));
        var parent = ParentOf(() => events.Publish(1), new StateSource<int>(0));
        harness.Show(parent);

        RunUntilEmpty(harness);

        Assert.Single(parent.Renders);
        Assert.Equal(1, heard);
        AssertNothingWrong(harness);
    }

    // As a load whose result is cached does with the state that says it is busy.
    [Fact]
    public void A_state_that_a_child_sets_and_resets_as_the_parent_renders_it_does_not_render_the_parent()
    {
        using var harness = new ComponentHarness();
        var busy = new StateSource<int>(0);
        var loads = 0;
        var parent = ParentOf(
            () =>
            {
                loads++;
                busy.Set(1);
                busy.Set(0);
            },
            busy);
        harness.Show(parent);

        RunUntilEmpty(harness);

        Assert.Single(parent.Renders);
        Assert.Equal(1, loads);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void An_unrelated_state_that_changes_as_the_component_renders_adds_no_render()
    {
        using var harness = new ComponentHarness();
        harness.Initializer.Start(null);
        var unrelated = new StateSource<int>(0);
        using var subscription = unrelated.Subscribe(new Observer(static () => { }));
        var parent = ParentOf(() => unrelated.Set(unrelated.Current + 1), new StateSource<int>(0));
        harness.Show(parent);

        RunUntilEmpty(harness);

        Assert.Single(parent.Renders);
        Assert.Equal(1, unrelated.Current);
    }

    // The parent's after-render call sees the state set each time, and the child's then resets it undelivered.
    [Fact]
    public void A_state_reset_after_each_render_of_the_parent_gives_it_one_more_render()
    {
        using var harness = new ComponentHarness();
        var busy = new StateSource<int>(0);
        var child = new Script { OnParametersSet = () => busy.Set(1), OnAfterRender = _ => busy.Set(0) };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(busy),
            Child = () => child,
        };
        harness.Show(parent);

        RunUntilEmpty(harness);

        Assert.Equal(2, parent.Renders.Count);
    }

    // At each check of the parent, one of the two states has the value it delivered, and the other does not.
    [Fact]
    public void States_that_a_child_sets_in_turn_and_resets_give_the_parent_one_more_render()
    {
        using var harness = new ComponentHarness();
        StateSource<int>[] states = [new(0), new(0)];
        var turn = 0;
        var child = new Script
        {
            OnParametersSet = () => states[turn++ % 2].Set(1),
            OnAfterRender = _ =>
            {
                states[0].Set(0);
                states[1].Set(0);
            },
        };
        var parent = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(states[0]);
                component.ObserveState(states[1]);
            },
            Child = () => child,
        };
        harness.Show(parent);

        RunUntilEmpty(harness);

        Assert.Equal(2, parent.Renders.Count);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_follow_up_that_ShouldRender_skips_is_not_the_one_that_corrects_a_later_render()
    {
        using var harness = new ComponentHarness();
        var first = new StateSource<int>(0);
        var second = new StateSource<int>(0);
        var renders = true;
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(first);
                component.ObserveState(second);
            },
            Text = () => (first.Current + second.Current).ToString(),
            ShouldRender = () => renders,
        };
        harness.Show(script);

        first.Set(1);
        harness.RenderParent();
        first.Set(0);
        renders = false;
        RunUntilEmpty(harness);
        Assert.Equal(["0", "1"], script.Renders);

        renders = true;
        second.Set(2);
        harness.RenderParent();
        second.Set(0);
        RunUntilEmpty(harness);

        Assert.Equal(["0", "1", "2", "0"], script.Renders);
        AssertNothingWrong(harness);
    }

    // The other system changes the value without a signal, so the state stays unlike what it delivered.
    [Fact]
    public void A_follow_up_that_ShouldRender_skips_is_not_asked_for_again()
    {
        using var harness = new ComponentHarness();
        var value = 0;
        var renders = true;
        var asked = 0;
        var state = OahuState.FromNotification(() => value, static (_, _) => new Observer(static () => { }));
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            ShouldRender = () =>
            {
                asked++;
                return renders;
            },
        };
        harness.Show(script);
        value = 1;
        harness.RenderParent();
        asked = 0;

        renders = false;
        RunUntilEmpty(harness);

        Assert.Equal(1, asked);
        Assert.Equal(2, script.Renders.Count);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void Each_undone_change_is_corrected_once_every_state_is_as_delivered_again()
    {
        using var harness = new ComponentHarness();
        var first = new StateSource<int>(0);
        var second = new StateSource<int>(0);
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(first);
                component.ObserveState(second);
            },
            Text = () => $"{first.Current}{second.Current}",
        };
        harness.Show(script);

        foreach (var state in new[] { first, second, second })
        {
            state.Set(1);
            harness.RenderParent();
            state.Set(0);
            RunUntilEmpty(harness);
        }

        Assert.Equal(["00", "10", "00", "01", "00", "01", "00"], script.Renders);
        AssertNothingWrong(harness);
    }

    // The other system changes its value without a signal, so that state stays unlike what it delivered.
    [Fact]
    public void A_delivery_of_another_source_allows_one_more_render_again()
    {
        using var harness = new ComponentHarness();
        var value = 0;
        var differing = OahuState.FromNotification(() => value, static (_, _) => new Observer(static () => { }));
        var list = new KeyedListSource<Row>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(differing);
                component.ObserveList(list);
            },
        };
        harness.Show(script);
        value = 1;
        harness.RenderParent();
        RunUntilEmpty(harness);
        Assert.Equal(3, script.Renders.Count);

        list.Apply([new ListOp<Row>.Insert(0, new Row("x"))]);
        RunUntilEmpty(harness);

        // The delivery's, and the one more.
        Assert.Equal(5, script.Renders.Count);
        AssertNothingWrong(harness);
    }

    // As above, but the other source delivers while the follow-up that the parent's render asked for is still pending. The
    // render that then comes is the delivery's, and not that follow-up.
    [Fact]
    public void A_delivery_while_a_follow_up_is_pending_leaves_the_one_more_render()
    {
        using var harness = new ComponentHarness();
        var value = 0;
        var differing = OahuState.FromNotification(() => value, static (_, _) => new Observer(static () => { }));
        var list = new KeyedListSource<Row>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(differing);
                component.ObserveList(list);
            },
        };
        harness.Show(script);
        value = 1;
        harness.RenderParent();
        Assert.Equal(2, script.Renders.Count);

        list.Apply([new ListOp<Row>.Insert(0, new Row("x"))]);
        RunUntilEmpty(harness);

        // The delivery's, and the one more.
        Assert.Equal(4, script.Renders.Count);
        AssertNothingWrong(harness);
    }

    // As when a render removes the focused input and the browser raises its blur event at once. Blazor WebAssembly queues
    // the event, and puts the after-render calls behind it. They must still come before StateHasChanged returns, or the
    // follow-up is not counted and the component renders without end.
    [Fact]
    public void An_after_render_call_that_waits_for_a_browser_event_still_counts_the_follow_up()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        var state = OahuState.FromNotification(
            static () => new object(), static (_, _) => new Observer(static () => { }));
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () =>
            {
                harness.CallFromJavaScript(() => steps.Add("event"));
                steps.Add("render");
                return "";
            },
            OnAfterRender = _ => steps.Add("after render"),
        };
        harness.Show(script);
        Assert.Equal(["render", "event", "after render"], steps);

        RunUntilEmpty(harness);

        Assert.Equal(["render", "event", "after render", "render", "event", "after render"], steps);
        AssertNothingWrong(harness);
    }

    // Blazor WebAssembly defers a render only while no call from JavaScript runs. Inside such a call, as in a browser
    // event, the render runs before the call goes on.
    [Fact]
    public void A_render_asked_for_inside_a_call_from_JavaScript_runs_before_the_call_goes_on()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        var script = new Script
        {
            Text = () =>
            {
                steps.Add("render");
                return "";
            },
            OnAfterRender = _ => steps.Add("after render"),
        };
        harness.Show(script);
        steps.Clear();

        harness.CallFromJavaScript(() =>
        {
            script.Component!.Render();
            steps.Add("call ends");
        });

        Assert.Equal(["render", "after render", "call ends"], steps);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_row_that_left_the_list_is_not_kept()
    {
        using var harness = new ComponentHarness();
        var list = new KeyedListSource<Row>();
        harness.Show(new Script { OnInitialized = component => component.ObserveList(list) });

        var row = InsertAndRemove(list);
        harness.Pump.RunAll();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(row.IsAlive);
        Assert.Empty(list.Items);
        AssertNothingWrong(harness);
    }

    // A method of its own, so that no local of the test keeps the row.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference InsertAndRemove(KeyedListSource<Row> list)
    {
        var row = new Row("x");
        list.Apply([new ListOp<Row>.Insert(0, row), new ListOp<Row>.Remove(0)]);
        return new WeakReference(row);
    }

    // The other system changes the value without a signal.
    [Fact]
    public void A_value_that_differs_and_is_never_delivered_gives_one_more_render()
    {
        using var harness = new ComponentHarness();
        var value = 0;
        var state = OahuState.FromNotification(() => value, static (_, _) => new Observer(static () => { }));
        var script = Observing(state);
        harness.Show(script);

        value = 1;
        harness.RenderParent();
        RunUntilEmpty(harness);
        Assert.Equal(["0", "1", "1"], script.Renders);

        harness.RenderParent();
        RunUntilEmpty(harness);
        Assert.Equal(["0", "1", "1", "1"], script.Renders);
    }

    [Fact]
    public void A_state_that_gives_a_new_unequal_value_at_each_read_gives_one_more_render_after_each_delivery()
    {
        using var harness = new ComponentHarness();
        Action? signal = null;
        var state = OahuState.FromNotification(
            static () => new object(),
            (given, _) =>
            {
                signal = given;
                return new Observer(static () => { });
            });
        var script = new Script { OnInitialized = component => component.ObserveState(state) };
        harness.Show(script);
        RunUntilEmpty(harness);
        Assert.Equal(2, script.Renders.Count);

        signal!();
        RunUntilEmpty(harness);
        Assert.Equal(4, script.Renders.Count);

        harness.RenderParent();
        RunUntilEmpty(harness);
        Assert.Equal(5, script.Renders.Count);
        AssertNothingWrong(harness);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_reading_or_comparing_a_state_throws_after_a_render_goes_to_Blazor(bool comparing)
    {
        using var harness = new ComponentHarness();
        var thrown = new ArithmeticException();
        var fails = false;
        var after = new List<string>();
        void Throw()
        {
            if (fails)
                throw thrown;
        }

        var state = OahuState.FromNotification(
            () =>
            {
                if (!comparing)
                    Throw();
                return new Compared(Throw);
            },
            static (_, _) => new Observer(static () => { }));
        var undone = new StateSource<int>(0);
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state);
                component.ObserveState(undone);
            },
            Text = () => undone.Current.ToString(),
            OnAfterRender = first => after.Add("sync " + first),
            OnAfterRenderAsync = first =>
            {
                after.Add("async " + first);
                return Task.CompletedTask;
            },
        };
        harness.Show(script);
        after.Clear();

        fails = true;
        undone.Set(1);
        harness.RenderParent();
        Assert.Equal(["sync False", "async False"], after);
        Assert.Empty(harness.Unhandled);
        fails = false;
        undone.Set(0);
        RunUntilEmpty(harness);

        Assert.Same(thrown, Assert.Single(harness.Unhandled));
        // The other state still has its follow-up.
        Assert.Equal(["0", "1", "0"], script.Renders);
        Assert.Empty(harness.Pump.Faults);
    }

    // As in an app whose logger shows each error elsewhere on the page: each error Blazor is given renders the component,
    // whose state then fails again. So each drain gives Blazor as many errors as waited for it, and as many wait for the
    // next. The state stops failing after a hundred, so that this fails, and does not hang, if one drain takes them all.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Errors_that_come_back_each_time_Blazor_has_them_neither_keep_the_drain_from_ending_nor_multiply(int errors)
    {
        using var harness = new ComponentHarness();
        var fails = false;
        var state = FailingState(harness, () => fails);
        harness.OnUnhandled = harness.RenderParent;
        harness.Show(new Script { OnInitialized = component => component.ObserveState(state) });

        fails = true;
        for (var render = 1; render <= errors; render++)
            harness.RenderParent();
        for (var drain = 1; drain <= 3; drain++)
        {
            harness.Pump.RunOne();
            Assert.Equal(drain * errors, harness.Unhandled.Count);
            Assert.Equal(1, harness.Pump.Waiting);
        }

        fails = false;
        RunUntilEmpty(harness);
        Assert.Equal(4 * errors, harness.Unhandled.Count);
        Assert.Empty(harness.Pump.Faults);
    }

    // The second component's first error waits as Blazor is given the first component's, which renders the second one, so
    // that it fails again. The end of that drain gives Blazor only the error that waited as it began.
    [Fact]
    public void An_error_that_comes_as_Blazor_has_another_components_waits_for_the_next_drain()
    {
        using var harness = new ComponentHarness();
        var fails = false;
        var events = new EventSource<int>();
        var thrown = new InvalidOperationException();
        var state = FailingState(harness, () => fails);
        harness.OnUnhandled = harness.RenderParent;
        harness.Show(
            new Script { OnInitialized = component => component.ObserveEvents(events, _ => throw thrown) },
            new Script { OnInitialized = component => component.ObserveState(state) });

        fails = true;
        harness.RenderParent();
        events.Publish(1);
        harness.Pump.RunOne();
        Assert.Equal(2, harness.Unhandled.Count);
        Assert.Same(thrown, harness.Unhandled[0]);
        Assert.IsType<ArithmeticException>(harness.Unhandled[1]);

        // Two came back: one as Blazor was given the first component's error, and one as it was given the second one's.
        harness.Pump.RunOne();
        Assert.Equal(4, harness.Unhandled.Count);

        fails = false;
        RunUntilEmpty(harness);
        Assert.Equal(6, harness.Unhandled.Count);
        Assert.Empty(harness.Pump.Faults);
    }

    // The second component's task fails while its own render is due, so Blazor is given that error before the render, and
    // not at the end of the next drain, for which it was queued. The error that comes back meanwhile is given there, and
    // the one that comes back then is not.
    [Fact]
    public void An_error_given_to_Blazor_before_a_render_leaves_its_place_in_the_next_drain_to_no_other()
    {
        using var harness = new ComponentHarness();
        var fails = false;
        var rendered = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var thrown = new InvalidOperationException();
        var state = FailingState(harness, () => fails);
        harness.OnUnhandled = harness.RenderParent;
        harness.Show(
            new Script
            {
                OnInitialized = component => component.ObserveState(rendered),
                OnAfterRender = isFirst =>
                {
                    if (!isFirst)
                        gate.TrySetResult();
                },
            },
            new Script
            {
                OnInitialized = component =>
                {
                    component.ObserveState(state);
                    component.ObserveState(rendered, async _ =>
                    {
                        await gate.Task;
                        fails = true;
                        throw thrown;
                    });
                },
            });

        rendered.Set(1);
        harness.Pump.RunOne();
        Assert.Same(thrown, Assert.Single(harness.Unhandled));
        for (var drain = 2; drain <= 4; drain++)
        {
            harness.Pump.RunOne();
            Assert.Equal(drain, harness.Unhandled.Count);
            Assert.IsType<ArithmeticException>(harness.Unhandled[^1]);
        }

        fails = false;
        RunUntilEmpty(harness);
        Assert.Equal(5, harness.Unhandled.Count);
        Assert.Empty(harness.Pump.Faults);
    }

    [Fact]
    public void The_after_render_methods_run_as_ComponentBase_runs_them()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var calls = new List<string>();
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => state.Current.ToString(),
            OnAfterRender = first => calls.Add("sync " + first),
            OnAfterRenderAsync = first =>
            {
                calls.Add("async " + first);
                return Task.CompletedTask;
            },
        };
        harness.Show(script);
        state.Set(1);
        harness.Pump.RunAll();

        Assert.Equal(["sync True", "async True", "sync False", "async False"], calls);
    }

    [Fact]
    public void An_after_render_method_that_throws_does_not_lose_the_next_render()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var thrown = new ArithmeticException();
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => state.Current.ToString(),
            OnAfterRender = _ =>
            {
                if (state.Current == 1)
                    throw thrown;
            },
        };
        harness.Show(script);

        state.Set(1);
        harness.RenderParent();
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Unhandled).InnerException);
        Assert.Equal(["0", "1", "0"], script.Renders);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_parent_renders_before_the_child_it_removes(bool childFirst)
    {
        using var harness = new ComponentHarness();
        var item = new StateSource<string?>("a");
        var shown = new StateSource<bool>(true);
        var closed = 0;
        var child = new Script
        {
            OnInitialized = component => component.ObserveState(item),
            Text = () => item.Current!.Length.ToString(),
            OnClosed = () => closed++,
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(shown),
            Text = () => shown.Current.ToString(),
            Child = () => shown.Current ? child : null,
        };
        harness.Show(parent);

        if (childFirst)
            item.Set(null);
        shown.Set(false);
        item.Set(null);
        harness.Pump.RunOne();

        Assert.Equal(["True", "False"], parent.Renders);
        Assert.Equal(["1"], child.Renders);
        Assert.Equal(1, closed);
        AssertNothingWrong(harness);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_child_that_stays_renders_once_after_its_parent(bool childFirst)
    {
        using var harness = new ComponentHarness();
        var parentState = new StateSource<int>(0);
        var childState = new StateSource<int>(0);
        var order = new List<string>();
        var child = new Script
        {
            OnInitialized = component => component.ObserveState(childState),
            Text = () => Logged("child " + childState.Current),
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(parentState),
            Text = () => Logged("parent " + parentState.Current),
            Child = () => child,
        };
        harness.Show(parent);

        (childFirst ? childState : parentState).Set(1);
        (childFirst ? parentState : childState).Set(1);
        harness.Pump.RunAll();
        childState.Set(2);
        harness.Pump.RunAll();

        Assert.Equal(["parent 0", "child 0", "parent 1", "child 1", "child 2"], order);
        AssertNothingWrong(harness);

        string Logged(string text)
        {
            order.Add(text);
            return text;
        }
    }

    // The parent's render shows the child what the drain settled on, except for the change made while it rendered.
    [Fact]
    public void A_change_made_as_the_parent_renders_reaches_the_child_in_the_next_drain()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var child = Observing(state);
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () =>
            {
                if (state.Current == 1)
                    state.Set(2);
                return state.Current.ToString();
            },
            Child = () => child,
        };
        harness.Show(parent);

        state.Set(1);
        harness.Pump.RunOne();
        Assert.Equal(["0", "2"], child.Renders);
        state.Set(1);
        state.Set(3);
        harness.Pump.RunOne();

        Assert.Equal(["0", "2", "3"], child.Renders);
        Assert.Equal(["0", "2", "3"], parent.Renders);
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

    // A documented limit. Blazor makes no after-render call for a render that threw, so the child does not learn that its
    // parent's render has tried it, and its own render is still due. An error boundary removes the child before that.
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void A_child_that_throws_in_its_parents_render_is_tried_again_unless_a_boundary_removes_it(
        bool inErrorBoundary, int attempts)
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var thrown = new ArithmeticException();
        var tried = 0;
        var child = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () =>
            {
                if (state.Current != 1)
                    return state.Current.ToString();
                tried++;
                throw thrown;
            },
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Child = () => child,
        };
        harness.Show(inErrorBoundary, parent);

        state.Set(1);
        harness.Pump.RunOne();

        Assert.Equal(attempts, tried);
        var reported = inErrorBoundary ? harness.Caught : harness.Unhandled;
        Assert.Equal(attempts, reported.Count);
        Assert.All(reported, exception => Assert.Same(thrown, exception));
        Assert.Empty(inErrorBoundary ? harness.Unhandled : harness.Caught);
        Assert.Equal(0, harness.Pump.Waiting);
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

    // Blazor is then given the exception at once, though the loop may be delivering, because no later call would give it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_callback_threw_goes_to_Blazor_also_when_the_pool_takes_no_drain(bool returnsTask)
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        var thrown = new ArithmeticException();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                if (returnsTask)
                    component.ObserveState(stub, _ => Task.FromException(thrown));
                else
                    component.ObserveState(stub, (int _) => throw thrown);
            },
        });

        harness.Pump.Refusal = static () => false;
        stub.Observer!.OnNext(1);

        Assert.Single(harness.Unhandled, exception => ReferenceEquals(exception, thrown));
        Assert.Empty(harness.Pump.Faults);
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

    // A parent that observes the state, and a child that does something each time its parameters are set.
    private static Script ParentOf(Action onParametersSet, IOahuState<int> state)
    {
        var child = new Script { OnParametersSet = onParametersSet };
        return new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Child = () => child,
        };
    }

    // Fails, and does not hang, if the drains never end.
    private static void RunUntilEmpty(ComponentHarness harness)
    {
        for (var drains = 0; drains < 20 && harness.Pump.Waiting > 0; drains++)
            harness.Pump.RunOne();
        Assert.Equal(0, harness.Pump.Waiting);
    }

    // Reading it throws while it fails, but not once Blazor has been given a hundred errors.
    private static IOahuState<int> FailingState(ComponentHarness harness, Func<bool> fails) =>
        OahuState.FromNotification(
            () => fails() && harness.Unhandled.Count < 100 ? throw new ArithmeticException() : 0,
            static (_, _) => new Observer(static () => { }));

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

    private sealed class Compared(Action onEquals)
    {
        public override bool Equals(object? obj)
        {
            onEquals();
            return obj is Compared;
        }

        public override int GetHashCode() => 0;
    }

    // Also what a listen function returns, where nothing is to be stopped.
    private sealed class Observer(Action onNext) : IObserver<int>, IDisposable
    {
        public void Dispose()
        {
        }

        public void OnNext(int value) => onNext();

        public void OnError(Exception error) => throw error;

        public void OnCompleted()
        {
        }
    }
}
