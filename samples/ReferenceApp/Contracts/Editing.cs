using System.Text;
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

public sealed class Editing : IEditingViewModel
{
    private readonly EditableSource<string> _title;
    private readonly StateSource<string> _saved = new("");

    public Editing()
    {
        _title = new("", Settle);
        Notes = new EditableSource<string>("", Settle);
        Query = new EditableSource<string>("", Settle);
    }

    public IOahuEditable<EditPolicy> Policy { get; } = new EditableSource<EditPolicy>(EditPolicy.Accept);
    public IOahuEditable<string> Title => _title;
    public IOahuEditable<string> Notes { get; }
    public IOahuEditable<string> Query { get; }
    public IOahuState<string> SavedTitle => _saved;

    public void Save() => _saved.Set(_title.Current);

    public void ReplaceTitle() => _title.Set("From C#");

    private string Settle(string current, string proposed) => Policy.Current switch
    {
        EditPolicy.Uppercase => proposed.ToUpperInvariant(),
        EditPolicy.Refuse => current,
        EditPolicy.Letters when !proposed.EnumerateRunes().All(Rune.IsLetter) => current,
        _ => proposed
    };
}
