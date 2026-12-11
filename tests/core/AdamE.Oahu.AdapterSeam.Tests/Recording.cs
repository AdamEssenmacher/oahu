namespace AdamE.Oahu.AdapterSeam.Tests;

/// <summary>An observer that records each value, and logs "name:value" to a shared log if it is given one.</summary>
internal sealed class Recording<T>(string name = "", List<string>? log = null) : IObserver<T>
{
    public List<T> Values { get; } = [];

    public void OnNext(T value)
    {
        Values.Add(value);
        log?.Add(name + ":" + value);
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }
}

internal static class OtherThread
{
    /// <summary>Runs <paramref name="action"/> on a new thread, waits for it, and returns what it threw, if anything.</summary>
    public static Exception? Catch(Action action)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        thread.Start();
        thread.Join();
        return thrown;
    }
}
