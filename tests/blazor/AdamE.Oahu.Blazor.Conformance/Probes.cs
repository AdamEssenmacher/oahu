using AdamE.Oahu.Blazor.Tests;

namespace AdamE.Oahu.Blazor.Conformance;

/// <summary>
/// The probes, in the order they run. Each returns what it saw, or throws. They use only the public API of the core
/// and the host.
/// </summary>
internal static class Probes
{
    internal static IEnumerable<(string Name, Func<Task<string>> Run)> All(HttpClient http) =>
    [
        ("initialize-succeeds", InitializeSucceeds),
        ("initialize-with-options-later-throws", InitializeWithOptionsLaterThrows),
        ("initialize-installs-no-context", InitializeInstallsNoContext),
        ("change-is-not-heard-inside-the-call", ChangeIsNotHeardInsideTheCall),
        ("initialize-again-does-nothing", InitializeAgainDoesNothing),
        ("change-is-heard-in-a-later-task", ChangeIsHeardInALaterTask),
        ("changes-before-the-turn-are-one-delivery", ChangesBeforeTheTurnAreOneDelivery),
        ("sources-deliver-in-the-order-changed", SourcesDeliverInTheOrderChanged),
        ("change-made-in-a-turn-waits-for-its-observer", ChangeMadeInATurnWaitsForItsObserver),
        ("posted-work-runs-in-the-order-posted", PostedWorkRunsInTheOrderPosted),
        ("work-posted-in-a-drain-waits-for-the-next", WorkPostedInADrainWaitsForTheNext),
        ("change-after-yield", () => ChangeAfter(static async () => await Task.Yield())),
        ("change-after-delay", () => ChangeAfter(static () => Task.Delay(1))),
        ("change-after-fetch", () => ChangeAfter(() => Fetch(http))),
        ("change-after-pool-work-without-context", ChangeAfterPoolWorkWithoutContext),
        ("failure-is-reported-and-the-app-goes-on", FailureIsReportedAndTheAppGoesOn),
        ("mount-is-listed-as-open-until-it-closes", MountIsListedAsOpenUntilItCloses),
    ];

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

    private static Task<string> MountIsListedAsOpenUntilItCloses()
    {
        var steps = new List<string> { Startup.OpenScreensBefore + " before Initialize" };
        var mount = OahuScreens.Mount<IBookViewModel>(new Book("Emma"));
        steps.AddRange(OahuScreens.OpenScreens.Select(
            screen => screen.MountId == mount.Id ? screen.ContractName + " while open" : "another screen"));
        mount.Dispose();
        steps.Add(OahuScreens.OpenScreens.Count + " after its close");
        return Task.FromResult(Expect("0 before Initialize, BookViewModel while open, 0 after its close", steps));
    }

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

    // The change is delivered in the same turn, so before any other work item.
    private static async Task<string> ChangeMadeInATurnWaitsForItsObserver()
    {
        var steps = new List<string>();
        var first = new StateSource<int>(0);
        var second = new StateSource<int>(0);
        using var ofSecond = second.Subscribe(new Observer<int>(_ => steps.Add("second")));
        using var ofFirst = first.Subscribe(new Observer<int>(value =>
        {
            if (value == 0)
                return;
            QueueWorkItem(steps);
            second.Set(value);
            steps.Add("first ends");
        }));
        steps.Clear();
        first.Set(1);
        await Until(() => steps.Count > 2);
        return Expect("first ends, second, next work item", steps);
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

    // The observer runs in a drain and has the loop post a release. A work item queued just before it tells the drain
    // that is running from the next one, because the pool runs its items in order.
    private static async Task<string> WorkPostedInADrainWaitsForTheNext()
    {
        var steps = new List<string>();
        var events = Holding("event");
        IDisposable? ofEvents = null;
        var source = new StateSource<int>(0);
        using var ofSource = source.Subscribe(new Observer<int>(value =>
        {
            if (value == 0)
                return;
            QueueWorkItem(steps);
            ofEvents = events.Subscribe(new Observer<string>(steps.Add));
            steps.Add("observer ends");
        }));
        source.Set(1);
        await Until(() => steps.Count > 2);
        ofEvents?.Dispose();
        return Expect("observer ends, next work item, event", steps);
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

    private static async Task Fetch(HttpClient http)
    {
        var text = await http.GetStringAsync(new Uri("probe.txt", UriKind.Relative));
        if (text != "served by the app\n")
            throw new InvalidOperationException("The app was served " + text);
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

    // The driver looks for the failure in the console.
    private static async Task<string> FailureIsReportedAndTheAppGoesOn()
    {
        using var exporter = new FailingExporter();
        exporter.Run(0, []);
        return await ChangeAfter(static () => Task.CompletedTask);
    }

    private static EventSource<string> Holding(string occurrence)
    {
        var source = new EventSource<string>(hold: 1);
        source.Publish(occurrence);
        return source;
    }

    private static void QueueWorkItem(List<string> steps) =>
        ThreadPool.UnsafeQueueUserWorkItem(static steps => steps.Add("next work item"), steps, preferLocal: false);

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
}
