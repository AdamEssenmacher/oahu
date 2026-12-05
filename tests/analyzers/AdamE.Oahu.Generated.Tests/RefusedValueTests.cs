using System.Reflection;
using System.Reflection.Emit;
using AdamE.Oahu.Testing;
using Vectors.Wire;
using Xunit;

namespace AdamE.Oahu.Generated.Tests;

/// <summary>
/// A value the wire format has no bytes for, which C# still lets a view model hand over: a null where the type has no
/// <c>?</c>, an enum value that is none of its enum's members, and a union value that is none of its union's cases.
/// The generated exporter refuses each where it reads it, the app ends in a fault, the end of the app prints a line
/// that says which value to fix, and nothing is sent for the value.
/// </summary>
public sealed class RefusedValueTests
{
    private const string NeverNull = " is null. A value whose type has no ? is never null.";

    private const string OneOfItsMembers = ". An enum's value is one of its members.";

    private static readonly Sampler Sample = new(
        true, 1, 2, 0.5, "text", DateTimeOffset.UnixEpoch, TimeSpan.Zero, Priority.Low, new Screen.Loading(), [], null, new Tagged(new Empty(), 0));

    /// <summary>The cases, by what is wrong.</summary>
    public static TheoryData<string> Cases => [.. Values.Keys];

