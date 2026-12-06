using AdamE.Oahu;

namespace Vectors.Rows;

// One record twice, each as a state's value and in no keyed list: Item is no row and ItemRow is. A row is keyed
// wherever it is used, so its line says so here too. The two types' lines differ in the name and in that word alone.
[OahuContract]
public interface IItemViewModel
{
    IOahuState<Item> Item { get; }
    IOahuState<ItemRow> Row { get; }
}

public sealed record Item(string Key);

public sealed record ItemRow(string Key) : IOahuKeyed;
