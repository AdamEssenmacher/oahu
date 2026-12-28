using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Change = AdamE.Oahu.ListOp<AdamE.Oahu.WinUI.Conformance.SavedCount>;

namespace AdamE.Oahu.WinUI.Conformance;

internal sealed partial class WindowCheck
{
    // Run the same changes through the ordinary counter and the candidate, with independent selections.
    private static async Task CheckKeyedRows(CounterView baseline)
    {
        var model = baseline.Model;
        await Task.WhenAll(model.SaveAsync(CancellationToken.None), model.SaveAsync(CancellationToken.None));
        await Task.Yield();
        var rows = new ObservableCollection<SavedCount>();
        var list = new ListView { ItemsSource = rows, ItemTemplate = baseline.List.ItemTemplate };
        var window = new Window { Content = list };
        using var attachment = KeyedRows.ForHistory(model.Rows, rows, list);
        try
        {
            var loaded = WhenLoaded(list);
            window.Activate();
            await loaded;
            void CheckRows(string operation)
            {
                list.UpdateLayout();
                Require(rows.SequenceEqual(model.Rows.Items) && rows.SequenceEqual(baseline.Rows)
                    && list.Items.Count == rows.Count, $"keyed rows after {operation}");
            }

            CheckRows("replay");
            var first = rows[0];
            var second = rows[1];
            baseline.List.SelectedIndex = 0;
            list.SelectedIndex = 1;
            model.MoveToTop(second.Key);
            await Task.Yield();
            CheckRows("move");
            Require(list.SelectedIndex == 0 && ReferenceEquals(list.SelectedItem, rows[0])
                && ReferenceEquals(baseline.List.SelectedItem, first), "independent selection by key");

            model.Remove(first.Key);
            await Task.Yield();
            CheckRows("remove other");
            Require(baseline.List.SelectedIndex == -1 && list.SelectedIndex == 0, "remove ends only that selection");
            model.Clear();
            await Task.Yield();
            CheckRows("clear");
            Require(list.SelectedIndex == -1, "candidate selection cleared");
            attachment.Dispose();
            await model.SaveAsync(CancellationToken.None);
            await Task.Yield();
            Require(rows.Count == 0 && baseline.Rows.Count == 1, "detached collection");
            model.Clear();
            await Task.Yield();

            var source = new KeyedListSource<SavedCount>();
            var a = new SavedCount("é", 1);
            var b = new SavedCount("e\u0301", 2);
            SavedCount[] initial = [a, b];
            source.Reconcile(initial);
            using var next = KeyedRows.ForHistory(source, rows, list);
            list.SelectedIndex = 0;
            source.Apply((Change[])[new Change.Move(0, 1), new Change.Replace(1, a with { Value = 9 })]);
            await Task.Yield();
            list.UpdateLayout();
            Require(list.SelectedIndex == 1 && ReferenceEquals(list.SelectedItem, rows[1])
                && HasLabel(list.ContainerFromIndex(1), "9"), "ordinal key and rendered replacement");
            source.Apply((Change[])[new Change.Remove(1), new Change.Insert(0, a)]);
            await Task.Yield();
            Require(list.SelectedIndex == -1 && rows.SequenceEqual(initial), "reused key starts unselected");
            list.SelectedIndex = 0;
            source.Apply((Change[])[new Change.Clear(), new Change.Insert(0, a)]);
            await Task.Yield();
            Require(list.SelectedIndex == -1 && rows.Count == 1 && rows[0] == a, "clear retires selection before insert");
        }
        finally { window.Close(); }
    }
}
