namespace AdamE.Oahu.Testing.Previews;

/// <summary>A class that holds a contract, whose full metadata name has the class's name and a plus.</summary>
public static class Panels
{
    /// <summary>A badge: one state of a string.</summary>
    [OahuContract]
    public interface IBadgeViewModel
    {
        IOahuState<string> Label { get; }
    }

    /// <summary>The view model of <see cref="IBadgeViewModel"/>.</summary>
    public sealed class BadgeViewModel : IBadgeViewModel
    {
        public StateSource<string> Label { get; } = new("New");

        IOahuState<string> IBadgeViewModel.Label => Label;
    }
}

/// <summary>The preview of the nested contract.</summary>
public static class BadgePreviews
{
    [OahuPreview("badge-new", Title = "A new badge")]
    public static Panels.IBadgeViewModel New_badge() => new Panels.BadgeViewModel();
}