    // For each case: the stream of the vectors' contract, the value sent on it, and the fault's message.
    private static Dictionary<string, (string Stream, object? Value, string Message)> Values => new(StringComparer.Ordinal)
    {
        // A null, at each position generated code names: a stream's value, a record's field, a field of a union's
        // case, and a list's item.
        ["a stream's string is null"] = (nameof(IVectorsViewModel.SendString), null, "Stream SendString's value" + NeverNull),
        ["a stream's record is null"] = (nameof(IVectorsViewModel.SendItem), null, "Stream SendItem's value" + NeverNull),
        ["a stream's union is null"] = (nameof(IVectorsViewModel.SendScreen), null, "Stream SendScreen's value" + NeverNull),
        ["a record's string is null"] = (nameof(IVectorsViewModel.SendItem), new Item(null!, 1, false, null), "Item.Name" + NeverNull),
        ["a record's record is null"] = (nameof(IVectorsViewModel.SendTagged), new Tagged(null!, 1), "Tagged.Marker" + NeverNull),
        ["a record's union is null"] = (nameof(IVectorsViewModel.SendSampler), Sample with { State = null! }, "Sampler.State" + NeverNull),
        ["a case's string is null"] = (nameof(IVectorsViewModel.SendScreen), new Screen.Failed(null!), "Screen.Failed.Message" + NeverNull),
        ["a case's string is null in a record"] = (nameof(IVectorsViewModel.SendSampler), Sample with { State = new Screen.Failed(null!) }, "Screen.Failed.Message" + NeverNull),
        ["a stream's list has a null string"] = (nameof(IVectorsViewModel.SendListOfString), OahuList.Create("a", null!), "An item of stream SendListOfString's value" + NeverNull),
        ["a stream's list has a null record"] = (nameof(IVectorsViewModel.SendListOfItem), OahuList.Create(new Item("a", 1, false, null), null!), "An item of stream SendListOfItem's value" + NeverNull),
        ["a record's list has a null record"] = (nameof(IVectorsViewModel.SendTree), new Tree("root", [new Tree("leaf", []), null!]), "An item of Tree.Children" + NeverNull),
        ["a case's list has a null union"] = (nameof(IVectorsViewModel.SendShape), new Shape.Group([null!]), "An item of Shape.Group.Shapes" + NeverNull),
        ["a present value's string is null"] = (nameof(IVectorsViewModel.SendMaybeItem), new Item(null!, 1, false, null), "Item.Name" + NeverNull),
        ["a present item's string is null"] = (nameof(IVectorsViewModel.SendSampler), Sample with { Items = [null, new Item(null!, 1, false, null)] }, "Item.Name" + NeverNull),
        ["a row's string is null"] = (
            nameof(IVectorsViewModel.SendBatchOfTaskRow),
            new List<ListOp<TaskRow>> { new ListOp<TaskRow>.Insert(0, new TaskRow("k", null!, false)) },
            "TaskRow.Text" + NeverNull),

        // An enum value that is none of its members: a number the enum does not declare, and two members together.
        ["an enum's value is none of its members"] = (nameof(IVectorsViewModel.SendPriority), (Priority)8, "Priority has no member with the number 8" + OneOfItsMembers),
        ["an enum's value is two members together"] = (nameof(IVectorsViewModel.SendPriority), Priority.High | Priority.Low, "Priority has no member with the number 15" + OneOfItsMembers),
        ["a record's enum is none of its members"] = (nameof(IVectorsViewModel.SendSampler), Sample with { Level = 0 }, "Priority has no member with the number 0" + OneOfItsMembers),
        ["a list's enum is none of its members"] = (nameof(IVectorsViewModel.SendListOfPriority), OahuList.Create(Priority.Low, (Priority)(-1)), "Priority has no member with the number -1" + OneOfItsMembers),

        // A union value that is none of its cases: a type from an assembly the analyzer never saw.
        ["a union's value is none of its cases"] = (nameof(IVectorsViewModel.SendScreen), Paused(), "Screen has no case App.Screens.Paused. A union's value is one of its cases."),
        ["a record's union is none of its cases"] = (nameof(IVectorsViewModel.SendSampler), Sample with { State = Paused() }, "Screen has no case App.Screens.Paused. A union's value is one of its cases."),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_value_with_no_bytes_is_refused_by_name_and_the_end_of_the_app_prints_the_refusal(string what)
    {
        var (name, value, message) = Values[what];
        using var screen = new Sending(name);

        var thrown = Assert.Throws<OahuFaultException>(() => screen.Send(value));

        // The test loop throws what the default end of the app would print, with the fault behind it.
        Assert.Equal("An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: " + message, thrown.Message);
        Assert.Equal(message, Assert.IsType<OahuFaultException>(thrown.InnerException).Message);
        Assert.Empty(screen.Sink.Messages);
    }

    // A keyed list's row and its key are checked by the writer itself, before it calls the row's generated method. So
    // a null row, or a row whose key is null, from a list that is not Oahu's own is refused with the writer's own
    // exception, whose message the end of the app does not print. KeyedListSource refuses both when it is given them.
    [Theory]
    [InlineData("a null row")]
    [InlineData("a row whose key is null")]
    public void A_keyed_list_s_null_row_or_null_key_is_refused_by_the_writer_before_the_rows_method_runs(string what)
    {
        using var screen = new Sending(nameof(IVectorsViewModel.SendBatchOfTaskRow));
        var row = what == "a null row" ? null! : new TaskRow(null!, "text", false);

        var thrown = Assert.Throws<OahuFaultException>(
            () => screen.Send(new List<ListOp<TaskRow>> { new ListOp<TaskRow>.Insert(0, row) }));

        Assert.Equal("An Oahu fault ended the app: System.ArgumentException.", thrown.Message);
        Assert.IsType<ArgumentException>(thrown.InnerException);
        Assert.Empty(screen.Sink.Messages);
    }

    // A union can declare a GetType of its own that hides object's. The refusal names the value's real type and runs
    // nothing of the union's.
    [Fact]
    public void A_union_that_hides_GetType_is_refused_with_the_values_real_type()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IHidingViewModel));
        var exporter = new HidingViewModelExporter((IHidingViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<Hiding>)standIn.Stream(typeof(IHidingViewModel).GetProperty(nameof(IHidingViewModel.Sent))!);
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });
        var outside = (Hiding)Outside(typeof(Hiding), "App.Screens.Hidden");
        Assert.Equal(typeof(int), outside.GetType());
        var asked = Hiding.Asked;

        var thrown = Assert.Throws<OahuFaultException>(() => loop.Run(() => source.Publish(outside)));

        Assert.Equal(
            "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: Hiding has no case App.Screens.Hidden. A union's value is one of its cases.",
            thrown.Message);
        Assert.Equal(asked, Hiding.Asked);
        Assert.Empty(sink.Messages);
    }

    // A list in a list: the position says "an item of" once for each list the value is inside.
    [Fact]
    public void A_null_in_a_list_of_lists_is_named_as_an_item_of_an_item()
    {
        using var loop = new OahuTestLoop();
        var (viewModel, standIn) = StandInViewModel.Of(typeof(IGridViewModel));
        var exporter = new GridViewModelExporter((IGridViewModel)viewModel);
        var sink = new RecordingSink();
        var source = (EventSource<OahuList<OahuList<string>>>)standIn.Stream(typeof(IGridViewModel).GetProperty(nameof(IGridViewModel.Rows))!);
        loop.Run(() =>
        {
            exporter.Connect(sink);
            exporter.Subscribe(0);
        });

        var thrown = Assert.Throws<OahuFaultException>(() => loop.Run(() => source.Publish([["a"], ["b", null!]])));

        Assert.Equal(
            "An Oahu fault ended the app: AdamE.Oahu.OahuFaultException: An item of an item of stream Rows's value" + NeverNull,
            thrown.Message);
        Assert.Empty(sink.Messages);
    }

    // The same streams send a value that has bytes, so each case above fails for its value and not for its stream.
    [Fact]
    public void A_value_that_has_bytes_is_sent_on_each_of_the_cases_streams()
    {
        var sent = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [nameof(IVectorsViewModel.SendString)] = "text",
            [nameof(IVectorsViewModel.SendItem)] = new Item("a", 1, false, null),
            [nameof(IVectorsViewModel.SendScreen)] = new Screen.Failed("x"),
            [nameof(IVectorsViewModel.SendTagged)] = new Tagged(new Empty(), 1),
            [nameof(IVectorsViewModel.SendSampler)] = Sample,
            [nameof(IVectorsViewModel.SendListOfString)] = OahuList.Create("a", "b"),
            [nameof(IVectorsViewModel.SendListOfItem)] = OahuList.Create(new Item("a", 1, false, null)),
            [nameof(IVectorsViewModel.SendTree)] = new Tree("root", [new Tree("leaf", [])]),
            [nameof(IVectorsViewModel.SendShape)] = new Shape.Group([new Shape.Group([])]),
            [nameof(IVectorsViewModel.SendMaybeItem)] = new Item("a", 1, false, null),
            [nameof(IVectorsViewModel.SendBatchOfTaskRow)] = new List<ListOp<TaskRow>> { new ListOp<TaskRow>.Insert(0, new TaskRow("k", "text", false)) },
            [nameof(IVectorsViewModel.SendPriority)] = Priority.Normal,
            [nameof(IVectorsViewModel.SendListOfPriority)] = OahuList.Create(Priority.Low, Priority.High),
        };
        Assert.Equal(Values.Values.Select(value => value.Stream).Distinct().Order(StringComparer.Ordinal), sent.Keys.Order(StringComparer.Ordinal));

        foreach (var (name, value) in sent)
        {
            using var screen = new Sending(name);

            screen.Send(value);

            Assert.Single(screen.Sink.Messages);
            screen.Loop.Finish();
        }
    }

    // A type that derives from the union Screen and is none of its cases, as an assembly that references the union's
    // can declare one. The contract rules refuse such a type in the union's assembly, so it is made here as the
    // program runs, in an assembly this project shows its internals to.
    private static Screen Paused() => (Screen)Outside(typeof(Screen), "App.Screens.Paused");

    private static readonly Lazy<ModuleBuilder> s_outside = new(() => AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("AdamE.Oahu.Generated.Tests.Outside"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Outside"));

    private static readonly Dictionary<string, Type> s_made = new(StringComparer.Ordinal);

    // A value of a new sealed type that derives from the union and declares nothing but what a record must.
    private static object Outside(Type union, string name)
    {
        lock (s_made)
        {
            if (!s_made.TryGetValue(name, out var made))
            {
                var type = s_outside.Value.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, union);
                const BindingFlags inherited = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                var constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator();
                constructor.Emit(OpCodes.Ldarg_0);
                constructor.Emit(OpCodes.Call, union.GetConstructor(inherited, Type.EmptyTypes)!);
                constructor.Emit(OpCodes.Ret);

                // An abstract record leaves one method to each record that derives from it: the one that copies it.
                var copy = union.GetMethod("<Clone>$", inherited)!;
                var copies = type.DefineMethod(copy.Name, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig, union, Type.EmptyTypes);
                var body = copies.GetILGenerator();
                body.Emit(OpCodes.Ldarg_0);
                body.Emit(OpCodes.Ret);
                type.DefineMethodOverride(copies, copy);
                s_made[name] = made = type.CreateType();
            }

            return Activator.CreateInstance(made)!;
        }
    }

    // A stand-in view model, its generated exporter and a sink, on a test loop, with one stream subscribed.
    private sealed class Sending : IDisposable
    {
        private readonly object _source;

        public Sending(string stream)
        {
            var property = typeof(IVectorsViewModel).GetProperty(stream)!;
            var number = Array.IndexOf(typeof(IVectorsViewModel).GetProperties(), property);
            Loop = new OahuTestLoop();
            var (viewModel, standIn) = StandInViewModel.Of(typeof(IVectorsViewModel));
            var exporter = new VectorsViewModelExporter((IVectorsViewModel)viewModel);
            _source = standIn.Stream(property);
            Loop.Run(() =>
            {
                exporter.Connect(Sink);
                exporter.Subscribe(number);
            });
        }

        public OahuTestLoop Loop { get; }

        public RecordingSink Sink { get; } = new();

        public void Send(object? value) => Loop.Run(() => _source.GetType().GetMethod("Publish")!.Invoke(_source, [value]));

        public void Dispose() => Loop.Dispose();
    }
}

[OahuContract]
internal interface IGridViewModel
{
    IOahuEvents<OahuList<OahuList<string>>> Rows { get; }
}

[OahuContract]
internal interface IHidingViewModel
{
    IOahuEvents<Hiding> Sent { get; }
}

// A union whose GetType is its own. It counts the calls that reach it from anything but the test.
internal abstract record Hiding
{
    public static int Asked { get; private set; }

    public new Type GetType()
    {
        Asked++;
        return typeof(int);
    }

    public sealed record Only : Hiding;
}
