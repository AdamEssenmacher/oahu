using System.Runtime.CompilerServices;
using AdamE.Oahu.Blazor;
using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

/// <summary>
/// The Blazor host's entry point: it runs the Oahu loop on the browser's thread, in a standalone, single-threaded
/// Blazor WebAssembly app, and mounts view models for the app's components to show.
/// </summary>
/// <remarks>
/// <para>
/// Call <see cref="Initialize()"/> once, at the start of <c>Program.cs</c>, which is always right. It creates the app's
/// <see cref="OahuLoop"/>, which lives as long as the page and is never disposed.
/// </para>
/// <para>
/// An app that uses the defaults may leave the call out only if nothing needs the loop before a component's first
/// <c>Observe</c> or the first <c>Mount</c>, each of which creates the loop if there is none. Two things need it:
/// subscribing to a source, also to a derived state, and <see cref="IOahuEditable{T}.Edit"/> of an Oahu editable.
/// Without a loop they throw an <see cref="InvalidOperationException"/>. So call <see cref="Initialize()"/> first if a
/// view model does either earlier, as in the constructor of one built in <c>Program.cs</c>, by a container, or just
/// before it is given to <c>Mount</c>. <see cref="Mount{TContract}(Func{OahuScope, TContract})"/> creates the loop
/// before it runs the factory.
/// </para>
/// <para>
/// Making a source, reading it, and changing a state or a keyed list need no loop: the value changes, and the source is
/// bound to the loop later. <see cref="EventSource{T}.Publish"/> without a loop does not throw, but drops the
/// occurrence, unless the source was made to hold those published before its first observer.
/// </para>
/// <para>
/// The loop posts its work to the .NET thread pool, which single-threaded WebAssembly runs on its one thread, and never
/// runs it inside the call that posts it. The pool runs on the browser's timers, so in a background tab the browser
/// delays every delivery, and not only the app's own timers. The host installs no
/// <see cref="SynchronizationContext"/>: with one thread, the code after an <see langword="await"/> in a view model's
/// method always resumes on the loop's thread.
/// </para>
/// <para>
/// Outside a browser, as in a component test on the desktop, a component that observes or mounts throws a
/// <see cref="PlatformNotSupportedException"/>. Test its view model with the test loop of <c>AdamE.Oahu.Testing</c>, and
/// the component in a browser.
/// </para>
/// </remarks>
public static class OahuScreens
{
    private static readonly LoopInitializer s_initializer = new(
        OperatingSystem.IsBrowser(),
        RuntimeFeature.IsMultithreadingSupported,
        static options => new BlazorMainThreadHost(options));

    /// <summary>The app's one initializer, for <see cref="OahuComponent"/>.</summary>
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

    /// <summary>Creates the app's Oahu loop, with the failure and fault handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the page. To make sure no earlier code created the loop with the defaults, call this first, at the start
    /// of <c>Program.cs</c>.
    /// </remarks>
    /// <param name="options">What the host does with failures and faults.</param>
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
    /// <para>
    /// The screens of this host are the mounts of <see cref="Mount{TContract}(TContract)"/>. The list is a copy, made at
    /// the call, as <see cref="OahuLoop.OpenScreens"/> describes. Reading it does not create the loop.
    /// </para>
    /// <para>
    /// A mount leaves the list as its close ends. A component can still show its view model then, and what the mount
    /// owns can still wait to be disposed.
    /// </para>
    /// </remarks>
    public static IReadOnlyList<OahuOpenScreen> OpenScreens => s_initializer.Loop?.OpenScreens ?? [];

