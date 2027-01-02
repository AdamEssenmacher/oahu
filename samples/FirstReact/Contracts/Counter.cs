using AdamE.Oahu;

namespace FirstReact;

/// <summary>What the counter's screen shows and can ask for. The page's TypeScript model is generated from it.</summary>
[OahuContract]
public interface ICounterViewModel
{
    /// <summary>The count.</summary>
    IOahuState<int> Count { get; }

    /// <summary>The label of the next mark, which the screen edits.</summary>
    IOahuEditable<string> Label { get; }

    /// <summary>The marks taken so far, newest first.</summary>
    IOahuKeyedList<Mark> Marks { get; }

    /// <summary>Adds one to the count.</summary>
    void Increment();

    /// <summary>Puts the count back where it started.</summary>
    void Reset();

    /// <summary>Takes a mark of the count, under the label, and empties the label.</summary>
    void AddMark();

    /// <summary>Removes the mark with this key.</summary>
    void RemoveMark(string key);
}

/// <summary>A count that was marked. Its key stays the same for as long as the mark is in the list.</summary>
public sealed record Mark(string Key, string Label, int Count) : IOahuKeyed;
