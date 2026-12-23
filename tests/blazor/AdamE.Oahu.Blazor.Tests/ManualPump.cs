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

    /// <summary>Runs the oldest scheduled drain.</summary>
    internal void RunOne() => _drains.Dequeue().Execute();

    /// <summary>Runs scheduled drains until none is left.</summary>
    internal void RunAll()
    {
        while (_drains.Count > 0)
            RunOne();
    }

    /// <summary>A host on the calling thread that this pump drains, and that a fault must not end.</summary>
    internal BlazorMainThreadHost CreateHost(OahuHostOptions? options = null) => new(
        options,
        static fault => throw new InvalidOperationException("Unexpected fault.", fault),
        static message => throw new InvalidOperationException("Unexpected fail-fast: " + message),
        Schedule);
}
