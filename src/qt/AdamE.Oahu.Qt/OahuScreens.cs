using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>Handlers for the Qt application. Default diagnostics omit application exception messages.</summary>
public sealed class OahuHostOptions
{
    /// <summary>Reports a failed call or cleanup on the Qt thread.</summary>
    public Action<OahuFailure>? OnFailure { get; init; }

    /// <summary>Reports a fatal fault on the thread where it occurred, just before process termination.</summary>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>Reports screen lifetimes on the Qt thread.</summary>
    public Action<OahuTraceEvent>? OnTrace { get; init; }
}

/// <summary>Runs a .NET app with Qt Quick windows on Linux.</summary>
public static class OahuScreens
{
    private static int s_started;
    [ThreadStatic] private static OahuLoop? t_loop;
    private static readonly HashSet<QtScreen> Screens = [];

    private static OahuLoop Current => t_loop ?? throw new InvalidOperationException(
        "Use the Qt application thread inside OahuScreens.Run.");

    /// <summary>Initializes Qt, calls start to open windows and runs the event loop. Call once on the process main thread.</summary>
    public static int Run(Action start, OahuHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Interlocked.Exchange(ref s_started, 1) != 0)
            throw new InvalidOperationException("Only one Qt application can run in this process.");
        return new QtDispatcher(options).Run(loop =>
        {
            t_loop = loop;
            start();
        }, () =>
        {
            t_loop = null;
            foreach (var screen in Screens.ToArray())
                screen.Dispose();
        });
    }

    /// <summary>Asks Qt to leave its event loop on a later pass. Call on the Qt thread.</summary>
    public static void Exit(int code = 0)
    {
        _ = Current;
        QtDispatcher.Exit(code);
    }

    /// <summary>A snapshot of the windows whose cleanup has not finished. Read on the Qt thread.</summary>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => Current.OpenScreens;

    /// <summary>Shows a window for the contract. Close it from Qt or dispose the returned owner on the Qt thread.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        _ = Current;
        var exporter = OahuExporter.Create(viewModel);
        try
        {
            var screen = new QtScreen(exporter, Screens);
            screen.Open();
            return screen;
        }
        catch
        {
            exporter.Dispose();
            throw;
        }
    }
}
