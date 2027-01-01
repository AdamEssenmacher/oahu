using System.Collections.ObjectModel;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>A keyed list in a list view: what is drawn after each batch, and what the keyboard selects.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class ListTests
{
    private sealed record Row(string Key, string Text) : IOahuKeyed;

    [Fact]
    public void Each_batch_is_drawn_whole_and_the_selection_stays_with_its_row()
    {
        var rows = new KeyedListSource<Row>();
        ListView? view = null;
        OahuListSource<Row>? source = null;
        var opened = new List<string>();
        var changes = 0;
        Headless.Run(
            ui =>
            {
                rows.Reconcile([new Row("1", "Buy milk"), new Row("2", "Write the report"), new Row("3", "Call Ada")]);
                var window = new Window { Title = "Tasks" };
                view = new ListView { Width = Dim.Fill(), Height = Dim.Fill() };
                source = OahuListSource<Row>.Bind(view, rows, row => row.Text);
                source.CollectionChanged += (_, _) => changes++;
                view.Accepting += (_, e) =>
                {
                    e.Handled = true;
                    if (view.SelectedItem is { } index)
                        opened.Add(source.Rows[index].Key);
                };
                window.Add(view);
                window.Disposing += (_, _) => source.Dispose();
                return window;
            },
            ui =>
            {
                var screen = ui.WaitForScreen("Call Ada");
                Assert.True(
                    Index(screen, "Buy milk") < Index(screen, "Write the report")
                    && Index(screen, "Write the report") < Index(screen, "Call Ada"),
                    screen);

                // The arrow keys move to the third row, and Enter opens it.
                for (var presses = 0; presses < 5 && ui.OnUi(() => view!.SelectedItem) != 2; presses++)
                    ui.Press(Key.CursorDown);
                Assert.Equal(2, ui.OnUi(() => view!.SelectedItem));
                ui.Press(Key.Enter);
                Assert.Equal(["3"], ui.OnUi(opened.ToArray));

                // One batch: a row goes, one is renamed to a shorter text, one arrives and the selected row moves up.
                var before = ui.OnUi(() => changes);
                ui.OnUi(() => rows.Reconcile(
                [
                    new Row("3", "Call Ada"),
                    new Row("2", "Write"),
                    new Row("4", "Water the plants"),
                ]));
                screen = ui.WaitForScreen("Water the plants");
                Assert.Equal(1, ui.OnUi(() => changes) - before);
                Assert.DoesNotContain("the report", screen, StringComparison.Ordinal);
                Assert.DoesNotContain("Buy milk", screen, StringComparison.Ordinal);
                Assert.True(Index(screen, "Call Ada") < Index(screen, "Write") && Index(screen, "Write") < Index(screen, "Water"), screen);
                Assert.Equal(0, ui.OnUi(() => view!.SelectedItem));
                ui.Press(Key.Enter);
                Assert.Equal(["3", "3"], ui.OnUi(opened.ToArray));

                // The list empties, and nothing of it stays on the screen.
                ui.OnUi(() => rows.Reconcile([]));
                ui.WaitFor(() => source!.Count == 0, "the list to empty");
                ui.WaitFor(() => !ui.App.Driver!.ToString()!.Contains("Water", StringComparison.Ordinal), "the rows to go");
                Assert.Null(ui.OnUi(() => view!.SelectedItem));
            });

        static int Index(string screen, string text) => screen.IndexOf(text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_is_drawn_as_the_librarys_own_list_source_draws_the_same_text()
    {
        string[] texts =
        [
            "Plain",
            "A row that is too long for the view",
            "",
            "日本語のテキストは幅が広い",
            "naïve café",
            "last",
        ];
        var rows = new KeyedListSource<Row>();
        Headless.Run(
            ui =>
            {
                rows.Reconcile([.. texts.Select((text, index) => new Row(index.ToString(System.Globalization.CultureInfo.InvariantCulture), text))]);
                var window = new Window { BorderStyle = Terminal.Gui.Drawing.LineStyle.None };
                var ours = new ListView { Width = 12, Height = Dim.Fill() };
                var source = OahuListSource<Row>.Bind(ours, rows, row => row.Text);
                var divider = new Label { X = 12, Width = 1, Height = Dim.Fill(), Text = string.Join('\n', Enumerable.Repeat("|", texts.Length)) };
                var theirs = new ListView { X = 13, Width = 12, Height = Dim.Fill(), CanFocus = false };
                theirs.SetSource(new ObservableCollection<string>(texts));
                window.Add(ours, divider, theirs);
                window.Disposing += (_, _) => source.Dispose();
                return window;
            },
            ui =>
            {
                var screen = ui.WaitForScreen("last");
                ui.WaitFor(() => ui.App.Driver!.ToString()!.Split('\n').Count(line => line.Contains('|', StringComparison.Ordinal)) == texts.Length, "both lists to draw");
                var lines = ui.Screen().Split('\n').Where(line => line.Contains('|', StringComparison.Ordinal)).ToArray();
                Assert.Equal(texts.Length, lines.Length);
                Assert.All(lines, line =>
                {
                    var halves = line.TrimEnd('\r').Split('|');
                    Assert.Equal(2, halves.Length);
                    Assert.Equal(halves[1].TrimEnd(), halves[0].TrimEnd());
                });
                Assert.StartsWith("Plain", lines[0], StringComparison.Ordinal);
                Assert.StartsWith("A row that i|", lines[1], StringComparison.Ordinal);
            });
    }
}
