using Probes;

namespace AdamE.Oahu.Web.Conformance;

/// <summary>
/// The probes of the loop and of screen lookup, in the order they run. Each returns what it saw, or throws. They use
/// only the public API of the core and the host.
/// </summary>
internal static class LoopProbes
{
    private static IEnumerable<(string Name, Func<Task<string>> Run)> All =>
    [
        ("initialize-succeeds", InitializeSucceeds),
        ("initialize-with-options-later-throws", InitializeWithOptionsLaterThrows),
        ("initialize-installs-no-context", InitializeInstallsNoContext),
        ("change-is-not-heard-inside-the-call", ChangeIsNotHeardInsideTheCall),
        ("initialize-again-does-nothing", InitializeAgainDoesNothing),
        ("change-is-heard-in-a-later-task", ChangeIsHeardInALaterTask),
        ("changes-before-the-turn-are-one-delivery", ChangesBeforeTheTurnAreOneDelivery),
        ("sources-deliver-in-the-order-changed", SourcesDeliverInTheOrderChanged),
        ("posted-work-runs-in-the-order-posted", PostedWorkRunsInTheOrderPosted),
        ("change-after-yield", () => ChangeAfter(static async () => await Task.Yield())),
        ("change-after-delay", () => ChangeAfter(static () => Task.Delay(1))),
        ("change-after-pool-work-without-context", ChangeAfterPoolWorkWithoutContext),
        ("mount-is-listed-as-open-until-it-closes", MountIsListedAsOpenUntilItCloses),
        ("owned-is-disposed-last", OwnedIsDisposedLast),
        ("contract-the-page-lacks-is-refused", ContractThePageLacksIsRefused),
        ("model-of-another-hash-is-refused", ModelOfAnotherHashIsRefused),
    ];

    /// <summary>Runs every probe and answers a line for each: PASS or FAIL, its name, and what it saw.</summary>
    internal static async Task<string> RunAll()
    {
        var lines = new List<string>();
        foreach (var (name, run) in All)
        {
            // Written before it runs, so a probe that ends the app, or never gives the thread back, is named.
            Console.Out.WriteLine("RUNNING " + name);
            try
            {
                lines.Add($"PASS {name}: {await run()}");
            }
            catch (Exception exception)
            {
                lines.Add($"FAIL {name}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        return string.Join('\n', lines);
    }

    private static Task<string> InitializeSucceeds()
    {
        if (Startup.Failure is { } failure)
            throw new InvalidOperationException("Initialize threw " + failure);
        return Task.FromResult("the call in Program.cs returned");
    }

    private static async Task<string> InitializeAgainDoesNothing()
    {
        var heard = new List<int>();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(heard.Add));
        heard.Clear();
        source.Set(1);
        OahuScreens.Initialize();
        await Until(() => heard.Count > 0);
        return Expect("1", heard);
    }

    private static Task<string> InitializeWithOptionsLaterThrows()
    {
        try
        {
            OahuScreens.Initialize(new OahuHostOptions());
        }
        catch (InvalidOperationException exception)
        {
            return Task.FromResult(exception.Message);
        }

        throw new InvalidOperationException("It did not throw.");
    }

    private static Task<string> InitializeInstallsNoContext() =>
        ReferenceEquals(Startup.ContextBefore, Startup.ContextAfter)
            ? Task.FromResult("the context stayed " + (Startup.ContextAfter?.GetType().Name ?? "null"))
            : throw new InvalidOperationException("The context became " + Startup.ContextAfter);

    private static async Task<string> ChangeIsNotHeardInsideTheCall()
    {
        var steps = new List<string>();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(value => steps.Add("heard " + value)));
        steps.Clear();
        source.Set(1);
        steps.Add("the call returned");
        await Until(() => steps.Contains("heard 1"));
        return Expect("the call returned, heard 1", steps);
    }

    // JavaScript makes the change, from a browser task that has no C# below it, and looks for the delivery after it.
    private static async Task<string> ChangeIsHeardInALaterTask()
    {
        var heard = 0;
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(_ => heard++));
        heard = 0;
        var saw = await Page.Turn(() => source.Set(1), () => heard);
        return Expect("0 in the change's task, 0 in its microtasks, 1 in a later task", [saw]);
    }

