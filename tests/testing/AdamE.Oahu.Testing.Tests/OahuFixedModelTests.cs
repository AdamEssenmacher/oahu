using System.Text.Json;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Testing.Previews;
using AdamE.Oahu.Testing.Tests;
using Xunit;

[assembly: ExtraRegistration(Signature = "oahu 4 contract Extra\nstream 0 state Count: int")]

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// A fixed model: a contract's values given by hand, with no view model. It holds what it was given, has a default
/// only where a generated Swift preview has one, runs nothing, and is captured as a view model is.
/// </summary>
public sealed class OahuFixedModelTests
{
    private static readonly CardRow[] TwoCards = [new("a", "Write"), new("b", "Test")];

    // Every stream given: a test screen receives each value from the real exporter, decoded.
    [Fact]
    public void A_screen_of_a_fixed_model_receives_the_values_given()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values => values
            .Set(m => m.Count, 7)
            .Set(m => m.Maybe, 3)
            .Set(m => m.Names, OahuList.Create("x", "y"))
            .Set(m => m.MaybeNames, OahuList.Create("z"))
            .Set(m => m.Title, " kept as given ")
            .Set(m => m.Note, "noted")
            .Set(m => m.Size, Level.Low)
            .Set(m => m.Outline, new Shape.Circle(new Point(1, 2), 1.5))
            .Rows(m => m.Cards, TwoCards));

        using var test = new OahuTestLoop();
        using var screen = test.Open<IDefaultsViewModel>(model);

        Assert.Equal(7, screen.Model.Count.Current);
        Assert.Equal(3, screen.Model.Maybe.Current);
        Assert.Equal(["x", "y"], screen.Model.Names.Current);
        Assert.Equal(["z"], screen.Model.MaybeNames.Current!.Value);
        Assert.Equal(" kept as given ", screen.Model.Title.Current);
        Assert.Equal("noted", screen.Model.Note.Current);
        Assert.Equal(Level.Low, screen.Model.Size.Current);
        Assert.Equal(new Shape.Circle(new Point(1, 2), 1.5), screen.Model.Outline.Current);
        Assert.Equal(TwoCards, screen.Model.Cards.Items);
        screen.Close();
        test.Finish();
    }

    // Only what must be given is: a nullable value is null, a list empty, a nullable list null, a keyed list of no rows.
    [Fact]
    public void A_nullable_value_a_list_and_a_keyed_list_have_a_value_without_being_given()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(OnlyRequired);

        using var test = new OahuTestLoop();
        using var screen = test.Open<IDefaultsViewModel>(model);

        Assert.Null(screen.Model.Maybe.Current);
        Assert.Empty(screen.Model.Names.Current);
        Assert.Null(screen.Model.MaybeNames.Current);
        Assert.Null(screen.Model.Note.Current);
        Assert.Empty(screen.Model.Cards.Items);
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_contract_whose_every_stream_has_a_default_needs_no_values()
    {
        var model = OahuPreviews.Fixed<IOptionalViewModel>();

        Assert.Null(model.Note.Current);
        Assert.Empty(model.Cards.Items);
    }

    // Each is named, in the order of the streams. The nullable value, the lists and the keyed list are not.
    [Fact]
    public void A_fixed_model_without_a_value_it_needs_is_refused_and_names_each()
    {
        var none = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IDefaultsViewModel>());
        var some = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IDefaultsViewModel>(values => values
            .Set(m => m.Title, "t")
            .Set(m => m.Count, 1)));

        Assert.Equal(
            "The fixed model of contract 'AdamE.Oahu.Testing.Previews.IDefaultsViewModel' was given no value for " +
            "Count, Title, Size, Outline. Give each with Set: only a nullable value, a list and a keyed list have a " +
            "value without one.",
            none.Message);
        Assert.Contains("was given no value for Size, Outline. ", some.Message, StringComparison.Ordinal);
    }

    // The capture of a fixture that returns a fixed model is, stream for stream, that of a view model with the same
    // values: the bytes are the exporter's own.
    [Fact]
    public void A_fixture_of_a_fixed_model_is_captured_as_a_view_model_of_the_same_values_is()
    {
        using var byHand = new MemoryStream();
        using var viewModel = new MemoryStream();

        OahuPreviews.Capture([typeof(ByHand)], byHand);
        OahuPreviews.Capture([typeof(ByViewModel)], viewModel);

        Assert.Equal(Streams(viewModel), Streams(byHand));
        Assert.Contains("\"number\":3,", Streams(byHand), StringComparison.Ordinal);
    }

    // An edit is accepted as proposed, with no rule of a view model's: the board's own trims its title.
    [Fact]
    public void An_editable_of_a_fixed_model_accepts_an_edit_as_proposed()
    {
        var model = OahuPreviews.Fixed<IBoardViewModel>(values => values.Set(m => m.Count, 0).Set(m => m.Title, ""));
        using var test = new OahuTestLoop();
        using var screen = test.Open<IBoardViewModel>(model);

        screen.Model.Title.Edit("  refuse  ");

        Assert.Equal("  refuse  ", screen.Model.Title.Current);
        Assert.Equal("  refuse  ", model.Title.Current);
        screen.Close();
        test.Finish();
    }

    // Through a screen, as native code calls them: nothing changes, nothing fails, and an awaited call completes.
    [Fact]
    public void The_methods_of_a_fixed_model_do_nothing_and_its_events_never_occur()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(OnlyRequired);
        using var test = new OahuTestLoop();
        using var screen = test.Open<IDefaultsViewModel>(model);

        screen.Model.Reset();
        screen.Model.Rename("other");
        test.Run(() => screen.Model.Save());
        test.Run(() => screen.Model.Load(CancellationToken.None));

        Assert.Equal("t", screen.Model.Title.Current);
        Assert.Empty(screen.Received(m => m.Sent));
        Assert.Empty(test.TakeFailures());
        screen.Close();
        test.Finish();
    }

    [Fact]
    public void A_method_of_a_fixed_model_that_returns_a_task_returns_one_already_complete()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(OnlyRequired);

        Assert.True(model.Save().IsCompletedSuccessfully);
        Assert.True(model.Load(new CancellationToken(canceled: true)).IsCompletedSuccessfully);
    }

    // It needs no loop and no thread of its own: made on another thread, with no loop there, it is opened on the test's.
    [Fact]
    public void A_fixed_model_made_on_another_thread_is_opened_on_the_test_loops()
    {
        IDefaultsViewModel? model = null;
        var maker = new Thread(() => model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
            Required(values).Rows(m => m.Cards, TwoCards)));
        maker.Start();
        maker.Join();

        using var test = new OahuTestLoop();
        using var screen = test.Open<IDefaultsViewModel>(model!);

        Assert.Equal(1, screen.Model.Count.Current);
        Assert.Equal(TwoCards, screen.Model.Cards.Items);
        screen.Close();
        test.Finish();
    }

    // Made inside a run of a test loop, with a value of each kind that is not its default: the model is bound to no
    // loop, so another test loop opens it, on this thread once the first has ended, and on another thread's too.
    [Fact]
    public void A_fixed_model_made_under_one_loop_is_opened_under_another()
    {
        static IDefaultsViewModel Make()
        {
            IDefaultsViewModel? made = null;
            using var first = new OahuTestLoop();
            first.Run(() => made = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
                Required(values).Set(m => m.Note, "noted").Set(m => m.Names, ["x"]).Rows(m => m.Cards, TwoCards)));
            first.Finish();
            return made!;
        }

        IDefaultsViewModel? elsewhere = null;
        var maker = new Thread(() => elsewhere = Make());
        maker.Start();
        maker.Join();

        foreach (var model in new[] { Make(), elsewhere! })
        {
            using var second = new OahuTestLoop();
            using var screen = second.Open<IDefaultsViewModel>(model);

            Assert.Equal(1, screen.Model.Count.Current);
            Assert.Equal("t", screen.Model.Title.Current);
            Assert.Equal("noted", screen.Model.Note.Current);
            Assert.Equal(["x"], screen.Model.Names.Current);
            Assert.Equal(TwoCards, screen.Model.Cards.Items);
            screen.Model.Title.Edit("edited");
            Assert.Equal("edited", screen.Model.Title.Current);
            screen.Close();
            second.Finish();
        }
    }

    // A source's Set leaves out a value equal to the one it has, and negative zero equals the zero a source of a
    // double starts with. A fixed model's source is made with the value, so the first replay has the sign.
    [Fact]
    public void A_negative_zero_keeps_its_sign_in_the_model_and_on_the_first_replay()
    {
        var model = OahuPreviews.Fixed<ISignedViewModel>(values => values.Set(m => m.Shown, -0.0).Set(m => m.Amount, -0.0));

        Assert.True(double.IsNegative(model.Shown.Current));
        Assert.True(double.IsNegative(model.Amount.Current));

        using var test = new OahuTestLoop();
        using var screen = test.Open<ISignedViewModel>(model);

        Assert.True(double.IsNegative(Assert.Single(screen.Received(m => m.Shown))));
        Assert.True(double.IsNegative(Assert.Single(screen.Received(m => m.Amount))));
        screen.Close();
        test.Finish();
    }

    // The rows are read once, as they are given: what the fixture does to its own list afterwards is not the model's.
    [Fact]
    public void The_rows_given_are_read_once()
    {
        var rows = new List<CardRow>(TwoCards);
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values => Required(values).Rows(m => m.Cards, rows));

        rows.Clear();

        Assert.Equal(TwoCards, model.Cards.Items);
        using var test = new OahuTestLoop();
        using var screen = test.Open<IDefaultsViewModel>(model);
        Assert.Equal(TwoCards, screen.Model.Cards.Items);
        screen.Close();
        test.Finish();
    }

    // An internal contract, and one nested in an internal class.
    [Fact]
    public void A_fixed_model_is_made_of_a_contract_that_is_not_public()
    {
        var hidden = OahuPreviews.Fixed<IHiddenViewModel>(values => values.Set(m => m.Count, 4));
        var panel = OahuPreviews.Fixed<HiddenPanels.IPanelViewModel>(values => values.Set(m => m.Name, "side"));
        using var test = new OahuTestLoop();
        using var hiddenScreen = test.Open<IHiddenViewModel>(hidden);
        using var panelScreen = test.Open<HiddenPanels.IPanelViewModel>(panel);

        hiddenScreen.Model.Increment();

        Assert.Equal(4, hiddenScreen.Model.Count.Current);
        Assert.Equal("side", panelScreen.Model.Name.Current);
        hiddenScreen.Close();
        panelScreen.Close();
        test.Finish();
    }

    // The type argument written as a type the value converts to: the value is checked against the stream's own type.
    [Fact]
    public void A_value_given_through_a_wider_type_argument_is_checked_against_the_streams_type()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            var wrong = Assert.Throws<ArgumentException>(() => values.Set<object>(m => m.Title, 5));
            Assert.Equal("value", wrong.ParamName);
            Assert.StartsWith(
                "Stream Title's value is a 'System.String', and the value given is a 'System.Int32'.",
                wrong.Message, StringComparison.Ordinal);

            // The refused value gave the stream nothing, so it is still given, here with the others.
            Required(values.Set<object?>(m => m.Note, "as an object"));
        });

        Assert.Equal("as an object", model.Note.Current);
        Assert.Equal("t", model.Title.Current);
    }

    [Fact]
    public void Null_is_refused_for_a_value_that_is_not_nullable()
    {
        OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            var title = Assert.Throws<ArgumentNullException>(() => values.Set(m => m.Title, null!));
            var outline = Assert.Throws<ArgumentNullException>(() => values.Set(m => m.Outline, null!));
            Assert.Equal("value", title.ParamName);
            Assert.StartsWith("Stream Title's value is not nullable.", title.Message, StringComparison.Ordinal);
            Assert.StartsWith("Stream Outline's value is not nullable.", outline.Message, StringComparison.Ordinal);

            // Null for the nullable ones is a value given.
            Required(values.Set(m => m.Note, null).Set(m => m.Maybe, null).Set(m => m.MaybeNames, null));
        });
    }

    [Fact]
    public void A_stream_is_given_once()
    {
        OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            Required(values).Rows(m => m.Cards, TwoCards).Set(m => m.Note, null);

            var count = Assert.Throws<ArgumentException>(() => values.Set(m => m.Count, 2));
            var note = Assert.Throws<ArgumentException>(() => values.Set(m => m.Note, "again"));
            var cards = Assert.Throws<ArgumentException>(() => values.Rows(m => m.Cards, []));

            Assert.Equal("stream", count.ParamName);
            Assert.StartsWith("Stream Count was already given.", count.Message, StringComparison.Ordinal);
            Assert.StartsWith("Stream Note was already given.", note.Message, StringComparison.Ordinal);
            Assert.Equal("list", cards.ParamName);
            Assert.StartsWith("Stream Cards was already given.", cards.Message, StringComparison.Ordinal);
        });
    }

    // A stream of another model, a source of the test's own, and null are none of this model's streams.
    [Fact]
    public void A_selector_that_returns_no_stream_of_the_model_is_refused()
    {
        var other = OahuPreviews.Fixed<IDefaultsViewModel>(OnlyRequired);

        OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            var foreign = Assert.Throws<ArgumentException>(() => values.Set(_ => other.Count, 1));
            Assert.Throws<ArgumentException>(() => values.Set(_ => new StateSource<int>(0), 1));
            Assert.Throws<ArgumentException>(() => values.Set<int>(_ => null!, 1));
            var list = Assert.Throws<ArgumentException>(() => values.Rows(_ => other.Cards, TwoCards));
            Assert.Throws<ArgumentException>(() => values.Rows(_ => new KeyedListSource<CardRow>(), TwoCards));

            Assert.Equal("stream", foreign.ParamName);
            Assert.StartsWith(
                "The selector must return a state or an editable of the model it is given, as in model => model.Title.",
                foreign.Message, StringComparison.Ordinal);
            Assert.Equal("list", list.ParamName);
            Assert.StartsWith(
                "The selector must return a keyed list of the model it is given, as in model => model.Tasks.",
                list.Message, StringComparison.Ordinal);
            Required(values);
        });

        Assert.Empty(other.Cards.Items);
    }

    [Fact]
    public void A_null_selector_and_null_rows_are_refused()
    {
        OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            Assert.Equal("stream", Assert.Throws<ArgumentNullException>(() => values.Set<int>(null!, 1)).ParamName);
            Assert.Equal("list", Assert.Throws<ArgumentNullException>(() => values.Rows<CardRow>(null!, [])).ParamName);
            Assert.Equal("rows", Assert.Throws<ArgumentNullException>(() => values.Rows(m => m.Cards, null!)).ParamName);
            Required(values);
        });
    }

    // The source refuses them, as it does a view model's, and the list was given nothing: it can be given again.
    [Fact]
    public void Rows_that_are_not_valid_are_refused_and_leave_the_list_to_be_given()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            Assert.Throws<ArgumentException>(() => values.Rows(m => m.Cards, [new("a", "One"), new("a", "Two")]));
            Assert.Throws<ArgumentException>(() => values.Rows(m => m.Cards, [null!]));

            Required(values).Rows(m => m.Cards, TwoCards);
        });

        Assert.Equal(TwoCards, model.Cards.Items);
    }

    // Rows that are read lazily run the fixture's code inside Rows. The list counts as given by then, so that code
    // cannot give it rows which this call would then replace.
    [Fact]
    public void Rows_that_give_the_list_again_as_they_are_read_are_refused_there()
    {
        ArgumentException? inner = null;
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            IEnumerable<CardRow> GivesAgain()
            {
                inner = Assert.Throws<ArgumentException>(() => values.Rows(m => m.Cards, [new("a", "Inner")]));
                yield return new("b", "Outer");
            }

            Required(values).Rows(m => m.Cards, GivesAgain());
        });

        Assert.StartsWith("Stream Cards was already given.", inner!.Message, StringComparison.Ordinal);
        Assert.Equal([new CardRow("b", "Outer")], model.Cards.Items);
    }

    // Rows whose reading throws gave the list nothing, so it can still be given.
    [Fact]
    public void Rows_whose_reading_throws_leave_the_list_to_be_given()
    {
        var broke = new FormatException("The rows broke.");
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            IEnumerable<CardRow> Throws()
            {
                yield return new("a", "One");
                throw broke;
            }

            Assert.Same(broke, Assert.Throws<FormatException>(() => values.Rows(m => m.Cards, Throws())));

            Required(values).Rows(m => m.Cards, TwoCards);
        });

        Assert.Equal(TwoCards, model.Cards.Items);
    }

    // A selector that gives its own stream, and then selects it, selects a stream already given.
    [Fact]
    public void A_selector_that_gives_its_own_stream_is_refused_as_given_twice()
    {
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            var count = Assert.Throws<ArgumentException>(() => values.Set(
                m =>
                {
                    values.Set(inner => inner.Count, 5);
                    return m.Count;
                },
                6));
            var cards = Assert.Throws<ArgumentException>(() => values.Rows(
                m =>
                {
                    values.Rows(inner => inner.Cards, TwoCards);
                    return m.Cards;
                },
                []));

            Assert.StartsWith("Stream Count was already given.", count.Message, StringComparison.Ordinal);
            Assert.StartsWith("Stream Cards was already given.", cards.Message, StringComparison.Ordinal);
            values.Set(m => m.Title, "t").Set(m => m.Size, Level.High).Set(m => m.Outline, new Shape.Dot());
        });

        Assert.Equal(5, model.Count.Current);
        Assert.Equal(TwoCards, model.Cards.Items);
    }

    // The values a closure kept give nothing once the model is returned, so a captured model does not change.
    [Fact]
    public void The_values_give_nothing_after_the_model_is_returned()
    {
        OahuFixedValues<IDefaultsViewModel>? kept = null;
        var model = OahuPreviews.Fixed<IDefaultsViewModel>(values => kept = Required(values));

        var set = Assert.Throws<InvalidOperationException>(() => kept!.Set(m => m.Note, "late"));
        Assert.Throws<InvalidOperationException>(() => kept!.Rows(m => m.Cards, TwoCards));
        Assert.Throws<InvalidOperationException>(() => kept!.Set<int>(null!, 1));

        Assert.Equal(
            "The fixed model has been returned, and its values are given only inside the closure of Fixed.", set.Message);
        Assert.Null(model.Note.Current);
        Assert.Empty(model.Cards.Items);
    }

    // What the closure throws is what Fixed throws, and the values it kept give nothing more.
    [Fact]
    public void A_closure_that_throws_ends_the_giving()
    {
        OahuFixedValues<IDefaultsViewModel>? kept = null;
        var broke = new FormatException("The closure broke.");

        var thrown = Assert.Throws<FormatException>(() => OahuPreviews.Fixed<IDefaultsViewModel>(values =>
        {
            kept = values;
            throw broke;
        }));

        Assert.Same(broke, thrown);
        Assert.Throws<InvalidOperationException>(() => kept!.Set(m => m.Count, 1));
    }

    [Fact]
    public void A_type_argument_that_is_not_an_interface_is_refused()
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<TasksViewModel>());

        Assert.Equal(
            "Fixed takes the contract interface as its type argument, and " +
            "'AdamE.Oahu.Testing.Previews.TasksViewModel' is not an interface. Call it as in " +
            "Fixed<IContract>(values => ...).",
            thrown.Message);
    }

    // No registration, two, and a signature that cannot be read: each as a test screen's Open says it.
    [Fact]
    public void A_contract_whose_registration_cannot_be_read_is_refused()
    {
        var none = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IDisposable>());
        var twice = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<ITwice>());
        var garbled = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IGarbled>());

        Assert.Equal("No exporter is registered for contract 'System.IDisposable'.", none.Message);
        Assert.StartsWith("2 exporters are registered for contract", twice.Message, StringComparison.Ordinal);
        Assert.Contains("records a signature this testing package cannot read", garbled.Message, StringComparison.Ordinal);
    }

    // A signature's stream the interface lacks, and a property of the interface the signature lacks.
    [Fact]
    public void A_contract_whose_properties_are_not_its_signatures_streams_is_refused()
    {
        var lacks = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IMismatched>());
        var extra = Assert.Throws<InvalidOperationException>(() => OahuPreviews.Fixed<IExtra>());

        Assert.Equal(
            "Contract 'AdamE.Oahu.Testing.Tests.IMismatched' cannot have a fixed model: its signature has the stream " +
            "Count, a IOahuState, and the interface has no such property.",
            lacks.Message);
        Assert.Equal(
            "Contract 'AdamE.Oahu.Testing.Tests.IExtra' cannot have a fixed model: its interface declares More, " +
            "which its signature does not have.",
            extra.Message);
    }

    // The values every fixed model of the defaults contract needs.
    private static OahuFixedValues<IDefaultsViewModel> Required(OahuFixedValues<IDefaultsViewModel> values) => values
        .Set(m => m.Count, 1)
        .Set(m => m.Title, "t")
        .Set(m => m.Size, Level.High)
        .Set(m => m.Outline, new Shape.Dot());

    private static void OnlyRequired(OahuFixedValues<IDefaultsViewModel> values) => Required(values);

    // The streams of a capture's one preview, as they are written.
    private static string Streams(MemoryStream capture)
    {
        using var json = JsonDocument.Parse(capture.ToArray());
        return json.RootElement.GetProperty("previews")[0].GetProperty("streams").GetRawText();
    }

    private static class ByHand
    {
        [OahuPreview]
        public static ITasksViewModel Seeded() => OahuPreviews.Fixed<ITasksViewModel>(values => values
            .Set(m => m.Note, "Due today")
            .Set(m => m.Draft, "Buy milk")
            .Rows(m => m.Tasks, [new TaskRow("a", "Write"), new TaskRow("b", "Test")]));
    }

    private static class ByViewModel
    {
        [OahuPreview]
        public static ITasksViewModel Seeded() => TasksPreviews.Seeded();
    }
}

/// <summary>A contract whose interface has a property its recorded signature lacks.</summary>
internal interface IExtra
{
    IOahuState<int> Count { get; }

    IOahuState<int> More { get; }
}

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class ExtraRegistrationAttribute : OahuExporterRegistrationAttribute<IExtra>
{
    public override OahuExporter CreateExporter(IExtra viewModel) => throw new NotSupportedException();
}
