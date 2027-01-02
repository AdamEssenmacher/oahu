using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>Typing into a text field bound to an editable, one key at a time as a terminal delivers them.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class TextTests
{
    [Fact]
    public void Each_key_is_one_proposal_and_the_field_shows_what_the_editable_settled_on()
    {
        // The view model keeps upper case, refuses a digit and takes two spaces as one.
        var proposals = new List<string>();
        var name = new EditableSource<string>("", (current, proposed) =>
        {
            proposals.Add(proposed);
            return proposed.Any(char.IsDigit)
                ? current
                : proposed.ToUpperInvariant().Replace("  ", " ", StringComparison.Ordinal);
        });
        TextField? field = null;
        Headless.Run(
            ui =>
            {
                var window = new Window { Title = "Name" };
                field = new TextField { Width = 20 };
                var binding = OahuTextField.Bind(field, name);
                var mirror = new Label { Y = 2, Width = Dim.Fill() };
                var observations = OahuObservations.Attach(
                    () => mirror.Text = $"Hello, {name.Current}!", observe => observe.Observe(name));
                window.Add(field, mirror);
                window.Disposing += (_, _) =>
                {
                    binding.Dispose();
                    observations.Dispose();
                };
                return window;
            },
            ui =>
            {
                ui.WaitForScreen("Hello, !");
                ui.Type("ab");
                Assert.Equal(("AB", "AB", 2), State(ui));
                ui.WaitForScreen("Hello, AB!");

                // A refused key changes nothing, and the insertion point stays.
                ui.Type("1");
                Assert.Equal(("AB", "AB", 2), State(ui));

                // In the middle of the text.
                ui.Press(Key.CursorLeft);
                ui.Press(Key.CursorLeft);
                ui.Type("c");
                Assert.Equal(("CAB", "CAB", 1), State(ui));
                ui.Type("7");
                Assert.Equal(("CAB", "CAB", 1), State(ui));
                ui.Type("d");
                Assert.Equal(("CDAB", "CDAB", 2), State(ui));
                ui.Press(Key.Backspace);
                Assert.Equal(("CAB", "CAB", 1), State(ui));
                ui.Press(Key.Delete);
                Assert.Equal(("CB", "CB", 1), State(ui));
                Assert.Equal(["a", "Ab", "AB1", "cAB", "C7AB", "CdAB", "CAB", "CB"], ui.OnUi(proposals.ToArray));
                var screen = ui.WaitForScreen("Hello, CB!");
                Assert.Contains("CB", screen.Split('\n')[1], StringComparison.Ordinal);

                // The view model changes the text: the field follows in the next iteration and proposes nothing.
                ui.OnUi(() => name.Set("Grace"));
                ui.WaitFor(() => field!.Text == "Grace", "the field to show the view model's text");
                ui.WaitForScreen("Hello, Grace!");
                Assert.Equal(8, ui.OnUi(() => proposals.Count));
                Assert.Equal(1, ui.OnUi(() => field!.InsertionPoint));
                ui.Press(Key.End);
                ui.Type("!");
                Assert.Equal(("GRACE!", "GRACE!", 6), State(ui));

                // A correction that comes to the text the field already shows: the second space, at the end and
                // in the middle.
                ui.Type(" ");
                Assert.Equal(("GRACE! ", "GRACE! ", 7), State(ui));
                ui.Type(" ");
                Assert.Equal(("GRACE! ", "GRACE! ", 7), State(ui));
                ui.Press(Key.CursorLeft);
                ui.Type(" ");
                Assert.Equal(("GRACE! ", "GRACE! ", 6), State(ui));
                ui.Type("x");
                Assert.Equal(("GRACE!X ", "GRACE!X ", 7), State(ui));
                ui.WaitForScreen("Hello, GRACE!X !");
            });

        (string Field, string Model, int InsertionPoint) State(Headless ui) =>
            ui.OnUi(() => (field!.Text, name.Current, field.InsertionPoint));
    }
}
