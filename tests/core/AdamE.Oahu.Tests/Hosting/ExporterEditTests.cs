using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Tests.Sources;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Hosting;

/// <summary>The edits a screen makes: proposing a value, the failures of an edit, and the check of its settlement.</summary>
public sealed class ExporterEditTests
{
    private const int Title = 0;
    private const int Custom = 1;
    private const int Ratio = 2;
    private const int Plain = 3;
    private const int Touchies = 4;
    private const int Fresh = 5;
    private const int Names = 6;
    private const int Unset = 7;
    private const int Rows = 8;
    private const int Mixed = 9;
    private const int NegativeCustom = -9;
    private const int NegativePlain = -8;
    private const int NegativeNames = -7;
    private const int NegativeUnset = -6;

    private const int EditTitle = 0;
    private const int EditCustom = 1;
    private const int EditRatio = 2;
    private const int EditCustomAsPlain = 3;
    private const int EditTouchies = 4;
    private const int EditNegativeCustom = 5;
    private const int EditCustomAsNegativePlain = 6;
    private const int EditFresh = 7;
    private const int EditNames = 8;
    private const int EditUnset = 9;
    private const int EditNegativeNames = 10;
    private const int EditNegativeUnset = 11;
    private const int EditCustomAsRows = 12;
    private const int EditCustomWithoutReader = 13;

    private const int EditMixedInt = 14;
    private const int EditMixedString = 15;

    private const string LateMessage = "The edit of stream 1 of EditsViewModel returned before its value settled";

