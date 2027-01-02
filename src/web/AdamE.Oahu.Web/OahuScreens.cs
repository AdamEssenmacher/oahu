using System.Runtime.CompilerServices;
using AdamE.Oahu.Hosting;
using AdamE.Oahu.Web;

namespace AdamE.Oahu;

/// <summary>
/// The web host's entry point: it runs the Oahu loop on the browser's thread, in .NET on single-threaded WebAssembly,
/// and connects view models to the screens the page wrote in JavaScript or TypeScript.
/// </summary>
/// <remarks>
/// <para>
/// The page starts its side first: it creates the .NET runtime, calls <c>OahuWebHost.start(runtime, screens)</c> of the
/// npm package <c>@oahu/runtime</c> with the generated <c>screens</c>, and then runs the app's <c>Main</c>. The app
/// calls <see cref="Initialize()"/> once, at the start of <c>Program.cs</c>, mounts its first view model, and names
/// that mount with <see cref="ShowRoot"/>. <c>Main</c> then returns, and the runtime stays for the life of the page.
/// </para>
/// <para>
/// <see cref="Initialize()"/> creates the app's <see cref="OahuLoop"/>, which is never disposed. The loop posts its work
/// to the .NET thread pool, which single-threaded WebAssembly runs on its one thread, and never runs it inside the call
/// that posts it. The pool runs on the browser's timers, so in a background tab the browser delays every delivery, and
/// not only the app's own timers. The host installs no <see cref="SynchronizationContext"/>: with one thread, the code
/// after an <see langword="await"/> in a view model's method always resumes on the loop's thread.
/// </para>
/// <para>
/// This host has no container. A mount is the one way to show a screen: the page places it by its ID, as the mount
/// component of <c>@oahu/react</c> does.
/// </para>
/// <para>
/// Outside a browser every member but <see cref="OpenScreens"/> throws a <see cref="PlatformNotSupportedException"/>.
/// Test a view model with the test loop of <c>AdamE.Oahu.Testing</c>, and a screen with the preview port of
/// <c>@oahu/runtime</c>.
/// </para>
/// </remarks>
public static class OahuScreens
{
    private static readonly LoopInitializer s_initializer = new(
        OperatingSystem.IsBrowser(),
        RuntimeFeature.IsMultithreadingSupported,
        static (options, page) => new WebMainThreadHost(options, page),
        OperatingSystem.IsBrowser() ? new JsPage() : new NoPage());

    /// <summary>The app's one initializer, which the port's exported functions reach.</summary>
    internal static LoopInitializer Initializer => s_initializer;

    /// <summary>
    /// Creates the app's Oahu loop, with failures written to standard output and faults to standard error, both of which
    /// a browser shows in its console. Does nothing if the loop exists already.
    /// </summary>
    /// <remarks>A second call is a no-op whichever overload created the loop.</remarks>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The thread already has an <see cref="OahuLoop"/> that this method did not create and that is not disposed.
    /// </exception>
    public static void Initialize() => s_initializer.Start(null);

    /// <summary>Creates the app's Oahu loop, with the failure, fault and trace handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the page. To make sure no earlier code created the loop with the defaults, call this first, at the start
    /// of <c>Program.cs</c>.
    /// </remarks>
    /// <param name="options">What the host does with failures, faults and trace events.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The loop exists already, so the options would be ignored; or the thread already has an <see cref="OahuLoop"/>
    /// that this class did not create and that is not disposed.
    /// </exception>
    public static void Initialize(OahuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        s_initializer.Start(options);
    }

    /// <summary>
    /// The screens this host opened whose close has not finished, in the order they opened: to find a mount that was
    /// never disposed. Empty before <see cref="Initialize()"/>.
    /// </summary>
    /// <remarks>
    /// The list is a copy, made at the call, as <see cref="OahuLoop.OpenScreens"/> describes. Reading it does not create
    /// the loop.
    /// </remarks>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => s_initializer.Loop?.OpenScreens ?? [];

