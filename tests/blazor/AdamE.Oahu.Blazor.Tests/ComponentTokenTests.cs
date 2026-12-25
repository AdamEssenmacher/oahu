using Xunit;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>The token of an <see cref="OahuComponent"/>, which its disposal cancels.</summary>
public sealed class ComponentTokenTests
{
    [Fact]
    public void The_token_is_cancelled_after_the_unsubscribes_and_before_the_hook()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        CancellationToken token = default;
        var first = new StubState { OnUnsubscribe = () => steps.Add("first, cancelled " + token.IsCancellationRequested) };
        var second = new StubState { OnUnsubscribe = () => steps.Add("second, cancelled " + token.IsCancellationRequested) };
        var script = new Script
        {
            OnInitialized = component =>
            {
                token = component.Token;
                token.Register(() => steps.Add("token"));
                component.ObserveState(first);
                component.ObserveState(second);
            },
            OnClosed = () => steps.Add("closed, cancelled " + token.IsCancellationRequested),
        };
        harness.Show(script);
        Assert.False(token.IsCancellationRequested);
        Assert.Equal(token, script.Component!.Token);

        harness.Remove(script);

        Assert.Equal(
            ["first, cancelled False", "second, cancelled False", "token", "closed, cancelled True"], steps);
        Assert.Equal(token, script.Component.Token);
    }

    [Fact]
    public void The_token_waits_for_the_handle_of_a_Subscribe_that_disposal_interrupted()
    {
        using var harness = new ComponentHarness();
        var steps = new List<string>();
        ScriptedComponent? component = null;
        var stub = new StubState
        {
            OnSubscribe = observer => _ = component!.DisposeAsync(),
            OnUnsubscribe = () => steps.Add("late"),
        };
        harness.Show(new Script
        {
            OnInitialized = created =>
            {
                component = created;
                created.Token.Register(() => steps.Add("token"));
                created.ObserveState(stub);
            },
            OnClosed = () => steps.Add("closed"),
        });

        Assert.Equal(["late", "token", "closed"], steps);
    }

    [Fact]
    public void What_the_token_s_callbacks_throw_is_collected_and_the_hook_runs()
    {
        using var harness = new ComponentHarness();
        Exception[] thrown = [new ArithmeticException(), new NotSupportedException(), new TimeoutException(), new IOException()];
        var stub = new StubState { OnUnsubscribe = () => throw thrown[0] };
        var script = new Script
        {
            OnInitialized = component =>
            {
                component.ObserveState(stub);
                // The callbacks run newest first.
                component.Token.Register(() => throw thrown[2]);
                component.Token.Register(() => throw thrown[1]);
            },
            OnClosed = () => throw thrown[3],
        };
        harness.Show(script);

        harness.Remove(script);

        var together = Assert.IsType<AggregateException>(Assert.Single(harness.Unhandled));
        Assert.Equal(thrown, together.InnerExceptions);
    }

    [Fact]
    public async Task What_one_token_callback_throws_leaves_the_disposal_as_itself()
    {
        using var harness = new ComponentHarness();
        var thrown = new ArithmeticException();
        var closed = 0;
        var script = new Script
        {
            OnInitialized = component => component.Token.Register(() => throw thrown),
            OnClosed = () => closed++,
        };
        harness.Show(script);

        var left = await Assert.ThrowsAsync<ArithmeticException>(
            () => script.Component!.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        Assert.Same(thrown, left);
        Assert.Equal(1, closed);
    }

    // A token of the component's own source is never equal to this one, which .NET keeps for all.
    [Fact]
    public void Read_first_after_disposal_the_token_is_cancelled_and_has_no_source()
    {
        using var harness = new ComponentHarness();
        var script = new Script();
        harness.Show(script);

        harness.Remove(script);

        Assert.True(script.Component!.Token.IsCancellationRequested);
        Assert.Equal(new CancellationToken(canceled: true), script.Component.Token);
    }

    [Fact]
    public void The_token_can_be_registered_on_after_disposal()
    {
        using var harness = new ComponentHarness();
        CancellationToken token = default;
        var script = new Script { OnInitialized = component => token = component.Token };
        harness.Show(script);
        harness.Remove(script);
        var ran = 0;

        token.Register(() => ran++);

        Assert.Equal(1, ran);
        // Throws when the source has been disposed.
        Assert.True(token.WaitHandle.WaitOne(0));
    }

    [Fact]
    public async Task A_call_given_the_token_is_cancelled_when_the_component_is_removed()
    {
        using var harness = new ComponentHarness();
        Task? call = null;
        var script = new Script
        {
            OnInitialized = component =>
                call = Task.Delay(Timeout.InfiniteTimeSpan, component.Token),
        };
        harness.Show(script);
        Assert.False(call!.IsCompleted);

        harness.Remove(script);

        // Without the limit, a token that is never cancelled would hang the test.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Empty(harness.Unhandled);
    }
}
