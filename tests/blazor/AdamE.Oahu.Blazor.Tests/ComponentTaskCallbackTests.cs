using System.Runtime.CompilerServices;
using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// The callbacks of an <see cref="OahuComponent"/> that return a task. Each test ends the task itself, on its own
/// thread, which is the loop's, as every task ends in a browser. Each callback awaits a task of its own: of several that
/// await one, desktop .NET can go on with some on another thread.
/// </summary>
[Collection(ConsoleOutput.Collection)]
public sealed class ComponentTaskCallbackTests
{
    private const string LostException =
        "Blazor was not given an exception of an Oahu component that had closed: System.ArithmeticException";

    // As an async void lambda, it would throw on the thread that ends the task, and Blazor would have nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_async_lambda_and_a_method_that_returns_a_task_use_the_task_form(bool method)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var state = new StateSource<int>(0);
        var gates = new List<TaskCompletionSource>();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                if (method)
                    component.ObserveWithTaskMethod(events, state, WorkAsync);
                else
                    component.ObserveWithAsyncLambda(events, state, WorkAsync);
            },
        });

        events.Publish(1);
        state.Set(2);
        harness.Pump.RunAll();
        Assert.Empty(harness.Unhandled);
        foreach (var gate in gates)
            gate.SetResult();
        harness.Pump.RunAll();

        Assert.Equal(["1", "2"], harness.Unhandled.Select(static exception => exception.Message));
        AssertNoFault(harness);

        async Task WorkAsync(int value)
        {
            var gate = new TaskCompletionSource();
            gates.Add(gate);
            await gate.Task;
            throw new ArithmeticException(value.ToString());
        }
    }

    // That these compile shows that no such call is ambiguous.
    [Fact]
    public void Callbacks_that_return_nothing_or_only_throw_still_run()
    {
        using var harness = new ComponentHarness();
        EventSource<int>[] events = [new(), new(), new(), new()];
        StateSource<int>[] states = [new(0), new(0), new(0), new(0)];
        var heard = new List<int>();
        harness.Show(new Script { OnInitialized = component => component.ObserveWithoutTask(events, states, heard) });

        foreach (var source in events)
            source.Publish(1);
        foreach (var state in states)
            state.Set(2);
        harness.Pump.RunAll();

        Assert.Equal([1, 2, 2, 2], heard);
        Assert.Equal(2, harness.Unhandled.Count);
        Assert.All(harness.Unhandled, static exception => Assert.IsType<ArithmeticException>(exception));
        AssertNoFault(harness);
    }

    [Fact]
    public void The_part_before_the_first_await_keeps_the_loop_s_order()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var state = new StateSource<int>(0);
        var other = new StateSource<int>(0);
        var gates = new List<TaskCompletionSource>();
        var steps = new List<string>();
        harness.Show(new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(state, _ => StepAsync("state"));
                component.ObserveState(other, _ => steps.Add("other"));
                component.ObserveEvents(events, _ => StepAsync("event"));
            },
        });

        events.Publish(1);
        other.Set(1);
        state.Set(1);
        harness.Pump.RunOne();
        Assert.Equal(["event", "other", "state"], steps);
        gates[1].SetResult();
        gates[0].SetResult();

        Assert.Equal(["event", "other", "state", "state ends", "event ends"], steps);

        async Task StepAsync(string name)
        {
            steps.Add(name);
            var gate = new TaskCompletionSource();
            gates.Add(gate);
            await gate.Task;
            steps.Add(name + " ends");
        }
    }

    // An OperationCanceledException too: only a cancelled task is ignored.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_the_callback_throws_in_place_of_a_task_goes_to_Blazor(bool cancellation)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        Exception thrown = cancellation ? new OperationCanceledException() : new ArithmeticException();
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, Task (_) => throw thrown),
        };
        harness.Show(script);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Same(thrown, Assert.Single(harness.Unhandled));
        Assert.Equal(2, script.Renders.Count);
        AssertNoFault(harness);
    }

    [Fact]
    public void A_null_task_is_an_error_that_Blazor_gets()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        harness.Show(new Script { OnInitialized = component => component.ObserveState(state, Task (_) => null!) });

        state.Set(1);
        harness.Pump.RunAll();

        var error = Assert.IsType<InvalidOperationException>(Assert.Single(harness.Unhandled));
        Assert.Contains("null task", error.Message, StringComparison.Ordinal);
        AssertNoFault(harness);
    }

    [Fact]
    public void Occurrences_overlap_and_each_end_renders()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        TaskCompletionSource[] gates = [new(), new()];
        var steps = "";
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, async value =>
            {
                steps += $"[{value}";
                await gates[value].Task;
                steps += $"{value}]";
            }),
            Text = () => steps,
        };
        harness.Show(script);

        events.Publish(0);
        events.Publish(1);
        harness.Pump.RunAll();
        Assert.Equal(["", "[0[1"], script.Renders);

        gates[1].SetResult();
        // Not inside the code that ends the task.
        Assert.Equal(2, script.Renders.Count);
        harness.Pump.RunAll();
        gates[0].SetResult();
        harness.Pump.RunAll();

        Assert.Equal(["", "[0[1", "[0[11]", "[0[11]0]"], script.Renders);
        Assert.Empty(harness.Unhandled);
        AssertNoFault(harness);
    }

    [Fact]
    public void Callbacks_that_end_together_render_once_and_a_parent_before_its_child()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var gates = new List<TaskCompletionSource>();
        var order = new List<string>();
        var child = Waiting("child", static () => null);
        var parent = Waiting("parent", () => child);
        harness.Show(parent);
        events.Publish(1);
        events.Publish(2);
        harness.Pump.RunAll();
        order.Clear();
        Assert.Equal(4, gates.Count);

        foreach (var gate in gates)
            gate.SetResult();
        harness.Pump.RunAll();

        Assert.Equal(["parent", "child"], order);

        Script Waiting(string name, Func<Script?> shows) => new()
        {
            OnInitialized = component => component.ObserveEvents(events, async _ =>
            {
                var gate = new TaskCompletionSource();
                gates.Add(gate);
                await gate.Task;
            }),
            Text = () =>
            {
                order.Add(name);
                return name;
            },
            Child = shows,
        };
    }

    // The dialog's OnClosed ends the task inside the batch that renders the component without it, and before the
    // component's after-render call. Outside a drain, the component's own code closes it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_task_that_ends_in_the_batch_of_the_component_s_render_is_rendered(bool outsideDrain)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var open = new StateSource<bool>(false);
        var closed = new TaskCompletionSource();
        var message = "";
        var dialog = new Script { OnClosed = closed.SetResult };
        var script = new Script
        {
            OnInitialized = component =>
            {
                if (!outsideDrain)
                    component.ObserveState(open);
                component.ObserveEvents(events, async _ =>
                {
                    open.Set(true);
                    await closed.Task;
                    message = "done";
                });
            },
            Text = () => message,
            Child = () => open.Current ? dialog : null,
        };
        harness.Show(script);
        events.Publish(1);
        harness.Pump.RunAll();
        Assert.NotNull(dialog.Component);

        open.Set(false);
        if (outsideDrain)
            script.Component!.Render();
        harness.Pump.RunAll();

        Assert.Equal(["", "", "", "done"], script.Renders);
        AssertNoFault(harness);
    }

    [Fact]
    public void A_task_that_a_sibling_s_after_render_ends_is_rendered()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var gate = new TaskCompletionSource();
        var message = "";
        var ends = false;
        var sibling = new Script
        {
            OnAfterRender = _ =>
            {
                if (ends)
                    gate.TrySetResult();
            },
        };
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, async _ =>
            {
                await gate.Task;
                message = "done";
            }),
            Text = () => message,
        };
        harness.Show(sibling, script);
        events.Publish(1);
        harness.Pump.RunAll();

        ends = true;
        harness.RenderParent();
        harness.Pump.RunAll();

        Assert.Equal(["", "", "", "done"], script.Renders);
        AssertNoFault(harness);
    }

    // The child has a render pending from its delivery, which the parent's render makes needless, and then its task ends.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_task_that_ends_while_an_older_render_is_pending_is_rendered(bool fails)
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var gate = new TaskCompletionSource();
        var error = new ArithmeticException();
        var message = "";
        var child = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, async _ =>
            {
                try
                {
                    await gate.Task;
                }
                finally
                {
                    message = "done";
                }
            }),
            Text = () => message,
        };
        var ends = false;
        var parent = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, _ => ends = true),
            Child = () => child,
            OnAfterRender = _ =>
            {
                if (!ends)
                    return;
                if (fails)
                    gate.TrySetException(error);
                else
                    gate.TrySetResult();
            },
        };
        harness.Show(parent);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Equal(["", "", "done"], child.Renders);
        Assert.Equal(fails ? [error] : [], harness.Unhandled);
        AssertNoFault(harness);
    }

    // Neither renders the other, so the second one's own render is still due as the first one's after-render call ends its
    // task. That render follows the end of the task and shows what the task left, so no other is needed.
    [Fact]
    public void A_task_that_ends_while_the_components_own_render_is_due_does_not_put_it_off()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var message = "";
        var first = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Text = () => state.Current.ToString(),
            OnAfterRender = isFirst =>
            {
                if (!isFirst)
                    gate.TrySetResult();
            },
        };
        var second = new Script
        {
            OnInitialized = component => component.ObserveState(state, async _ =>
            {
                await gate.Task;
                message = " done";
            }),
            Text = () => state.Current + message,
        };
        harness.Show(first, second);

        state.Set(1);
        harness.Pump.RunOne();

        Assert.Equal(["0", "1"], first.Renders);
        Assert.Equal(["0", "1 done"], second.Renders);

        harness.Pump.RunAll();
        Assert.Equal(["0", "1"], first.Renders);
        Assert.Equal(["0", "1 done"], second.Renders);
        AssertNoFault(harness);
    }

    // The second one's own render is still due as its task fails, and it fails too, on the state the task left. Blazor has
    // the task's exception first, and an error boundary then removes the component before that render.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_task_that_fails_while_the_components_own_render_is_due_is_reported_before_that_render(
        bool inErrorBoundary)
    {
        using var harness = new ComponentHarness();
        using var console = new ConsoleOutput();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var error = new ArithmeticException();
        string? row = "row";
        var first = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            OnAfterRender = isFirst =>
            {
                if (!isFirst)
                    gate.TrySetResult();
            },
        };
        var second = new Script
        {
            OnInitialized = component => component.ObserveState(state, async _ =>
            {
                await gate.Task;
                row = null;
                throw error;
            }),
            Text = () => row!.Length.ToString(),
        };
        harness.Show(inErrorBoundary, first, second);

        state.Set(1);
        harness.Pump.RunAll();

        if (inErrorBoundary)
        {
            Assert.Same(error, Assert.Single(harness.Caught));
            Assert.Empty(harness.Unhandled);
        }
        else
        {
            Assert.Equal(2, harness.Unhandled.Count);
            Assert.Same(error, harness.Unhandled[0]);
            Assert.IsType<NullReferenceException>(harness.Unhandled[1]);
        }

        Assert.Equal("", console.Error);
        AssertNoFault(harness);
    }

    // The boundary removes the component as it is given what the task threw, and the component's own render was still due.
    // Blazor would drop a render asked for then, but first ask the closed component's ShouldRender.
    [Fact]
    public void A_component_removed_for_what_its_task_threw_is_not_asked_whether_to_render()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var error = new ArithmeticException();
        var calls = new List<string>();
        var first = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            OnAfterRender = isFirst =>
            {
                if (!isFirst)
                    gate.TrySetResult();
            },
        };
        var second = new Script
        {
            OnInitialized = component => component.ObserveState(state, async _ =>
            {
                await gate.Task;
                throw error;
            }),
            ShouldRender = () =>
            {
                calls.Add("ShouldRender");
                return true;
            },
            OnClosed = () => calls.Add("closed"),
        };
        harness.Show(inErrorBoundary: true, first, second);

        state.Set(1);
        harness.Pump.RunAll();

        Assert.Same(error, Assert.Single(harness.Caught));
        Assert.Equal(["closed"], calls);
        Assert.Empty(harness.Unhandled);
        AssertNoFault(harness);
    }

    // With no error boundary, the component stays as Blazor is given what its task threw. The app's logger, which Blazor
    // gives the error, renders the page again and the component with it, so the component's own due render has nothing
    // left to show. The one the task's end asked for is still to come.
    [Fact]
    public void A_component_rendered_as_Blazor_has_what_its_task_threw_does_not_render_again_in_that_drain()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var error = new ArithmeticException();
        var first = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            OnAfterRender = isFirst =>
            {
                if (!isFirst)
                    gate.TrySetResult();
            },
        };
        var second = new Script
        {
            OnInitialized = component => component.ObserveState(state, async _ =>
            {
                await gate.Task;
                throw error;
            }),
            Text = () => $"{state.Current} {harness.Unhandled.Count}",
        };
        harness.OnUnhandled = harness.RenderParent;
        harness.Show(first, second);

        state.Set(1);
        harness.Pump.RunOne();
        Assert.Same(error, Assert.Single(harness.Unhandled));
        Assert.Equal(["0 0", "1 1"], second.Renders);

        harness.Pump.RunAll();
        Assert.Equal(["0 0", "1 1", "1 1"], second.Renders);
        Assert.Single(harness.Unhandled);
        AssertNoFault(harness);
    }

    // The parent's render has rendered the child, before the parent's after-render call ends the child's task. So the
    // child's own render is no longer due, and the one the task asked for waits for the next drain.
    [Fact]
    public void A_task_that_ends_once_the_parent_has_rendered_the_component_is_shown_in_the_next_drain()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var message = "";
        var child = new Script
        {
            OnInitialized = component => component.ObserveState(state, async _ =>
            {
                await gate.Task;
                message = " done";
            }),
            Text = () => state.Current + message,
        };
        var parent = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            Child = () => child,
            OnAfterRender = isFirst =>
            {
                if (!isFirst)
                    gate.TrySetResult();
            },
        };
        harness.Show(parent);

        state.Set(1);
        harness.Pump.RunOne();
        Assert.Equal(["0", "1"], child.Renders);

        harness.Pump.RunAll();
        Assert.Equal(["0", "1", "1 done"], child.Renders);
        AssertNoFault(harness);
    }

    [Fact]
    public void Tasks_that_end_at_every_drains_end_do_not_keep_a_component_from_rendering()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var first = new Script
        {
            OnInitialized = component => component.ObserveState(state),
            OnAfterRender = isFirst =>
            {
                if (isFirst)
                    return;
                gate.TrySetResult();
                if (state.Current < 5)
                    state.Set(state.Current + 1);
            },
        };
        var second = new Script
        {
            OnInitialized = component => component.ObserveState(state, _ => (gate = new TaskCompletionSource()).Task),
            Text = () => state.Current.ToString(),
        };
        harness.Show(first, second);

        state.Set(1);
        for (var drain = 1; drain <= 4; drain++)
        {
            harness.Pump.RunOne();
            Assert.Equal(drain + 1, second.Renders.Count);
        }

        harness.Pump.RunAll();
        Assert.Equal("5", second.Renders[^1]);
        AssertNoFault(harness);
    }

    [Fact]
    public void A_task_that_had_ended_as_it_was_returned_gives_one_render()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var script = new Script { OnInitialized = component => component.ObserveEvents(events, _ => Task.CompletedTask) };
        harness.Show(script);

        events.Publish(1);
        harness.Pump.RunAll();

        Assert.Equal(2, script.Renders.Count);
        Assert.Equal(1, harness.Pump.Scheduled);
    }

    [Fact]
    public void A_task_that_fails_goes_to_the_error_boundary()
    {
        using var harness = new ComponentHarness();
        var state = new StateSource<int>(0);
        var gate = new TaskCompletionSource();
        var error = new ArithmeticException();
        var closed = 0;
        harness.Show(inErrorBoundary: true, new Script
        {
            OnInitialized = component => component.ObserveState(state, _ => gate.Task),
            OnClosed = () => closed++,
        });

        state.Set(1);
        harness.Pump.RunAll();
        gate.SetException(error);
        Assert.Empty(harness.Caught);
        harness.Pump.RunAll();

        Assert.Same(error, Assert.Single(harness.Caught));
        Assert.Equal(1, closed);
        Assert.Empty(harness.Unhandled);
        AssertNoFault(harness);
    }

    [Fact]
    public void A_cancelled_task_is_ignored_and_its_end_is_rendered()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        using var cancellation = new CancellationTokenSource();
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(
                events, async _ => await UntilCancelled(cancellation.Token)),
            Text = () => cancellation.IsCancellationRequested.ToString(),
        };
        harness.Show(script);
        events.Publish(1);
        harness.Pump.RunAll();
        using var console = new ConsoleOutput();

        cancellation.Cancel();
        harness.Pump.RunAll();

        Assert.Equal(["False", "False", "True"], script.Renders);
        Assert.Empty(harness.Unhandled);
        Assert.Equal("", console.Error);
        AssertNoFault(harness);
    }

    [Fact]
    public void The_disposal_waits_for_no_callback_and_Closed_ends_one_that_listens()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var gate = new TaskCompletionSource();
        var steps = new List<string>();
        var script = new Script
        {
            OnInitialized = component => component.ObserveEvents(events, async value =>
            {
                try
                {
                    await (value == 0 ? gate.Task : UntilCancelled(component.Token));
                }
                finally
                {
                    steps.Add($"{value} ends, closed: {component.Token.IsCancellationRequested}");
                }
            }),
            OnClosed = () => steps.Add("OnClosed"),
        };
        harness.Show(script);
        events.Publish(0);
        events.Publish(1);
        harness.Pump.RunAll();
        using var console = new ConsoleOutput();
        var scheduled = harness.Pump.Scheduled;

        harness.Remove(script);
        Assert.Equal(["1 ends, closed: True", "OnClosed"], steps);
        gate.SetResult();

        Assert.Equal("0 ends, closed: True", steps[^1]);
        // Nothing is asked for: the component is gone.
        Assert.Equal(scheduled, harness.Pump.Scheduled);
        Assert.Equal(2, script.Renders.Count);
        Assert.Empty(harness.Unhandled);
        Assert.Equal("", console.Error);
        AssertNoFault(harness);
    }

    [Fact]
    public void A_task_that_fails_after_the_component_closed_goes_to_standard_error()
    {
        using var harness = new ComponentHarness();
        var events = new EventSource<int>();
        var gate = new TaskCompletionSource();
        var script = new Script { OnInitialized = component => component.ObserveEvents(events, _ => gate.Task) };
        harness.Show(script);
        events.Publish(1);
        harness.Pump.RunAll();
        harness.Remove(script);
        using var console = new ConsoleOutput();

        gate.SetException(new ArithmeticException("private"));
        harness.Pump.RunAll();

        Assert.Equal(LostException + Environment.NewLine, console.Error);
        Assert.Empty(harness.Unhandled);
        AssertNoFault(harness);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_task_leaves_no_unobserved_exception(bool closed)
    {
        using var harness = new ComponentHarness();
        using var console = new ConsoleOutput();
        const string mark = "A_failed_task_leaves_no_unobserved_exception";
        var unobserved = 0;
        void Count(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.InnerExceptions.Any(static exception => exception.Message == mark))
                Interlocked.Increment(ref unobserved);
        }

        TaskScheduler.UnobservedTaskException += Count;
        try
        {
            Fail(harness, closed);
            harness.Pump.RunAll();
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Count;
        }

        Assert.Equal(0, unobserved);
        AssertNoFault(harness);

        // In a method of its own, so that nothing on this stack keeps the task.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Fail(ComponentHarness harness, bool closed)
        {
            var events = new EventSource<int>();
            TaskCompletionSource? gate = new();
            var script = new Script { OnInitialized = component => component.ObserveEvents(events, _ => gate!.Task) };
            harness.Show(script);
            events.Publish(1);
            harness.Pump.RunAll();
            if (closed)
                harness.Remove(script);
            gate.SetException(new ArithmeticException(mark));
            gate = null;
        }
    }

    // Ends inside the cancellation. Task.Delay ends on a thread of the pool, which on desktop .NET is another one.
    private static Task UntilCancelled(CancellationToken cancellation)
    {
        var gate = new TaskCompletionSource();
        cancellation.Register(() => gate.SetCanceled(cancellation));
        return gate.Task;
    }

    private static void AssertNoFault(ComponentHarness harness)
    {
        Assert.Empty(harness.Pump.Faults);
        Assert.Null(harness.Initializer.Loop!.GetFirstFault());
    }
}
