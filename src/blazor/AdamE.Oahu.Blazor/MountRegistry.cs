using System.Reflection;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu.Blazor;

/// <summary>
/// The mounts of one loop: it registers a view model under an ID, and gives a mount view the view model of an ID.
/// </summary>
/// <remarks>
/// A Razor component reads the view model itself, so the screen the core owns for a mount is a stand-in: a
/// <see cref="Mounted"/>, which connects no sink, subscribes to no stream and calls no member. The mount, its state,
/// its close and its tracing are the core's.
/// </remarks>
/// <param name="initializer">Creates the loop at the first mount, and has its host.</param>
internal sealed class MountRegistry(LoopInitializer initializer)
{
    // The last ID issued. It starts at a random positive point, far below long.MaxValue, and only grows, so an ID is
    // positive and never issued twice, and one kept from an earlier page load is unlikely to name a mount. It starts
    // below 2^52 because an app can pass an ID through JavaScript, whose numbers are exact only up to 2^53. That leaves
    // more IDs than a page can issue.
    private static long s_lastId = Random.Shared.NextInt64(1, 1L << 52);

    // The mounts whose close has not been requested.
    private readonly Dictionary<long, Mounted> _open = [];

    // The number of the last mount begun.
    private long _lastCreated;

    // The number of the last mount that closed while a mount view used it.
    private long _lastHeld;

    // The uses given back since the last drain ended, each by its mount. EndUses is scheduled while there is any.
    private readonly List<Mounted> _returned = [];

    // Mount has started the loop before anything here needs its host.
    private BlazorMainThreadHost Host => initializer.Host!;

    /// <summary>Mounts the view model. Once the arguments are checked, <paramref name="owned"/> is the host's.</summary>
    internal OahuMount Mount<TContract>(TContract viewModel, IDisposable? owned) where TContract : class =>
        Mount(viewModel, owned, ++_lastCreated);

    private OahuMount Mount<TContract>(TContract viewModel, IDisposable? owned, long created) where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<Mounted> screen;
        try
        {
            initializer.Start(null);
            var exporter = CreateExporter(viewModel);
            contractName = exporter.ContractName;
            var mounted = new Mounted<TContract>(this, viewModel, contractName, owned, created);
            try
            {
                screen = exporter.CreateOwnedScreen(
                    new StandInProvider(mounted, exporter.ContractHash), static _ => { }, owned is null ? null : mounted);
            }
            catch
            {
                exporter.Dispose();
                throw;
            }
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The screen has owned now, and its close disposes it.
        try
        {
            return screen.RegisterMount(Register, id => _open.Remove(id));
        }
        catch
        {
            // The core has closed the screen already, unless it refused the call, as after a fault in the trace handler
            // when the screen opened.
            screen.Dispose();
            throw;
        }
    }

    /// <summary>Builds the view model with a new scope and mounts it with the scope's owner.</summary>
    internal OahuMount Mount<TContract>(Func<OahuScope, TContract> factory) where TContract : class
    {
        initializer.Start(null);
        // Before the factory runs, which can mount children.
        var created = ++_lastCreated;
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

        return Mount(viewModel, owner, created);
    }

    /// <summary>
    /// Finds the open mount that has the ID and is of the contract, and takes a use of it, which
    /// <see cref="Mounted.GiveBack"/> gives back. Null if there is none.
    /// </summary>
    internal Mounted<TContract>? Use<TContract>(long id) where TContract : class
    {
        if (!_open.TryGetValue(id, out var found) || found is not Mounted<TContract> mounted)
            return null;

        mounted.Take();
        return mounted;
    }

    // Runs EndUses at the end of a drain, after every component's render.
    private void Return(Mounted mounted)
    {
        if (_returned.Count == 0 && !Host.TryRunAfterDrain(long.MaxValue, EndUses))
            throw new InvalidOperationException("The .NET thread pool did not take the mount's work.");
        _returned.Add(mounted);
    }

    // Every use ends before anything is disposed. A mount's scope can close a child's mount, and what the child owns is
    // then disposed there, in its place in the scope, and is not held back for a use that is about to end too. The rest
    // goes in the order the core closed the mounts, and not in the order Blazor removed their views, except that a scope
    // waits for every mount begun after its own. Such a mount can be a child in the scope that was closed after the
    // parent. The scope would pass over it as closed, and dispose the older resources that the child may still use. What a
    // scope waits for goes right before it, by the same rule. An older mount that was closed after the scope still goes
    // after it, since the scope may use what that mount owns.
    private void EndUses()
    {
        Mounted[] returned = [.. _returned];
        _returned.Clear();
        foreach (var mounted in returned)
            mounted.EndUse();

        List<Mounted> held =
            [.. returned.Where(static mounted => mounted.IsDue).Distinct().OrderBy(static mounted => mounted.HeldOrder)];
        while (held.Count > 0)
        {
            // One pass is enough. What it leaves behind was begun before next, so it cannot come next in this chain.
            var next = 0;
            for (var index = 1; index < held.Count && held[next].OwnsScope; index++)
            {
                if (held[index].Created > held[next].Created)
                    next = index;
            }

            var mounted = held[next];
            held.RemoveAt(next);
            mounted.DisposeHeld();
        }
    }

