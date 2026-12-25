using System.Runtime.CompilerServices;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>The callbacks an <see cref="OahuComponent"/> gives with the events and states it observes.</summary>
[Collection(ConsoleOutput.Collection)]
public sealed class ComponentCallbackTests
{
    [Fact]
    public void Two_events_of_a_delivery_run_the_callback_twice_in_order_and_render_once()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<string>();
        var heard = "";
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, value => heard += value),
            Text = () => heard,
        };
        harness.Show(script);

        events.Publish("a");
        events.Publish("b");
        Assert.Equal("", heard);
        harness.Pump.RunAll();
        Assert.Equal(["", "ab"], script.Renders);

        // Equal occurrences are not merged.
        events.Publish("b");
        harness.Pump.RunAll();
        Assert.Equal(["", "ab", "abb"], script.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void An_event_published_before_the_component_observes_is_not_delivered()
    {
        using var harness = new ComponentHarness();
        harness.Initializer.Start(null);
        var events = new EventSource<string>();
        var heard = new List<string>();
        events.Publish("before");

        harness.Show(Hearing(events, heard));
        harness.Pump.RunAll();
        Assert.Empty(heard);

        events.Publish("after");
        harness.Pump.RunAll();
        Assert.Equal(["after"], heard);
    }

    [Fact]
    public void Events_a_source_held_reach_the_first_component_after_its_first_render()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<string>(hold: 2);
        var first = new List<string>();
        var second = new List<string>();
        events.Publish("dropped");
        events.Publish("a");
        events.Publish("b");
        Script[] scripts = [Hearing(events, first), Hearing(events, second)];

        harness.Show(scripts);
        Assert.Empty(first);
        Assert.Single(scripts[0].Renders);
        harness.Pump.RunAll();

        Assert.Equal(["a", "b"], first);
        Assert.Empty(second);
        Assert.Equal((2, 1), (scripts[0].Renders.Count, scripts[1].Renders.Count));
    }

    [Fact]
    public void A_state_callback_skips_the_replay_and_has_each_delivery_s_settled_value()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(1);
        var editable = new EditableSource<string>("x", static (_, proposed) => proposed.Trim());
        var heard = new List<string>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state, value => heard.Add("state " + value));
                component.ObserveState(editable, value => heard.Add("editable " + value));
            },
            Text = () => string.Join(", ", heard),
        };
        harness.Show(script);
        harness.Pump.RunAll();
        Assert.Empty(heard);

        state.Set(2);
        editable.Edit(" y ");
        state.Set(3);
        harness.Pump.RunAll();
        Assert.Equal(["", "state 3, editable y"], script.Renders);

        state.Set(4);
        state.Set(3);
        editable.Edit("y ");
        harness.Pump.RunAll();
        Assert.Equal(2, heard.Count);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void Callbacks_run_in_the_order_the_loop_delivers_among_other_observers()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        var events = new EventSource<int>();
        var heard = new List<string>();
        harness.Show(
            new Script
            {
                OnInitialized = component =>
                {
                    component.ObserveState(state, _ => heard.Add("state"));
                    component.ObserveEvents(events, _ => heard.Add("event"));
                },
            },
            new Script { OnInitialized = component => component.ObserveState(other, _ => heard.Add("other component")) });

        events.Publish(1);
        other.Set(1);
        state.Set(1);
        harness.Pump.RunAll();

        Assert.Equal(["event", "other component", "state"], heard);
    }

    [Fact]
    public void A_callback_that_changes_a_source_is_delivered_in_the_same_turn_and_rendered_with_it()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var events = new EventSource<int>();
        var heard = new List<string>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state, value => heard.Add("state " + value));
                component.ObserveEvents(events, value =>
                {
                    state.Set(value);
                    heard.Add("event ends");
                });
            },
            Text = () => state.Current.ToString(),
        };
        harness.Show(script);

        events.Publish(5);
        harness.Pump.RunOne();

        Assert.Equal(["event ends", "state 5"], heard);
        Assert.Equal(["0", "5"], script.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_callback_can_observe_another_source()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var state = new StateSource<int>(7);
        var heard = new List<int>();
        var script = new Script
        {
            OnInitialized = component =>
                component.ObserveEvents(events, _ => component.ObserveState(state, heard.Add)),
        };
        harness.Show(script);

        events.Publish(1);
        harness.Pump.RunAll();
        Assert.Empty(heard);
        state.Set(8);
        harness.Pump.RunAll();

        Assert.Equal([8], heard);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_callback_that_has_the_component_removed_is_its_last()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<string>();
        var state = new StateSource<int>(0);
        var stub = new StubState();
        var steps = new List<string>();
        Script? script = null;
        script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(stub);
                component.ObserveEvents(events, value =>
                {
                    steps.Add(value);
                    harness.Remove(script!);
                    steps.Add("callback ends");
                });
                component.ObserveState(state, _ => steps.Add("state"));
            },
            OnClosed = () => steps.Add("closed " + stub.Unsubscribed),
        };
        var others = new List<string>();
        harness.Show(script, Hearing(events, others));

        events.Publish("a");
        events.Publish("b");
        state.Set(1);
        harness.Pump.RunAll();

        Assert.Equal(["a", "closed 1", "callback ends"], steps);
        Assert.Single(script.Renders);
        Assert.Equal(["a", "b"], others);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_callback_does_not_run_once_the_parent_has_rendered_without_the_component()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var heard = new List<int>();
        var removed = Hearing(events, heard);
        var removes = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, _ => harness.Remove(removed)),
        };
        harness.Show(removes, removed);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Empty(heard);
        Assert.Single(removed.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void What_the_callbacks_of_a_drain_set_is_rendered_by_the_parent_first()
    {
        using var harness = new ComponentHarness();
        var childEvents = new EventSource<int>();
        var parentEvents = new EventSource<int>();
        var item = "a";
        var shown = true;
        var child = new Script
        {
            OnInitialized = component => component.ObserveEvents(childEvents, _ => item = null!),
            Text = () => item.Length.ToString(),
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveEvents(parentEvents, _ => shown = false),
            Text = () => shown.ToString(),
            Child = () => shown ? child : null,
        };
        harness.Show(parent);

        childEvents.Publish(1);
        parentEvents.Publish(1);
        harness.Pump.RunAll();

        Assert.Equal(["True", "False"], parent.Renders);
        Assert.Equal(["1"], child.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_state_with_a_callback_that_is_changed_back_after_a_render_is_rendered_again()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var heard = new List<int>();
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state, heard.Add),
            Text = () => state.Current.ToString(),
        };
        harness.Show(script);

        state.Set(1);
        harness.RenderParent();
        state.Set(0);
        harness.Pump.RunAll();

        Assert.Empty(heard);
        Assert.Equal(["0", "1", "0"], script.Renders);
    }

    [Fact]
    public void A_value_that_a_callback_has_rendered_and_then_undoes_is_rendered_again()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var state = new StateSource<int>(0);
        var heard = new List<int>();
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state, heard.Add);
                component.ObserveEvents(events, _ =>
                {
                    state.Set(1);
                    component.Render();
                    state.Set(0);
                });
            },
            Text = () => state.Current.ToString(),
        };
        harness.Show(script);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Empty(heard);
        Assert.Equal(["0", "1", "0"], script.Renders);
    }

    [Fact]
    public void A_child_that_its_parent_s_render_shows_does_not_render_again_for_its_callback()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var heard = new List<int>();
        var child = Hearing(events, heard);
        var parent = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, heard.Add),
            Child = () => child,
        };
        harness.Show(parent);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Equal([1, 1], heard);
        Assert.Equal(2, parent.Renders.Count);
        Assert.Equal(2, child.Renders.Count);
        Assert.Equal(1, harness.Pump.Scheduled);
    }

    [Fact]
    public void An_occurrence_that_was_heard_is_not_kept()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<object>();
        var heard = 0;
        harness.Show(new Script { OnInitialized = component => component.ObserveEvents(events, _ => heard++) });

        var occurrence = PublishNew(events);
        harness.Pump.RunAll();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(1, heard);
        Assert.False(occurrence.IsAlive);
        AssertNothingWrong(harness);
    }

    // A method of its own, so that no local of the test keeps the occurrence.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference PublishNew(EventSource<object> events)
    {
        var occurrence = new object();
        events.Publish(occurrence);
        return new WeakReference(occurrence);
    }

    // The callback removes its own component, or another observer does before the drain ends.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_a_callback_threw_goes_to_standard_error_if_its_component_has_closed(bool byAnother)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        Script? script = null;
        script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, _ =>
            {
                if (!byAnother)
                    harness.Remove(script!);
                throw new ArithmeticException("private");
            }),
        };
        var other = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, _ =>
            {
                if (byAnother)
                    harness.Remove(script);
            }),
        };
        harness.Show(script, other);
        using var console = new ConsoleOutput();

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Equal(
            "Blazor was not given an exception of an Oahu component that had closed: System.ArithmeticException" +
            Environment.NewLine,
            console.Error);
        AssertNothingWrong(harness);
    }

    // The source goes on calling the observer after the handle was disposed.
    [Fact]
    public void A_callback_does_not_run_after_disposal()
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        var heard = new List<int>();
        var script = new Script { OnInitialized = component => component.ObserveState(stub, heard.Add) };
        harness.Show(script);
        stub.Observer!.OnNext(1);
        harness.Remove(script);

        stub.Observer.OnNext(2);
        harness.Pump.RunAll();

        Assert.Equal([1], heard);
    }

    [Fact]
    public void A_callback_that_throws_goes_to_Blazor_and_the_next_occurrence_runs_it_again()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var thrown = new ArithmeticException();
        var heard = new List<int>();
        var others = new List<int>();
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, value =>
            {
                heard.Add(value);
                // Blazor is not told while the loop delivers.
                Assert.Empty(harness.Unhandled);
                if (value == 1)
                    throw thrown;
            }),
        };
        harness.Show(script, Hearing(events, others));

        events.Publish(1);
        events.Publish(2);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Unhandled));
        Assert.Equal([1, 2], heard);
        Assert.Equal([1, 2], others);
        Assert.Equal(2, script.Renders.Count);
        Assert.Empty(harness.Pump.Faults);
        Assert.Null(harness.Initializer.Loop!.GetFirstFault());
    }

    // Whichever callback asked for the render, the state that the one that throws leaves cannot be rendered.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void What_a_callback_threw_reaches_the_error_boundary_before_a_render_that_would_throw(int throwing)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var thrown = new ArithmeticException();
        var item = "a";
        var renders = 0;
        harness.Show(inErrorBoundary: true, new Script
        {
            OnInitialized = component => component.ObserveEvents(events, value =>
            {
                if (value != throwing)
                    return;
                item = null!;
                throw thrown;
            }),
            Text = () =>
            {
                renders++;
                return item.Length.ToString();
            },
        });
        using var console = new ConsoleOutput();

        events.Publish(1);
        events.Publish(2);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Caught));
        Assert.Equal(1, renders);
        Assert.Equal("", console.Error);
        AssertNothingWrong(harness);
    }

    // Each ancestor observes the event too, so it has a render of its own to come, which would render the child.
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void What_a_child_s_callback_threw_reaches_the_error_boundary_before_an_ancestor_renders(
        int ancestors, bool returnsTask)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var thrown = new ArithmeticException();
        var item = "a";
        var renders = 0;
        void Fail()
        {
            item = null!;
            throw thrown;
        }

        var child = new Script
        {
            OnInitialized = component =>
            {
                if (returnsTask)
                {
                    component.ObserveEvents(events, async _ =>
                    {
                        Fail();
                        await Task.Yield();
                    });
                }
                else
                {
                    component.ObserveEvents(events, _ => Fail());
                }
            },
            Text = () =>
            {
                renders++;
                return item.Length.ToString();
            },
        };
        var shown = child;
        for (var i = 0; i < ancestors; i++)
        {
            var inner = shown;
            shown = new Script
            {
                OnInitialized = component => component.ObserveEvents(events, static _ => { }),
                Child = () => inner,
            };
        }

        harness.Show(inErrorBoundary: true, shown);
        using var console = new ConsoleOutput();

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Caught));
        Assert.Equal(1, renders);
        Assert.Single(shown.Renders);
        Assert.Equal("", console.Error);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void What_the_callbacks_of_two_siblings_threw_reaches_Blazor_in_their_order_and_before_either_renders()
    {
        using var harness = new ComponentHarness();
        Exception[] thrown = [new ArithmeticException(), new TimeoutException()];
        EventSource<int>[] events = [new(), new()];
        Script Throwing(int index) => new()
        {
            OnInitialized = component => component.ObserveEvents(events[index], _ => throw thrown[index]),
            Text = () => harness.Unhandled.Count.ToString(),
        };
        Script[] siblings = [Throwing(0), Throwing(1)];
        harness.Show(siblings);

        // The later sibling's callback throws first.
        events[1].Publish(1);
        events[0].Publish(1);
        harness.Pump.RunAll();

        Assert.Equal(thrown, harness.Unhandled);
        Assert.All(siblings, static sibling => Assert.Equal(["0", "2"], sibling.Renders));
        Assert.Empty(harness.Pump.Faults);
    }

    // As an app does that shows elsewhere on the page what its error boundary caught.
    [Fact]
    public void A_component_that_is_rendered_as_an_error_boundary_catches_does_not_render_again()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var state = new StateSource<int>(0);
        var failing = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, static _ => throw new ArithmeticException()),
        };
        var other = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => $"{state.Current} {harness.Caught.Count}",
        };
        harness.OnCaught = harness.RenderParent;
        harness.Show(inErrorBoundary: true, other, failing);

        state.Set(1);
        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Single(harness.Caught);
        Assert.Equal(["0 0", "1 1"], other.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_component_that_survives_what_its_callback_threw_renders_once_after_it()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, static value =>
            {
                if (value == 2)
                    throw new ArithmeticException();
            }),
            Text = () => harness.Unhandled.Count.ToString(),
        };
        harness.Show(script);

        events.Publish(1);
        events.Publish(2);
        harness.Pump.RunAll();

        Assert.Equal(["0", "1"], script.Renders);
        Assert.Empty(harness.Pump.Faults);
    }

    [Fact]
    public void A_state_callback_that_throws_goes_to_the_error_boundary()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var thrown = new ArithmeticException();
        var closed = 0;
        var script = new Script
        {
            OnInitialized = component => component.ObserveState(state, _ => throw thrown),
            OnClosed = () => closed++,
        };
        harness.Show(inErrorBoundary: true, script);

        state.Set(1);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Caught));
        Assert.Equal(1, closed);
        Assert.Single(script.Renders);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void A_source_is_observed_once_whichever_form_is_used()
    {
        using var harness = new ComponentHarness();
        var plain = new StateSource<int>(0);
        var withCallback = new StateSource<int>(0);
        var events = new EventSource<int>();
        var heard = new List<int>();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(plain);
                component.ObserveState(withCallback, heard.Add);
                component.ObserveEvents(events, heard.Add);
                Assert.Throws<InvalidOperationException>(() => component.ObserveState(plain, heard.Add));
                Assert.Throws<InvalidOperationException>(() => component.ObserveState(withCallback));
                Assert.Throws<InvalidOperationException>(() => component.ObserveState(withCallback, heard.Add));
                Assert.Throws<InvalidOperationException>(() => component.ObserveEvents(events, heard.Add));
            },
        });

        plain.Set(1);
        withCallback.Set(2);
        events.Publish(3);
        harness.Pump.RunAll();

        Assert.Equal([2, 3], heard);
        AssertNothingWrong(harness);
    }

    [Fact]
    public void Null_arguments_throw_and_observe_nothing()
    {
        using var harness = new ComponentHarness();
        var stub = new StubState();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                Assert.Throws<ArgumentNullException>("state", () => component.ObserveState(null!, static (int _) => { }));
                Assert.Throws<ArgumentNullException>("onChange", () => component.ObserveState(stub, (Action<int>)null!));
                Assert.Throws<ArgumentNullException>("events", () => component.ObserveEvents(null!, static (int _) => { }));
                Assert.Throws<ArgumentNullException>(
                    "onEvent", () => component.ObserveEvents(new EventSource<int>(), (Action<int>)null!));
                Assert.Throws<ArgumentNullException>(
                    "state", () => component.ObserveState(null!, static (int _) => Task.CompletedTask));
                Assert.Throws<ArgumentNullException>(
                    "onChange", () => component.ObserveState(stub, (Func<int, Task>)null!));
                Assert.Throws<ArgumentNullException>(
                    "events", () => component.ObserveEvents(null!, static (int _) => Task.CompletedTask));
                Assert.Throws<ArgumentNullException>(
                    "onEvent", () => component.ObserveEvents(new EventSource<int>(), (Func<int, Task>)null!));
            },
        });

        Assert.Null(stub.Observer);
        // Blazor catches what OnInitialized throws, so an assertion that fails there shows only here.
        AssertNothingWrong(harness);
    }

    private static Script Hearing<T>(IOahuEvents<T> events, List<T> heard) => new()
    {
        OnInitialized = component => component.ObserveEvents(events, heard.Add),
    };

    private static void AssertNothingWrong(ComponentHarness harness)
    {
        Assert.Empty(harness.Unhandled);
        Assert.Empty(harness.Pump.Faults);
    }
}