    /// <summary>
    /// Registers a view model as a mount, which a component shows with
    /// <see cref="OahuMountView{TContract}"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call on the browser's thread, which is the only one the app has. It calls <see cref="Initialize()"/> first,
    /// creates the exporter registered for <typeparamref name="TContract"/>, and issues the screen's ID, which the
    /// returned mount gives as <see cref="OahuMount.Id"/>. The ID is positive and is not issued again while the page is
    /// loaded. Do not keep it past that, as in the address or the browser's storage: a reloaded page issues its own IDs,
    /// so an old one names no screen or another screen. Mount the view model again and use the new ID.
    /// </para>
    /// <para>
    /// Razor components read the view model itself, so no native screen is behind the mount: nothing subscribes to the
    /// view model or calls it through the exporter. It is a screen of the loop all the same, listed in
    /// <see cref="OpenScreens"/> and traced by <see cref="OahuHostOptions.OnTrace"/>.
    /// </para>
    /// <para>
    /// Disposing the mount removes the ID, so that no new mount view finds the view model, and disposes the exporter. A
    /// mount view that shows it already goes on showing it until its parent removes it. A view model that composes child
    /// screens can take this method as a <c>Func&lt;TChild, OahuMount&gt;</c>, and stay free of Blazor types.
    /// </para>
    /// <para>
    /// As any creation of a screen does, a call leaves the changes already waiting to the delivery turn that is posted
    /// or running, and does not deliver them before it returns. So a method can change a state and then mount a child
    /// screen, and the mount runs no observer in the middle of it.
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
    /// The contract has no exporter registration, as when its project does not reference the <c>AdamE.Oahu</c> package
    /// itself; or the thread has a loop that this class did not create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        return s_initializer.Mounts.Mount(viewModel, null);
    }

    /// <summary>
    /// Registers a view model as a mount, which a component shows with <see cref="OahuMountView{TContract}"/>, and
    /// disposes <paramref name="owned"/> once the screen has closed and no component shows it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="Mount{TContract}(TContract)"/>. Disposing the mount disposes <paramref name="owned"/> last, after
    /// the ID is removed and the exporter is disposed. If no mount view shows the view model then, that is before the
    /// mount's <see cref="OahuMount.Dispose"/> returns, unless the close itself waits.
    /// </para>
    /// <para>
    /// If a mount view shows it, <paramref name="owned"/> waits until the last such view is removed, or is given another
    /// ID, and the components in it have been disposed. The mount is <see cref="OahuMountState.Closed"/> before that.
    /// The wait is for their unsubscribing and for <see cref="OahuComponent.OnClosed"/>, and not for what a component's
    /// asynchronous disposal, such as <see cref="OahuComponent.OnClosedAsync"/>, does after an <see langword="await"/>.
    /// What <paramref name="owned"/> throws is reported to <see cref="OahuHostOptions.OnFailure"/> either way.
    /// </para>
    /// <para>
    /// If an argument is null, this throws and leaves <paramref name="owned"/> as it was. From then on
    /// <paramref name="owned"/> is the host's, and a failure to create the loop, the exporter or the mount disposes it
    /// before the exception reaches the caller. If disposing it throws, what it threw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>, or written to standard output if creating the loop is what failed, and
    /// the mount's exception is the one thrown.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">
    /// Disposed after the screen closes, or after creating it fails, at the time the remarks give.
    /// </param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="viewModel"/> or <paramref name="owned"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The contract has no exporter registration, as when its project does not reference the <c>AdamE.Oahu</c> package
    /// itself; or the thread has a loop that this class did not create.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        return s_initializer.Mounts.Mount(viewModel, owned);
    }

    /// <summary>
    /// Registers the view model that <paramref name="factory"/> builds with a scope, as a mount, which a component shows
    /// with <see cref="OahuMountView{TContract}"/>, and closes the scope once the screen has closed and no component
    /// shows it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="Mount{TContract}(TContract, IDisposable)"/>, with the scope's owner as <c>owned</c>. After the
    /// argument check, this calls <see cref="Initialize()"/> and builds the view model with
    /// <see cref="Hosting.OahuScopeOwner.Build{TViewModel}"/>, which runs <paramref name="factory"/> with a new
    /// <see cref="OahuScope"/>, to which the view model adds its child mounts and other resources. If the factory throws
    /// or returns null, the scope closes before the exception leaves, and what the close throws is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>. From then on the scope is closed as that overload closes <c>owned</c>.
    /// The close disposes the view model first, if it is <see cref="IDisposable"/>, and then each resource once, newest
    /// first, those added after the factory returned included.
    /// </para>
    /// <para>
    /// A child mount can be closed after this one while components still show both. If they leave together, what the
    /// child owns is disposed before the scope closes, so the child can still use the scope's older resources.
    /// </para>
    /// <para>
    /// Use it for the app's first screen too, when its view model needs a scope: this host has no container.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="factory">Builds the view model with the scope that the screen closes.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The factory returned null; the contract has no exporter registration, as when its project does not reference the
    /// <c>AdamE.Oahu</c> package itself; or the thread has a loop that this class did not create. Another exception is
    /// one the factory threw.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The app does not run in a browser, or runs there on the multithreaded WebAssembly runtime.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        return s_initializer.Mounts.Mount(factory);
    }
}
