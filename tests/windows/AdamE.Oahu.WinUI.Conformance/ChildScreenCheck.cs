using AdamE.Oahu.Generated.Tests;
using AdamE.Oahu.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;

namespace AdamE.Oahu.WinUI.Conformance;

internal sealed partial class WindowCheck
{
    private readonly List<OahuTraceEvent> _trace = [];

    internal void Trace(OahuTraceEvent item) => _trace.Add(item);

    private async Task CheckChildren()
    {
        Require(OahuScreens.OpenScreens.Count == 0, "no previous mounts");
        var log = new List<string>();
        var library = new LibraryWindow(title => title switch
        {
            "Emma" => OahuScreens.Mount<IBookViewModel>(new Book(title)),
            "Persuasion" => OahuScreens.Mount<IBookViewModel>(new Book(title), new Cleanup(() => log.Add(title))),
            _ => OahuScreens.Mount<IBookViewModel>(scope =>
            {
                scope.Add(new Cleanup(() => log.Add("scope")));
                return new TrackedBook(title, log);
            })
        });
        library.Activate();
        var model = library.Model;
        model.Open("Emma");
        await Task.Yield();
        Require(library.ShownBook?.Displayed == "Emma", "first child");
        model.Open("Persuasion");
        model.Open("Sanditon");
        await Task.Yield();
        var path = model.Path.Current;
        var open = OahuScreens.OpenScreens;
        Require(path.Count == 3 && open.Count == 4 && open[0].ContractName == "LibraryViewModel"
            && open.Skip(1).Select(item => item.MountId!.Value).SequenceEqual(path), "open stack in order");
        Require(library.ShownBook?.Displayed == "Sanditon", "top child");
        Require(OahuScreens.Resolve<ILibraryViewModel>(path[2]) == null, "contract mismatch");

        // Two real controls hold the same book. The second outlives the pop and the first view.
        var other = new BookView(OahuScreens.Resolve<IBookViewModel>(path[2])!);
        var window = new Window { Content = other };
        window.Closed += (_, _) => other.Dispose();
        window.Activate();
        await Task.Yield();
        Require(other.Displayed == "Sanditon", "second book view");
        model.PopTo(1);
        Require(OahuScreens.Resolve<IBookViewModel>(path[2]) == null
            && OahuScreens.Resolve<IBookViewModel>(path[1]) == null, "popped IDs withdrawn immediately");
        Require(log.SequenceEqual(new[] { "Persuasion" }), "scope waits for outgoing views");
        await Task.Yield();
        Require(library.ShownBook?.Displayed == "Emma" && other.Displayed == "Sanditon"
            && log.Count == 1 && OahuScreens.OpenScreens.Count == 2, "remaining lease holds scope");
        window.Close();
        Require(log.SequenceEqual(new[] { "Persuasion", "unsubscribed", "scope" }), "unsubscribe before scope cleanup");

        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        library.BackControl.Click += (_, _) => clicked.TrySetResult();
        new ButtonAutomationPeer(library.BackControl).Invoke();
        await clicked.Task;
        await Task.Yield();
        Require(library.ShownBook == null && model.Path.Current.IsEmpty && OahuScreens.OpenScreens.Count == 1,
            "back to library");
        model.Open("Sanditon");
        await Task.Yield();
        long last = model.Path.Current[0];
        Require(last != path[2] && library.ShownBook?.Displayed == "Sanditon", "fresh child ID");
        library.Close();
        Require(OahuScreens.OpenScreens.Count == 0 && OahuScreens.Resolve<IBookViewModel>(last) == null
            && log.SequenceEqual(new[] { "Persuasion", "unsubscribed", "scope", "unsubscribed", "scope" }),
            "library close releases the stack");

        var events = _trace.Where(e => e.ScreenId == open[3].ScreenId).ToArray();
        Require(events.Select(e => e.Kind).SequenceEqual(new[] { OahuTraceKind.ScreenOpening,
            OahuTraceKind.ScreenOpened, OahuTraceKind.ScreenCloseRequested, OahuTraceKind.ScreenClosed })
            && events[2].MountId == path[2] && events[3].MountId == path[2], "book trace");
    }

    private sealed class TrackedBook(string title, List<string> log) : IBookViewModel
    {
        // The listener ends when the last title observer leaves.
        public IOahuState<string> Title { get; } = OahuState.FromNotification(
            () => title, (_, _) => new Cleanup(() => log.Add("unsubscribed")));
    }

    private sealed class Cleanup(Action close) : IDisposable
    {
        public void Dispose() => close();
    }
}
