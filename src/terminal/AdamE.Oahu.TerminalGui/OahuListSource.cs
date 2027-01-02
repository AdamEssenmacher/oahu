using System.Collections;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using Terminal.Gui.Text;
using Terminal.Gui.Views;

namespace AdamE.Oahu;

/// <summary>Shows a keyed list in a Terminal.Gui <see cref="ListView"/>, one line of text for each row.</summary>
/// <typeparam name="T">The row type of the keyed list.</typeparam>
/// <remarks>
/// <para>
/// Each batch is applied as a whole or not at all. The source checks every operation against the rows as the
/// operations before it leave them, then replaces its rows in one step and raises
/// <see cref="CollectionChanged"/> once, so the list view never draws the rows between two operations of a batch. A
/// batch with an operation that is not valid where it applies changes nothing and throws in the delivery, which is
/// a fault.
/// </para>
/// <para>
/// The selected row and the marked rows follow their keys: a row that moves stays selected, and a mark stays with
/// its row. When the selected row is removed, the row that takes its index is selected. The selection moves before
/// the list view hears of the batch, so the list view's selection event gives the index of the row that is
/// selected, in the new rows.
/// </para>
/// <para>
/// Bind, read and dispose on the UI thread. Dispose the source when the view closes, before releasing the view's
/// lease. It then keeps the rows it has and stops following the list.
/// </para>
/// </remarks>
public sealed class OahuListSource<T> : IListDataSource where T : IOahuKeyed
{
    private readonly ListView _view;
    private readonly Func<T, string> _text;
    private ImmutableList<T> _rows = ImmutableList<T>.Empty;
    private ImmutableHashSet<string> _keys = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private ImmutableList<string> _texts = ImmutableList<string>.Empty;
    private HashSet<string>? _marked;
    private IDisposable? _subscription;
    private int _maxItemLength = -1;
    private bool _disposed;

    private OahuListSource(ListView view, Func<T, string> text)
    {
        _view = view;
        _text = text;
    }

