using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Controls;

namespace AdamE.Oahu.WinUI.Conformance;

// Experiment confined to the conformance app. The view owns the collection and its compiled template.
internal static class KeyedRows
{
    internal static IDisposable ForHistory<T>(IOahuKeyedList<T> source, ObservableCollection<T> rows,
        ListView history) where T : IOahuKeyed =>
        source.Subscribe(new Adapter<T, T>(rows, item => item, history));

    internal static IDisposable ForEditors<T, TRow>(IOahuKeyedList<T> source, ObservableCollection<TRow> rows,
        Func<T, TRow> resolve) where T : IOahuKeyed =>
        source.Subscribe(new Adapter<T, TRow>(rows, resolve, null));

    private sealed class Adapter<T, TRow>(ObservableCollection<TRow> rows, Func<T, TRow> resolve, ListView? history)
        : IObserver<IReadOnlyList<ListOp<T>>> where T : IOahuKeyed
    {
        public void OnNext(IReadOnlyList<ListOp<T>> batch)
        {
            // Apply indexes against the displayed rows, never against the already updated source.Items.
            var key = (history?.SelectedItem as IOahuKeyed)?.Key;
            foreach (var change in batch)
            {
                switch (change)
                {
                    case ListOp<T>.Clear:
                        key = null;
                        rows.Clear();
                        break;
                    case ListOp<T>.Insert(var index, var item):
                        rows.Insert(index, resolve(item));
                        break;
                    case ListOp<T>.Replace(var index, var item):
                        rows[index] = resolve(item);
                        break;
                    case ListOp<T>.Remove(var index):
                        // A later insert can reuse the same key but cannot inherit selection.
                        if (rows[index] is IOahuKeyed removed && removed.Key == key) key = null;
                        rows.RemoveAt(index);
                        break;
                    case ListOp<T>.Move(var from, var to) when from != to:
                        if (history != null) rows.Move(from, to);
                        else
                        {
                            // Force ItemsRepeater to clear and prepare the affected editor.
                            var row = rows[from];
                            rows.RemoveAt(from);
                            rows.Insert(to, row);
                        }
                        break;
                }
            }

            if (history != null)
                history.SelectedItem = key == null ? null : rows.First(row => row is IOahuKeyed item && item.Key == key);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
