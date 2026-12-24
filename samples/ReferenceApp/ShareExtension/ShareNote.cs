using System.Text;
using AdamE.Oahu;

namespace ReferenceApp;

/// <summary>A note about a shared link. It lasts as long as the sheet: nothing is saved.</summary>
internal sealed class ShareNote(Action done) : IShareNoteViewModel
{
    private readonly StateSource<string> _link = new("Reading the link");

    public IOahuState<string> Link => _link;
    public IOahuEditable<string> Note { get; } = new EditableSource<string>("");
    public IOahuEditable<string> Label { get; } = new EditableSource<string>("", Settle);

    public void Receive(string? link) => _link.Set(link ?? "No link was shared");

    public void Done() => done();

    // A label is capital letters: a small letter becomes one, and an edit with anything else is refused.
    private static string Settle(string current, string proposed) =>
        proposed.EnumerateRunes().All(Rune.IsLetter) ? proposed.ToUpperInvariant() : current;
}
