using System.ComponentModel;
using System.Windows.Input;
using AdamE.Oahu.Tests.Loop;
using Xunit;

namespace AdamE.Oahu.Tests.Sources;

public sealed class PropertyStateTests
{
    [Fact]
    public void A_null_or_empty_argument_throws_and_names_it()
    {
        var owner = new Owner();

        Assert.Equal("owner", Assert.Throws<ArgumentNullException>(
            () => OahuState.FromProperty(null!, nameof(Owner.Value), () => 1)).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentNullException>(
            () => OahuState.FromProperty(owner, null!, () => 1)).ParamName);
        Assert.Equal("propertyName", Assert.Throws<ArgumentException>(
            () => OahuState.FromProperty(owner, "", () => 1)).ParamName);
        Assert.Equal("read", Assert.Throws<ArgumentNullException>(
            () => OahuState.FromProperty<int>(owner, nameof(Owner.Value), null!)).ParamName);
        Assert.Equal("command", Assert.Throws<ArgumentNullException>(() => OahuState.FromCanExecute(null!)).ParamName);
    }

    [Fact]
    public void It_is_a_state_made_from_notifications_so_a_screen_checks_its_loop()
    {
        var owner = new Owner();

        Assert.IsType<NotificationState<int>>(owner.State());
        Assert.IsType<NotificationState<bool>>(OahuState.FromCanExecute(new Command()));
    }

    [Fact]
    public void Current_reads_the_property_without_a_loop_and_without_a_handler()
    {
        var owner = new Owner { Value = 1 };
        var state = owner.State();

        Assert.Equal(1, state.Current);
        owner.Value = 2;
        Assert.Equal(2, state.Current);
        Assert.Equal(0, owner.Handlers);
    }

    [Fact]
    public void Its_property_changing_reaches_the_observer_in_a_later_turn()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var observer = new RecordingObserver<int>();
        using var subscription = owner.State().Subscribe(observer);

        owner.Change(2);
        Assert.Equal([1], observer.Values);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_event_with_no_property_name_is_a_signal(string? name)
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var observer = new RecordingObserver<int>();
        using var subscription = owner.State().Subscribe(observer);