    /// <summary>Subscribes to the list and makes the result the list view's source.</summary>
    /// <param name="view">The list view that shows the rows.</param>
    /// <param name="list">The keyed list to follow.</param>
    /// <param name="text">
    /// Gives a row's line of text. It is called once for each inserted or replaced row, as the batch is checked, and
    /// only reads the row. Control characters in the result are shown as their printable pictures.
    /// </param>
    /// <returns>The source, which the caller disposes when the view closes.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static OahuListSource<T> Bind(ListView view, IOahuKeyedList<T> list, Func<T, string> text)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(text);
        var source = new OahuListSource<T>(view, text);
        // The replay fills the rows before the view first asks for them.
        source._subscription = list.Subscribe(new Observer(source));
        view.Source = source;
        return source;
    }

    /// <summary>The rows the list view shows, after the last batch applied. A list it returned never changes.</summary>
    public IReadOnlyList<T> Rows => _rows;

    /// <inheritdoc/>
    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <inheritdoc/>
    public int Count => _rows.Count;

    /// <inheritdoc/>
    public int MaxItemLength
    {
        get
        {
            if (_maxItemLength < 0)
            {
                var widest = 0;
                foreach (var text in _texts)
                    widest = Math.Max(widest, text.GetColumns());
                _maxItemLength = widest;
            }
            return _maxItemLength;
        }
    }

    /// <inheritdoc/>
    public bool SuspendCollectionChangedEvent { get; set; }

    /// <inheritdoc/>
    public bool IsMarked(int item) =>
        _marked is not null && (uint)item < (uint)_rows.Count && _marked.Contains(_rows[item].Key);

    /// <inheritdoc/>
    public void SetMark(int item, bool value)
    {
        if ((uint)item >= (uint)_rows.Count)
            return;
        var key = _rows[item].Key;
        if (value)
            (_marked ??= new HashSet<string>(StringComparer.Ordinal)).Add(key);
        else
            _marked?.Remove(key);
    }

    /// <summary>The lines of text the list view shows, in row order, for its keyboard search.</summary>
    /// <returns>A read-only list. Read the rows themselves from <see cref="Rows"/>.</returns>
    public IList ToList() => _texts;

    /// <inheritdoc/>
    public void Render(ListView listView, bool selected, int item, int col, int row, int width, int viewportX = 0)
    {
        ArgumentNullException.ThrowIfNull(listView);
        listView.Move(Math.Max(col - viewportX, 0), row);
        listView.AddStr(Fit((uint)item < (uint)_texts.Count ? _texts[item] : "", viewportX, width));
    }

    /// <inheritdoc/>
    public bool RenderMark(ListView listView, int item, int row, bool isMarked, bool markMultiple) => false;

    /// <summary>Stops following the list. The rows stay as they are. Call on the UI thread.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var subscription = _subscription;
        _subscription = null;
        subscription?.Dispose();
    }

    // The text from the column `skip` on, cut to `width` columns and filled with spaces to exactly that many, so that
    // nothing of the row drawn there before stays. A wide character cut by either edge is drawn as spaces.
    private static string Fit(string text, int skip, int width)
    {
        if (width <= 0)
            return "";

        var line = new StringBuilder(width);
        var column = 0;
        var used = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (used < width && elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var columns = Math.Max(element.GetColumns(), 0);
            if (column < skip)
            {
                column += columns;
                if (column > skip)
                {
                    var visible = Math.Min(column - skip, width);
                    line.Append(' ', visible);
                    used += visible;
                }
                continue;
            }

            if (used + columns > width)
                break;
            line.Append(element);
            used += columns;
        }

        return line.Append(' ', width - used).ToString();
    }

    private void Apply(IReadOnlyList<ListOp<T>> batch)
    {
        if (_disposed)
            return;

        // Every operation is checked and applied to copies. The rows change only when the whole batch is valid.
        var rows = _rows.ToBuilder();
        var keys = _keys.ToBuilder();
        var texts = _texts.ToBuilder();
        for (var i = 0; i < batch.Count; i++)
        {
            var operation = batch[i];
            var count = rows.Count;
            if (KeyedListBatchRules.Apply(operation, rows, keys) is { } fault)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                    $"A keyed list delivered a batch that is not valid. Operation {i} of {batch.Count}, on a list of " +
                    $"{count} rows: {fault}. The list view keeps the rows it had."));
            }

            switch (operation)
            {
                case ListOp<T>.Insert(var index, var row):
                    texts.Insert(index, Line(row));
                    break;
                case ListOp<T>.Remove(var index):
                    texts.RemoveAt(index);
                    break;
                case ListOp<T>.Move(var from, var to):
                    var moved = texts[from];
                    texts.RemoveAt(from);
                    texts.Insert(to, moved);
                    break;
                case ListOp<T>.Replace(var index, var row):
                    texts[index] = Line(row);
                    break;
                case ListOp<T>.Clear:
                    texts.Clear();
                    break;
            }
        }

        var shown = ReferenceEquals(_view.Source, this);
        var selectedIndex = shown ? _view.SelectedItem : null;
        var selectedKey = selectedIndex is { } at && (uint)at < (uint)_rows.Count ? _rows[at].Key : null;

        _rows = rows.ToImmutable();
        _keys = keys.ToImmutable();
        _texts = texts.ToImmutable();
        _maxItemLength = -1;
        _marked?.IntersectWith(_keys);

        // The selection moves to its row before the list view hears of the change. Told first, the list view keeps
        // the old index, brings it into the new rows, and raises its selection event for a row nobody selected.
        if (shown)
            Select(Followed(selectedIndex, selectedKey));

        // The handlers of that event are the app's, and can close the view.
        if (_disposed || SuspendCollectionChangedEvent)
            return;
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

        // So are the handlers of this one, and one of them is the list view's own.
        if (shown && !_disposed)
            Select(Followed(selectedIndex, selectedKey));
    }

    // Where the selection belongs in the rows as they are now: with the row that had it, or, when that row has gone,
    // at the index it had, brought into the rows.
    private int? Followed(int? selectedIndex, string? selectedKey)
    {
        if (_rows.Count == 0 || selectedIndex is not { } previous)
            return null;

        var followed = selectedKey is null
            ? -1
            : _rows.FindIndex(row => string.Equals(row.Key, selectedKey, StringComparison.Ordinal));
        return followed >= 0 ? followed : Math.Clamp(previous, 0, _rows.Count - 1);
    }

    private void Select(int? selection)
    {
        if (ReferenceEquals(_view.Source, this) && _view.SelectedItem != selection)
            _view.SelectedItem = selection;
    }

    private string Line(T row)
    {
        var text = _text(row) ?? "";
        var start = 0;
        while (start < text.Length && !char.IsControl(text[start]))
            start++;
        if (start == text.Length)
            return text;

        // A line break, a tab or an escape written to the terminal as it is would move the cursor or start a
        // sequence, and draw outside the row.
        var line = new StringBuilder(text.Length).Append(text, 0, start);
        foreach (var rune in text.AsSpan(start).EnumerateRunes())
            line.Append(Rune.IsControl(rune) ? rune.MakePrintable().ToString() : rune.ToString());
        return line.ToString();
    }

    private sealed class Observer(OahuListSource<T> source) : IObserver<IReadOnlyList<ListOp<T>>>
    {
        public void OnNext(IReadOnlyList<ListOp<T>> value) => source.Apply(value);
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
    }
}