    [Fact]
    public void An_accepted_edit_reaches_the_screen_before_the_call_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);

        screen.Exporter.Run(EditTitle, StringBytes("Plan"));

        Assert.Equal("Plan", screen.ViewModel.Title.Current);
        Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void Edits_made_while_creating_a_screen_reach_its_sink_before_creation_returns()
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var provider = new TestScreenProvider(() => screen.Exporter.ContractHash, exporter =>
        {
            exporter.Connect(screen.Sink);
            exporter.Subscribe(Title);
            exporter.Run(EditTitle, StringBytes("Plan"));
            Assert.Equal([""], screen.Sink.Strings(Title));
            return screen.Sink;
        });

        Assert.Same(screen.Sink, screen.Exporter.CreateScreen(provider));
        Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void Edits_made_while_creating_a_screen_with_a_change_waiting_reach_its_sink_in_the_next_turn_after_that_change()
    {
        using var host = new LoopHarness();
        var log = new List<string>();
        var earlier = new StateSource<int>(0);
        using var subscription = earlier.Subscribe(new RecordingObserver<int>(then: value => log.Add($"earlier {value}")));
        var screen = new Screen(connect: false);
        using var titles = screen.ViewModel.Title.Subscribe(new RecordingObserver<string>(then: value => log.Add($"title {value}")));
        var provider = new TestScreenProvider(() => screen.Exporter.ContractHash, exporter =>
        {
            exporter.Connect(screen.Sink);
            exporter.Subscribe(Title);
            exporter.Run(EditTitle, StringBytes("Plan"));
            return screen.Sink;
        });
        log.Clear();

        earlier.Set(1);
        screen.Exporter.CreateScreen(provider);

        Assert.Empty(log);
        Assert.Equal([""], screen.Sink.Strings(Title));
        host.Dispatcher.RunPosted();
        Assert.Equal(["earlier 1", "title Plan"], log);
        Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
        AssertNothingWentWrong(host);
    }

    // Only the drain at the end of the creation is skipped. A provider that runs a nested run loop reaches the posted turn,
    // which delivers inside the creation; what changes after that waits for another turn.
    [Fact]
    public void A_nested_run_loop_during_creation_can_run_the_turn_that_a_waiting_change_posted()
    {
        using var host = new LoopHarness();
        var earlier = new StateSource<int>(0);
        var observer = new RecordingObserver<int>();
        using var subscription = earlier.Subscribe(observer);
        var screen = new Screen(connect: false);
        int[] duringCreation = [];
        var provider = new TestScreenProvider(() => screen.Exporter.ContractHash, exporter =>
        {
            exporter.Connect(screen.Sink);
            exporter.Subscribe(Title);
            host.Dispatcher.RunPosted();
            duringCreation = [.. observer.Values];
            exporter.Run(EditTitle, StringBytes("Plan"));
            return screen.Sink;
        });

        earlier.Set(1);
        screen.Exporter.CreateScreen(provider);

        Assert.Equal([0, 1], duringCreation);
        Assert.Equal([""], screen.Sink.Strings(Title));
        host.Dispatcher.RunPosted();
        Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
        AssertNothingWentWrong(host);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_made_while_creating_a_screen_with_a_change_waiting_is_checked_in_the_next_turn()
    {
        using var host = new LoopHarness();
        var earlier = new StateSource<int>(0);
        using var subscription = earlier.Subscribe(new RecordingObserver<int>());
        var screen = new Screen(connect: false);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        var provider = new TestScreenProvider(() => screen.Exporter.ContractHash, exporter =>
        {
            exporter.Connect(screen.Sink);
            exporter.Subscribe(Custom);
            exporter.Run(EditCustom, IntBytes(5));
            return screen.Sink;
        });

        earlier.Set(1);
        screen.Exporter.CreateScreen(provider);

        Assert.Empty(host.Sink.Faults);
        host.Dispatcher.RunPosted();
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(LateMessage, fault.Message);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_made_in_nested_screen_creation_is_checked_when_outermost_creation_returns()
    {
        using var host = new LoopHarness();
        var outer = new Screen(connect: false);
        var inner = new Screen(connect: false);
        inner.ViewModel.Custom.Delivers = Delivery.Never;
        var innerProvider = new TestScreenProvider(() => inner.Exporter.ContractHash, exporter =>
        {
            exporter.Connect(inner.Sink);
            exporter.Subscribe(Custom);
            exporter.Run(EditCustom, IntBytes(5));
            return inner.Sink;
        });
        var outerProvider = new TestScreenProvider(() => outer.Exporter.ContractHash, _ =>
        {
            inner.Exporter.CreateScreen(innerProvider);
            Assert.Empty(host.Sink.Faults);
            return outer.Sink;
        });

        outer.Exporter.CreateScreen(outerProvider);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(LateMessage, fault.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_provider_hash_read_cannot_attach_a_sink_or_call_a_member_and_a_new_exporter_creates_the_screen(bool matches)
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var premature = new RecordingSink();
        var provider = new TestScreenProvider(() =>
        {
            screen.Exporter.Connect(premature);
            screen.Exporter.Subscribe(Title);
            screen.Exporter.Run(EditTitle, StringBytes("Premature"));
            return matches ? screen.Exporter.ContractHash : 0;
        }, _ => throw new NotSupportedException());

        var error = Assert.Throws<InvalidOperationException>(() => screen.Exporter.CreateScreen(provider));

        Assert.Empty(premature.Messages);
        Assert.Equal("", screen.ViewModel.Title.Current);
        if (matches)
            Assert.Equal(ScreenCreationTests.CalledDuringHashReadMessage, error.Message);
        else
            Assert.Equal("Contract EditsViewModel has exporter hash 4544495453564d31 and screen provider hash 0000000000000000." +
                ScreenCreationTests.Rebuild + " " + ScreenCreationTests.CalledDuringHashReadMessage, error.Message);

        AssertRefusedAndANewExporterCreatesTheScreen(screen);
        Assert.Empty(premature.Messages);
        AssertNothingWentWrong(host);
    }

    // Before creation the exporter has no sink, so it has no subscription to end: the refusal is what shows the call.
    [Fact]
    public void An_unsubscribe_during_a_matching_provider_hash_read_refuses_creation_and_a_new_exporter_creates_the_screen()
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var provider = new TestScreenProvider(() =>
        {
            screen.Exporter.Unsubscribe(Title);
            return screen.Exporter.ContractHash;
        }, _ => throw new NotSupportedException());

        var error = Assert.Throws<InvalidOperationException>(() => screen.Exporter.CreateScreen(provider));

        Assert.Equal(ScreenCreationTests.CalledDuringHashReadMessage, error.Message);
        AssertRefusedAndANewExporterCreatesTheScreen(screen);
        AssertNothingWentWrong(host);
    }

    // The run faults during the hash read, after the read queued a change. A faulted loop drops what is queued, so the
    // observer that would call into the refused exporter never hears of the change, and the view model is not edited.
    [Fact]
    public void A_rejected_hash_read_in_a_run_that_faults_drops_the_queued_change_that_would_call_the_exporter()
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var changed = new StateSource<bool>(false);
        var observer = new RecordingObserver<bool>(then: value =>
        {
            if (value)
                screen.Exporter.Run(EditTitle, StringBytes("Late"));
        });
        using var subscription = changed.Subscribe(observer);
        var rejected = new TestScreenProvider(() =>
        {
            changed.Set(true);
            host.Loop.RaiseFault(new InvalidOperationException("A fault."));
            return screen.Exporter.ContractHash ^ (1UL << 63);
        }, _ => throw new NotSupportedException());
        Exception? error = null;

        host.Loop.Post(() => error = Record.Exception(() => screen.Exporter.CreateScreen(rejected)));
        host.Dispatcher.RunPosted();

        Assert.Equal(
            "Contract EditsViewModel has exporter hash 4544495453564d31 and screen provider hash c544495453564d31." +
            ScreenCreationTests.Rebuild,
            Assert.IsType<InvalidOperationException>(error).Message);
        Assert.True(host.Loop.IsFaulted);
        Assert.Equal([false], observer.Values);
        Assert.Equal("", screen.ViewModel.Title.Current);
        Assert.Equal("A fault.", host.Sink.Faults[0].Message);
    }

    [Theory]
    [InlineData("direct", false)]
    [InlineData("direct", true)]
    [InlineData("parent provider", false)]
    [InlineData("parent provider", true)]
    [InlineData("posted work", false)]
    [InlineData("posted work", true)]
    public void A_call_from_an_observer_queued_by_a_rejected_hash_read_is_dropped_and_a_new_exporter_creates_the_screen(string caller, bool getterThrows)
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var stale = new RecordingSink();
        var changed = new StateSource<bool>(false);
        var observer = new RecordingObserver<bool>(then: value =>
        {
            if (value)
            {
                screen.Exporter.Connect(stale);
                screen.Exporter.Subscribe(Title);
            }
        });
        using var subscription = changed.Subscribe(observer);
        var unreadable = new FormatException();
        var rejected = new TestScreenProvider(() =>
        {
            changed.Set(true);
            return getterThrows ? throw unreadable : screen.Exporter.ContractHash ^ (1UL << 63);
        }, _ => throw new NotSupportedException());

        void CreateChild() => screen.Exporter.CreateScreen(rejected);

        Exception? error;
        if (caller == "parent provider")
        {
            var parent = new Screen(connect: false);
            var provider = new TestScreenProvider(() => parent.Exporter.ContractHash, _ =>
            {
                CreateChild();
                return parent.Sink;
            });
            error = Record.Exception(() => parent.Exporter.CreateScreen(provider));
        }
        else if (caller == "posted work")
        {
            error = null;
            host.Loop.Post(() =>
            {
                error = Record.Exception(CreateChild);
                Assert.Equal([false], observer.Values);
            });
            host.Dispatcher.RunPosted();
        }
        else
        {
            error = Record.Exception(CreateChild);
        }

        if (getterThrows)
            Assert.Same(unreadable, error);
        else
            Assert.Equal("Contract EditsViewModel has exporter hash 4544495453564d31 and screen provider hash c544495453564d31." +
                ScreenCreationTests.Rebuild, Assert.IsType<InvalidOperationException>(error).Message);
        Assert.Equal([false, true], observer.Values);
        Assert.Empty(stale.Messages);

        AssertRefusedAndANewExporterCreatesTheScreen(screen);
        Assert.Empty(stale.Messages);
        AssertNothingWentWrong(host);
    }

    // The refused exporter refuses every later provider. A new exporter over the same view model creates the screen.
    private static void AssertRefusedAndANewExporterCreatesTheScreen(Screen screen)
    {
        TestScreenProvider Current(OahuExporter target) => new(() => target.ContractHash, exporter =>
        {
            exporter.Connect(screen.Sink);
            exporter.Subscribe(Title);
            return screen.Sink;
        });

        var refused = Assert.Throws<InvalidOperationException>(() => screen.Exporter.CreateScreen(Current(screen.Exporter)));
        Assert.Equal(ScreenCreationTests.RefusedMessage, refused.Message);
        Assert.Empty(screen.Sink.Messages);

        using var fresh = new EditsExporter(screen.ViewModel);
        Assert.Same(screen.Sink, fresh.CreateScreen(Current(fresh)));
        Assert.Equal([""], screen.Sink.Strings(Title));
    }

    [Theory]
    [InlineData("refused", "Plan")]
    [InlineData("landing back on the value held", "Plan  ")]
    public void An_edit_that_settles_on_the_value_held_sends_nothing(string what, string proposed)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Run(EditTitle, StringBytes("Plan"));
        screen.ViewModel.Refuses = what == "refused";

        screen.Exporter.Run(EditTitle, StringBytes(proposed));
        host.Dispatcher.RunPosted();

        Assert.Equal("Plan", screen.ViewModel.Title.Current);
        Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void An_edit_whose_accept_function_throws_is_a_failure_and_changes_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        var broken = new InvalidOperationException("The accept function broke.");
        screen.ViewModel.AcceptThrows = broken;

        screen.Exporter.Run(EditTitle, StringBytes("Plan"));

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal("", screen.ViewModel.Title.Current);
        Assert.Equal([""], screen.Sink.Strings(Title));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_that_changes_its_value_and_then_throws_is_a_failure_and_the_value_reaches_the_screen()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        var broken = new InvalidOperationException("Edit broke after settling.");
        screen.ViewModel.Custom.ThrowsAfter = broken;

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Same(broken, Assert.Single(host.Failures.Failures));
        Assert.Equal([0, 5], screen.Sink.Ints(Custom));
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 10, 0 })]
    public void An_argument_that_is_not_the_editables_value_is_a_fault_and_proposes_nothing(byte[] argument)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);

        screen.Exporter.Run(EditCustom, argument);

        // The fault names the member, and carries what the reader found wrong with the bytes.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith($"Member {EditCustom} of EditsViewModel's argument is not its value in the wire format: ", fault.Message);
        Assert.IsType<OahuFormatException>(fault.InnerException);
        Assert.Equal(0, screen.ViewModel.Custom.Edits);
    }

    // Delivering during Edit breaks the timing rule of IOahuEditable<T>.Edit. The check cannot see that: it sees only that
    // the value last sent to the screen is Current, once the call has delivered.
    [Fact]
    public void An_editable_of_its_own_that_delivers_during_the_edit_passes_the_check_though_it_breaks_the_timing_rule()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Equal([0, 5], screen.Sink.Ints(Custom));
        AssertNothingWentWrong(host);
    }

    public static TheoryData<Delivery> LateDeliveries =>
    [
        Delivery.Posted,
        Delivery.OldValueLast,
        Delivery.Never,
    ];

    [Theory]
    [MemberData(nameof(LateDeliveries))]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_editable_whose_value_has_not_reached_the_screen_once_the_call_delivered_is_a_fault(Delivery delivery)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = delivery;
        var faultsWhenEditReturned = -1;
        screen.ViewModel.Custom.Edited = () => faultsWhenEditReturned = host.Sink.Faults.Count;

        screen.Exporter.Run(EditCustom, IntBytes(5));

        // Checked once the call had delivered, not inside the edit. The rule is Oahu's, so the fault is of its type.
        Assert.Equal(0, faultsWhenEditReturned);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(LateMessage, fault.Message);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_rereads_Current_only_for_verification_and_releases_the_previous_value_by_default()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var editable = screen.ViewModel.Touchies;
        screen.Exporter.Subscribe(Touchies);
        var replayed = WeakCurrent(editable);
        var reads = 0;
        editable.Reading = () => reads++;

        // Replace the replayed object with a distinct, equal value. The screen needs no further notification.
        editable.Delivers = Delivery.Never;
        screen.Exporter.Run(EditTouchies, IntBytes(0));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var verifies = AppContext.TryGetSwitch("AdamE.Oahu.VerifyEditSettlement", out var enabled) && enabled;
        var productionDefaults = Environment.GetEnvironmentVariable("OAHU_TEST_PRODUCTION_DEFAULTS") == "1";
        Assert.Equal(!productionDefaults, verifies);
        Assert.Equal(productionDefaults ? 0 : 1, reads);
        if (productionDefaults)
            Assert.False(replayed.IsAlive);
        Assert.Equal([0], screen.Sink.Ints(Touchies));
        AssertNothingWentWrong(host);
        GC.KeepAlive(screen);
    }

    // Keep the reference read from Current out of the frame that forces collection.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WeakCurrent(CustomEditable<Touchy> editable) => new(editable.Current);

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void The_settlement_is_checked_after_an_edit_that_threw_too()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.ViewModel.Custom.ThrowsAfter = new InvalidOperationException("Edit broke.");

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Single(host.Failures.Failures);
        Assert.StartsWith(LateMessage, Assert.Single(host.Sink.Faults).Message);
    }

    // An edit made inside an outer native call, as one exporter's call into another's is, that ends the loop: the edit
    // disposes it, which lets it go as the thread's loop, or faults it, or a worker stops or faults it during a second
    // edit, after the first registered the exporter's check. The loop takes no check, and the loop's thread drops the
    // one it has when the edit returns, so the loop does not keep the exporter while the outer call is in progress.
    [Theory]
    [InlineData("the edit disposes the loop")]
    [InlineData("the edit faults the loop")]
    [InlineData("a worker stops the loop during a second edit")]
    [InlineData("a worker faults the loop during a second edit")]
    public void An_edit_inside_an_outer_native_call_that_ends_the_loop_keeps_nothing_of_the_exporter(string ends)
    {
        using var host = new LoopHarness();
        host.Loop.EnterNativeCall();

        var exporter = EditThatEnds(host, ends);
        var kept = IsAliveAfterCollecting(exporter);
        host.Loop.ExitNativeCall(drain: false);

        Assert.False(kept);
        Assert.Equal("The edit failed.", Assert.Single(host.Failures.Failures).Message);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(ends.Contains("faults", StringComparison.Ordinal) ? ["A fault."] : [], host.Sink.Faults.Select(fault => fault.Message));
    }

    // The same inside a parent's screen creation: a child exporter's second edit, during which a worker faults the loop,
    // leaves nothing of the child in the loop while the parent's callback goes on, whether the edit also disposed the
    // child or left it live.
    [Theory]
    [InlineData("a worker faults the loop during a second edit")]
    [InlineData("a worker faults the loop during a second edit that disposes the exporter")]
    public void A_child_edit_in_a_parent_s_screen_creation_that_a_worker_faults_keeps_nothing_of_the_child(string ends)
    {
        using var host = new LoopHarness();
        var parent = new Screen(connect: false);
        bool? keptInTheCallback = null;
        var provider = new TestScreenProvider(() => parent.Exporter.ContractHash, _ =>
        {
            var child = EditThatEnds(host, ends);
            Assert.True(host.Loop.IsFaulted);
            keptInTheCallback = IsAliveAfterCollecting(child);
            return parent.Sink;
        });

        Assert.Same(parent.Sink, parent.Exporter.CreateScreen(provider));

        Assert.False(keptInTheCallback);
        Assert.Equal("The edit failed.", Assert.Single(host.Failures.Failures).Message);
        Assert.Equal(["A fault."], host.Sink.Faults.Select(fault => fault.Message));
    }

    // Disposing the child after the worker faults the loop drops the check registered by the earlier edit.
    [Fact]
    public void Disposing_a_child_after_a_worker_faults_the_loop_releases_it_inside_the_parent_callback()
    {
        using var host = new LoopHarness();
        var parent = new Screen(connect: false);
        bool? kept = null;
        var provider = new TestScreenProvider(() => parent.Exporter.ContractHash, _ =>
        {
            var child = EditThenFaultAndDispose(host);
            kept = IsAliveAfterCollecting(child);
            return parent.Sink;
        });

        Assert.Same(parent.Sink, parent.Exporter.CreateScreen(provider));
        Assert.False(kept);
        Assert.Equal(["A fault."], host.Sink.Faults.Select(fault => fault.Message));
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void Two_edits_of_one_stream_in_one_call_are_checked_once()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        var again = true;
        screen.ViewModel.Custom.Edited = () =>
        {
            if (!again)
                return;

            again = false;
            screen.Exporter.Run(EditCustom, IntBytes(6));
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Equal(2, screen.ViewModel.Custom.Edits);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(LateMessage, fault.Message);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_the_screen_makes_while_it_receives_a_message_is_delivered_later_in_the_turn_and_checked_after_it()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        var faultsInside = -1;
        screen.Sink.OnReceive = (stream, bytes) =>
        {
            if (stream != Title || new OahuReader(bytes).ReadString() != "Draft")
                return;

            screen.Exporter.Run(EditTitle, StringBytes("Plan"));
            screen.Exporter.Run(EditCustom, IntBytes(5));
            faultsInside = host.Sink.Faults.Count;

            // Not outermost: the title's new value comes later in the turn already running.
            Assert.Equal(["", "Draft"], screen.Sink.Strings(Title));
        };

        screen.ViewModel.Title.Set("Draft");
        host.Dispatcher.RunPosted();

        Assert.Equal(["", "Draft", "Plan"], screen.Sink.Strings(Title));
        Assert.Equal(0, faultsInside);

        // The title settled. The editable of its own did not, and that is found once the turn has ended.
        Assert.StartsWith(LateMessage, Assert.Single(host.Sink.Faults).Message);
    }

    // A worker faults the loop during an edit the screen makes while it receives a message, after an earlier edit in the
    // same turn registered the exporter's checks. The message's callback goes on, as the active callback on a faulted
    // loop does, but the edit adds no check: the editable it edited, which nothing else holds, can be collected before the run ends.
    [Fact]
    public void An_edit_during_a_run_a_worker_faults_keeps_nothing_of_its_editable_until_the_run_ends()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.ViewModel.FreshEdited =
            () => OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault.")));
        bool? keptInTheRun = null;
        screen.Sink.OnReceive = (stream, bytes) =>
        {
            if (stream != Title || new OahuReader(bytes).ReadString() != "Draft")
                return;

            screen.Exporter.Run(EditCustom, IntBytes(5));
            var fresh = EditFresh5(screen);
            Assert.True(host.Loop.IsFaulted);
            Assert.True(host.Loop.IsTurnRunning);
            keptInTheRun = IsAliveAfterCollecting(fresh);
        };

        screen.ViewModel.Title.Set("Draft");
        host.Dispatcher.RunPosted();

        Assert.False(keptInTheRun);
        Assert.Equal(["A fault."], host.Sink.Faults.Select(fault => fault.Message));
    }

    [Theory]
    [InlineData(EditTitle)]
    [InlineData(EditTouchies, Traits = ["EditSettlement", "RequiresVerification"])]
    public void An_edit_the_screen_makes_while_it_receives_a_message_sent_outside_any_turn_is_checked_after_the_turn_that_delivers_it(
        int member)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Touchies);
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        screen.Sink.OnReceive = (stream, bytes) =>
        {
            if (stream == Custom && new OahuReader(bytes).ReadInt() == 9)
                screen.Exporter.Run(member, member == EditTitle ? StringBytes("Plan") : IntBytes(3));
        };

        // The editable of its own delivers at once, so the screen receives 9 outside any turn, which breaks the rule of
        // delivery turns. No drain follows that message, so nothing is checked when it has been handed out.
        screen.ViewModel.Custom.Edit(9);
        Assert.Empty(host.Sink.Faults);

        host.Dispatcher.RunPosted();

        if (member == EditTitle)
        {
            // Delivered by the turn the loop posted, and checked once it had been.
            Assert.Equal(["", "Plan"], screen.Sink.Strings(Title));
            AssertNothingWentWrong(host);
        }
        else
        {
            // Never delivered: the turn's end still checks it.
            Assert.StartsWith("The edit of stream 4 of EditsViewModel returned", Assert.Single(host.Sink.Faults).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_outermost_subscribe_checks_an_edit_made_in_a_turn_pumped_by_its_replay()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.Exporter.Subscribe(Ratio);
        var faultsAfterTurn = -1;
        var editedDuringTurn = false;
        screen.Sink.OnReceive = (stream, _) =>
        {
            if (stream == Title)
            {
                screen.ViewModel.Ratio.Set(2.0);
                host.Dispatcher.RunPosted();
                faultsAfterTurn = host.Sink.Faults.Count;
            }
            else if (stream == Ratio)
            {
                editedDuringTurn = host.Loop.IsTurnRunning;
                screen.Exporter.Run(EditCustom, IntBytes(5));
            }
        };

        screen.Exporter.Subscribe(Title);

        Assert.True(editedDuringTurn);
        Assert.Equal(1, screen.ViewModel.Custom.Edits);
        Assert.Equal(0, faultsAfterTurn);
        Assert.StartsWith(LateMessage, Assert.Single(host.Sink.Faults).Message);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void Another_native_call_checks_an_edit_from_a_standalone_message_before_the_posted_turn_runs()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Touchies);
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        screen.Sink.OnReceive = (stream, _) =>
        {
            if (stream == Custom)
                screen.Exporter.Run(EditTouchies, IntBytes(3));
        };

        screen.ViewModel.Custom.Edit(9);

        Assert.Empty(host.Sink.Faults);
        Assert.True(host.Dispatcher.PostedCount > 0);
        screen.Exporter.Subscribe(Title);
        Assert.StartsWith("The edit of stream 4 of EditsViewModel returned", Assert.Single(host.Sink.Faults).Message, StringComparison.Ordinal);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_the_screen_makes_while_it_receives_that_editables_own_value_has_settled()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Sink.OnReceive = (stream, bytes) =>
        {
            // As the screen receives 5, it proposes 7, which the editable delivers at once, inside this receipt.
            if (stream == Custom && new OahuReader(bytes).ReadInt() == 5)
                screen.Exporter.Run(EditCustom, IntBytes(7));
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Equal([0, 5, 7], screen.Sink.Ints(Custom));
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void An_observer_that_changes_the_edited_value_again_in_the_same_turn_leaves_it_settled()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        using var upper = screen.ViewModel.Title.Subscribe(new RecordingObserver<string>(then: value =>
        {
            if (value != value.ToUpperInvariant())
                screen.ViewModel.Title.Set(value.ToUpperInvariant());
        }));

        screen.Exporter.Run(EditTitle, StringBytes("plan"));

        Assert.Equal("PLAN", screen.Sink.Strings(Title)[^1]);
        AssertNothingWentWrong(host);
    }

    public static TheoryData<string> Skipped =>
    [
        "a stream that is not subscribed",
        "a stream the edit unsubscribes",
        "an exporter the edit disposes",
        "a loop the edit disposes",
        "a loop a worker stops during the edit",
        "a loop the edit faults",
        new TheoryDataRow<string>("a loop the editable's Current disposes as it is checked").WithTrait("EditSettlement", "RequiresVerification"),
        new TheoryDataRow<string>("a loop a worker stops as it is checked").WithTrait("EditSettlement", "RequiresVerification"),
        new TheoryDataRow<string>("a loop the editable's Current faults as it is checked").WithTrait("EditSettlement", "RequiresVerification"),
    ];

    [Theory]
    [MemberData(nameof(Skipped))]
    public void The_check_is_skipped_where_nothing_could_be_delivered(string where)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        if (where != "a stream that is not subscribed")
            screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        var checking = false;
        screen.ViewModel.Custom.Edited = where switch
        {
            "a stream the edit unsubscribes" => () => screen.Exporter.Unsubscribe(Custom),
            "an exporter the edit disposes" => screen.Exporter.Dispose,
            "a loop the edit disposes" => host.Loop.Dispose,
            "a loop a worker stops during the edit" => host.StopOnAWorker,
            "a loop the edit faults" => () => host.Loop.RaiseFault(new InvalidOperationException("A fault.")),
            _ => () => checking = true,
        };

        // Only the check reads Current here, and it throws for a check that should have stopped before reading it.
        var reads = 0;
        screen.ViewModel.Custom.Reading = () =>
        {
            reads++;
            if (!checking)
                throw new InvalidOperationException("Current was read where nothing could be delivered.");

            checking = false;
            switch (where)
            {
                case "a loop the editable's Current disposes as it is checked":
                    host.Loop.Dispose();
                    break;
                case "a loop a worker stops as it is checked":
                    host.StopOnAWorker();
                    break;
                case "a loop the editable's Current faults as it is checked":
                    host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                    break;
            }
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));

        // Current is read only where the check could still see something, and once.
        Assert.Equal(where.EndsWith("as it is checked", StringComparison.Ordinal) ? 1 : 0, reads);
        Assert.Equal(where.Contains("faults", StringComparison.Ordinal) ? 1 : 0, host.Sink.Faults.Count);
        Assert.All(host.Sink.Faults, fault => Assert.Equal("A fault.", fault.Message));
    }

    // Disposing an owned exporter only requests the deferred close, so the exporter's teardown has not begun when the
    // check runs: it reads Current, and still finds a value that did not settle.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("EditSettlement", "RequiresVerification")]
    public void The_check_still_runs_when_the_edit_disposes_an_owned_exporter(bool settles)
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        var closed = 0;
        var owner = screen.Exporter.CreateOwnedScreen(new TestScreenProvider(() => screen.Exporter.ContractHash,
            exporter =>
            {
                exporter.Connect(screen.Sink);
                return new object();
            }), _ => closed++);
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Delivers = settles ? Delivery.AtOnce : Delivery.Never;
        screen.ViewModel.Custom.Edited = screen.Exporter.Dispose;
        var reads = 0;
        screen.ViewModel.Custom.Reading = () => reads++;

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Equal(1, reads);
        Assert.Equal(0, closed);
        if (settles)
        {
            Assert.Empty(host.Sink.Faults);
        }
        else
        {
            var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
            Assert.StartsWith(LateMessage, fault.Message);
        }

        host.Dispatcher.RunPosted();
        Assert.Equal(1, closed);
        owner.Dispose();
        Assert.Equal(1, closed);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData("disposes the loop")]
    [InlineData("faults the loop")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_comparison_that_ends_the_loop_reports_no_mismatch(string what)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Touchies);

        // Delivered at once, so that the value last sent is one whose comparison runs the test's code.
        screen.Exporter.Run(EditTouchies, IntBytes(5));
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        var checking = false;
        screen.ViewModel.Touchies.Edited = () => checking = true;
        screen.ViewModel.Comparing = () =>
        {
            if (!checking)
                return;

            checking = false;
            switch (what)
            {
                case "disposes the loop":
                    host.Loop.Dispose();
                    break;
                case "faults the loop":
                    host.Loop.RaiseFault(new InvalidOperationException("A fault."));
                    break;
            }
        };

        // 6 is not the value last sent, but the comparison ended the loop, and nothing is delivered then either.
        screen.Exporter.Run(EditTouchies, IntBytes(6));

        Assert.False(checking);
        Assert.Equal(what == "faults the loop" ? 1 : 0, host.Sink.Faults.Count);
        Assert.All(host.Sink.Faults, fault => Assert.Equal("A fault.", fault.Message));
    }

    public static TheoryData<string, Delivery> PumpedDeliveries => new()
    {
        { "the outermost call", Delivery.Posted },
        { "the outermost call", Delivery.Relayed },
        { "the turn", Delivery.Posted },
        { "the turn", Delivery.Relayed },
    };

    [Theory]
    [MemberData(nameof(PumpedDeliveries))]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_late_delivery_that_the_run_loop_reaches_during_the_check_waits_until_it_has_ended(
        string exit, Delivery delivery)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var custom = screen.ViewModel.Custom;
        custom.Delivers = delivery;
        if (delivery == Delivery.Relayed)
        {
            custom.Relay = new StateSource<int>(0);
            custom.PostToApp = action => host.Dispatcher.TryPost(action);
        }

        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Custom);
        var checking = false;
        List<int>? sentAfterPumping = null;
        custom.Edited = () => checking = true;
        custom.Reading = () =>
        {
            if (!checking)
                return;

            // The editable's code runs a nested run loop, as a modal dialog does, which reaches what is posted.
            checking = false;
            host.Dispatcher.RunPosted();
            sentAfterPumping = screen.Sink.Ints(Custom);
        };

        EditAt(exit, host, screen, EditCustom, IntBytes(5));

        // The late value had not reached the screen when the check compared, so the check saw that it had not settled.
        Assert.Equal([0], sentAfterPumping);
        Assert.StartsWith(LateMessage, Assert.Single(host.Sink.Faults).Message);

        // The fault ended the loop, so what waited is dropped, and nothing is posted for it.
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([0], screen.Sink.Ints(Custom));
    }

    [Theory]
    [InlineData("the outermost call")]
    [InlineData("the turn")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void Work_the_run_loop_reaches_during_the_check_runs_after_it(string exit)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Custom);
        var order = new List<string>();
        var checking = false;
        screen.ViewModel.Custom.Edited = () =>
        {
            checking = true;
            host.Loop.Post(() => order.Add("posted work"));
        };
        screen.ViewModel.Custom.Reading = () =>
        {
            if (!checking)
                return;

            checking = false;
            host.Dispatcher.RunPosted();
            order.Add("checked");
        };

        EditAt(exit, host, screen, EditCustom, IntBytes(5));
        host.Dispatcher.RunPosted();

        Assert.Equal(["checked", "posted work"], order);
        AssertNothingWentWrong(host);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_dispatcher_that_refuses_the_turn_for_what_the_check_queued_stops_the_loop()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Plain);
        var checking = false;
        screen.ViewModel.Custom.Edited = () => checking = true;
        screen.ViewModel.Custom.Reading = () =>
        {
            if (!checking)
                return;

            checking = false;
            screen.ViewModel.Plain.Set(1);
            host.Dispatcher.Mode = PostMode.Refuses;
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.True(host.Loop.IsStopped);
        Assert.Equal(1, host.Dispatcher.Refusals);
        Assert.Equal(0, host.Loop.QueuedCount);
        Assert.Equal([0], screen.Sink.Ints(Plain));
    }

    [Theory]
    [InlineData("the outermost call")]
    [InlineData("the turn")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_change_the_editables_code_makes_during_the_check_is_delivered_in_a_later_turn(string exit)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Title);
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Plain);
        var checking = false;
        screen.ViewModel.Custom.Edited = () => checking = true;
        screen.ViewModel.Custom.Reading = () =>
        {
            if (!checking)
                return;

            checking = false;
            screen.ViewModel.Plain.Set(1);
        };

        EditAt(exit, host, screen, EditCustom, IntBytes(5));
        host.Dispatcher.RunPosted();

        Assert.Equal([0, 1], screen.Sink.Ints(Plain));
        AssertNothingWentWrong(host);
    }

    public static TheoryData<string, string> CallsFromTheCheck()
    {
        var calls = new TheoryData<string, string>();
        foreach (var site in new[] { "the editable's Current", "the value's comparison" })
        {
            foreach (var entry in new[]
                { "unsubscribes the stream", "subscribes another stream", "makes another edit", "disposes the exporter" })
            {
                calls.Add(site, entry);
            }
        }

        return calls;
    }

    [Theory]
    [MemberData(nameof(CallsFromTheCheck))]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_call_into_the_exporter_from_the_check_of_a_settlement_is_a_fault_and_does_nothing(string site, string entry)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var current = site == "the editable's Current";
        var (stream, member) = current ? (Custom, EditCustom) : (Touchies, EditTouchies);
        screen.Exporter.Subscribe(stream);

        // Delivered at once, so that the value last sent is one whose comparison runs the test's code.
        screen.Exporter.Run(member, IntBytes(5));
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        var edits = (screen.ViewModel.Custom.Edits, screen.ViewModel.Touchies.Edits);

        // The check reads Current and compares after the edit has returned, and only then.
        var checking = false;
        Action call = () =>
        {
            if (!checking)
                return;

            checking = false;
            switch (entry)
            {
                case "unsubscribes the stream":
                    screen.Exporter.Unsubscribe(stream);
                    break;
                case "subscribes another stream":
                    screen.Exporter.Subscribe(Title);
                    break;
                case "makes another edit":
                    screen.Exporter.Run(current ? EditTouchies : EditCustom, IntBytes(9));
                    break;
                case "disposes the exporter":
                    screen.Exporter.Dispose();
                    break;
            }
        };
        if (current)
        {
            screen.ViewModel.Custom.Edited = () => checking = true;
            screen.ViewModel.Custom.Reading = call;
        }
        else
        {
            screen.ViewModel.Touchies.Edited = () => checking = true;
            screen.ViewModel.Comparing = call;
        }

        screen.Exporter.Run(member, IntBytes(6));

        // Current and the comparison are code that only reads, as a codec is: the call is refused where it is made.
        Assert.False(checking);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith("An exporter was used while Oahu was running code that reads or writes a value.", fault.Message);
        Assert.Equal(1, screen.Exporter.SubscribedCount);
        Assert.Empty(screen.Sink.Strings(Title));
        Assert.Equal(
            current ? (edits.Item1 + 1, edits.Item2) : (edits.Item1, edits.Item2 + 1),
            (screen.ViewModel.Custom.Edits, screen.ViewModel.Touchies.Edits));
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData("another thread stops the loop")]
    [InlineData("the loop's thread disposes the loop")]
    [InlineData("the dispatcher refuses work, which stops the loop")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_loop_that_ends_during_the_check_of_one_editable_has_the_next_editable_read_nothing(string ends)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Touchies);
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.ViewModel.Touchies.Delivers = Delivery.Never;

        // Two edits in one delivery: the edit of the first editable has the screen edit the second, whose check runs
        // first.
        screen.ViewModel.Custom.Edited = () => screen.Exporter.Run(EditTouchies, IntBytes(0));
        var ended = false;
        screen.ViewModel.Touchies.Reading = () =>
        {
            End(host, ends);
            ended = true;
        };
        var readsAfterTheEnd = 0;
        screen.ViewModel.Custom.Reading = () =>
        {
            if (ended)
            {
                readsAfterTheEnd++;
                throw new InvalidOperationException("The second editable was read after the loop had ended.");
            }
        };

        screen.Exporter.Run(EditCustom, IntBytes(0));

        Assert.True(ended);
        Assert.True(
            readsAfterTheEnd == 0 && host.Sink.Faults.Count == 0,
            $"Reads after the end: {readsAfterTheEnd}. Faults: {string.Join(", ", host.Sink.Faults.Select(f => f.Message))}");
    }

    [Theory]
    [InlineData("another thread stops the loop")]
    [InlineData("the loop's thread disposes the loop")]
    [InlineData("the dispatcher refuses work, which stops the loop")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_loop_that_ends_as_an_editables_current_is_read_has_that_value_compared_with_nothing(string ends)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Touchies);

        // Delivered at once, so that the value last sent is one whose comparison runs the test's code.
        screen.Exporter.Run(EditTouchies, IntBytes(5));
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        var checking = false;
        var ended = false;
        var compared = 0;
        screen.ViewModel.Touchies.Edited = () => checking = true;
        screen.ViewModel.Touchies.Reading = () =>
        {
            if (checking)
            {
                End(host, ends);
                ended = true;
            }
        };
        screen.ViewModel.Comparing = () =>
        {
            if (checking)
                compared++;
        };

        screen.Exporter.Run(EditTouchies, IntBytes(6));

        Assert.True(ended);
        Assert.True(host.Loop.IsDisposedOrStopped);
        Assert.Equal(0, compared);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_fault_in_the_settlement_read_skips_the_comparison()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Touchies);
        screen.Exporter.Run(EditTouchies, IntBytes(5));
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        var checking = false;
        var compared = 0;
        screen.ViewModel.Touchies.Edited = () => checking = true;
        screen.ViewModel.Touchies.Reading = () =>
        {
            if (checking)
                host.Loop.RaiseFault(new InvalidOperationException("A fault."));
        };
        screen.ViewModel.Comparing = () =>
        {
            if (checking)
                compared++;
        };

        screen.Exporter.Run(EditTouchies, IntBytes(6));

        Assert.Equal(0, compared);
        Assert.Equal("A fault.", Assert.Single(host.Sink.Faults).Message);
    }

    // Ends the loop from code that only reads, in the way named.
    private static void End(LoopHarness host, string ends)
    {
        switch (ends)
        {
            case "another thread stops the loop":
                host.StopOnAWorker();
                break;
            case "the loop's thread disposes the loop":
                host.Loop.Dispose();
                break;
            default:
                host.Dispatcher.Mode = PostMode.Refuses;
                host.Loop.Post(() => { });
                Assert.True(host.Loop.IsStopped);
                break;
        }
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_fault_in_one_settlement_check_stops_the_remaining_checks()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Subscribe(Touchies);
        var checking = false;
        screen.ViewModel.Custom.Reading = () =>
        {
            if (checking)
                throw new InvalidOperationException("Broke during the check.");
        };
        screen.ViewModel.Touchies.Delivers = Delivery.Never;
        screen.ViewModel.Custom.Edited = () =>
        {
            checking = true;
            screen.Exporter.Run(EditTouchies, IntBytes(3));
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.StartsWith("The edit of stream 4 of EditsViewModel returned", Assert.Single(host.Sink.Faults).Message);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void Each_calls_edits_are_checked_after_that_call()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        screen.Exporter.Run(EditCustom, IntBytes(5));
        Assert.Empty(host.Sink.Faults);

        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.Exporter.Run(EditCustom, IntBytes(6));

        Assert.StartsWith(LateMessage, Assert.Single(host.Sink.Faults).Message);
    }

    [Fact]
    public void The_check_is_skipped_for_a_stream_whose_replay_sent_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        screen.ViewModel.Custom.ReplaysNothing = true;
        screen.Exporter.Subscribe(Custom);
        screen.ViewModel.Custom.Reading = () => throw new InvalidOperationException("Current was read.");

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Empty(screen.Sink.Messages);
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void Values_are_compared_as_a_state_compares_them()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Ratio);

        screen.Exporter.Run(EditRatio, DoubleBytes(double.NaN));
        screen.Exporter.Run(EditRatio, DoubleBytes(double.NaN));
        screen.Exporter.Run(EditRatio, DoubleBytes(0.0));
        screen.Exporter.Run(EditRatio, DoubleBytes(-0.0));

        Assert.Equal(3, screen.Sink.Bytes(Ratio).Count);
        AssertNothingWentWrong(host);
    }

    [Theory]
    [InlineData("Current")]
    [InlineData("Equals")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void What_the_editables_code_throws_during_the_check_is_a_fault(string what)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Custom);
        var broken = new InvalidOperationException("Broke during the check.");
        var checking = false;
        screen.ViewModel.Custom.Edited = () => checking = true;
        void BreakWhileChecking()
        {
            if (checking)
                throw broken;
        }

        if (what == "Current")
        {
            screen.ViewModel.Custom.Reading = BreakWhileChecking;
            screen.Exporter.Run(EditCustom, IntBytes(5));
        }
        else
        {
            screen.Exporter.Subscribe(Touchies);
            screen.ViewModel.Touchies.Edited = () => checking = true;
            screen.ViewModel.Comparing = BreakWhileChecking;
            screen.Exporter.Run(EditTouchies, IntBytes(5));
        }

        Assert.Same(broken, Assert.Single(host.Sink.Faults));
    }

    [Fact]
    public void An_edit_given_a_new_editable_while_its_stream_forwards_another_is_a_fault_and_edits_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Fresh);

        screen.Exporter.Run(EditFresh, IntBytes(5));

        // The view model's property makes a new editable at each read: one for the stream, and one for the edit.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OtherObject("5"), fault.Message);
        Assert.Equal(2, screen.ViewModel.FreshMade);
        Assert.Equal(0, screen.ViewModel.FreshEdits);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_of_a_stream_that_is_not_subscribed_is_not_compared_with_what_the_stream_would_forward()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(EditFresh, IntBytes(5));

        // Nothing is kept for a stream the screen does not show, so there is nothing to compare the editable with.
        Assert.Equal(1, screen.ViewModel.FreshMade);
        Assert.Equal(1, screen.ViewModel.FreshEdits);
        AssertNothingWentWrong(host);
    }

    [Fact]
    public void An_edit_that_names_another_stream_than_its_editables_is_a_fault_and_edits_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Plain);

        // An exporter written by hand that passes the number of another stream with the editable.
        screen.Exporter.Run(EditCustomAsPlain, IntBytes(5));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OtherObject("3"), fault.Message);
        Assert.Equal(0, screen.ViewModel.Custom.Edits);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_that_names_the_stream_of_a_keyed_list_is_a_fault_and_edits_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Rows);

        // What a keyed list's stream forwards is kept too, so the editable is found to be another object.
        screen.Exporter.Run(EditCustomAsRows, IntBytes(5));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OtherObject("8"), fault.Message);
        Assert.Equal(0, screen.ViewModel.Custom.Edits);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_of_an_object_that_its_stream_forwards_as_another_type_is_a_fault_and_edits_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Exporter.Subscribe(Names);

        // The same object, but the stream forwards it as a state of objects, so nothing was kept to compare with.
        screen.Exporter.Run(EditNames, StringBytes("Plan"));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal("Stream 6 of EditsViewModel is not an editable of System.String, so it is not the one edited.", fault.Message);
        Assert.Equal(0, screen.ViewModel.Names.Edits);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void A_stream_subscribed_during_the_edit_that_forwards_another_object_is_a_fault_when_the_edit_is_checked()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.ViewModel.FreshEdited = () => screen.Exporter.Subscribe(Fresh);

        screen.Exporter.Run(EditFresh, IntBytes(5));

        // Not subscribed when the edit was made, so the edit ran. The check then finds a stream that forwards another
        // object, and says that: comparing the two would report a late settlement that is not one.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(OtherObject("5"), fault.Message);
        Assert.Equal(1, screen.ViewModel.FreshEdits);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void Edits_of_distinct_objects_fault_when_the_stream_is_subscribed_before_settlement()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Sink.OnReceive = (stream, _) =>
        {
            if (stream != Title)
                return;

            // Fresh returns a new editable at each read. Both edits run before the subscription exists.
            screen.Exporter.Run(EditFresh, IntBytes(5));
            screen.Exporter.Run(EditFresh, IntBytes(6));
            screen.Exporter.Subscribe(Fresh);
        };

        screen.Exporter.Subscribe(Title);

        Assert.Equal(2, screen.ViewModel.FreshEdits);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("Edits of stream 5 of EditsViewModel used different objects during one delivery", fault.Message);
        Assert.Contains("a property that makes a new editable at each read", fault.Message);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [Trait("EditSettlement", "BothModes")]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_cannot_hide_an_earlier_value_type_when_the_stream_is_subscribed_at_settlement(bool subscribed)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        screen.Sink.OnReceive = (stream, _) =>
        {
            if (stream != Title)
                return;

            screen.Exporter.Run(EditMixedInt, IntBytes(5));
            screen.Exporter.Subscribe(Mixed);
            screen.Exporter.Run(EditMixedString, StringBytes(""));
            screen.Exporter.Run(EditMixedString, StringBytes(""));
            if (!subscribed)
                screen.Exporter.Unsubscribe(Mixed);
        };

        screen.Exporter.Subscribe(Title);

        Assert.Equal(5, ((IOahuState<int>)screen.ViewModel.Mixed).Current);
        Assert.Equal(2, screen.ViewModel.Mixed.Edits);
        if (subscribed)
            Assert.Contains("Edits of stream 9 of EditsViewModel used different value types", Assert.Single(host.Sink.Faults).Message);
        else
            Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_whose_editable_is_null_is_a_fault_that_names_the_stream()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        screen.Exporter.Run(EditUnset, IntBytes(5));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            "Stream 7 of EditsViewModel has no source: the view model's editable is null. A stream of a contract is never null.",
            fault.Message);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    public void An_edit_whose_editable_is_null_is_that_fault_before_its_argument_is_read()
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // Bytes that are no value: had the argument been read first, the fault would say so instead.
        screen.Exporter.Run(EditUnset, [0xFF]);

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            "Stream 7 of EditsViewModel has no source: the view model's editable is null. A stream of a contract is never null.",
            fault.Message);
    }

    [Fact]
    public void An_edit_given_a_null_reader_is_a_fault_that_names_the_member_and_proposes_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var held = screen.ViewModel.Custom.Current;

        screen.Exporter.Run(EditCustomWithoutReader, [0xFF]);

        // Oahu's own type, so the default end of the app prints the message, as for a null method given to Call.
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Equal(
            $"Member {EditCustomWithoutReader} of EditsViewModel has no argument reader: the exporter gave CallEdit a null one.",
            fault.Message);
        Assert.Equal(held, screen.ViewModel.Custom.Current);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData("no editable")]
    [InlineData("no reader")]
    public void An_edit_made_outside_CallMember_is_refused_before_its_editable_is_looked_at(string given)
    {
        using var host = new LoopHarness();
        var screen = new Screen();

        // No call from the native side is in progress to raise a fault, so the caller is told, whatever it passed.
        var thrown = Assert.Throws<InvalidOperationException>(
            given == "no editable" ? screen.Exporter.EditUnsetOutside : screen.Exporter.EditWithoutReaderOutside);

        Assert.IsNotType<OahuFaultException>(thrown);
        Assert.Equal("Call, CallTask and CallEdit are called from CallMember only.", thrown.Message);
        AssertNothingWentWrong(host);
    }

    // The stream an edit names is written into a fault as every number of Oahu's is: without the app's culture.
    [Theory]
    [InlineData("settles late", Traits = ["EditSettlement", "RequiresVerification"])]
    [InlineData("is given another object")]
    [InlineData("is forwarded as another type")]
    [InlineData("has no editable")]
    public void A_fault_that_names_the_negative_stream_of_an_edit_is_written_without_reading_the_apps_culture(string rule)
    {
        using var host = new LoopHarness();
        var screen = new Screen();
        var (stream, member, argument) = rule switch
        {
            "settles late" => (NegativeCustom, EditNegativeCustom, IntBytes(5)),
            "is given another object" => (NegativePlain, EditCustomAsNegativePlain, IntBytes(5)),
            "is forwarded as another type" => (NegativeNames, EditNegativeNames, StringBytes("Plan")),
            _ => (NegativeUnset, EditNegativeUnset, IntBytes(5)),
        };
        if (rule != "has no editable")
            screen.Exporter.Subscribe(stream);
        if (rule == "settles late")
            screen.ViewModel.Custom.Delivers = Delivery.Never;

        var escaped = UnreadableCulture.Run(() => screen.Exporter.Run(member, argument));

        Assert.Null(escaped);
        var message = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults)).Message;
        switch (rule)
        {
            case "settles late":
                Assert.StartsWith("The edit of stream -9 of EditsViewModel returned before its value settled", message);
                break;
            case "is given another object":
                Assert.Equal(OtherObject("-8"), message);
                break;
            case "is forwarded as another type":
                Assert.Equal("Stream -7 of EditsViewModel is not an editable of System.String, so it is not the one edited.", message);
                break;
            default:
                Assert.Equal(
                    "Stream -6 of EditsViewModel has no source: the view model's editable is null. A stream of a contract is never null.",
                    message);
                break;
        }
    }

    [Fact]
    public void An_edit_before_the_screen_connects_is_proposed_and_checks_nothing()
    {
        using var host = new LoopHarness();
        var screen = new Screen(connect: false);
        screen.ViewModel.Custom.Delivers = Delivery.Never;

        screen.Exporter.Run(EditCustom, IntBytes(5));

        Assert.Equal(5, screen.ViewModel.Custom.Current);
        AssertNothingWentWrong(host);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference EditThenFaultAndDispose(LoopHarness host)
    {
        var child = new Screen();
        child.Exporter.Run(EditCustom, IntBytes(4));
        Assert.Equal(1, child.ViewModel.Custom.Edits);
        Assert.True(host.Loop.TakesWork);

        OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault.")));
        Assert.True(host.Loop.IsFaulted);
        child.Exporter.Dispose();
        return new WeakReference(child.Exporter);
    }

    // Makes an edit whose check runs at the exit named: the end of the outermost native call, or the end of the delivery
    // turn running, for an edit the screen makes as it receives the title "Draft".
    private static void EditAt(string exit, LoopHarness host, Screen screen, int member, byte[] argument)
    {
        if (exit == "the outermost call")
        {
            screen.Exporter.Run(member, argument);
            return;
        }

        var edited = false;
        screen.Sink.OnReceive = (stream, bytes) =>
        {
            if (edited || stream != Title || new OahuReader(bytes).ReadString() != "Draft")
                return;

            edited = true;
            screen.Exporter.Run(member, argument);
        };

        screen.ViewModel.Title.Set("Draft");
        host.Dispatcher.RunPosted();
        Assert.True(edited);
    }

    // The fault for an edit given another object than its stream forwards.
    private static string OtherObject(string stream) =>
        $"The edit of stream {stream} of EditsViewModel was given a different object from the one the stream forwards to the screen. " +
        "A stream's property returns the same object each time it is read: the likely cause is a property that makes " +
        "a new editable at each read.";

    private static void AssertNothingWentWrong(LoopHarness host)
    {
        Assert.Empty(host.Failures.Failures);
        Assert.Empty(host.Sink.Faults);
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private static byte[] StringBytes(string value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteString(value)).ToArray();

    private static byte[] DoubleBytes(double value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteDouble(value)).ToArray();

    /// <summary>How an edit's result reaches the observers of a <see cref="CustomEditable{T}"/>.</summary>
    public enum Delivery
    {
        /// <summary>
        /// During the edit. That breaks the timing rule of <see cref="IOahuEditable{T}.Edit"/>, which allows no
        /// observer call while it runs, but the value has reached the screen when the check compares it, so it passes.
        /// </summary>
        AtOnce,

        /// <summary>From a callback posted to the loop's thread, as an ObserveOn would.</summary>
        Posted,

        /// <summary>
        /// Through a state source of Oahu's own, set from a callback posted to the app's run loop, as a view model that
        /// wraps one and sets it later would.
        /// </summary>
        Relayed,

        /// <summary>The new value, then the one held before.</summary>
        OldValueLast,

        /// <summary>Not at all.</summary>
        Never,
    }

    // Not inlined, so that nothing on the test's stack refers to the screen once it returns.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference EditThatEnds(LoopHarness host, string ends)
    {
        var screen = new Screen();
        screen.ViewModel.Custom.Delivers = Delivery.Never;
        if (ends.Contains("a second edit", StringComparison.Ordinal))
        {
            // The first edit registers the exporter's check while the loop still takes work.
            screen.Exporter.Run(EditCustom, IntBytes(4));
            Assert.True(host.Loop.TakesWork);
        }

        screen.ViewModel.Custom.ThrowsAfter = new InvalidOperationException("The edit failed.");
        screen.ViewModel.Custom.Edited = ends switch
        {
            "the edit disposes the loop" => host.Loop.Dispose,
            "the edit faults the loop" => () => host.Loop.RaiseFault(new InvalidOperationException("A fault.")),
            "a worker stops the loop during a second edit" => host.StopOnAWorker,
            "a worker faults the loop during a second edit that disposes the exporter" => DisposeAndFaultOnAWorker,
            _ => () => OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault."))),
        };

        screen.Exporter.Run(EditCustom, IntBytes(5));
        return new WeakReference(screen.Exporter);

        void DisposeAndFaultOnAWorker()
        {
            screen.Exporter.Dispose();
            OtherThread.Run(() => host.Loop.RaiseFault(new InvalidOperationException("A fault.")));
        }
    }

    // Edits the stream that makes a new editable each time it is read, and returns that editable, held by nothing.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference EditFresh5(Screen screen)
    {
        screen.Exporter.Run(EditFresh, IntBytes(5));
        return screen.ViewModel.LastFresh!;
    }

    private static bool IsAliveAfterCollecting(WeakReference reference)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return reference.IsAlive;
    }

    /// <summary>An editable that is not Oahu's own, which settles and delivers as the test says.</summary>
    private class CustomEditable<T>(T initial) : IOahuEditable<T>
    {
        private readonly List<IObserver<T>> _observers = [];
        private T _current = initial;

        public Delivery Delivers { get; set; }

        public OahuLoop? Loop { get; set; }

        /// <summary>The state source a <see cref="Delivery.Relayed"/> editable delivers through.</summary>
        public StateSource<T>? Relay { get; set; }

        /// <summary>Posts to the app's run loop, as a synchronization context does.</summary>
        public Action<Action>? PostToApp { get; set; }

        public Exception? ThrowsAfter { get; set; }

        /// <summary>Runs at the end of each edit, before it throws, if it does.</summary>
        public Action? Edited { get; set; }

        public Action? Reading { get; set; }

        public bool ReplaysNothing { get; set; }

        public int Edits { get; private set; }

        public T Current
        {
            get
            {
                Reading?.Invoke();
                return _current;
            }
        }

        public void Edit(T value)
        {
            Edits++;
            var before = _current;
            _current = value;
            switch (Delivers)
            {
                case Delivery.AtOnce:
                    Notify(value);
                    break;
                case Delivery.Posted:
                    Loop!.Post(() => Notify(value));
                    break;
                case Delivery.Relayed:
                    PostToApp!(() => Relay!.Set(value));
                    break;
                case Delivery.OldValueLast:
                    Notify(value);
                    Notify(before);
                    break;
            }

            Edited?.Invoke();
            if (ThrowsAfter is { } thrown)
                throw thrown;
        }

        public IDisposable Subscribe(IObserver<T> observer)
        {
            if (Relay is { } relay)
                return relay.Subscribe(observer);

            _observers.Add(observer);
            if (!ReplaysNothing)
                observer.OnNext(_current);
            return new Subscription(this, observer);
        }

        private void Notify(T value)
        {
            foreach (var observer in _observers.ToArray())
                observer.OnNext(value);
        }

        private sealed class Subscription(CustomEditable<T> editable, IObserver<T> observer) : IDisposable
        {
            public void Dispose() => editable._observers.Remove(observer);
        }
    }

    // A hand-written exporter can pass the same object as two different editable interfaces.
    private sealed class MixedEditable() : CustomEditable<string>(""), IOahuEditable<int>
    {
        private readonly CustomEditable<int> _numbers = new(0);

        int IOahuState<int>.Current => _numbers.Current;

        void IOahuEditable<int>.Edit(int value) => _numbers.Edit(value);

        IDisposable IObservable<int>.Subscribe(IObserver<int> observer) => _numbers.Subscribe(observer);
    }

    // A value whose comparison runs what the test gives it.
    private sealed class Touchy(int number, Action? comparing) : IEquatable<Touchy>
    {
        public int Number { get; } = number;

        public bool Equals(Touchy? other)
        {
            comparing?.Invoke();
            return other is not null && Number == other.Number;
        }

        public override bool Equals(object? obj) => Equals(obj as Touchy);

        public override int GetHashCode() => Number;
    }

    private sealed class Screen
    {
        public Screen(bool connect = true)
        {
            ViewModel.Custom.Loop = OahuLoop.ForCurrentThread;
            Exporter = new EditsExporter(ViewModel);
            if (connect)
                Exporter.Connect(Sink);
        }

        public ViewModel ViewModel { get; } = new();

        public RecordingSink Sink { get; } = new();

        public EditsExporter Exporter { get; }
    }

    private sealed class ViewModel
    {
        public ViewModel()
        {
            Title = new EditableSource<string>("", (current, proposed) =>
            {
                if (AcceptThrows is { } thrown)
                    throw thrown;
                return Refuses ? current : proposed.TrimEnd();
            });
        }

        public bool Refuses { get; set; }

        public Exception? AcceptThrows { get; set; }

        public EditableSource<string> Title { get; }

        public CustomEditable<int> Custom { get; } = new(0);

        public CustomEditable<Touchy> Touchies { get; } = new(new Touchy(0, null));

        public Action? Comparing { get; set; }

        public EditableSource<double> Ratio { get; } = new(1.0);

        public StateSource<int> Plain { get; } = new(0);

        public MixedEditable Mixed { get; } = new();

        public CustomEditable<string> Names { get; } = new("");

        public KeyedListSource<KeyedListSourceTests.Row> Rows { get; } = new();

        /// <summary>A property with no editable behind it.</summary>
        public CustomEditable<int>? Unset => null;

        /// <summary>
        /// A property that breaks the rule for a stream's property: it makes a new editable each time it is read. The
        /// view model holds none of them.
        /// </summary>
        public CustomEditable<int> Fresh
        {
            get
            {
                FreshMade++;
                var made = new CustomEditable<int>(0)
                {
                    Delivers = Delivery.Never,
                    Edited = () =>
                    {
                        FreshEdits++;
                        FreshEdited?.Invoke();
                    },
                };
                LastFresh = new WeakReference(made);
                return made;
            }
        }

        /// <summary>The editable <see cref="Fresh"/> made last, which nothing holds once it is made.</summary>
        public WeakReference? LastFresh { get; private set; }

        public int FreshMade { get; private set; }

        public int FreshEdits { get; private set; }

        public Action? FreshEdited { get; set; }
    }

    private sealed class EditsExporter(ViewModel viewModel) : OahuExporter("EditsViewModel", 0x4544495453564D31UL)
    {
        protected override IDisposable? OpenStream(int stream) => stream switch
        {
            Title => Forward(stream, viewModel.Title, static (writer, value) => writer.WriteString(value)),
            Custom => Forward(stream, viewModel.Custom, static (writer, value) => writer.WriteInt(value)),
            Ratio => Forward(stream, viewModel.Ratio, static (writer, value) => writer.WriteDouble(value)),
            Plain => Forward(stream, viewModel.Plain, static (writer, value) => writer.WriteInt(value)),
            Touchies => Forward(stream, viewModel.Touchies, static (writer, value) => writer.WriteInt(value.Number)),
            NegativeCustom => Forward(stream, viewModel.Custom, static (writer, value) => writer.WriteInt(value)),
            NegativePlain => Forward(stream, viewModel.Plain, static (writer, value) => writer.WriteInt(value)),
            Fresh => Forward(stream, viewModel.Fresh, static (writer, value) => writer.WriteInt(value)),
            Mixed => Forward<string>(stream, viewModel.Mixed, static (writer, value) => writer.WriteString(value)),
            Rows => ForwardList(stream, viewModel.Rows, static (writer, row) => writer.WriteString(row.Text)),

            // The editable of strings, forwarded as a state of objects.
            Names or NegativeNames => Forward<object>(
                stream, viewModel.Names, static (writer, value) => writer.WriteString((string)value)),
            _ => null,
        };

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            switch (member)
            {
                case EditTitle:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadString(), Title, viewModel.Title);
                    break;
                case EditCustom:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Custom, viewModel.Custom);
                    break;
                case EditRatio:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadDouble(), Ratio, viewModel.Ratio);
                    break;
                case EditCustomAsPlain:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Plain, viewModel.Custom);
                    break;
                case EditTouchies:
                    CallEdit(
                        argument,
                        (ref OahuReader reader) => new Touchy(reader.ReadInt(), () => viewModel.Comparing?.Invoke()),
                        Touchies,
                        viewModel.Touchies);
                    break;
                case EditNegativeCustom:
                    CallEdit(
                        argument, static (ref OahuReader reader) => reader.ReadInt(), NegativeCustom, viewModel.Custom);
                    break;
                case EditCustomAsNegativePlain:
                    CallEdit(
                        argument, static (ref OahuReader reader) => reader.ReadInt(), NegativePlain, viewModel.Custom);
                    break;
                case EditCustomAsRows:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Rows, viewModel.Custom);
                    break;
                case EditFresh:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Fresh, viewModel.Fresh);
                    break;
                case EditNames:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadString(), Names, viewModel.Names);
                    break;
                case EditNegativeNames:
                    CallEdit(
                        argument, static (ref OahuReader reader) => reader.ReadString(), NegativeNames, viewModel.Names);
                    break;
                case EditMixedInt:
                    CallEdit<int>(argument, static (ref OahuReader reader) => reader.ReadInt(), Mixed, viewModel.Mixed);
                    break;
                case EditMixedString:
                    CallEdit<string>(argument, static (ref OahuReader reader) => reader.ReadString(), Mixed, viewModel.Mixed);
                    break;
                case EditUnset:
                    CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), Unset, viewModel.Unset!);
                    break;
                case EditNegativeUnset:
                    CallEdit(
                        argument, static (ref OahuReader reader) => reader.ReadInt(), NegativeUnset, viewModel.Unset!);
                    break;
                case EditCustomWithoutReader:
                    CallEdit(argument, null!, Custom, viewModel.Custom);
                    break;
                default:
                    // No member has this number: nothing is called, and Run raises the fault.
                    break;
            }
        }

        /// <summary>An edit made where no call from the native side is in progress, with no editable either.</summary>
        public void EditUnsetOutside() =>
            CallEdit(IntBytes(5), static (ref OahuReader reader) => reader.ReadInt(), Unset, viewModel.Unset!);

        /// <summary>An edit made where no call from the native side is in progress, with no reader either.</summary>
        public void EditWithoutReaderOutside() => CallEdit(IntBytes(5), null!, Custom, viewModel.Custom);
    }

    private sealed class RecordingSink : IOahuSink
    {
        public List<(int Stream, byte[] Bytes)> Messages { get; } = [];

        public Action<int, byte[]>? OnReceive { get; set; }

        public void Receive(int stream, ReadOnlySpan<byte> message)
        {
            var bytes = message.ToArray();
            Messages.Add((stream, bytes));
            OnReceive?.Invoke(stream, bytes);
        }

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");

        public List<byte[]> Bytes(int stream) =>
            [.. Messages.Where(message => message.Stream == stream).Select(message => message.Bytes)];

        public List<int> Ints(int stream) => [.. Bytes(stream).Select(bytes => new OahuReader(bytes).ReadInt())];

        public List<string> Strings(int stream) =>
            [.. Bytes(stream).Select(bytes => new OahuReader(bytes).ReadString())];
    }
}
