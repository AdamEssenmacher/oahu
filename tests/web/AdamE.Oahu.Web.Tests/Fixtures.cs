using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Web.Tests;

/// <summary>A screen with a state, a method that changes it, and a method whose task the test ends.</summary>
[OahuContract]
public interface ICounterViewModel
{
    IOahuState<int> Count { get; }

    void Increment();

    Task Wait(CancellationToken cancellation);

    void Leave();
}

/// <summary>A contract the page of the tests has no model of.</summary>
[OahuContract]
public interface IAbsentViewModel
{
    IOahuState<int> Count { get; }
}

internal sealed class Counter : ICounterViewModel, IAbsentViewModel
{
    private readonly StateSource<int> _count = new(0);

    /// <summary>Ends the task of the last <see cref="Wait"/>.</summary>
    internal TaskCompletionSource? Waiting { get; private set; }

    /// <summary>The token the last <see cref="Wait"/> was given.</summary>
    internal CancellationToken Token { get; private set; }

    /// <summary>What <see cref="Leave"/> does.</summary>
    internal Action? OnLeave { get; set; }

    public IOahuState<int> Count => _count;

    public void Increment() => _count.Set(_count.Current + 1);

    public Task Wait(CancellationToken cancellation)
    {
        Token = cancellation;
        Waiting = new TaskCompletionSource();
        return Waiting.Task;
    }

    public void Leave() => OnLeave?.Invoke();
}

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

/// <summary>
/// Plays the page: the host of <c>@oahu/runtime</c> and the generated model it opens. It logs every call the C# host
/// makes, and makes the port calls a model makes as it opens and closes.
/// </summary>
internal sealed class FakePage : IOahuPage
{
    private long _lastMount;

    /// <summary>The C# host's port, which the page calls. Set before the first mount.</summary>
    internal WebScreens? Port { get; set; }

    internal List<string> Log { get; } = [];

    /// <summary>The hash of each contract the page has a model of, by its name.</summary>
    internal Dictionary<string, string> Hashes { get; } = new(StringComparer.Ordinal)
    {
        ["CounterViewModel"] = HashOf<ICounterViewModel>(),
    };

    /// <summary>The streams a model subscribes as it opens, in order.</summary>
    internal int[] Streams { get; set; } = [0];

    /// <summary>What a call throws, by the name of the page's function.</summary>
    internal Dictionary<string, Exception> Failures { get; } = new(StringComparer.Ordinal);

    /// <summary>The ID the next <see cref="Register"/> answers, in place of the next in order.</summary>
    internal long? NextMount { get; set; }

    /// <summary>The contract hash of the generated exporter, as a generated model carries it.</summary>
    internal static string HashOf<TContract>() where TContract : class
    {
        var signature = typeof(TContract).Assembly
            .GetCustomAttributes<OahuExporterRegistrationAttribute<TContract>>().Single().Signature;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature)).AsSpan(0, 8));
    }

    public string? ContractHash(string contract)
    {
        Enter("contractHash");
        return Hashes.GetValueOrDefault(contract);
    }

    public void Open(int screen, string contract)
    {
        Log.Add($"open {screen} {contract}");
        Enter("open");
        Port!.Connect(screen);
        foreach (var stream in Streams)
        {
            Log.Add($"subscribe {screen} {stream}");
            Port.Subscribe(screen, stream);
        }

        Log.Add($"opened {screen}");
    }

    public void Close(int screen)
    {
        Log.Add($"close {screen}");
        foreach (var stream in Streams)
            Port!.Unsubscribe(screen, stream);
        Enter("close");
        Log.Add($"closed {screen}");
    }

    public long Register(int screen)
    {
        Enter("register");
        var id = NextMount ?? ++_lastMount;
        Log.Add($"register {screen} as {id}");
        return id;
    }

    public void Unregister(long mount)
    {
        Log.Add($"unregister {mount}");
        Enter("unregister");
    }

    public void ShowRoot(long mount)
    {
        Enter("showRoot");
        Log.Add($"root {mount}");
    }

    public void Receive(int screen, int stream, ReadOnlySpan<byte> message) =>
        Log.Add($"receive {screen} {stream} {Convert.ToHexStringLower(message)}");

    public void Complete(int screen, long call) => Log.Add($"complete {screen} {call}");

    public void End()
    {
        Log.Add("end");
        Enter("end");
    }

    private void Enter(string function)
    {
        if (Failures.TryGetValue(function, out var failure))
            throw failure;
    }
}
