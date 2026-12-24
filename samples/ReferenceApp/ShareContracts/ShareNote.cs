using AdamE.Oahu;

namespace ReferenceApp;

[OahuContract]
public interface IShareNoteViewModel
{
    IOahuState<string> Link { get; }
    IOahuEditable<string> Note { get; }
    IOahuEditable<string> Label { get; }

    void Done();
}
