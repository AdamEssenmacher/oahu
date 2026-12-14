using System.ComponentModel;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Tests.Loop;
using AdamE.Oahu.Wire;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class PropertyEditableTests
{
    [Fact]
    public void A_null_or_empty_argument_throws_and_names_it()
    {
        var owner = new Owner();

        Assert.Equal("owner", Assert.Throws<ArgumentNullException>(
            () => OahuEditable.FromProperty(null!, nameof(Owner.Value), () => 1, _ => { })).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentNullException>(
            () => OahuEditable.FromProperty(owner, null!, () => 1, _ => { })).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentException>(
            () => OahuEditable.FromProperty(owner, "", () => 1, _ => { })).ParamName);
        Assert.Equal("read", Assert.Throws<ArgumentNullException>(
            () => OahuEditable.FromProperty<int>(owner, nameof(Owner.Value), null!, _ => { })).ParamName);
        Assert.Equal("write", Assert.Throws<ArgumentNullException>(
            () => OahuEditable.FromProperty(owner, nameof(Owner.Value), () => 1, null!)).ParamName);
    }

    [Fact]
    public void Its_state_is_a_state_made_from_notifications_over_the_property()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();

        Assert.IsAssignableFrom<NotificationState<int>>(editable);
        Assert.Equal(1, editable.Current);
        using (editable.Subscribe(observer))
        {
            Assert.Equal(1, owner.Handlers);
            owner.Change(2);
            host.Dispatcher.RunPosted();
        }

        Assert.Equal([1, 2], observer.Values);
        Assert.Equal(0, owner.Handlers);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_whose_setter_takes_the_value_is_delivered_once_whether_the_setter_raises_or_not(bool raises)
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = raises };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        var doubled = new RecordingObserver<int>();
        using var subscription = editable.Subscribe(observer);
        using var derived = OahuState.Derive(editable, value => value * 2).Subscribe(doubled);

        editable.Edit(2);
        Assert.Equal(2, editable.Current);
        Assert.Equal([1], observer.Values);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Equal([2, 4], doubled.Values);
        Assert.Equal([2], owner.Writes);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edit_whose_setter_normalises_the_value_is_delivered_as_the_setter_left_it(bool raises)
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = raises, Normalise = value => Math.Min(value, 10) };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        using var subscription = editable.Subscribe(observer);

        editable.Edit(50);
        host.Dispatcher.RunPosted();

        Assert.Equal(10, editable.Current);
        Assert.Equal([1, 10], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_whose_setter_refuses_the_value_delivers_nothing_and_leaves_Current_as_it_was()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Refuses = true };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        using var subscription = editable.Subscribe(observer);

        editable.Edit(2);
        host.Dispatcher.RunPosted();

        Assert.Equal(1, editable.Current);
        Assert.Equal([1], observer.Values);
        Assert.Equal([2], owner.Writes);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_a_setter_throws_goes_to_the_editor_at_once_and_the_delivery_reads_back_what_it_changed(bool changedFirst)
    {
        using var host = new LoopHarness();
        var failure = new WriteFailed();
        var owner = new Owner { Value = 1, Raises = false, Throws = failure, ChangesBeforeThrowing = changedFirst };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        using var subscription = editable.Subscribe(observer);

        Assert.Same(failure, Assert.Throws<WriteFailed>(() => editable.Edit(2)));
        Assert.Equal([1], observer.Values);
        host.Dispatcher.RunPosted();

        // What it changed before it threw is delivered; if it changed nothing, nothing is.
        Assert.Equal(changedFirst ? [1, 2] : [1], observer.Values);
        Assert.Equal(changedFirst ? 2 : 1, editable.Current);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_off_the_loops_thread_is_a_fault_and_the_setter_is_not_called()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();
        using var subscription = editable.Subscribe(new RecordingObserver<int>());

        var thrown = OtherThread.Catch(() => editable.Edit(2));

        Assert.IsType<OahuFaultException>(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("was edited off its loop's thread", fault.Message, StringComparison.Ordinal);
        Assert.Empty(owner.Writes);
        Assert.Equal(1, editable.Current);
    }

    [Fact]
    public void Its_property_changing_off_the_loops_thread_is_a_fault_that_names_its_factory()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        using var subscription = owner.Editable().Subscribe(new RecordingObserver<int>());

        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => owner.Change(2)));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(
            "An editable made with OahuEditable.FromProperty was signalled off its loop's thread", fault.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_edit_on_a_thread_with_no_loop_before_it_is_bound_throws_and_the_setter_is_not_called()
    {
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();

        var refusal = Assert.Throws<InvalidOperationException>(() => editable.Edit(2));

        Assert.Contains("edited on a thread that has no Oahu loop", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(owner.Writes);
    }

    [Fact]
    public void An_edit_while_it_is_not_observed_sets_the_property_binds_and_queues_nothing()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();

        editable.Edit(2);

        Assert.Equal(2, editable.Current);
        Assert.Equal(0, owner.Handlers);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.IsType<OahuFaultException>(OtherThread.Catch(() => editable.Edit(3)));
        Assert.Single(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_from_inside_the_setter_is_one_more_write_and_the_last_value_is_delivered_once()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        IOahuEditable<int>? editable = null;
        owner.Written = value =>
        {
            if (value == 2)
                editable!.Edit(3);
        };
        editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        using var subscription = editable.Subscribe(observer);

        editable.Edit(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([2, 3], owner.Writes);
        Assert.Equal([1, 3], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_from_a_delivery_is_delivered_later_in_that_turn()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>(then: value =>
        {
            if (value == 2)
                editable.Edit(4);
        });
        using var subscription = editable.Subscribe(observer);

        editable.Edit(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2, 4], observer.Values);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData("takes it")]
    [InlineData("takes it without raising")]
    [InlineData("normalises it")]
    [InlineData("refuses it")]
    [Trait("EditSettlement", "RequiresVerification")]
    public void An_edit_from_a_screen_settles_before_the_call_returns(string setter)
    {
        using var host = new LoopHarness();
        var owner = new Owner
        {
            Value = 1,
            Raises = setter != "takes it without raising",
            Refuses = setter == "refuses it",
            Normalise = setter == "normalises it" ? value => value * 10 : null,
        };
        var screen = new Screen(owner.Editable());
        screen.Exporter.Subscribe(0);

        screen.Exporter.Run(0, IntBytes(2));

        int[] expected = setter switch
        {
            "refuses it" => [1],
            "normalises it" => [1, 20],
            _ => [1, 2],
        };
        Assert.Equal(expected, screen.Sink.Values);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_setter_that_applies_the_value_in_a_later_turn_is_not_caught_and_the_screen_shows_the_old_value_first(bool raisesWhenApplied)
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = raisesWhenApplied, ApplyLater = action => host.Dispatcher.TryPost(action) };
        var screen = new Screen(owner.Editable());
        screen.Exporter.Subscribe(0);

        screen.Exporter.Run(0, IntBytes(2));

        // The check compared the value sent with the property as the setter left it: the same, so no fault.
        Assert.Equal([1], screen.Sink.Values);
        Assert.Empty(host.Sink.Faults);

        host.Dispatcher.RunPosted();
        Assert.Equal(2, owner.Value);
        if (raisesWhenApplied)
            Assert.Equal([1, 2], screen.Sink.Values);
        else
            Assert.Equal([1], screen.Sink.Values);
        Assert.Empty(host.Sink.Faults);
        Assert.Empty(host.Failures.Failures);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_setter_whose_value_lands_later_in_the_same_turn_is_caught_by_the_settlement_check()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = false };
        var x = new StateSource<int>(1);
        var y = new StateSource<int>(1);
        // The setter sets x; x's observer sets y; y's observer assigns the property, without raising. The editable is
        // queued after x and before y, so it delivers the old value, and the property changes later in that turn.
        using var fromX = x.Subscribe(new RecordingObserver<int>(then: y.Set));
        using var fromY = y.Subscribe(new RecordingObserver<int>(then: value => owner.Value = value));
        var screen = new Screen(OahuEditable.FromProperty(owner, nameof(Owner.Value), () => owner.Value, x.Set));
        screen.Exporter.Subscribe(0);

        screen.Exporter.Run(0, IntBytes(2));

        Assert.Equal(2, owner.Value);
        Assert.Equal([1], screen.Sink.Values);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("before its value settled", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_setter_whose_value_lands_later_in_the_same_turn_with_the_event_is_delivered_again_and_passes_the_check()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = false };
        var x = new StateSource<int>(1);
        var y = new StateSource<int>(1);
        // As above, but y's observer changes the property with the event: another round of the turn delivers it, so
        // the last value sent is the property's once the turn has finished.
        using var fromX = x.Subscribe(new RecordingObserver<int>(then: y.Set));
        using var fromY = y.Subscribe(new RecordingObserver<int>(then: owner.Change));
        var screen = new Screen(OahuEditable.FromProperty(owner, nameof(Owner.Value), () => owner.Value, x.Set));
        screen.Exporter.Subscribe(0);

        screen.Exporter.Run(0, IntBytes(2));

        Assert.Equal(2, owner.Value);
        Assert.Equal([1, 2], screen.Sink.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    [Trait("EditSettlement", "RequiresVerification")]
    public void A_setter_that_throws_from_a_screen_is_a_failure_and_what_it_changed_reaches_the_screen()
    {
        using var host = new LoopHarness();
        var failure = new WriteFailed();
        var owner = new Owner { Value = 1, Raises = false, Throws = failure, ChangesBeforeThrowing = true };
        var screen = new Screen(owner.Editable());
        screen.Exporter.Subscribe(0);

        screen.Exporter.Run(0, IntBytes(2));

        Assert.Equal([1, 2], screen.Sink.Values);
        Assert.Same(failure, Assert.Single(host.Failures.Failures));
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_edit_from_a_screen_of_another_loop_is_a_fault_before_the_setter_runs()
    {
        var owner = new Owner { Value = 1 };
        var editable = owner.Editable();
        using (new LoopHarness())
            editable.Edit(2);

        using var replacement = new LoopHarness();
        var screen = new Screen(editable);
        screen.Exporter.Run(0, IntBytes(3));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(replacement.Sink.Faults));
        Assert.Contains(
            "cannot edit an editable made with OahuEditable.FromProperty bound to a different loop", fault.Message,
            StringComparison.Ordinal);
        Assert.Equal([2], owner.Writes);
    }

    [Fact]
    public void An_edit_from_a_screen_of_another_loop_of_an_editable_source_names_an_editable_source()
    {
        var editable = new EditableSource<int>(1);
        using (new LoopHarness())
            editable.Edit(2);

        using var replacement = new LoopHarness();
        var screen = new Screen(editable);
        screen.Exporter.Run(0, IntBytes(3));

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(replacement.Sink.Faults));
        Assert.Contains("cannot edit an editable source bound to a different loop", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_edit_of_an_editable_observed_only_through_a_derived_state_reaches_it_when_the_setter_does_not_raise()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1, Raises = false };
        var editable = owner.Editable();
        var observer = new RecordingObserver<int>();
        using var subscription = OahuState.Derive(editable, value => value * 10).Subscribe(observer);

        editable.Edit(2);
        host.Dispatcher.RunPosted();

        Assert.Equal([10, 20], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    private static byte[] IntBytes(int value) =>
        new OahuWriter().WriteMessage(value, static (writer, value) => writer.WriteInt(value)).ToArray();

    private sealed class WriteFailed : Exception;

    // A view model's property, whose setter may raise, normalise, refuse, throw or apply later as the test says.
    private sealed class Owner : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Value { get; set; }

        public bool Raises { get; set; } = true;

        public bool Refuses { get; set; }

        public Func<int, int>? Normalise { get; set; }

        public Exception? Throws { get; set; }

        public bool ChangesBeforeThrowing { get; set; }

        public Action<Action>? ApplyLater { get; set; }

        public Action<int>? Written { get; set; }

        public List<int> Writes { get; } = [];

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public IOahuEditable<int> Editable() =>
            OahuEditable.FromProperty(this, nameof(Value), () => Value, Write);

        public void Change(int value)
        {
            Value = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }

        private void Write(int value)
        {
            Writes.Add(value);
            if (Throws is { } thrown)
            {
                if (ChangesBeforeThrowing)
                    Value = value;
                throw thrown;
            }

            if (Refuses)
                return;

            var settled = Normalise?.Invoke(value) ?? value;
            if (ApplyLater is { } later)
            {
                later(() => Apply(settled));
                return;
            }

            Apply(settled);
            Written?.Invoke(value);
        }

        private void Apply(int value)
        {
            Value = value;
            if (Raises)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }

    private sealed class Screen
    {
        public Screen(IOahuEditable<int> editable)
        {
            Exporter = new EditableExporter(editable);
            Exporter.Connect(Sink);
        }

        public IntSink Sink { get; } = new();

        public EditableExporter Exporter { get; }
    }

    private sealed class EditableExporter(IOahuEditable<int> editable) : OahuExporter("PropertyViewModel", 0x50524F5056UL)
    {
        protected override IDisposable? OpenStream(int stream) =>
            stream == 0 ? Forward(stream, editable, static (writer, value) => writer.WriteInt(value)) : null;

        protected override void CallMember(int member, ReadOnlySpan<byte> argument)
        {
            if (member == 0)
                CallEdit(argument, static (ref OahuReader reader) => reader.ReadInt(), 0, editable);
        }
    }

    private sealed class IntSink : IOahuSink
    {
        public List<int> Values { get; } = [];

        public void Receive(int stream, ReadOnlySpan<byte> message) => Values.Add(new OahuReader(message).ReadInt());

        public void Complete(long call) => throw new NotSupportedException("No member is run awaited here.");
    }
}
