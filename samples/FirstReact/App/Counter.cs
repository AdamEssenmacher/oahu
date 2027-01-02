using System.Globalization;
using AdamE.Oahu;

namespace FirstReact;

/// <summary>The counter: plain C#, with no reference to a browser. A test drives it with OahuTestLoop.</summary>
public sealed class Counter : ICounterViewModel
{
    private const int Initial = 41;
    private const int LongestLabel = 20;
    private readonly StateSource<int> _count = new(Initial);

    // A label starts with no space and is at most twenty characters: the spaces are taken from a longer one's start,
    // and one that is still too long is refused, which leaves the label as it was.
    private readonly EditableSource<string> _label = new(
        "",
        static (held, proposed) => proposed.TrimStart() is { Length: <= LongestLabel } label ? label : held);

    private readonly KeyedListSource<Mark> _marks = new();
    private int _lastKey;

    /// <inheritdoc />
    public IOahuState<int> Count => _count;

    /// <inheritdoc />
    public IOahuEditable<string> Label => _label;

    /// <inheritdoc />
    public IOahuKeyedList<Mark> Marks => _marks;

    /// <inheritdoc />
    public void Increment() => _count.Set(_count.Current + 1);

    /// <inheritdoc />
    public void Reset() => _count.Set(Initial);

    /// <inheritdoc />
    public void AddMark()
    {
        var key = (++_lastKey).ToString(CultureInfo.InvariantCulture);
        var label = _label.Current.TrimEnd() is { Length: > 0 } given ? given : "Mark " + key;
        _marks.Apply([new ListOp<Mark>.Insert(0, new Mark(key, label, _count.Current))]);
        _label.Set("");
    }

    /// <inheritdoc />
    public void RemoveMark(string key)
    {
        var index = _marks.IndexOf(key);
        if (index >= 0)
            _marks.Apply([new ListOp<Mark>.Remove(index)]);
    }
}
