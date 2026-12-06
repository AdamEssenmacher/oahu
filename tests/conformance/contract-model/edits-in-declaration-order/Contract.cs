using AdamE.Oahu;

namespace Vectors.Edits;

// An editable's edit is numbered at the editable's place among the methods, and the editable is a stream as well.
[OahuContract]
public interface IRenameViewModel
{
    void Save();
    IOahuEditable<string> Title { get; }
    void Load();
    IOahuState<bool> Busy { get; }
    IOahuEditable<int> Count { get; }
    void Rename(string name);
}
