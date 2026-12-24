namespace AdamE.Oahu.Blazor.Conformance.ChildScreens;

/// <summary>
/// The second contract of the mixed path in docs/child-screens.md. The Razor files beside it are the page's blocks,
/// which ChildStackTests compares, and what the blocks name. They are compiled and not shown.
/// </summary>
[OahuContract]
public interface IAuthorViewModel
{
    IOahuState<string> Name { get; }
}
