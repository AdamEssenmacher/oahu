using AdamE.Oahu;

namespace Vectors.Plain;

// A record that is no row, as a state's value. Its pair is state-of-a-keyed-record, where the record is a row and
// nothing else differs: the two signatures differ in the one line of the type.
[OahuContract]
public interface IItemViewModel
{
    IOahuState<Item> Item { get; }
}

public sealed record Item(string Key);