    private long Register(Mounted mounted)
    {
        var id = Interlocked.Increment(ref s_lastId);
        _open.Add(id, mounted);
        return id;
    }

    private static OahuExporter CreateExporter<TContract>(TContract viewModel) where TContract : class
    {
        try
        {
            return OahuExporter.Create(viewModel);
        }
        catch (InvalidOperationException exception)
            when (!typeof(TContract).Assembly.IsDefined(typeof(OahuExporterRegistrationAttribute<TContract>)))
        {
            // Blazor needs the exporter for nothing but a mount, so an app can meet this here first.
            throw new InvalidOperationException(
                exception.Message + " Give Mount the contract interface as its type argument, as in " +
                "Mount<IContract>(viewModel). The interface needs [OahuContract], and its project a reference of its " +
                "own to the AdamE.Oahu package, whose generator writes the exporter.",
                exception);
        }
    }

    private void DisposeAfterFailure(IDisposable? owned, string contractName)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception exception)
        {
            // The mount's exception is the one that leaves.
            var failure = new OahuFailure(exception, contractName, memberName: null);
            if (initializer.Host is { } host)
                host.ReportCleanupFailure(failure);
            else
                BlazorMainThreadHost.LogFailure(failure);
        }
    }

    // A generated exporter's name for the contract: the interface's name without a leading I that an upper-case
    // letter follows, as the contract model gives it. A handwritten exporter may give another.
    private static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsAsciiLetterUpper(interfaceName[1])
            ? interfaceName[1..]
            : interfaceName;

    /// <summary>A mounted view model, how many mount views use it, and what its mount owns.</summary>
    /// <remarks>
    /// It is the stand-in for a native screen, and what the core disposes last in place of what the app gave as
    /// <c>owned</c>. The core cannot wait for Razor: it closes a mount inside its <see cref="OahuMount.Dispose"/>, while
    /// the components that show it are still subscribed to the view model, and may render once more before their parent
    /// removes them. So while a mount view uses the view model, <c>owned</c> is held back until the last use ends.
    /// </remarks>
    internal abstract class Mounted(MountRegistry registry, string contractName, IDisposable? owned, long created)
        : IDisposable
    {
        private IDisposable? _owned = owned;
        private int _uses;

        /// <summary>
        /// The mount's place among those the core closed while a mount view used them. 0 if nothing is held back.
        /// </summary>
        internal long HeldOrder { get; private set; }

        /// <summary>
        /// The mount's place among those begun. A mount that a factory makes, or its view model later, comes after the
        /// factory's own.
        /// </summary>
        internal long Created => created;

        /// <summary>Whether the mount owns a scope, which can hold the mounts of children.</summary>
        internal bool OwnsScope { get; } = owned is OahuScopeOwner;

        /// <summary>Whether something is held back and no use is left.</summary>
        internal bool IsDue => HeldOrder != 0 && _uses == 0;

        /// <summary>
        /// Takes one more use, which <see cref="GiveBack"/> gives back. Only while the mount is open or has a use already.
        /// </summary>
        internal void Take() => _uses++;

        /// <summary>
        /// Ends a use at the end of the drain whose posted actions are running, or else of the next one. A mount view
        /// calls it as it lets go of the view model, and its content as Blazor disposes it, which is before Blazor
        /// disposes the components in it.
        /// </summary>
        /// <remarks>
        /// Blazor disposes a removed component before its descendants, and all of them in one go, which a component that
        /// throws does not stop. So it is over before the drain runs its next action.
        /// </remarks>
        internal void GiveBack() => registry.Return(this);

        /// <summary>The core's disposal of what the mount owns, the last step of its close.</summary>
        void IDisposable.Dispose()
        {
            if (_uses == 0)
            {
                // What it throws joins the core's report.
                DisposeOwned();
                return;
            }

            HeldOrder = ++registry._lastHeld;
        }

        internal void EndUse() => _uses--;

        /// <summary>Disposes what was held back. Only when <see cref="IsDue"/>.</summary>
        internal void DisposeHeld()
        {
            HeldOrder = 0;
            try
            {
                DisposeOwned();
            }
            catch (Exception exception)
            {
                // The core's report of the close is over, so this is one of its own, in the same shape.
                registry.Host.ReportCleanupFailure(new OahuFailure(
                    new AggregateException("Closing the hosted screen failed.", exception), contractName, memberName: null));
            }
        }

        private void DisposeOwned()
        {
            var resource = _owned;
            _owned = null;
            resource?.Dispose();
        }
    }

    /// <summary>A mounted view model of a contract. The type tells a mount view whether the contract is its own.</summary>
    internal sealed class Mounted<TContract>(
        MountRegistry registry, TContract viewModel, string contractName, IDisposable? owned, long created)
        : Mounted(registry, contractName, owned, created)
        where TContract : class
    {
        internal TContract ViewModel => viewModel;
    }

    // Reports the exporter's own hash, so the core's contract check runs and passes.
    private sealed class StandInProvider(Mounted mounted, ulong contractHash) : IOahuScreenProvider<Mounted>
    {
        public ulong ContractHash => contractHash;

        Mounted IOahuScreenProvider<Mounted>.CreateScreen(OahuExporter exporter) => mounted;
    }
}