        owner.Value = 2;
        owner.Raise(name);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
    }

    [Theory]
    [InlineData(nameof(Owner.Other))]
    [InlineData("value")]
    [InlineData("Value ")]
    public void An_event_for_another_property_is_not_a_signal(string name)
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var observer = new RecordingObserver<int>();
        var doubled = OahuState.Derive(owner.State(), value => value * 2);
        using var subscription = doubled.Subscribe(observer);

        owner.Value = 2;
        owner.Raise(name);

        Assert.Equal(0, host.Dispatcher.PostedCount);
        host.Dispatcher.RunPosted();
        Assert.Equal([2], observer.Values);
        // The derived state kept its value: nothing told it of the change.
        Assert.Equal(2, doubled.Current);
    }

    [Fact]
    public void Its_handler_is_there_only_while_it_is_observed_or_watched_and_once_for_all_its_users()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var state = owner.State();
        var doubled = OahuState.Derive(state, value => value * 2);
        Assert.Equal(0, owner.Handlers);

        var direct = state.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, owner.Handlers);
        var derived = doubled.Subscribe(new RecordingObserver<int>());
        Assert.Equal(1, owner.Handlers);

        direct.Dispose();
        Assert.Equal(1, owner.Handlers);
        derived.Dispose();
        Assert.Equal(0, owner.Handlers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void A_subscribe_after_the_last_one_left_adds_a_handler_again_and_receives_changes()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var state = owner.State();
        state.Subscribe(new RecordingObserver<int>()).Dispose();
        owner.Change(2);
        Assert.Equal(0, host.Dispatcher.PostedCount);

        var observer = new RecordingObserver<int>();
        using var subscription = state.Subscribe(observer);
        Assert.Equal(1, owner.Handlers);
        owner.Change(3);
        host.Dispatcher.RunPosted();

        Assert.Equal([2, 3], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_event_raised_off_the_loops_thread_is_a_fault_thrown_to_the_raiser_that_changes_nothing()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var observer = new RecordingObserver<int>();
        var doubled = OahuState.Derive(owner.State(), value => value * 2);
        using var subscription = doubled.Subscribe(observer);

        owner.Value = 2;
        var thrown = OtherThread.Catch(() => owner.Raise(nameof(Owner.Value)));

        Assert.IsType<OahuFaultException>(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(
            "A state made with OahuState.FromProperty was signalled off its loop's thread", fault.Message,
            StringComparison.Ordinal);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal(2, doubled.Current);
    }

    [Fact]
    public void An_event_for_another_property_raised_off_the_loops_thread_is_no_fault()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var observer = new RecordingObserver<int>();
        using var subscription = owner.State().Subscribe(observer);

        Assert.Null(OtherThread.Catch(() => owner.Raise(nameof(Owner.Other))));

        Assert.Empty(host.Sink.Faults);
        Assert.Equal(0, host.Dispatcher.PostedCount);
        Assert.Equal([1], observer.Values);
    }

    [Fact]
    public void A_fault_names_the_factory_that_made_the_state()
    {
        var owner = new Owner();
        var fromProperty = owner.State();
        var fromCanExecute = OahuState.FromCanExecute(new Command());

        // Subscribed on a thread with no loop: the refusal names the factory too.
        Assert.StartsWith(
            "A state made with OahuState.FromProperty was subscribed to on a thread that has no Oahu loop",
            Assert.Throws<InvalidOperationException>(() => fromProperty.Subscribe(new RecordingObserver<int>())).Message,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "A state made with OahuState.FromCanExecute was subscribed to on a thread that has no Oahu loop",
            Assert.Throws<InvalidOperationException>(() => fromCanExecute.Subscribe(new RecordingObserver<bool>())).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_owner_that_changes_and_raises_as_its_property_is_read_is_delivered_the_change()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var state = OahuState.FromProperty(owner, nameof(Owner.Value), () =>
        {
            var value = owner.Value;
            if (owner.Handlers > 0 && value == 1)
                owner.Change(2);
            return value;
        });
        var observer = new RecordingObserver<int>();

        using var subscription = state.Subscribe(observer);
        host.Dispatcher.RunPosted();

        Assert.Equal([1, 2], observer.Values);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void An_owner_that_raises_at_every_read_never_settles_and_faults_at_the_round_limit()
    {
        using var host = new LoopHarness();
        var owner = new Owner { Value = 1 };
        var reads = 0;
        var state = OahuState.FromProperty(owner, nameof(Owner.Value), () =>
        {
            owner.Raise(nameof(Owner.Value));
            return ++reads;
        });
        using var subscription = state.Subscribe(new RecordingObserver<int>());

        host.Dispatcher.RunPosted();

        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.Contains("did not settle", fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_read_throws_goes_to_the_subscriber_and_no_handler_stays()
    {
        using var host = new LoopHarness();
        var owner = new Owner();
        var state = OahuState.FromProperty<int>(owner, nameof(Owner.Value), () => throw new ReadFailed());

        Assert.Throws<ReadFailed>(() => state.Subscribe(new RecordingObserver<int>()));

        Assert.Equal(0, owner.Handlers);
        Assert.Empty(host.Sink.Faults);
    }

    // A handler counts as added from before its add is called: one the add kept before it threw is removed again.
    [Fact]
    public void A_handler_whose_add_kept_it_and_threw_is_removed_again()
    {
        using var host = new LoopHarness();
        var owner = new StoresThenThrows();
        var property = OahuState.FromProperty(owner, "Value", () => 1);
        var canExecute = OahuState.FromCanExecute(owner);
        var editable = OahuEditable.FromProperty(owner, "Value", () => 1, _ => { });

        Assert.Throws<ReadFailed>(() => property.Subscribe(new RecordingObserver<int>()));
        Assert.Throws<ReadFailed>(() => canExecute.Subscribe(new RecordingObserver<bool>()));
        Assert.Throws<ReadFailed>(() => editable.Subscribe(new RecordingObserver<int>()));

        Assert.Equal(0, owner.Handlers);
    }

    [Fact]
    public void Can_execute_reads_the_command_with_a_null_parameter()
    {
        var command = new Command { Can = true };
        var state = OahuState.FromCanExecute(command);

        Assert.True(state.Current);
        command.Can = false;
        Assert.False(state.Current);
        Assert.Equal([null, null], command.Parameters);
        Assert.Equal(0, command.Handlers);
    }

    [Fact]
    public void Can_execute_changing_reaches_the_observer_and_its_handler_is_there_only_while_it_is_observed_or_watched()
    {
        using var host = new LoopHarness();
        var command = new Command { Can = false };
        var state = OahuState.FromCanExecute(command);
        var negated = OahuState.Derive(state, can => !can);
        var observer = new RecordingObserver<bool>();

        var direct = state.Subscribe(observer);
        var derived = negated.Subscribe(new RecordingObserver<bool>());
        Assert.Equal(1, command.Handlers);

        command.Change(true);
        host.Dispatcher.RunPosted();
        Assert.Equal([false, true], observer.Values);

        direct.Dispose();
        Assert.Equal(1, command.Handlers);
        derived.Dispose();
        Assert.Equal(0, command.Handlers);

        using var again = state.Subscribe(new RecordingObserver<bool>());
        Assert.Equal(1, command.Handlers);
        Assert.Empty(host.Sink.Faults);
    }

    [Fact]
    public void What_can_execute_throws_goes_to_the_reader_and_the_subscriber_and_in_a_delivery_is_a_fault()
    {
        using var host = new LoopHarness();
        var command = new Command { Throws = true };
        var state = OahuState.FromCanExecute(command);

        Assert.Throws<ReadFailed>(() => state.Current);
        Assert.Throws<ReadFailed>(() => state.Subscribe(new RecordingObserver<bool>()));
        Assert.Equal(0, command.Handlers);
        Assert.Empty(host.Sink.Faults);

        command.Throws = false;
        var observer = new RecordingObserver<bool>();
        using var subscription = state.Subscribe(observer);
        command.Throws = true;
        command.Change(true);
        host.Dispatcher.RunPosted();

        Assert.IsType<ReadFailed>(Assert.Single(host.Sink.Faults));
        Assert.Equal([false], observer.Values);
    }

    [Fact]
    public void Can_execute_changed_off_the_loops_thread_is_a_fault_thrown_to_the_raiser()
    {
        using var host = new LoopHarness();
        var command = new Command();
        using var subscription = OahuState.FromCanExecute(command).Subscribe(new RecordingObserver<bool>());

        var thrown = OtherThread.Catch(() => command.Change(true));

        Assert.IsType<OahuFaultException>(thrown);
        var fault = Assert.IsType<OahuFaultException>(Assert.Single(host.Sink.Faults));
        Assert.StartsWith(
            "A state made with OahuState.FromCanExecute was signalled off its loop's thread", fault.Message,
            StringComparison.Ordinal);
        Assert.Equal(0, host.Dispatcher.PostedCount);
    }

    [Fact]
    public void A_state_over_a_command_typed_over_a_non_nullable_value_type_is_false_as_it_is_asked_with_null()
    {
        using var host = new LoopHarness();
        var command = new Typed<int>(_ => true);
        var observer = new RecordingObserver<bool>();

        using var subscription = OahuState.FromCanExecute(command).Subscribe(observer);
        command.Change();
        host.Dispatcher.RunPosted();

        Assert.Equal([false], observer.Values);
        Assert.Equal(0, command.Asked);
    }

    [Fact]
    public void A_state_over_a_command_typed_over_a_nullable_value_type_asks_its_predicate_with_null()
    {
        using var host = new LoopHarness();
        var command = new Typed<int?>(parameter => parameter is null);
        var observer = new RecordingObserver<bool>();

        using var subscription = OahuState.FromCanExecute(command).Subscribe(observer);

        Assert.Equal([true], observer.Values);
        Assert.Equal(1, command.Asked);
    }

    // A command typed over its parameter, as CommunityToolkit's RelayCommand<T> is: a null for a non-nullable value
    // type is false, and its predicate is not asked; for a nullable value type or a reference type, null is asked.
    private sealed class Typed<T>(Func<T?, bool> canExecute) : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public int Asked { get; private set; }

        public bool CanExecute(object? parameter)
        {
            if (parameter is null && default(T) is not null)
                return false;
            Asked++;
            return canExecute((T?)parameter);
        }

        public void Execute(object? parameter)
        {
        }

        public void Change() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class ReadFailed : Exception;

    // An owner and a command whose add accessors keep the handler and then throw.
    private sealed class StoresThenThrows : INotifyPropertyChanged, ICommand
    {
        private PropertyChangedEventHandler? _changed;
        private EventHandler? _canExecuteChanged;

        public int Handlers => (_changed?.GetInvocationList().Length ?? 0) +
            (_canExecuteChanged?.GetInvocationList().Length ?? 0);

        event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
        {
            add
            {
                _changed += value;
                throw new ReadFailed();
            }
            remove => _changed -= value;
        }

        event EventHandler? ICommand.CanExecuteChanged
        {
            add
            {
                _canExecuteChanged += value;
                throw new ReadFailed();
            }
            remove => _canExecuteChanged -= value;
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
        }
    }

    private sealed class Owner : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Value { get; set; }

        public int Other { get; set; }

        public int Handlers => PropertyChanged?.GetInvocationList().Length ?? 0;

        public IOahuState<int> State() => OahuState.FromProperty(this, nameof(Value), () => Value);

        public void Change(int value)
        {
            Value = value;
            Raise(nameof(Value));
        }

        public void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private sealed class Command : ICommand
    {
        public event EventHandler? CanExecuteChanged;

        public bool Can { get; set; }

        public bool Throws { get; set; }

        public List<object?> Parameters { get; } = [];

        public int Handlers => CanExecuteChanged?.GetInvocationList().Length ?? 0;

        public bool CanExecute(object? parameter)
        {
            Parameters.Add(parameter);
            return Throws ? throw new ReadFailed() : Can;
        }

        public void Execute(object? parameter)
        {
        }

        public void Change(bool can)
        {
            Can = can;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
