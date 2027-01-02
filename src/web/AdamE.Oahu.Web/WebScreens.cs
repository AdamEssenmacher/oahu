using System.Globalization;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Web;

/// <summary>
/// The screens of one loop: it connects a view model to the page's model of its contract, registers it as a mount,
/// and routes the page's port calls to the screen's exporter.
/// </summary>
/// <param name="initializer">Creates the loop at the first mount, and has its host.</param>
/// <param name="page">The page's side of the binding.</param>
/// <param name="failFast">Ends the process when the binding itself fails. Only a test passes one that returns.</param>
internal sealed class WebScreens(LoopInitializer initializer, IOahuPage page, Action<string>? failFast = null)
{
    private const string NotStarted =
        "The page did not answer Oahu's web host. Start the page's side before the .NET code mounts a screen: call " +
        "OahuWebHost.start(runtime, screens), of the npm package @oahu/runtime, before runMain.";

    private readonly Action<string> _failFast = failFast ?? Environment.FailFast;

    // The screens the page can call: from the moment the page is asked to open one until its native close has run.
    private readonly Dictionary<int, WebScreen> _open = [];

    // The last screen number issued. Numbers are positive and never issued twice.
    private int _lastScreen;

    /// <summary>How many screens the page can call.</summary>
    internal int OpenCount => _open.Count;

    /// <summary>Mounts the view model. Once the arguments are checked, <paramref name="owned"/> is the host's.</summary>
    internal OahuMount Mount<TContract>(TContract viewModel, IDisposable? owned) where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<WebScreen> screen;
        try
        {
            initializer.Start(null);
            OahuExporter? exporter = null;
            try
            {
                exporter = OahuExporter.Create(viewModel);
                contractName = exporter.ContractName;
                var provider = new Provider(this, contractName, FindHash(contractName));
                screen = exporter.CreateOwnedScreen(provider, static screen => screen.Close(), owned);
            }
            catch
            {
                // The core leaves the exporter to its creator when creation throws. If the exporter was disposed during
                // creation, this second dispose does nothing.
                exporter?.Dispose();
                throw;
            }
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The owner has owned now. If the page throws or issues no valid ID, the core closes the screen, which disposes
        // it: at once, or on a later pass if this runs inside a call from the page.
        return screen.RegisterMount(registered => page.Register(registered.Id), page.Unregister);
    }

    /// <summary>Builds the view model with a new scope and mounts it with the scope's owner.</summary>
    internal OahuMount Mount<TContract>(Func<OahuScope, TContract> factory) where TContract : class
    {
        initializer.Start(null);
        var owner = new OahuScopeOwner();
        TContract viewModel;
        try
        {
            viewModel = owner.Build(factory);
        }
        catch
        {
            DisposeAfterFailure(owner, NativeName(typeof(TContract).Name));
            throw;
        }

        return Mount(viewModel, owner);
    }

    /// <summary>Names the mount the page shows first.</summary>
    internal void ShowRoot(OahuMount mount)
    {
        try
        {
            page.ShowRoot(mount.Id);
        }
        catch (Exception failure) when (failure is not PlatformNotSupportedException)
        {
            // Outside a browser there is no page to start: what says so leaves as it is.
            throw new InvalidOperationException(NotStarted, failure);
        }
    }

