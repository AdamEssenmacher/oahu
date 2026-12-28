using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ReferenceApp;

namespace AdamE.Oahu.WinUI.Conformance;

internal sealed partial class WindowCheck
{
    private enum InputMode { CheckFocus = -1, Insert, Compose }

    [LibraryImport("OahuTestInput.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Input(string? value, InputMode mode);

    private static void TypeText(string? text, bool composing = false)
    {
        int hr = Input(text, composing ? InputMode.Compose : InputMode.Insert);
        Require(hr == 0, $"Text Services edit failed (0x{hr:X8})");
    }

    private static async Task Focus(TextBox box)
    {
        Require(box.Focus(FocusState.Programmatic), "editor focus");
        // WinUI can report keyboard focus before Text Services has a document.
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(16);
            if (box.FocusState != FocusState.Unfocused && Input(box.Text, InputMode.CheckFocus) == 0) return;
        }
        throw new InvalidOperationException($"Text Services did not focus '{box.Text}'");
    }

    private static async Task CheckEditing()
    {
        var window = new EditingWindow();
        var box = window.Editor;
        var loaded = WhenLoaded(box);
        window.Activate();
        await loaded;
        await Focus(box);
        var model = window.Model;

        void Check(string expected, int count, int start, int length = 0)
        {
            Require(box.Text == expected && model.Title.Current == expected && window.Proposals == count
                && box.SelectionStart == start && box.SelectionLength == length,
                $"expected '{expected}' #{count} [{start},{length}], got '{box.Text}' / '{model.Title.Current}' " +
                $"#{window.Proposals} [{box.SelectionStart},{box.SelectionLength}]");
        }

        TypeText("Ma");
        TypeText("ry");
        Check("Mary", 2, 4);
        box.Select(1, 2);
        window.SelectPolicy(EditPolicy.Uppercase);
        TypeText("ill");
        Check("MILLY", 3, 4);
        box.Select(1, 3);
        window.SelectPolicy(EditPolicy.Refuse);
        TypeText("q");
        Check("MILLY", 4, 1, 3);
        await Task.Yield();
        Check("MILLY", 4, 1, 3);
        box.Select(2, 0);
        window.SelectPolicy(EditPolicy.Letters);
        TypeText("7");
        Check("MILLY", 5, 2);
        TypeText("a");
        Check("MIaLLY", 6, 3);
        box.Select(1, 2);
        model.ReplaceTitle();
        await Task.Yield();
        Check("From C#", 6, 1, 2);

        int starts = 0, ends = 0;
        box.TextCompositionStarted += (_, _) => starts++;
        box.TextCompositionEnded += (_, _) => ends++;
        window.SelectPolicy(EditPolicy.Uppercase);
        box.SelectAll();
        TypeText("a", composing: true);
        TypeText("ab", composing: true);
        await Task.Yield();
        Require(starts == 1 && ends == 0 && box.Text == "ab" && model.Title.Current == "From C#"
            && window.Proposals == 6, "marked text stays with the input method");
        TypeText(null, composing: true);
        await Task.Yield();
        Require(ends == 1, "composition ended");
        Check("AB", 7, 2);
        TypeText("x", composing: true);
        model.ReplaceTitle();
        await Task.Yield();
        Require(box.Text == "ABx" && model.Title.Current == "From C#" && ends == 1,
            "model change leaves composition intact");
        TypeText(null, composing: true);
        await Task.Yield();
        Require(box.Text == "From C#" && ends == 2 && window.Proposals == 7, "external change wins at commit");

        await CheckRecycling(window);
        window.Close();
        model.Title.Edit("closed");
        await Task.Yield();
        Require(box.Text == "From C#", "editor detached on close");
    }

    private static async Task CheckRecycling(EditingWindow window)
    {
        var rows = window.Rows;
        var list = window.List;
        var scroll = window.Scroller;
        Dictionary<TextBox, Draft> Realized()
        {
            var result = new Dictionary<TextBox, Draft>();
            for (int i = 0; i < rows.Count; i++)
                if (list.TryGetElement(i) is { } element)
                    result.Add(EditingWindow.Box(element), rows[i]);
            return result;
        }

        var original = Realized();
        Require(original.Count > 0 && original.Count < rows.Count, "virtualized drafts");
        TextBox? recycled = null;
        Draft? draft = null;
        for (int page = 1; page <= 4 && recycled == null; page++)
        {
            scroll.ChangeView(null, page * scroll.ViewportHeight * 2, null, true);
            await Task.Yield();
            for (int attempt = 0; attempt < 30 && scroll.VerticalOffset < page * scroll.ViewportHeight * 2 - 1; attempt++)
                await Task.Delay(16);
            list.UpdateLayout();
            foreach (var pair in Realized())
                if (original.TryGetValue(pair.Key, out var previous) && previous != pair.Value)
                {
                    (recycled, draft) = (pair.Key, pair.Value);
                    break;
                }
        }
        if (recycled == null || draft == null) throw new InvalidOperationException("No recycled TextBox");
        var old = original[recycled];
        old.Model.ReplaceTitle();
        await Task.Yield();
        Require(recycled.Text == draft.Model.Title.Current, "recycled editor ignores old delivery");
        await Focus(recycled);
        recycled.SelectAll();
        int edits = window.Proposals;
        TypeText("draft");
        Require(recycled.Text == "DRAFT" && draft.Model.Title.Current == "DRAFT" && window.Proposals == edits + 1,
            "corrected recycled edit");
        int index = rows.IndexOf(draft);
        var next = rows[index + 1];
        var untouched = next.Model.Title.Current;
        window.MoveToEnd(draft);
        await Task.Yield();
        list.UpdateLayout();
        Require(rows[index] == next && next.Model.Title.Current == untouched && draft.Model.Title.Current == "DRAFT"
            && old.Model.Title.Current == "From C#" && window.Proposals == edits + 1, "move preserves edit target");
        var replacement = EditingWindow.Box(list.TryGetElement(index));
        Require(replacement.Text == untouched,
            $"editor {index} after move expected '{untouched}', got '{replacement.Text}' ({replacement.DataContext})");
        await Focus(replacement);
        window.SelectPolicy(EditPolicy.Accept);
        replacement.SelectAll();
        TypeText("Next");
        Require(next.Model.Title.Current == "Next" && draft.Model.Title.Current == "DRAFT"
            && window.Proposals == edits + 2, "next edit goes to the replacement draft");
        window.SelectPolicy(EditPolicy.Refuse);
        replacement.SelectAll();
        TypeText("rejected");
        await Task.Yield();
        Require(replacement.Text == "Next" && next.Model.Title.Current == "Next"
            && draft.Model.Title.Current == "DRAFT" && window.Proposals == edits + 3, "row refusal");
    }
}
