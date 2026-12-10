using Xunit;

namespace AdamE.Oahu.Tests.Loop;

/// <summary>
/// The helper that makes a loop on a thread of its own: what that thread throws reaches the test, on the test's thread.
/// </summary>
public sealed class LoopElsewhereTests
{
    [Fact]
    public void What_the_thread_throws_as_it_makes_the_loop_is_thrown_to_the_test()
    {
        var ran = false;

        var thrown = Record.Exception(() => new LoopElsewhere(
            static () => throw new InvalidOperationException("The loop was not made."),
            () => ran = true));

        Assert.Equal("The loop was not made.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.False(ran);
    }

    [Fact]
    public void What_the_thread_throws_running_what_it_was_given_is_thrown_to_the_test_after_the_loop_is_ended_there()
    {
        LoopHarness? made = null;

        var thrown = Record.Exception(() => new LoopElsewhere(
            () =>
            {
                made = new LoopHarness();
                return made;
            },
            static () => throw new InvalidOperationException("The test's code broke.")));

        Assert.Equal("The test's code broke.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.False(made!.Loop.TakesWork);
    }

    [Fact]
    public void When_the_thread_throws_running_what_it_was_given_and_again_disposing_the_loop_both_are_thrown_to_the_test()
    {
        LoopHarness? made = null;

        var thrown = Record.Exception(() => new LoopElsewhere(
            () =>
            {
                made = new LoopHarness { Disposing = static () => throw new InvalidOperationException("The end broke.") };
                return made;
            },
            static () => throw new InvalidOperationException("The test's code broke.")));

        var both = Assert.IsType<AggregateException>(thrown);
        Assert.Equal(["The test's code broke.", "The end broke."], both.InnerExceptions.Select(inner => inner.Message));
        Assert.False(made!.Loop.TakesWork);
    }

    [Fact]
    public void What_the_thread_throws_as_it_disposes_the_loop_is_thrown_to_the_test_once()
    {
        var elsewhere = new LoopElsewhere(static () => { });
        elsewhere.Harness.Disposing = static () => throw new InvalidOperationException("The end broke.");

        var thrown = Record.Exception(elsewhere.Dispose);

        Assert.Equal("The end broke.", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.False(elsewhere.Harness.Loop.TakesWork);
        Assert.Null(Record.Exception(elsewhere.Dispose));
    }
}