    internal void Connect(int screen)
    {
        var found = Find(screen);
        try
        {
            found.Exporter.Connect(found);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    internal void Subscribe(int screen, int stream)
    {
        var found = Find(screen);
        try
        {
            found.Exporter.Subscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    internal void Unsubscribe(int screen, int stream)
    {
        var found = Find(screen);
        try
        {
            found.Exporter.Unsubscribe(stream);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    internal void Run(int screen, int member, ReadOnlySpan<byte> argument)
    {
        var found = Find(screen);
        try
        {
            found.Exporter.Run(member, argument);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    /// <returns>
    /// True when no completion follows: the member's work was over as it returned, or the call was a fault.
    /// </returns>
    internal bool RunAwaited(int screen, int member, long call, ReadOnlySpan<byte> argument)
    {
        var found = Find(screen);
        try
        {
            return found.Exporter.RunAwaited(member, call, argument);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
            return true;
        }
    }

    internal void Cancel(int screen, long call)
    {
        var found = Find(screen);
        try
        {
            found.Exporter.Cancel(call);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    // The page's own diagnostic is Oahu's text with no value of the app's, so it is kept. A fault ends the app whatever
    // the screen, so one from a screen that is not open, whose loop is out of reach, ends it here, with no fault sink.
    internal void ReportFault(int screen, string message)
    {
        if (!_open.TryGetValue(screen, out var found))
        {
            End(
                "An Oahu fault ended the app. The page reported it for screen " + Text(screen) +
                ", which is not open: " + message);
            return;
        }

        try
        {
            found.Exporter.ReportFault(message);
        }
        catch (Exception failure)
        {
            Fail(found, failure);
        }
    }

    // Disposing the exporter asks for the same ordered close as disposing the owner or the mount, and is there from
    // the moment the page can name the screen.
    internal void RequestClose(int screen)
    {
        if (_open.TryGetValue(screen, out var found))
            found.Exporter.Dispose();
    }

    internal WebScreen Find(int screen) =>
        _open.TryGetValue(screen, out var found)
            ? found
            : throw new InvalidOperationException(
                "The page called the port of screen " + Text(screen) + ", which is not open. A screen's port takes " +
                "calls from the moment its model opens until its close has run.");

    // The host's fault sink sees the failure first. In an app it ends the process there; a sink that returns does not
    // keep the screen running. The end names the port and the failure's type: the failure's own message may run the
    // app's code or carry its values. The exporter reports what goes wrong in a call as a fault itself and lets no
    // exception go, so this is reached only through a defect of the core's, and a test calls it.
    internal void Fail(WebScreen screen, Exception failure)
    {
        var message = "The web port failed with " + OahuExceptionDescription.TypeName(failure) + ".";
        try
        {
            screen.Exporter.ReportFault(message, failure);
        }
        finally
        {
            End(message);
        }
    }

    // Ends the process where no fault sink has: the page is told first, as the sink tells it.
    private void End(string message)
    {
        WebMainThreadHost.TellPage(page);
        _failFast(message);
    }

    // The hash the page's model was generated from. The core compares it with the exporter's before the page is asked
    // to open anything.
    private ulong FindHash(string contractName)
    {
        string? hex;
        try
        {
            hex = page.ContractHash(contractName);
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException(NotStarted, failure);
        }

        if (hex is null)
        {
            throw new InvalidOperationException(
                $"Contract {contractName} has no screen in the page: the screens given to OahuWebHost.start have no " +
                $"model named {contractName}. Pass the screens of the generated oahu/screens.ts, and build the page " +
                "after the .NET build has generated it.");
        }

        if (hex.Length != 16 ||
            !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hash))
        {
            throw new InvalidOperationException(
                $"Contract {contractName} has no usable screen in the page: its model's contractHash is not 16 " +
                "hexadecimal digits, so it is not a generated model.");
        }

        return hash;
    }

    private void DisposeAfterFailure(IDisposable? owned, string contractName)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception failure)
        {
            // The creation's exception is the one that leaves. What owned threw is reported as the core reports what
            // an owner's resource throws as it closes: to the failure handler, or, when creating the loop is what
            // failed and there is none, to the console as the default handler would.
            var reported = new OahuFailure(failure, contractName, memberName: null);
            if (initializer.Host is { } host)
                host.ReportCleanupFailure(reported);
            else
                WebMainThreadHost.LogFailure(reported);
        }
    }

    // A generated exporter's name for the contract: the interface's name without a leading I that an upper-case
    // letter follows, as the contract model gives it. A handwritten exporter may give another.
    private static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsAsciiLetterUpper(interfaceName[1])
            ? interfaceName[1..]
            : interfaceName;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// One screen: its number, its exporter, and the sink the exporter sends to, which passes each message to the page
    /// under the screen's number. The core's <see cref="OahuScreen{TScreen}"/> owns it.
    /// </summary>
    internal sealed class WebScreen(WebScreens screens, int id, OahuExporter exporter) : IOahuSink
    {
        internal int Id => id;

        internal OahuExporter Exporter => exporter;

        public void Receive(int stream, ReadOnlySpan<byte> message) => screens.Page.Receive(id, stream, message);

        public void Complete(long call) => screens.Page.Complete(id, call);

        // The core's teardown calls this, then disposes the exporter. The page closes its model, which unsubscribes
        // each stream through the port, so the screen takes calls until the page has returned, and none after, even if
        // the page threw.
        internal void Close()
        {
            try
            {
                screens.Page.Close(id);
            }
            finally
            {
                screens._open.Remove(id);
            }
        }
    }

    private IOahuPage Page => page;

    // The core reads the hash, and calls CreateScreen only if it matches the exporter's.
    private sealed class Provider(WebScreens screens, string contractName, ulong contractHash)
        : IOahuScreenProvider<WebScreen>
    {
        public ulong ContractHash => contractHash;

        WebScreen IOahuScreenProvider<WebScreen>.CreateScreen(OahuExporter exporter)
        {
            var screen = new WebScreen(screens, checked(++screens._lastScreen), exporter);
            screens._open.Add(screen.Id, screen);
            try
            {
                screens.Page.Open(screen.Id, contractName);
            }
            catch
            {
                // No model came back, so nothing will close through this port. The exporter is the caller's.
                screens._open.Remove(screen.Id);
                throw;
            }

            return screen;
        }
    }
}
