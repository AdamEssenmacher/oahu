using AdamE.Oahu.Blazor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdamE.Oahu;

/// <summary>
/// Shows the view model that <see cref="OahuScreens.Mount{TContract}(TContract)"/> mounted, found by the mount's ID, in
/// the markup given as its content.
/// </summary>
/// <remarks>
/// <para>
/// A view model that composes child screens publishes the IDs of their mounts. The mount has the view model, and the
/// component that uses this view says how to draw it:
/// </para>
/// <code>
/// @foreach (var id in Model.Path.Current)
/// {
///     &lt;OahuMountView TContract="IBookViewModel" Id="id" Context="book"&gt;
///         &lt;BookView Model="book" /&gt;
///     &lt;/OahuMountView&gt;
/// }
/// </code>
/// <para>
/// <b>What redraws it.</b> The mount view observes nothing. So its content must be a component that derives from
/// <see cref="OahuComponent"/> and observes what it reads, as <c>BookView</c> does here. Markup written directly in the
/// mount view reads the view model only when the parent renders, and otherwise goes on showing old values.
/// </para>
/// <para>
/// <b>What it finds.</b> It looks the ID up when it is first given it, and again when <see cref="Id"/> changes. If the
/// ID names no open mount of this page, or a mount of another contract, it renders nothing and throws nothing. So where
/// the mounts of one path have several contracts, put one mount view for each contract on the same ID, in an element
/// that has the ID as its key. The view whose contract it is shows it:
/// </para>
/// <code>
/// &lt;div @key="id"&gt;
///     &lt;OahuMountView TContract="IBookViewModel" Id="id" Context="book"&gt;
///         &lt;BookView Model="book" /&gt;
///     &lt;/OahuMountView&gt;
///     &lt;OahuMountView TContract="IAuthorViewModel" Id="id" Context="author"&gt;
///         &lt;AuthorView Model="author" /&gt;
///     &lt;/OahuMountView&gt;
/// &lt;/div&gt;
/// </code>
/// <para>
/// <b>When the ID changes.</b> The content is keyed by the ID, so Blazor disposes the components that showed the old view
/// model and creates new ones. The components in the content need no <c>@key</c> of their own for the model. In a loop
/// from which an entry before the last can be removed, set <c>@key="id"</c> once for each entry, as for any row, so
/// that the entries after it keep their components: on the mount view, or on the element around the views if an entry
/// has several. Blazor refuses siblings with the same key.
/// </para>
/// <para>
/// <b>When the mount closes.</b> A view that has found its view model goes on showing it, also after the mount has
/// closed, until its parent no longer renders it or its ID changes. A new view finds nothing by that ID.
/// What the mount owns, such as the scope of the view model, is disposed only after the components in the content have
/// been disposed, so they never show a view model that is already closed. A parent that goes on rendering the view of a
/// closed mount therefore keeps the view model, and what it owns, alive.
/// </para>
/// </remarks>
/// <typeparam name="TContract">
/// The contract interface the view model was mounted as: the type argument of <c>Mount</c>.
/// </typeparam>
public sealed class OahuMountView<TContract> : ComponentBase, IDisposable
    where TContract : class
{
    private MountRegistry.Mounted<TContract>? _shown;

    // The ID that _shown was looked up by. Null before the first.
    private long? _shownId;

    /// <summary>The mount's <see cref="OahuMount.Id"/>.</summary>
    [Parameter, EditorRequired]
    public required long Id { get; set; }

    /// <summary>
    /// The markup that draws the view model, which it is given. The mount view observes nothing, so this must be a
    /// component that derives from <see cref="OahuComponent"/> and observes what it reads.
    /// </summary>
    [Parameter, EditorRequired]
    public required RenderFragment<TContract> ChildContent { get; set; }

    /// <summary>The app's initializer. Only a test gives a view another one, before its first render.</summary>
    internal LoopInitializer Initializer { get; set; } = OahuScreens.Initializer;

    /// <summary>Looks the ID up if it has changed.</summary>
    protected override void OnParametersSet()
    {
        if (_shownId == Id)
            return;

        var outgoing = _shown;
        _shownId = Id;
        _shown = Initializer.Mounts.Use<TContract>(Id);
        outgoing?.GiveBack();
    }

    /// <summary>Renders the content, keyed by the ID, or nothing.</summary>
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (_shown is null)
            return;

        // Only a component or an element takes a key. An ID names one mount for good, so a content keeps its mount.
        builder.OpenComponent<Content>(0);
        builder.SetKey(_shownId);
        builder.AddComponentParameter(1, nameof(Content.Mounted), _shown);
        builder.AddComponentParameter(2, nameof(Content.Fragment), ChildContent);
        builder.CloseComponent();
    }

    void IDisposable.Dispose()
    {
        var outgoing = _shown;
        _shown = null;
        outgoing?.GiveBack();
    }

    // It has a use of its own beside the view's. The view gives its use back as its parent sets another ID, and the old
    // content is removed only by the view's next render. Blazor can put that off, as when another component of the batch
    // cannot be created: it then aborts the batch, and the view's render waits for the next one. Until then the old
    // components are still subscribed.
    private sealed class Content : ComponentBase, IDisposable
    {
        private MountRegistry.Mounted<TContract>? _used;

        [Parameter]
        public required MountRegistry.Mounted<TContract> Mounted { get; set; }

        [Parameter]
        public required RenderFragment<TContract> Fragment { get; set; }

        protected override void OnInitialized()
        {
            _used = Mounted;
            _used.Take();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) =>
            builder.AddContent(0, Fragment, Mounted.ViewModel);

        void IDisposable.Dispose()
        {
            _used?.GiveBack();
            _used = null;
        }
    }
}
