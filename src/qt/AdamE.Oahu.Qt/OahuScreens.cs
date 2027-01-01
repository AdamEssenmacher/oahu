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
    [ThreadStatic] private static QtDispatcher? t_dispatcher;
    private static readonly HashSet<QtScreen> Screens = [];

    private static OahuLoop Current => t_loop ?? throw new InvalidOperationException(
        "Use the Qt application thread inside OahuScreens.Run.");

    /// <summary>Initializes Qt, calls start to open windows and runs the event loop. Call once on the process main thread.</summary>
    public static int Run(Action start, OahuHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Interlocked.Exchange(ref s_started, 1) != 0)
            throw new InvalidOperationException("Only one Qt application can run in this process.");
        var dispatcher = new QtDispatcher(options);
        return dispatcher.Run(loop =>
        {
            t_loop = loop;
            t_dispatcher = dispatcher;
            start();
        }, () =>
        {
            t_loop = null;
            t_dispatcher = null;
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

    /// <summary>A snapshot of windows and mounts whose cleanup has not finished. Read on the Qt thread.</summary>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => Current.OpenScreens;

    /// <summary>Shows a window for the contract. Close it from Qt or dispose the returned owner on the Qt thread.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class =>
        Create(viewModel, null, mounted: false);

    /// <summary>Shows a window and disposes the supplied resource after its exporter, or on creation failure.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned) where TContract : class =>
        Create(viewModel, owned ?? throw new ArgumentNullException(nameof(owned)), mounted: false);

    /// <summary>Builds the window's view model in a scope that closes after the window and its exporter.</summary>
    public static IDisposable Open<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory) where TContract : class =>
        Build(factory, mounted: false);

    /// <summary>Connects a child model without a window. Give its ID to OahuMount in QML. Dispose on the Qt thread.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class =>
        Create(viewModel, null, mounted: true).Register();

    /// <summary>Mounts a child and disposes the supplied resource after its exporter, or on creation failure.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned) where TContract : class =>
        Create(viewModel, owned ?? throw new ArgumentNullException(nameof(owned)), mounted: true).Register();

    /// <summary>Builds a mounted child in a scope. A pop during a callback unregisters its ID immediately.
    /// The model, exporter and scope close in order on a later Qt pass.</summary>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory) where TContract : class =>
        Build(factory, mounted: true).Register();

    private static QtScreen Build<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory, bool mounted)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        _ = Current;
        var owner = new OahuScopeOwner();
        TContract viewModel;
        try
        {
            viewModel = owner.Build(factory);
        }
        catch
        {
            ReleaseAfterFailure(owner, typeof(TContract).Name);
            throw;
        }
        return Create(viewModel, owner, mounted);
    }

    private static QtScreen Create<[OahuContractLookup] TContract>(TContract viewModel, IDisposable? owned, bool mounted)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _ = Current;
        OahuExporter? exporter = null;
        try
        {
            exporter = OahuExporter.Create(viewModel);
            var screen = new QtScreen(exporter, Screens, mounted);
            screen.Open(owned);
            // From here the core owns cleanup, including registration failures.
            return screen;
        }
        catch
        {
            try { exporter?.Dispose(); }
            finally { ReleaseAfterFailure(owned, exporter?.ContractName ?? typeof(TContract).Name); }
            throw;
        }
    }

    private static void ReleaseAfterFailure(IDisposable? resource, string contract)
    {
        try { resource?.Dispose(); }
        catch (Exception error)
        {
            t_dispatcher!.ReportFailure(new OahuFailure(error, contract, null));
        }
    }
}
