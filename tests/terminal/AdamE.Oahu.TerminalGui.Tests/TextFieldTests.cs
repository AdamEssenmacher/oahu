using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Tests;

/// <summary>
/// The text-field attachment, with the field's text set as a paste sets it. The conformance tests type into a field
/// in a running application.
/// </summary>
public sealed class TextFieldTests
{
    [Fact]
    public void The_field_shows_the_current_value_and_proposes_each_change_once() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var name = new EditableSource<string>("Ada");
        var heard = new List<string>();
        using var observation = name.Subscribe(new Observer<string>(heard.Add));
        using var field = new TextField();
        using var binding = OahuTextField.Bind(field, name);
        Assert.Equal("Ada", field.Text);
        Assert.Equal(3, field.InsertionPoint);

        field.Text = "Adam";
        Assert.Equal("Adam", name.Current);
        host.Pump();
        host.Pump();
        Assert.Equal("Adam", field.Text);
        Assert.Equal(["Ada", "Adam"], heard);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_correction_is_shown_without_a_second_edit_and_a_refusal_keeps_the_text() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var proposals = new List<string>();
        var name = new EditableSource<string>("ab", (current, proposed) =>
        {
            proposals.Add(proposed);
            return proposed.Contains('!') ? current : proposed.Trim();
        });
        using var field = new TextField();
        using var binding = OahuTextField.Bind(field, name);

        field.Text = "abc ";
        Assert.Equal("abc", name.Current);
        Assert.Equal("abc", field.Text);

        field.Text = "abc!";
        Assert.Equal("abc", name.Current);
        Assert.Equal("abc", field.Text);

        // A proposal whose correction is the text the field already shows.
        field.Text = "abc  ";
        Assert.Equal("abc", field.Text);
        host.Pump();
        Assert.Equal("abc", field.Text);
        Assert.Equal(["abc ", "abc!", "abc  "], proposals);
        Assert.Empty(host.Ended);
    });

    [Fact]
    public void A_change_from_the_view_model_replaces_the_text_and_proposes_nothing() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var proposals = 0;
        var name = new EditableSource<string>("first", (_, proposed) =>
        {
            proposals++;
            return proposed;
        });
        using var field = new TextField();
        using var binding = OahuTextField.Bind(field, name);
        field.InsertionPoint = 2;

        name.Set("a much longer text");
        Assert.Equal("first", field.Text);
        host.Pump();
        Assert.Equal("a much longer text", field.Text);
        Assert.Equal(2, field.InsertionPoint);

        name.Set("x");
        host.Pump();
        Assert.Equal("x", field.Text);
        Assert.Equal(1, field.InsertionPoint);
        Assert.Equal(0, proposals);
    });

    [Fact]
    public void An_edit_that_throws_is_a_failure_and_the_field_shows_the_current_value() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var error = new IOException();
        var name = new EditableSource<string>("ok", (_, proposed) =>
            proposed == "bad" ? throw error : proposed);
        using var field = new TextField();
        using var binding = OahuTextField.Bind(field, name);

        field.Text = "bad";
        Assert.Same(error, Assert.Single(host.Failures).Exception);
        Assert.Equal("ok", field.Text);
        Assert.Empty(host.Ended);
        field.Text = "fine";
        Assert.Equal("fine", name.Current);
    });

    [Fact]
    public void A_field_has_one_attachment_and_a_disposed_one_leaves_the_text_to_the_field() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        var first = new EditableSource<string>("one");
        var second = new EditableSource<string>("two");
        using var field = new TextField();
        var binding = OahuTextField.Bind(field, first);
        Assert.Throws<InvalidOperationException>(() => OahuTextField.Bind(field, second));
        Assert.Equal("one", field.Text);

        Exception? offThread = null;
        var worker = new Thread(() => offThread = Record.Exception(binding.Dispose));
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
        Assert.IsType<InvalidOperationException>(offThread);

        binding.Dispose();
        binding.Dispose();
        field.Text = "typed later";
        first.Set("changed later");
        host.Pump();
        Assert.Equal("changed later", first.Current);
        Assert.Equal("typed later", field.Text);

        using var next = OahuTextField.Bind(field, second);
        Assert.Equal("two", field.Text);
        Assert.Throws<ArgumentNullException>(() => OahuTextField.Bind(null!, second));
        Assert.Throws<ArgumentNullException>(() => OahuTextField.Bind(field, null!));
    });

    [Fact]
    public void Disposing_the_attachment_inside_an_edit_stops_it_there() => UiThread.Run(() =>
    {
        using var host = new ManualHost();
        OahuTextField? binding = null;
        var name = new EditableSource<string>("a", (_, proposed) =>
        {
            binding!.Dispose();
            return proposed.ToUpperInvariant();
        });
        using var field = new TextField();
        binding = OahuTextField.Bind(field, name);

        field.Text = "ab";
        host.Pump();
        Assert.Equal("AB", name.Current);
        Assert.Equal("ab", field.Text);
        Assert.Empty(host.Ended);
    });
}
