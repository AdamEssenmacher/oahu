using AdamE.Oahu;

namespace ReferenceApp;

public enum EditPolicy
{
    Accept,
    Uppercase,
    Refuse,
    Letters
}

[OahuContract]
public interface IEditingViewModel
{
    IOahuEditable<EditPolicy> Policy { get; }
    IOahuEditable<string> Title { get; }
    IOahuEditable<string> Notes { get; }
    IOahuEditable<string> Query { get; }
    IOahuState<string> SavedTitle { get; }

    void Save();
    void ReplaceTitle();
}
