using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>
/// Value code only reads: while an exporter runs code that reads or writes a value, a method's argument reader or a
/// stream's codec, every way into an exporter of the loop is a fault and does nothing. So is every way in from inside
/// the dispatcher's TryPost, which only queues.
/// </summary>
public sealed class ValueCodeTests
{
    private const int Inline = 0;
    private const int Count = 1;

    private const int Take = 0;
    private const int Plain = 1;
    private const int Watch = 2;

    private const string Codec = "a codec";
    private const string Reader = "an argument reader";
    private const string Own = "its own exporter";
    private const string Another = "another screen's exporter";

    private const string Refused =
        "An exporter was used while Oahu was running code that reads or writes a value. That code only reads: it " +
        "must not use Oahu, and must not run a nested run loop.";

    private const string OffThread =
        "An exporter was used on a thread other than its loop's. An exporter is used on the UI thread only.";

    private const string RefusedInsideTryPost =
        "An exporter was used from inside IOahuDispatcher.TryPost. TryPost only queues the action: on the " +
        "dispatcher's thread it must not call into an exporter, or run the run loop. A dispatcher that closes its " +
        "screens as it stops taking work returns false first and disposes their exporters once TryPost has returned, " +
        "or disposes the loop, which it may do inside TryPost.";

    private static readonly byte[] NoValue = [];

    private static readonly string[] Entries =
        ["connects", "subscribes", "unsubscribes", "runs a member", "disposes", "delivers a value"];

    public static TheoryData<string, string, string> Calls()
    {
        var calls = new TheoryData<string, string, string>();
        foreach (var site in new[] { Codec, Reader })
        {
            foreach (var whose in new[] { Own, Another })
            {
                foreach (var entry in Entries)
                {
                    // A codec runs only for an exporter that has its sink, and a second sink is another fault.
                    if (entry == "connects" && site == Codec && whose == Own)
                        continue;

                    calls.Add(site, entry, whose);
                }
            }
        }

        return calls;
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public void A_call_into_an_exporter_from_value_code_is_a_fault_and_does_nothing(string site, string entry, string whose)
    {
        using var host = new LoopHarness();
        var connects = entry == "connects";
        var own = new Screen(connect: !(connects && whose == Own));
        var target = whose == Own ? own : new Screen(connect: !connects);
        var (attempt, nothingHappened, afterwards) = Attempt(host, target, entry);

        if (site == Codec && own.Exporter.SubscribedCount == 0)
            own.Exporter.Subscribe(Inline);
        var subscribed = target.Exporter.SubscribedCount;
        var escaped = Record.Exception(() => RunValueCode(own, site, attempt));

        // The fault is raised where the call was made, and nothing is thrown to the value code or to its caller.
        Assert.Null(escaped);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(Refused, fault.Message);
        Assert.Empty(host.Failures.Failures);
        Assert.Equal(subscribed, target.Exporter.SubscribedCount);
        nothingHappened();

        // The value code ended, so the same exporter is called again without a fault.
        own.Exporter.Run(Plain, NoValue);
        Assert.Contains("Plain", own.ViewModel.Calls);
        Assert.Single(host.Sink.Faults);
        afterwards();
    }

    public static TheoryData<string, string, string> CallsInsideTryPost()
    {
        var calls = new TheoryData<string, string, string>();
        foreach (var entry in Entries)
        {
            foreach (var posted in new[] { "a turn", "work" })
            {
                foreach (var then in new[] { nameof(PostMode.Queues), nameof(PostMode.Refuses), nameof(PostMode.Throws) })
                    calls.Add(entry, posted, then);
            }
        }

        return calls;
    }

    [Theory]
    [MemberData(nameof(CallsInsideTryPost))]
    public void A_call_into_an_exporter_from_inside_the_dispatchers_TryPost_is_a_fault_and_does_nothing(
        string entry,
        string posted,
        string then)
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: entry != "connects");
        var (attempt, nothingHappened, afterwards) = Attempt(host, screen, entry);
        var log = new List<string>();

