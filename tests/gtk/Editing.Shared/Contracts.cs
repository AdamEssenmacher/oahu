using AdamE.Oahu;

namespace Editing;

[OahuContract]
public interface IWorkspaceViewModel
{
    IOahuState<long> EditorId { get; }
    void ShowEditor();
}

public sealed record Line(string Key, string Text) : IOahuKeyed;

[OahuContract]
public interface IEditorViewModel
{
    IOahuEditable<string> Title { get; }
    IOahuKeyedList<Line> Lines { get; }
    void ReplaceTitle(string text);
    void Revise(Line line);
    void MoveFirst();
    void Dismiss();
}
