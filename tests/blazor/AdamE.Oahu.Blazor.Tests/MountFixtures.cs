using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdamE.Oahu.Blazor.Tests;

/// <summary>A contract no mount of the tests is of, so that a mount view of it finds nothing.</summary>
[OahuContract]
public interface IOtherViewModel
{
    IOahuState<int> Count { get; }
}

/// <summary>An interface that is no contract, so it has no exporter.</summary>
public interface IWithoutExporter;

/// <summary>A resource that logs its disposal, and then throws if it is told to.</summary>
internal sealed class LoggedResource(string name, List<string> log, Exception? failure = null) : IDisposable
{
    public void Dispose()
    {
        log.Add("disposed " + name);
        if (failure is not null)
            throw failure;
    }
}

/// <summary>A book that logs when an observer of its title unsubscribes.</summary>
internal sealed class LoggedBook(string title, List<string> log) : IBookViewModel, IOahuState<string>
{
    internal StateSource<string> Source { get; } = new(title);

    internal string Name => title;

    public IOahuState<string> Title => this;

    public string Current => Source.Current;

    public IDisposable Subscribe(IObserver<string> observer) => new Handle(title, log, Source.Subscribe(observer));

    private sealed class Handle(string title, List<string> log, IDisposable subscription) : IDisposable
    {
        public void Dispose()
        {
            subscription.Dispose();
            log.Add("unsubscribed " + title);
        }
    }
}

/// <summary>The component a mount view shows for a book: it logs each render and its close.</summary>
internal sealed class BookView : OahuComponent
{
    private string _name = "";

    [Parameter]
    public required IBookViewModel Book { get; set; }

    [Parameter]
    public required List<string> Log { get; set; }

    /// <summary>A callback that runs in the delivery of a new title.</summary>
    [Parameter]
    public Action<string>? OnTitle { get; set; }

    protected override void OnInitialized()
    {
        _name = Book.Title.Current;
        Log.Add("created " + _name);
        if (OnTitle is { } onTitle)
            Observe(Book.Title, onTitle);
        else
            Observe(Book.Title);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder) => Log.Add("shows " + Book.Title.Current);

    protected override void OnClosed() => Log.Add("closed " + _name);
}

/// <summary>A component that Blazor cannot create, because its constructor throws.</summary>
internal sealed class ThrowingView : ComponentBase
{
    public ThrowingView() => throw new ArithmeticException();
}

/// <summary>A component that Blazor cannot create, because the app has no such service.</summary>
internal sealed class InjectedView : ComponentBase
{
    [Inject]
    public required IWithoutExporter Service { get; set; }
}

/// <summary>A root component whose content a test gives, and which can observe a state.</summary>
internal sealed class Page : OahuComponent
{
    internal required Action<RenderTreeBuilder> Content { get; set; }

    internal IOahuState<OahuList<long>>? Path { get; init; }

    internal void Render() => StateHasChanged();

    protected override void OnInitialized()
    {
        if (Path is not null)
            Observe(Path);
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder) => Content(builder);
}