        // The dispatcher's TryPost calls into the exporter, and then queues the action, refuses it, or throws.
        host.Dispatcher.Mode = Enum.Parse<PostMode>(then);
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            attempt();
        };
        var subscribed = screen.Exporter.SubscribedCount;
        var escaped = Record.Exception(() =>
        {
            if (posted == "a turn")
                host.Loop.Enqueue(new LoggingEntry("entry", log));
            else
                host.Loop.Post(() => log.Add("work"));
        });

        // The fault is raised where the call was made, and nothing is thrown to the dispatcher or to what posted.
        Assert.Null(escaped);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(RefusedInsideTryPost, fault.Message);
        Assert.Empty(host.Failures.Failures);
        Assert.Equal(subscribed, screen.Exporter.SubscribedCount);
        nothingHappened();
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal(then != nameof(PostMode.Queues), host.Loop.IsStopped);
        host.Dispatcher.RunPosted();
        Assert.Empty(log);

        // TryPost has returned, so the same exporter is called again without a fault.
        screen.Exporter.Run(Plain, NoValue);
        Assert.Contains("Plain", screen.ViewModel.Calls);
        Assert.Single(host.Sink.Faults);
        afterwards();
    }

    // What a call into an exporter attempts, how the test sees afterwards that it did nothing, and what the test checks
    // once the call is allowed again.
    private static (Action Attempt, Action NothingHappened, Action Afterwards) Attempt(
        LoopHarness host,
        Screen target,
        string entry)
    {
        Action attempt;
        Action nothingHappened;
        Action afterwards = () => { };
        switch (entry)
        {
            case "connects":
                attempt = () => target.Exporter.Connect(target.Sink);
                nothingHappened = () => { };
                afterwards = () =>
                {
                    // Still without its sink.
                    target.Exporter.Subscribe(Count);
                    Assert.Equal(2, host.Sink.Faults.Count);
                    Assert.Equal("The exporter has no sink yet. Connect it before subscribing.", host.Sink.Faults[1].Message);
                };
                break;
            case "subscribes":
                attempt = () => target.Exporter.Subscribe(Count);
                nothingHappened = () => Assert.Empty(target.Sink.Ints(Count));
                break;
            case "unsubscribes":
                target.Exporter.Subscribe(Inline);
                attempt = () => target.Exporter.Unsubscribe(Inline);
                nothingHappened = () => Assert.True(target.ViewModel.Stream.IsObserved);
                afterwards = () =>
                {
                    target.ViewModel.Stream.Send(5);
                    Assert.Contains(5, target.Sink.Ints(Inline));
                };
                break;
            case "runs a member":
                attempt = () => target.Exporter.Run(Plain, NoValue);
                nothingHappened = () => Assert.DoesNotContain("Plain", target.ViewModel.Calls);
                break;
            case "disposes":
                target.Exporter.Subscribe(Inline);
                target.Exporter.Run(Watch, NoValue);
                var token = Assert.Single(target.ViewModel.Tokens);
                attempt = target.Exporter.Dispose;
                nothingHappened = () =>
                {
                    Assert.True(target.ViewModel.Stream.IsObserved);
                    Assert.False(token.IsCancellationRequested);
                };
                afterwards = () =>
                {
                    // A dispose from where it is allowed ends everything, as if the first had not been tried.
                    target.Exporter.Dispose();
                    Assert.Equal(0, target.Exporter.SubscribedCount);
                    Assert.False(target.ViewModel.Stream.IsObserved);
                    Assert.True(token.IsCancellationRequested);
                };
                break;
            case "delivers a value":
                target.Exporter.Subscribe(Inline);
                attempt = () => target.ViewModel.Stream.Send(99);
                nothingHappened = () => Assert.DoesNotContain(99, target.Sink.Ints(Inline));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(entry));
        }

        return (attempt, nothingHappened, afterwards);
    }

    [Theory]
    [InlineData(Codec)]
    [InlineData(Reader)]
    [InlineData("an argument reader, of bytes that are not the value")]
    public void Value_code_that_throws_has_ended_and_the_exporter_is_called_again_without_a_fault(string site)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        var thrown = new InvalidOperationException("The value code broke.");

        switch (site)
        {
            case Codec:
                screen.Exporter.Writing = () => throw thrown;
                screen.ViewModel.Stream.Send(3);
                Assert.Same(thrown, Assert.Single(host.Sink.Faults));
                Assert.Empty(screen.Sink.Ints(Inline));
                break;
            case Reader:
                screen.Exporter.Reading = () => throw thrown;
                screen.Exporter.Run(Take, IntBytes(3));
                Assert.Same(thrown, Assert.Single(host.Sink.Faults));
                Assert.Empty(screen.ViewModel.Calls);
                break;
            default:
                screen.Exporter.Run(Take, NoValue);
                Assert.IsType<OahuFormatException>(Assert.Single(host.Sink.Faults).InnerException);
                Assert.Empty(screen.ViewModel.Calls);
                break;
        }

        screen.Exporter.Writing = null;
        screen.Exporter.Reading = null;
        screen.Exporter.Run(Plain, NoValue);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Stream.Send(4);

        Assert.Contains("Plain", screen.ViewModel.Calls);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal([4], screen.Sink.Ints(Inline));
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void The_screen_calls_in_as_it_receives_the_message_a_codec_wrote()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Sink.OnReceive = Once(() =>
        {
            screen.Exporter.Run(Plain, NoValue);
            screen.Exporter.Subscribe(Count);
            screen.Exporter.Unsubscribe(Inline);
        });

        screen.ViewModel.Stream.Send(3);

        Assert.Equal(["Plain"], screen.ViewModel.Calls);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.False(screen.ViewModel.Stream.IsObserved);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_method_calls_in_once_its_argument_has_read()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.ViewModel.Taking = Once(() =>
        {
            screen.Exporter.Run(Plain, NoValue);
            screen.Exporter.Subscribe(Count);
            screen.ViewModel.Stream.Send(3);
            screen.Exporter.Unsubscribe(Inline);
        });

        screen.Exporter.Run(Take, IntBytes(7));

        Assert.Equal(["Take:7", "Plain"], screen.ViewModel.Calls);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal([3], screen.Sink.Ints(Inline));
        Assert.False(screen.ViewModel.Stream.IsObserved);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Value_code_that_starts_inside_value_code_does_not_end_it_early()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // Value code runs inside a turn or a native call: here, a message handed out.
        host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
        {
            using (host.Loop.EnterValueCode())
            {
            }

            // The outer one is still running.
            screen.Exporter.Run(Plain, NoValue);
            Assert.Empty(screen.ViewModel.Calls);
            Assert.Equal(Refused, Assert.Single(host.Sink.Faults).Message);
        }

        host.Loop.ExitNativeCall(drain: false);
        screen.Exporter.Run(Plain, NoValue);
        Assert.Equal(["Plain"], screen.ViewModel.Calls);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData(Codec)]
    [InlineData(Reader)]
    public void A_call_from_another_thread_while_value_code_runs_is_the_fault_of_the_thread(string site)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);

        RunValueCode(screen, site, () => OtherThread.Run(() => screen.Exporter.Run(Plain, NoValue)));

        // The thread is checked first: the mark of value code is the loop thread's, and no other thread reads it.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith("An exporter was used on a thread other than its loop's.", fault.Message);
        Assert.DoesNotContain("Plain", screen.ViewModel.Calls);
    }

    [Theory]
    [InlineData("on another thread")]
    [InlineData(Codec)]
    [InlineData(Reader)]
    [InlineData("inside TryPost")]
    public void A_second_dispose_where_a_call_is_refused_is_a_fault_as_the_first_would_be(string site)
    {
        using var host = new LoopHarness();
        var other = new Screen();
        var target = new Screen();
        target.Exporter.Dispose();
        Assert.Empty(host.Sink.Faults);

        switch (site)
        {
            case "on another thread":
                OtherThread.Run(target.Exporter.Dispose);
                break;
            case "inside TryPost":
                host.Dispatcher.BeforePost = () =>
                {
                    host.Dispatcher.BeforePost = null;
                    target.Exporter.Dispose();
                };
                host.Loop.Post(() => { });
                break;
            default:
                if (site == Codec)
                    other.Exporter.Subscribe(Inline);
                RunValueCode(other, site, target.Exporter.Dispose);
                break;
        }

        // The caller is checked before the exporter is found disposed, as every way in checks it first.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        var expected = site switch
        {
            "on another thread" => OffThread,
            "inside TryPost" => RefusedInsideTryPost,
            _ => Refused,
        };
        Assert.Equal(expected, fault.Message);
    }

    [Theory]
    [InlineData("after the first")]
    [InlineData("while the first ends a stream")]
    public void A_second_dispose_where_a_call_is_allowed_does_nothing(string when)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Run(Watch, NoValue);
        var observedAtCancel = new List<bool>();
        Assert.Single(screen.ViewModel.Tokens).Register(() => observedAtCancel.Add(screen.ViewModel.Stream.IsObserved));
        if (when == "while the first ends a stream")
            screen.ViewModel.Stream.Unsubscribing = screen.Exporter.Dispose;

        screen.Exporter.Dispose();
        if (when == "after the first")
            screen.Exporter.Dispose();

        // The token is cancelled once, by the first, after it has ended every stream.
        Assert.Equal([false], observedAtCancel);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_call_from_another_thread_while_the_loops_thread_is_inside_TryPost_is_the_fault_of_the_thread()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        host.Dispatcher.BeforePost = () =>
        {
            host.Dispatcher.BeforePost = null;
            OtherThread.Run(() => screen.Exporter.Run(Plain, NoValue));
        };

        host.Loop.Post(() => { });

        // The thread is checked first: the flag for TryPost is the loop thread's, and no other thread reads it.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith("An exporter was used on a thread other than its loop's.", fault.Message);
        Assert.DoesNotContain("Plain", screen.ViewModel.Calls);
    }

    [Fact]
    public void Posted_work_that_a_codec_reaches_by_pumping_the_run_loop_in_a_turn_waits_for_the_turn_to_end()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        var ran = false;
        bool? ranInside = null;
        screen.ViewModel.Count.Set(2);
        host.Loop.Post(() => ran = true);
        screen.Exporter.Writing = Once(() =>
        {
            host.Dispatcher.RunPosted();
            ranInside = ran;
        });
        int? postedAsReceived = null;
        screen.Sink.OnReceive = Once(() => postedAsReceived = host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();

        // The end of the codec posted nothing again: the turn it is inside has not ended.
        Assert.Equal(0, postedAsReceived);

        // Value code is a run: what the dispatcher reaches while it runs waits, as it does for any pump in a turn.
        Assert.False(ranInside);
        Assert.True(ran);
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_that_a_reader_reaches_by_pumping_the_run_loop_waits_and_is_delivered_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);
        List<int>? sentInside = null;
        screen.Exporter.Reading = Once(() =>
        {
            host.Dispatcher.RunPosted();
            sentInside = screen.Sink.Ints(Count);
        });

        screen.Exporter.Run(Take, IntBytes(3));

        // The posted turn delivers nothing inside the reader. The call's drain delivers it.
        Assert.Equal([1], sentInside);
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Equal(["Take:3"], screen.ViewModel.Calls);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_turn_that_a_codec_reaches_by_pumping_in_a_replay_waits_for_the_drain_of_the_call_that_subscribes()
    {
        using var host = new LoopHarness();
        var other = new Screen();
        other.Exporter.Subscribe(Count);
        var screen = new Screen();

        // Changed after every call that would drain it, so its turn is still posted when the codec pumps.
        other.ViewModel.Count.Set(2);
        List<int>? sentInside = null;
        screen.Exporter.Writing = Once(() =>
        {
            host.Dispatcher.RunPosted();
            sentInside = other.Sink.Ints(Count);
        });

        screen.Exporter.Subscribe(Count);

        Assert.Equal([1], sentInside);
        Assert.Equal([1, 2], other.Sink.Ints(Count));
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_a_codec_reaches_by_pumping_outside_any_turn_or_call_waits_and_is_posted_again()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);
        var ran = false;
        host.Loop.Post(() => ran = true);
        bool? ranInside = null;
        List<int>? sentInside = null;
        screen.Exporter.Writing = Once(() =>
        {
            host.Dispatcher.RunPosted();
            ranInside = ran;
            sentInside = screen.Sink.Ints(Count);
        });

        // The stream is not Oahu's own: it delivers here, where no turn runs and no call is in progress.
        screen.ViewModel.Stream.Send(3);

        // Neither the turn nor the work ran inside the codec. The message is handed over, and then both are posted
        // again: the codec is part of the message, and it is the end of the message that posts them.
        Assert.False(ranInside);
        Assert.Equal([1], sentInside);
        Assert.Equal([3], screen.Sink.Ints(Inline));
        Assert.False(ran);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal(2, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();
        Assert.True(ran);
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_codec_that_pumps_outside_any_turn_or_call_and_then_throws_leaves_nothing_to_run()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);
        var ran = false;
        host.Loop.Post(() => ran = true);
        var thrown = new InvalidOperationException("The codec broke.");
        screen.Exporter.Writing = Once(() =>
        {
            host.Dispatcher.RunPosted();
            throw thrown;
        });

        screen.ViewModel.Stream.Send(3);

        // What the codec threw is the fault. A loop that has faulted delivers nothing and runs no posted work, so what
        // waited is dropped: the turn and the work that the end of the message posted again find the loop ended.
        Assert.Same(thrown, Assert.Single(host.Sink.Faults));
        host.Dispatcher.RunPosted();
        Assert.False(ran);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Empty(screen.Sink.Ints(Inline));
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Single(host.Sink.Faults);
    }

    [Theory]
    [InlineData("disposes the exporter")]
    [InlineData("unsubscribes the stream")]
    [InlineData("has the stream send a newer value")]
    [InlineData("sets a state the screen watches")]
    public void A_dispatcher_given_what_a_codec_made_wait_is_given_it_after_the_message_and_may_change_only_a_source(string does)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Subscribe(Count);
        host.Loop.Post(() => { });
        var log = new List<string>();
        var armed = false;
        host.Dispatcher.BeforePost = () =>
        {
            if (!armed)
                return;

            armed = false;
            log.Add(does);
            switch (does)
            {
                case "disposes the exporter":
                    screen.Exporter.Dispose();
                    break;
                case "unsubscribes the stream":
                    screen.Exporter.Unsubscribe(Inline);
                    break;
                case "has the stream send a newer value":
                    // The stream is not Oahu's own: it delivers to the exporter during the call that sends.
                    screen.ViewModel.Stream.Send(4);
                    break;
                default:
                    screen.ViewModel.Count.Set(2);
                    break;
            }
        };
        screen.Exporter.Writing = Once(() =>
        {
            // The posted work arrives and waits. The loop posts it again, and the dispatcher's TryPost is code of the
            // app: this one changes the screen whose message is in progress.
            host.Dispatcher.RunPosted();
            armed = true;
        });
        screen.Sink.OnReceive = () => log.Add("received");

        screen.ViewModel.Stream.Send(3);

        // Nothing of the app runs between the codec and the screen: the post comes once the screen has the message.
        Assert.Equal(["received", does], log);
        Assert.Equal([3], screen.Sink.Ints(Inline));
        if (does == "sets a state the screen watches")
        {
            // A source changed inside TryPost queues, and the screen has the value in a later turn.
            Assert.Empty(host.Sink.Faults);
            host.Dispatcher.RunPosted();
            Assert.Equal([1, 2], screen.Sink.Ints(Count));
            Assert.Empty(host.Sink.Faults);
            return;
        }

        // TryPost only queues: a call into an exporter from inside it is a fault, made where the call was, and does
        // nothing. The stream is still subscribed, and the value sent there did not reach the screen.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(RefusedInsideTryPost, fault.Message);
        Assert.True(screen.ViewModel.Stream.IsObserved);
        Assert.Equal(2, screen.Exporter.SubscribedCount);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData("the codec")]
    [InlineData("the sink")]
    public void A_message_that_throws_after_a_turn_waited_is_a_fault_before_the_dispatcher_is_given_anything(string thrower)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);
        var log = new List<string>();
        var armed = false;
        host.Dispatcher.BeforePost = () =>
        {
            if (!armed)
                return;

            // A dispatcher whose TryPost is code of the app: this one has the screen call in, and that call drains.
            armed = false;
            log.Add("the dispatcher is given a post");
            screen.Exporter.Run(Take, IntBytes(7));
        };
        var broken = new InvalidOperationException("The message broke.");
        if (thrower == "the codec")
        {
            screen.Exporter.Writing = Once(() =>
            {
                // The turn for the count arrives in the codec, and waits. Then the codec fails.
                host.Dispatcher.RunPosted();
                armed = true;
                throw broken;
            });
        }
        else
        {
            screen.Sink.OnReceive = Once(() =>
            {
                // The screen calls in as it receives, and the turn arrives in that call's reader, and waits. Then
                // the screen fails.
                screen.Exporter.Reading = Once(host.Dispatcher.RunPosted);
                screen.Exporter.Run(Take, IntBytes(7));
                armed = true;
                throw broken;
            });
        }

        host.Sink.Handling = () => log.Add("the sink has the fault");

        screen.ViewModel.Stream.Send(3);

        // The fault is raised while the message is still in progress, so its end finds the loop faulted and drops
        // what waited. Nothing is posted, and nothing more reaches the screen before the app ends.
        Assert.Equal(["the sink has the fault"], log);
        Assert.Same(broken, Assert.Single(host.Sink.Faults));
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal(0, host.Loop.QueuedCount);
    }

    [Fact]
    public void A_turn_that_a_reader_reaches_while_the_screen_receives_a_message_sent_outside_any_turn_is_posted_again()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        screen.Exporter.Subscribe(Count);
        screen.ViewModel.Count.Set(2);
        screen.Exporter.Reading = Once(host.Dispatcher.RunPosted);
        screen.Sink.OnReceive = Once(() => screen.Exporter.Run(Take, IntBytes(7)));

        screen.ViewModel.Stream.Send(3);

        // A message handed over outside a run has no drain after it, so the turn is posted again when its call ends.
        Assert.Equal(["Take:7"], screen.ViewModel.Calls);
        Assert.Equal([1], screen.Sink.Ints(Count));
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();
        Assert.Equal([1, 2], screen.Sink.Ints(Count));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void Value_code_posts_nothing_again_and_the_end_of_the_message_it_is_part_of_does()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        source.Set(2);
        var ran = false;
        host.Loop.Post(() => ran = true);

        // A message handed out, as Send brackets it: the codec first, then the screen.
        host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
        {
            using (host.Loop.EnterValueCode())
                host.Dispatcher.RunPosted();

            Assert.Equal(0, host.Dispatcher.PostedCount);
        }

        // The value code has ended and the message has not: the end of value code releases nothing.
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.False(ran);
        Assert.Equal([1], observer.Values);

        host.Loop.ExitNativeCall(drain: false);
        Assert.Equal(2, host.Dispatcher.PostedCount);
        Assert.False(ran);
        Assert.Equal([1], observer.Values);

        host.Dispatcher.RunPosted();
        Assert.True(ran);
        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_end_of_a_message_on_a_loop_that_another_thread_stopped_in_its_value_code_posts_nothing_and_drops_what_is_queued()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        using var subscription = source.Subscribe(new RecordingObserver<int>());
        source.Set(2);

        host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
        {
            // The posted turn arrives and waits, and then a worker stops the loop.
            host.Dispatcher.RunPosted();
            host.StopOnAWorker();
        }

        // The end of value code does nothing but end it.
        Assert.Equal(1, host.Loop.QueuedCount);

        // The end of the call drops the queue, and posts nothing.
        host.Loop.ExitNativeCall(drain: false);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void The_end_of_value_code_inside_a_native_call_leaves_what_waited_to_the_end_of_the_call()
    {
        using var host = new LoopHarness();
        var source = new StateSource<int>(1);
        var observer = new RecordingObserver<int>();
        using var subscription = source.Subscribe(observer);
        source.Set(2);
        var ran = false;
        host.Loop.Post(() => ran = true);

        var outermost = host.Loop.EnterNativeCall();
        using (host.Loop.EnterValueCode())
            host.Dispatcher.RunPosted();

        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([1], observer.Values);

        // The call's drain delivers what the turn would have, and the work is posted again.
        host.Loop.ExitNativeCall(outermost);
        Assert.Equal([1, 2], observer.Values);
        Assert.False(ran);
        Assert.Equal(1, host.Dispatcher.PostedCount);

        host.Dispatcher.RunPosted();
        Assert.True(ran);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(Codec)]
    [InlineData(Reader)]
    public void A_fault_sink_that_calls_in_as_it_is_told_of_the_refused_call_is_refused_too(string site)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        host.Sink.Handling = Once(() => screen.Exporter.Run(Plain, NoValue));

        RunValueCode(screen, site, () => screen.Exporter.Unsubscribe(Inline));

        // The sink is told inside the value code, so its call is one more of the same, and the last.
        Assert.Equal([Refused, Refused], host.Sink.Faults.Select(fault => fault.Message));
        Assert.DoesNotContain("Plain", screen.ViewModel.Calls);
        Assert.True(screen.ViewModel.Stream.IsObserved);
        Assert.Empty(host.FailFasts);
    }

    [Theory]
    [InlineData(Codec)]
    [InlineData(Reader)]
    public void A_fault_sink_that_throws_as_it_is_told_of_the_refused_call_throws_nothing_into_the_value_code(string site)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        host.Sink.Handling = () => throw new InvalidOperationException("The sink broke.");
        Exception? reachedTheValueCode = null;

        var escaped = Record.Exception(() => RunValueCode(
            screen,
            site,
            () => reachedTheValueCode = Record.Exception(() => screen.Exporter.Unsubscribe(Inline))));

        // The loop ends the process itself for a sink that throws. The test's loop only records that.
        Assert.Null(escaped);
        Assert.Null(reachedTheValueCode);
        Assert.Single(host.FailFasts);
        Assert.True(screen.ViewModel.Stream.IsObserved);
    }

    [Theory]
    [InlineData(Codec)]
    [InlineData(Reader)]
    public void A_fault_sink_that_disposes_the_loop_as_it_is_told_of_the_refused_call_leaves_the_value_code_to_finish(string site)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Inline);
        host.Sink.Handling = Once(host.Loop.Dispose);

        var escaped = Record.Exception(() => RunValueCode(screen, site, () => screen.Exporter.Unsubscribe(Inline)));

        Assert.Null(escaped);
        Assert.Equal(Refused, Assert.Single(host.Sink.Faults).Message);
        Assert.Empty(host.FailFasts);
        Assert.True(screen.ViewModel.Stream.IsObserved);
    }

    // Runs the action once inside the screen's value code: its codec, as it writes a value the stream sends, or the
    // reader of its member's argument.
    private static void RunValueCode(Screen screen, string site, Action action)
    {
        if (site == Codec)
        {
            screen.Exporter.Writing = Once(action);
            screen.ViewModel.Stream.Send(3);
            Assert.Contains(3, screen.Sink.Ints(Inline));
        }
        else
        {
            screen.Exporter.Reading = Once(action);
            screen.Exporter.Run(Take, IntBytes(3));
            Assert.Contains("Take:3", screen.ViewModel.Calls);
        }
    }

    private static Action Once(Action action)
    {
        var ran = false;
        return () =>
        {
            if (ran)
                return;

            ran = true;
            action();
        };
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private sealed class Screen
    {
        public Screen(bool connect = true)
        {
            Exporter = new SampleExporter(ViewModel);
            if (connect)
                Exporter.Connect(Sink);
        }

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public SampleExporter Exporter { get; }
    }

    private sealed class ViewModel
    {
        public InlineStream Stream { get; } = new();

        public StateSource<int> Count { get; } = new(1);

        public List<string> Calls { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Action? Taking { get; set; }

        public void Take(int value)
        {
            Calls.Add("Take:" + value);
            Taking?.Invoke();
        }

        public void Plain() => Calls.Add(nameof(Plain));

        public Task Watch(CancellationToken closing)
        {
            Tokens.Add(closing);
            return new TaskCompletionSource().Task;
        }
    }

    // A stream that is not Oahu's own: it delivers during the call that sends, outside any turn.
    private sealed class InlineStream : IObservable<int>
    {
        private IObserver<int>? _observer;

        public bool IsObserved => _observer is not null;

        /// <summary>Runs as a subscription is disposed, before it ends.</summary>
        public Action? Unsubscribing { get; set; }

        public IDisposable Subscribe(IObserver<int> observer)
        {
            _observer = observer;
            return new Unsubscriber(this);
        }

        public void Send(int value) => _observer?.OnNext(value);

        private sealed class Unsubscriber(InlineStream stream) : IDisposable
        {
            public void Dispose()
            {
                stream.Unsubscribing?.Invoke();
                stream._observer = null;
            }
        }
    }

    private sealed class SampleExporter(ViewModel viewModel) : OahuExporter("ValueCodeViewModel", 0x56414C5545434F44UL)
    {
        /// <summary>Runs inside the codec of each stream, before it writes the value.</summary>
        public Action? Writing { get; set; }

        /// <summary>Runs inside the reader of member <see cref="Take"/>, before it reads the value.</summary>
        public Action? Reading { get; set; }

        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Inline => Forward(stream, viewModel.Stream, Write),
            Count => Forward(stream, viewModel.Count, Write),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case Take:
                    Call(
                        argument,
                        (ref OahuReader reader) =>
                        {
                            Reading?.Invoke();
                            return reader.ReadInt();
                        },
                        viewModel.Take);
                    break;
                case Plain:
                    Call(argument, viewModel.Plain);
                    break;
                case Watch:
                    CallTask(argument, viewModel.Watch);
                    break;
                default:
                    break;
            }
        }

        private void Write(OahuWriter writer, int value)
        {
            Writing?.Invoke();
            writer.WriteInt(value);
        }
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

        public Action? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            Messages.Add((stream, message.ToArray()));
            OnReceive?.Invoke();
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

        public List<int> Ints(int stream) =>
            [.. Messages.Where(message => message.Stream == stream).Select(message => new OahuReader(message.Bytes).ReadInt())];
    }
}
