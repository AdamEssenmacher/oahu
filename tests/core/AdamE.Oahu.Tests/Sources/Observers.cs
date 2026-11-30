namespace AdamE.Oahu.Tests.Sources;

/// <summary>
/// An observer that records each value, logs "name:value" to a shared log if it is given one, then does what the test
/// gives it. It counts completions and errors, which a state never sends.
/// </summary>
internal sealed class RecordingObserver<T>(string name = "", List<string>? log = null, Action<T>? then = null)
    : IObserver<T>
{
    public List<T> Values { get; } = [];

    public int Completions { get; private set; }

    public int Errors { get; private set; }

    public void OnNext(T value)
    {
        Values.Add(value);
        log?.Add(name + ":" + value);
        then?.Invoke(value);
    }

    public void OnCompleted() => Completions++;

    public void OnError(Exception error) => Errors++;
}

/// <summary>An observer that counts the values it receives and allocates nothing.</summary>
internal sealed class CountingObserver<T> : IObserver<T>
{
    public int Count { get; private set; }

    public void OnNext(T value) => Count++;

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}