    private static async Task<string> ChangesBeforeTheTurnAreOneDelivery()
    {
        var heard = new List<int>();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(heard.Add));
        heard.Clear();
        source.Set(1);
        source.Set(2);
        source.Set(3);
        await Until(() => heard.Count > 0);
        return Expect("3", heard);
    }

    private static async Task<string> SourcesDeliverInTheOrderChanged()
    {
        var heard = new List<string>();
        var first = new StateSource<int>(0);
        var second = new StateSource<int>(0);
        using var ofFirst = first.Subscribe(new Observer<int>(value => heard.Add("first " + value)));
        using var ofSecond = second.Subscribe(new Observer<int>(value => heard.Add("second " + value)));
        heard.Clear();
        second.Set(1);
        first.Set(1);
        second.Set(2);
        await Until(() => heard.Count > 1);
        return Expect("second 2, first 1", heard);
    }

    // The first observer of an event source that held an event has the loop post its release, as work of its own. The
    // three are posted before the host's drain runs, so one drain runs them.
    private static async Task<string> PostedWorkRunsInTheOrderPosted()
    {
        var heard = new List<string>();
        using var a = Holding("a").Subscribe(new Observer<string>(heard.Add));
        using var b = Holding("b").Subscribe(new Observer<string>(heard.Add));
        using var c = Holding("c").Subscribe(new Observer<string>(heard.Add));
        await Until(() => heard.Count > 2);
        return Expect("a, b, c", heard);
    }

    // A change off the loop's thread would be a fault and end the app.
    private static async Task<string> ChangeAfter(Func<Task> awaited)
    {
        var heard = new List<int>();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(heard.Add));
        heard.Clear();
        await awaited();
        source.Set(1);
        await Until(() => heard.Count > 0);
        return Expect("1", heard);
    }

    // ChangeAfter's own await would hide where this resumes, so it makes its change here.
    private static async Task<string> ChangeAfterPoolWorkWithoutContext()
    {
        var heard = new List<int>();
        var source = new StateSource<int>(0);
        using var subscription = source.Subscribe(new Observer<int>(heard.Add));
        heard.Clear();
        await Task.Run(static () => { }).ConfigureAwait(false);
        source.Set(1);
        await Until(() => heard.Count > 0);
        return Expect("1", heard);
    }

    private static Task<string> MountIsListedAsOpenUntilItCloses()
    {
        var steps = new List<string> { Startup.OpenScreensBefore + " before Initialize" };
        var before = OahuScreens.OpenScreens.Count;
        var mount = OahuScreens.Mount<IProbeViewModel>(new ProbeModel());
        steps.AddRange(OahuScreens.OpenScreens.Skip(before).Select(
            screen => screen.MountId == mount.Id ? screen.ContractName + " while open" : "another screen"));
        mount.Dispose();
        steps.Add(OahuScreens.OpenScreens.Count - before + " more after its close");
        steps.Add("mount " + mount.State);
        return Task.FromResult(Expect(
            "0 before Initialize, ProbeViewModel while open, 0 more after its close, mount Closed", steps));
    }

    private static Task<string> OwnedIsDisposedLast()
    {
        var steps = new List<string>();
        OahuMount? mount = null;
        mount = OahuScreens.Mount<IProbeViewModel>(
            new ProbeModel(), new Resource(() => steps.Add("owned disposed while the mount is " + mount!.State)));
        steps.Add("mounted");
        mount.Dispose();
        return Task.FromResult(Expect("mounted, owned disposed while the mount is Closed", steps));
    }

    private static Task<string> ContractThePageLacksIsRefused()
    {
        var disposed = false;
        try
        {
            OahuScreens.Mount<IAbsentViewModel>(new Valued(), new Resource(() => disposed = true));
        }
        catch (InvalidOperationException exception)
            when (disposed && exception.Message.Contains("AbsentViewModel has no screen in the page", StringComparison.Ordinal))
        {
            return Task.FromResult("owned was disposed, and the mount threw: " + exception.Message);
        }

        throw new InvalidOperationException("It did not throw as expected, or kept what it owned.");
    }

    private static Task<string> ModelOfAnotherHashIsRefused()
    {
        var before = OahuScreens.OpenScreens.Count;
        try
        {
            OahuScreens.Mount<IStaleViewModel>(new Valued());
        }
        catch (InvalidOperationException exception)
            when (exception.Message.Contains("0123456789abcdef", StringComparison.Ordinal) &&
                OahuScreens.OpenScreens.Count == before)
        {
            return Task.FromResult("the mount threw: " + exception.Message);
        }

        throw new InvalidOperationException("It did not throw as expected.");
    }

    private static EventSource<string> Holding(string occurrence)
    {
        var source = new EventSource<string>(hold: 1);
        source.Publish(occurrence);
        return source;
    }

    // Waits for the condition, and then a little longer for what should not come.
    private static async Task Until(Func<bool> condition)
    {
        for (var waited = 0; !condition() && waited < 300; waited++)
            await Task.Delay(10);
        await Task.Delay(20);
    }

    private static string Expect<T>(string expected, IEnumerable<T> actual)
    {
        var saw = string.Join(", ", actual);
        return saw == expected
            ? saw
            : throw new InvalidOperationException($"Expected \"{expected}\" and saw \"{saw}\".");
    }

    private sealed class Resource(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class Valued : IAbsentViewModel, IStaleViewModel
    {
        public IOahuState<int> Value { get; } = new StateSource<int>(0);
    }
}

/// <summary>The view model of the page's probes.</summary>
internal sealed class ProbeModel : IProbeViewModel
{
    private readonly StateSource<int> _count = new(0);
    private readonly StateSource<long> _child = new(0);
    private OahuMount? _childMount;

    /// <summary>What happened to each call of <see cref="Work"/>, in order.</summary>
    internal List<string> Works { get; } = [];

    /// <summary>The child's view model, while there is one.</summary>
    internal ProbeModel? ChildModel { get; private set; }

    public IOahuState<int> Count => _count;

    public IOahuState<long> Child => _child;

    public void Increment() => _count.Set(_count.Current + 1);

    public async Task Work(int milliseconds, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(milliseconds, cancellation);
        }
        catch (OperationCanceledException)
        {
            Works.Add("cancelled");
            throw;
        }

        _count.Set(_count.Current + 10);
        Works.Add("done");
    }

    public void OpenChild()
    {
        if (_childMount is not null)
            return;
        ChildModel = new ProbeModel();
        ChildModel.Increment();
        _childMount = OahuScreens.Mount<IProbeViewModel>(ChildModel);
        _child.Set(_childMount.Id);
    }

    public void CloseChild()
    {
        _childMount?.Dispose();
        _childMount = null;
        _child.Set(0);
    }

    // Inside a call from the page the change is delivered as the call ends, so the fault is raised in the call.
    public void Break() => Faults.RaiseInTurn();
}