    /// <summary>
    /// Connects a view model to the page's model of its contract and registers it as a mount, which the page places by
    /// its ID.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call on the browser's thread, which is the only one the app has. It calls <see cref="Initialize()"/> first,
    /// creates the exporter registered for <typeparamref name="TContract"/>, and finds the page's model of the contract
    /// by the contract's native name among the screens the page gave <c>OahuWebHost.start</c>. The core compares the
    /// hash the model was generated from with the exporter's, and refuses a model of another version of the contract.
    /// The page then opens the model, which subscribes its streams and has their first values before this returns, and
    /// issues the mount's ID, which the returned mount gives as <see cref="OahuMount.Id"/>.
    /// </para>
    /// <para>
    /// The ID is positive and is not issued again while the page is loaded. Do not keep it past that, as in the address
    /// or the browser's storage: a reloaded page issues its own IDs.
    /// </para>
    /// <para>
    /// Disposing the mount closes the screen in the order every host keeps: the ID stops resolving, the page's model
    /// closes and unsubscribes, and the exporter is disposed. A placement that already resolved the ID keeps its model,
    /// which shows what it last received. A view model that composes child screens can take this method as a
    /// <c>Func&lt;TChild, OahuMount&gt;</c>, and stay free of this host's types.
    /// </para>
    /// <para>
    /// The contract is <typeparamref name="TContract"/>, so name it when the view model's type is a class:
    /// <c>Mount&lt;IMyViewModel&gt;(viewModel)</c>.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The contract has no exporter registration; the page has not started its side, has no model of the contract, or
    /// has one generated from another version of it; or the thread has a loop that this class did not create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return s_initializer.Screens.Mount(viewModel, null);
    }

    /// <summary>
    /// Connects a view model to the page's model of its contract, registers it as a mount, and disposes
    /// <paramref name="owned"/> once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="Mount{TContract}(TContract)"/>. Disposing the mount disposes <paramref name="owned"/> last, after
    /// the page's model has closed and the exporter is disposed.
    /// </para>
    /// <para>
    /// If an argument is null, this throws and leaves <paramref name="owned"/> as it was. From then on
    /// <paramref name="owned"/> is the host's, and a failure to create the loop, the exporter or the screen disposes it
    /// before the exception reaches the caller. If disposing it throws, what it threw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>, or written to standard output if creating the loop is what failed, and
    /// the mount's exception is the one thrown.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">Disposed after the screen closes, or after creating it fails.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="viewModel"/> or <paramref name="owned"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The contract has no exporter registration; the page has not started its side, has no model of the contract, or
    /// has one generated from another version of it; or the thread has a loop that this class did not create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        return s_initializer.Screens.Mount(viewModel, owned);
    }

    /// <summary>
    /// Connects the view model that <paramref name="factory"/> builds with a scope to the page's model of its contract,
    /// registers it as a mount, and closes the scope once the screen has closed.
    /// </summary>
    /// <remarks>
    /// As <see cref="Mount{TContract}(TContract, IDisposable)"/>, with the scope's owner as <c>owned</c>. After the
    /// argument check, this calls <see cref="Initialize()"/> and builds the view model with
    /// <see cref="OahuScopeOwner.Build{TViewModel}"/>, which runs <paramref name="factory"/> with a new
    /// <see cref="OahuScope"/>, to which the view model adds its child mounts and other resources. If the factory throws
    /// or returns null, the scope closes before the exception leaves, and what the close throws is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>. The close disposes the view model first, if it is
    /// <see cref="IDisposable"/>, and then each resource once, newest first, those added after the factory returned
    /// included.
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="factory">Builds the view model with the scope that the screen closes.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The factory returned null; the contract has no exporter registration; the page has not started its side, has no
    /// model of the contract, or has one generated from another version of it; or the thread has a loop that this class
    /// did not create. Another exception is one the factory threw.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        return s_initializer.Screens.Mount(factory);
    }

    /// <summary>Names the mount the page shows first, which the page's host gives as its <c>root</c>.</summary>
    /// <remarks>
    /// The page has no other way to learn the ID of the app's first screen: every other ID reaches it in a value of a
    /// view model. Call it once the first view model is mounted, as at the end of <c>Main</c>. A later call names
    /// another mount, and the page shows that one. When the mount closes, the page's root is empty until the next call.
    /// </remarks>
    /// <param name="mount">The mount of the app's first screen.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mount"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The page has not started its side.</exception>
    /// <exception cref="PlatformNotSupportedException">The app does not run in a browser.</exception>
    public static void ShowRoot(OahuMount mount)
    {
        ArgumentNullException.ThrowIfNull(mount);
        s_initializer.Screens.ShowRoot(mount);
    }

    // Outside a browser the loop does not start, so no member reaches the page but ShowRoot.
    private sealed class NoPage : IOahuPage
    {
        private static PlatformNotSupportedException NotABrowser() =>
            new("Oahu's web host runs only in a browser, in .NET on WebAssembly.");

        public string? ContractHash(string contract) => throw NotABrowser();

        public void Open(int screen, string contract) => throw NotABrowser();

        public void Close(int screen) => throw NotABrowser();

        public long Register(int screen) => throw NotABrowser();

        public void Unregister(long mount) => throw NotABrowser();

        public void ShowRoot(long mount) => throw NotABrowser();

        public void Receive(int screen, int stream, ReadOnlySpan<byte> message) => throw NotABrowser();

        public void Complete(int screen, long call) => throw NotABrowser();

        public void End() => throw NotABrowser();
    }
}
