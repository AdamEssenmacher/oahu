using System.CodeDom.Compiler;
using System.Globalization;
using System.Reflection;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing;
using AdamE.Oahu.Wire;
using App.Screens;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// The generated exporter of a contract of built-in values, run against the real exporter base: each stream sends the
/// bytes of the wire format, each member reaches the view model with its value, and a number the contract does not have
/// is the base's fault.
/// </summary>
public sealed class BuiltInValuesExporterTests
{
    // The numbers the contract's declaration order gives, as docs/contract-model.md numbers them.
    private const int Count = 0, Title = 1, Refreshed = 2, Running = 3, Ticks = 4, Fraction = 5, Started = 6, Interval = 7, Tint = 8, Due = 9, Alarm = 10, Avatar = 11, Messages = 12;

    private const int EditTitle = 0, EditInterval = 1, EditAlarm = 2, EditAvatar = 3, Reset = 4, Add = 5, Refresh = 6, Load = 7, Sync = 8,
        Find = 9, Skip = 10, Attach = 11;

    private static readonly DateTimeOffset AnInstant = new(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);

    private static readonly DateOnly ADay = new(2024, 2, 29);

    private static readonly OahuBytes SomeBytes = OahuBytes.Create([0x00, 0xff, 0x80]);

    [Fact]
    public void Each_state_replays_its_value_as_the_wire_format_writes_it()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            foreach (var stream in new[] { Count, Title, Running, Ticks, Fraction, Started, Interval, Tint, Due, Alarm, Avatar })
                screen.Exporter.Subscribe(stream);
        });

        Assert.Equal(Bytes(writer => writer.WriteInt(7)), Assert.Single(screen.Sink.Of(Count)));
        Assert.Equal(Bytes(writer => writer.WriteString("Clock")), Assert.Single(screen.Sink.Of(Title)));
        Assert.Equal(Bytes(writer => writer.WriteBool(true)), Assert.Single(screen.Sink.Of(Running)));
        Assert.Equal(Bytes(writer => writer.WriteLong(long.MinValue)), Assert.Single(screen.Sink.Of(Ticks)));
        Assert.Equal(Bytes(writer => writer.WriteDouble(0.25)), Assert.Single(screen.Sink.Of(Fraction)));
        Assert.Equal(Bytes(writer => writer.WriteInstant(AnInstant)), Assert.Single(screen.Sink.Of(Started)));
        Assert.Equal(Bytes(writer => writer.WriteDuration(TimeSpan.FromSeconds(90))), Assert.Single(screen.Sink.Of(Interval)));
        Assert.Equal(Bytes(writer => writer.WriteColor(new OahuColor(1, 2, 3, 4))), Assert.Single(screen.Sink.Of(Tint)));
        Assert.Equal(Bytes(writer => writer.WriteDay(ADay)), Assert.Single(screen.Sink.Of(Due)));
        Assert.Equal(Bytes(writer => writer.WriteTime(new TimeOnly(9, 15))), Assert.Single(screen.Sink.Of(Alarm)));
        Assert.Equal(Bytes(writer => writer.WriteBytes(SomeBytes)), Assert.Single(screen.Sink.Of(Avatar)));
        screen.Loop.Finish();
    }

    [Fact]
    public void A_state_that_changes_and_an_event_that_is_published_are_sent()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            screen.Exporter.Subscribe(Count);
            screen.Exporter.Subscribe(Refreshed);
            screen.Exporter.Subscribe(Messages);
        });
        screen.Loop.Run(() =>
        {
            screen.ViewModel.CountSource.Set(8);
            screen.ViewModel.RefreshedSource.Publish(OahuUnit.Value);
            screen.ViewModel.MessagesSource.Publish("Saved");
        });

        Assert.Equal([Bytes(writer => writer.WriteInt(7)), Bytes(writer => writer.WriteInt(8))], screen.Sink.Of(Count));

        // The no-value type is no bytes: the message is empty.
        Assert.Equal([[]], screen.Sink.Of(Refreshed));
        Assert.Equal([Bytes(writer => writer.WriteString("Saved"))], screen.Sink.Of(Messages));
        screen.Loop.Finish();
    }

    [Fact]
    public void Each_method_is_called_with_its_value()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            screen.Exporter.Run(Reset, []);
            screen.Exporter.Run(Add, Bytes(writer => writer.WriteInt(-3)));
            screen.Exporter.Run(Refresh, []);
            screen.Exporter.Run(Load, Bytes(writer => writer.WriteString("a file")));
            screen.Exporter.Run(Sync, []);
            screen.Exporter.Run(Find, Bytes(writer => writer.WriteString("needle")));
            screen.Exporter.Run(Skip, Bytes(writer =>
            {
                writer.WritePresence(true);
                writer.WriteDay(ADay);
            }));
            screen.Exporter.Run(Skip, Bytes(writer => writer.WritePresence(false)));
            screen.Exporter.Run(Attach, Bytes(writer =>
            {
                writer.WritePresence(true);
                writer.WriteBytes(SomeBytes);
            }));
            screen.Exporter.Run(Attach, Bytes(writer =>
            {
                writer.WritePresence(true);
                writer.WriteBytes(OahuBytes.Empty);
            }));
            screen.Exporter.Run(Attach, Bytes(writer => writer.WritePresence(false)));
        });

        Assert.Equal(
            [
                "Reset", "Add -3", "Refresh", "Load a file", "Sync with a token", "Find needle with a token", "Skip 2024-02-29", "Skip no day",
                "Attach 00ff80", "Attach 0 bytes", "Attach nothing",
            ],
            screen.ViewModel.Calls);
        screen.Loop.Finish();
    }

    [Fact]
    public void An_edit_reaches_its_editable_with_the_value_read()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            screen.Exporter.Run(EditTitle, Bytes(writer => writer.WriteString("Timer")));
            screen.Exporter.Run(EditInterval, Bytes(writer => writer.WriteDuration(TimeSpan.FromMinutes(5))));
            screen.Exporter.Run(EditAlarm, Bytes(writer => writer.WriteTime(TimeOnly.MaxValue)));
            screen.Exporter.Run(EditAvatar, Bytes(writer => writer.WriteBytes(OahuBytes.Create([0xde, 0xad]))));
        });

        Assert.Equal("Timer", screen.ViewModel.TitleSource.Current);
        Assert.Equal(TimeSpan.FromMinutes(5), screen.ViewModel.IntervalSource.Current);
        Assert.Equal(TimeOnly.MaxValue, screen.ViewModel.AlarmSource.Current);
        Assert.Equal(OahuBytes.Create([0xde, 0xad]), screen.ViewModel.AvatarSource.Current);
        screen.Loop.Finish();
    }

    // Each edit must target the same editable object that was forwarded on its stream.
    [Fact]
    public void An_edit_settles_on_its_own_editables_stream()
    {
        using var screen = new Screen();

        screen.Loop.Run(() =>
        {
            foreach (var stream in new[] { Count, Title, Running, Ticks, Fraction, Started, Interval, Tint, Due, Alarm, Avatar })
                screen.Exporter.Subscribe(stream);
        });
        screen.Loop.Run(() => screen.Exporter.Run(EditTitle, Bytes(writer => writer.WriteString("Timer"))));
        screen.Loop.Run(() => screen.Exporter.Run(EditInterval, Bytes(writer => writer.WriteDuration(TimeSpan.FromMinutes(5)))));

        Assert.Equal([Bytes(writer => writer.WriteString("Clock")), Bytes(writer => writer.WriteString("Timer"))], screen.Sink.Of(Title));
        Assert.Equal(
            [Bytes(writer => writer.WriteDuration(TimeSpan.FromSeconds(90))), Bytes(writer => writer.WriteDuration(TimeSpan.FromMinutes(5)))],
            screen.Sink.Of(Interval));
        screen.Loop.Finish();
    }

    [Fact]
    public void A_stream_number_the_contract_does_not_have_is_the_bases_fault()
    {
        using var screen = new Screen();

        var fault = Fault(screen, () => screen.Exporter.Subscribe(13));

        Assert.StartsWith("OpenStream returned null for stream 13 of ClockViewModel:", fault.Message);
        Assert.Empty(screen.Sink.Messages);
    }

    [Fact]
    public void A_member_number_the_contract_does_not_have_is_the_bases_fault()
    {
        using var screen = new Screen();

        var fault = Fault(screen, () => screen.Exporter.Run(12, []));

        Assert.StartsWith("CallMember called no method for member 12 of ClockViewModel:", fault.Message);
        Assert.Empty(screen.ViewModel.Calls);
    }

    [Theory]
    [InlineData(Add, "add", new byte[0])]
    [InlineData(Add, "add", new byte[] { 0x02, 0x00 })]
    [InlineData(Reset, "reset", new byte[] { 0x00 })]
    [InlineData(Load, "load", new byte[] { 0x05, 0x61 })]
    public void An_argument_that_is_not_the_members_value_is_a_fault_and_calls_nothing(int member, string name, byte[] argument)
    {
        using var screen = new Screen();

        var fault = Fault(screen, () => screen.Exporter.Run(member, argument));

        Assert.StartsWith($"Member {member} (ClockViewModel.{name})'s argument is not its value in the wire format:", fault.Message);
        Assert.Empty(screen.ViewModel.Calls);
    }

    [Fact]
    public void The_exporter_says_which_contract_it_is_for()
    {
        using var screen = new Screen();

        Assert.Equal("ClockViewModel", screen.Exporter.ContractName);

        // The hash in the expected text of this contract's exporter, which the analyzers' tests compare with the model's.
        Assert.Equal(0x33cf5104b900ce90UL, screen.Exporter.ContractHash);
    }

    [Fact]
    public void The_exporter_refuses_a_null_view_model()
    {
        using var loop = new OahuTestLoop();

        Assert.Throws<ArgumentNullException>("viewModel", () => new ClockViewModelExporter(null!));
    }

    [Theory]
    [InlineData(typeof(ClockViewModelExporter), typeof(IClockViewModel), "App.Screens", true)]
    [InlineData(typeof(SmallViewModelExporter), typeof(ISmallViewModel), null, false)]
    [InlineData(typeof(App.Outer.NestedViewModelExporter), typeof(App.Outer.Screens.INestedViewModel), "App.Outer", true)]
    [InlineData(typeof(App.Outer.EmptyViewModelExporter), typeof(App.Outer.IEmptyViewModel), "App.Outer", true)]
    public void An_exporter_is_a_sealed_class_beside_its_contract_with_one_constructor(
        Type exporter, Type contract, string? @namespace, bool isPublic)
    {
        Assert.True(exporter.IsSealed);
        Assert.Equal(typeof(OahuExporter), exporter.BaseType);
        Assert.Equal(@namespace, exporter.Namespace);
        Assert.False(exporter.IsNested);
        Assert.Equal(isPublic, exporter.IsPublic);
        Assert.Equal("AdamE.Oahu", exporter.GetCustomAttribute<GeneratedCodeAttribute>()!.Tool);

        var constructor = Assert.Single(exporter.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        Assert.True(constructor.IsPublic);
        Assert.Equal(contract, Assert.Single(constructor.GetParameters()).ParameterType);

        // Nothing of its own is visible beyond the constructor: the rest is the base's.
        Assert.DoesNotContain(
            exporter.GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly),
            member => member is not ConstructorInfo);
    }

    [Fact]
    public void A_contract_whose_names_are_keywords_is_exported()
    {
        using var loop = new OahuTestLoop();
        var viewModel = new NestedViewModel();
        var sink = new RecordingSink();

        loop.Run(() =>
        {
            var exporter = new App.Outer.NestedViewModelExporter(viewModel);
            exporter.Connect(sink);
            exporter.Subscribe(0);
            exporter.Run(0, Bytes(writer => writer.WriteInt(5)));
            exporter.Run(1, Bytes(writer => writer.WriteInt(9)));
        });

        Assert.Equal([Bytes(writer => writer.WriteString("text"))], sink.Of(0));
        Assert.Equal(5, viewModel.@int.Current);
        Assert.Equal(9, viewModel.Event);
        loop.Finish();
    }

    // The fault that ends the run. The test loop throws what the loop says of its first fault, which holds the fault.
    private static OahuFaultException Fault(Screen screen, Action action)
    {
        var thrown = Assert.Throws<OahuFaultException>(() => screen.Loop.Run(action));
        return Assert.IsType<OahuFaultException>(thrown.InnerException);
    }

    private static byte[] Bytes(Action<OahuWriter> write) =>
        new OahuWriter().WriteMessage(write, static (writer, write) => write(writer)).ToArray();

    // A view model, its generated exporter and a sink, on a test loop.
    private sealed class Screen : IDisposable
    {
        public Screen()
        {
            Loop = new OahuTestLoop();
            ViewModel = new ClockViewModel();
            Exporter = new ClockViewModelExporter(ViewModel);
            Loop.Run(() => Exporter.Connect(Sink));
        }

        public OahuTestLoop Loop { get; }

        public ClockViewModel ViewModel { get; }

        public ClockViewModelExporter Exporter { get; }

        public RecordingSink Sink { get; } = new();

        public void Dispose() => Loop.Dispose();
    }

    private sealed class ClockViewModel : IClockViewModel
    {
        public List<string> Calls { get; } = [];

        public StateSource<int> CountSource { get; } = new(7);

        public EditableSource<string> TitleSource { get; } = new("Clock");

        public EventSource<OahuUnit> RefreshedSource { get; } = new();

        public EditableSource<TimeSpan> IntervalSource { get; } = new(TimeSpan.FromSeconds(90));

        public EditableSource<TimeOnly> AlarmSource { get; } = new(new TimeOnly(9, 15));

        public EditableSource<OahuBytes> AvatarSource { get; } = new(SomeBytes);

        public EventSource<string> MessagesSource { get; } = new();

        public IOahuState<int> Count => CountSource;

        public IOahuEditable<string> Title => TitleSource;

        public IOahuEvents<OahuUnit> Refreshed => RefreshedSource;

        public IOahuState<bool> Running { get; } = new StateSource<bool>(true);

        public IOahuState<long> Ticks { get; } = new StateSource<long>(long.MinValue);

        public IOahuState<double> Fraction { get; } = new StateSource<double>(0.25);

        public IOahuState<DateTimeOffset> Started { get; } = new StateSource<DateTimeOffset>(AnInstant);

        public IOahuEditable<TimeSpan> Interval => IntervalSource;

        public IOahuState<OahuColor> Tint { get; } = new StateSource<OahuColor>(new OahuColor(1, 2, 3, 4));

        public IOahuState<DateOnly> Due { get; } = new StateSource<DateOnly>(ADay);

        public IOahuEditable<TimeOnly> Alarm => AlarmSource;

        public IOahuEditable<OahuBytes> Avatar => AvatarSource;

        public IOahuEvents<string> Messages => MessagesSource;

        public void Reset() => Calls.Add("Reset");

        public void Add(int amount) => Calls.Add($"Add {amount}");

        public Task Refresh()
        {
            Calls.Add("Refresh");
            return Task.CompletedTask;
        }

        public Task Load(string name)
        {
            Calls.Add($"Load {name}");
            return Task.CompletedTask;
        }

        public Task Sync(CancellationToken cancellation)
        {
            Calls.Add(cancellation.CanBeCanceled ? "Sync with a token" : "Sync with no token");
            return Task.CompletedTask;
        }

        public Task Find(string text, CancellationToken cancellation)
        {
            Calls.Add(cancellation.CanBeCanceled ? $"Find {text} with a token" : $"Find {text} with no token");
            return Task.CompletedTask;
        }

        public void Skip(DateOnly? day) =>
            Calls.Add(day is { } found ? $"Skip {found.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : "Skip no day");

        // A value with no bytes says so, as hexadecimal digits would not.
        public void Attach(OahuBytes? content) =>
            Calls.Add(content switch
            {
                null => "Attach nothing",
                { IsEmpty: true } => "Attach 0 bytes",
                { } found => $"Attach {Convert.ToHexStringLower(found.AsSpan())}",
            });
    }

    private sealed class NestedViewModel : App.Outer.Screens.INestedViewModel
    {
        public int Event { get; private set; }

        public IOahuState<string> @string { get; } = new StateSource<string>("text");

        public IOahuEditable<int> @int { get; } = new EditableSource<int>(0);

        public void @event(int @class) => Event = @class;
    }
}
