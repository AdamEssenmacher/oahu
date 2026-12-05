using AdamE.Oahu;

namespace Vectors.Keyed;

// A row as a state's value, and in no keyed list. A row is keyed wherever it is used, so its line says so here too.
// Its pair is state-of-a-record, where the record is no row and nothing else differs.
[OahuContract]
public interface IItemViewModel
{
    IOahuState<Item> Item { get; }
}

public sealed record Item(string Key) : IOahuKeyed;
