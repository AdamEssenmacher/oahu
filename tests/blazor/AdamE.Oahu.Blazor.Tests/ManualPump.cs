namespace AdamE.Oahu.Blazor.Tests;

/// <summary>
/// Stands in for the browser's thread pool: it keeps the drains a host schedules until the test runs them, on the
/// test's thread.
/// </summary>
internal sealed class ManualPump
{
    private readonly Queue<IThreadPoolWorkItem> _drains = new();

    /// <summary>How many drains the host has scheduled so far.</summary>
    internal int Scheduled { get; private set; }

    /// <summary>
    /// The faults that would have ended the process of a host from <see cref="CreateHost"/>. Kept and not thrown: the
    /// loop answers a throw there with a fail-fast, which would end the test process and name no test.
    /// </summary>
    internal List<Exception> Faults { get; } = [];

    /// <summary>What <see cref="Schedule"/> does in place of queuing, if set.</summary>
    internal Func<bool>? Refusal { get; set; }

    internal bool Schedule(IThreadPoolWorkItem drain)
    {
        if (Refusal is { } refusal)
            return refusal();
        Scheduled++;
        _drains.Enqueue(drain);
        return true;
    }

    /// <summary>How many scheduled drains have not run.</summary>
    internal int Waiting => _drains.Count;

    /// <summary>Runs the oldest scheduled drain.</summary>
    internal void RunOne() => _drains.Dequeue().Execute();

    /// <summary>Runs scheduled drains until none is left.</summary>
    internal void RunAll()
    {
        while (_drains.Count > 0)
            RunOne();
    }

    /// <summary>A host on the calling thread that this pump drains.</summary>
    internal BlazorMainThreadHost CreateHost(OahuHostOptions? options = null) => new(
        options,
        Faults.Add,
        static message => throw new InvalidOperationException("Unexpected fail-fast: " + message),
        Schedule);
}
