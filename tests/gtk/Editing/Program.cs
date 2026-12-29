using System.Runtime.InteropServices;
using AdamE.Oahu;
using AdamE.Oahu.Hosting;
using Editing;

var check = args is ["--check"];
var log = new List<string>();
AppContext.SetSwitch("AdamE.Oahu.VerifyEditSettlement", true);
var result = OahuScreens.Run(() =>
{
    if (check)
    {
        // The editor has a model provider but no window. A failed open must
        // release both subscriptions and scope even before the loop starts.
        try
        {
            OahuScreens.Open<IEditorViewModel>(scope => new Editor(scope, () => { }, log));
            throw new InvalidOperationException("A child-only provider opened a window.");
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith("Could not open the GTK window", StringComparison.Ordinal))
        {
            if (OahuScreens.OpenScreens.Count != 0 || log is not ["model", "scope"])
                throw new InvalidOperationException("The failed open leaked a child.");
            log.Clear();
        }

        // The same view model can back independent placements. Only the
        // first mount owns it. Closing its peer must leave it usable.
        var owner = new OahuScopeOwner();
        var shared = owner.Build(scope => new Editor(scope, () => { }, log));
        var first = OahuScreens.Mount<IEditorViewModel>(shared, owner);
        var second = OahuScreens.Mount<IEditorViewModel>(shared);
        if (first.Id == second.Id || OahuScreens.OpenScreens.Count != 2 || Native.Resolves(second.Id) != 1)
            throw new InvalidOperationException("Placements shared a registration.");
        second.Dispose();
        if (Native.Resolves(first.Id) != 1 || Native.Resolves(second.Id) != 0 || log is not ["closed"])
            throw new InvalidOperationException("A sibling mount lost its model or its registration.");
        first.Dispose();
        if (OahuScreens.OpenScreens.Count != 0 || log is not ["closed", "model", "scope", "closed"])
            throw new InvalidOperationException("An explicitly owned mount leaked its scope.");
        log.Clear();
    }
    OahuScreens.Open<IWorkspaceViewModel>(scope => new Workspace(scope, log));
    if (check)
        Native.Check();
}, new OahuHostOptions
{
    OnFailure = failure => log.Add(failure.Exception.ToString()),
    OnTrace = entry =>
    {
        if (entry is { Kind: OahuTraceKind.ScreenClosed, MountId: not null })
            log.Add("closed");
    },
});

if (check)
{
    if (result != 0 || log is not ["pop", "model", "scope", "closed", "model", "scope", "closed"])
    {
        Console.Error.WriteLine($"Editing check failed ({result}). Screen lifetime was {string.Join(", ", log)}");
        return 1;
    }
    Console.WriteLine("PASS independent mounts, callback unregister, deferred close, subscriptions before scope and parent cleanup");
}
return result;

internal sealed class Workspace(OahuScope scope, List<string> log) : IWorkspaceViewModel
{
    private readonly StateSource<long> _id = new(0);
    private OahuMount? _child;
    public IOahuState<long> EditorId => _id;

    public void ShowEditor()
    {
        if (_child is not null)
            return;
        _child = scope.Add(OahuScreens.Mount<IEditorViewModel>(child => new Editor(child, Pop, log)));
        if (Native.Resolves(_child.Id) != 1)
            throw new InvalidOperationException("The new mount is missing.");
        _id.Set(_child.Id);
    }

    private void Pop()
    {
        var child = _child!;
        _child = null;
        _id.Set(0);
        child.Dispose();
        child.Dispose();
        if (child.State != OahuMountState.Closing || Native.Resolves(child.Id) != 0 ||
            !OahuScreens.OpenScreens.Any(s => s.MountId == child.Id && s.State == OahuScreenState.CloseRequested))
            throw new InvalidOperationException("A pop did not unregister before returning to the child.");
        log.Add("pop");
    }
}

// Count real exporter subscriptions, including the keyed list. A scope closes
// its view model first and then its remaining resources.
internal sealed class Editor : IEditorViewModel, IOahuEditable<string>, IOahuKeyedList<Line>, IDisposable
{
    private readonly EditableSource<string> _title = new("PLAN", Settle);
    private readonly KeyedListSource<Line> _lines = new();
    private readonly Action _pop;
    private readonly List<string> _log;
    private int _subscriptions;

    public Editor(OahuScope scope, Action pop, List<string> log)
    {
        _pop = pop;
        _log = log;
        scope.Add(new Cleanup(() => log.Add("scope")));
        _lines.Reconcile(Enumerable.Range(0, 600).Select(i => new Line($"line-{i}", $"ROW {i}")));
    }

    public IOahuEditable<string> Title => this;
    public IOahuKeyedList<Line> Lines => this;
    public string Current => _title.Current;
    public IReadOnlyList<Line> Items => _lines.Items;

    private static string Settle(string current, string proposal) =>
        proposal.Contains('!') ? current : proposal.ToUpperInvariant();

    public void Edit(string value) => _title.Edit(value);
    public void ReplaceTitle(string text) => _title.Set(text);
    public void Revise(Line line)
    {
        if (!_lines.Update(line.Key, row => row with { Text = Settle(row.Text, line.Text) }))
            throw new InvalidOperationException($"Stale edit for {line.Key}");
    }
    public void MoveFirst() => _lines.Apply([new ListOp<Line>.Move(0, 1)]);
    public void Dismiss()
    {
        _pop();
        if (_subscriptions != 2)
            throw new InvalidOperationException("The child was torn down on its own call stack.");
    }

    public IDisposable Subscribe(IObserver<string> observer) => Track(_title.Subscribe(observer));
    public IDisposable Subscribe(IObserver<IReadOnlyList<ListOp<Line>>> observer) => Track(_lines.Subscribe(observer));

    private IDisposable Track(IDisposable subscription)
    {
        ++_subscriptions;
        return new Cleanup(() =>
        {
            subscription.Dispose();
            --_subscriptions;
        });
    }

    public void Dispose() => _log.Add(_subscriptions == 0 ? "model" : "subscriptions still live");

    private sealed class Cleanup(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

internal static partial class Native
{
    [LibraryImport("oahu-gtk", EntryPoint = "editing_check")]
    internal static partial void Check();

    [LibraryImport("oahu-gtk", EntryPoint = "editing_resolves")]
    internal static partial int Resolves(long id);
}
