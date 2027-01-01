using System.Runtime.CompilerServices;
using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;
using Foundation;

namespace AdamE.Oahu;

/// <summary>The host's entry point: it runs the Oahu loop on the app's main thread.</summary>
/// <remarks>
/// <para>
/// Call <see cref="Initialize()"/> once on the main thread before any view model on that thread uses Oahu, typically
/// in the app delegate's <c>FinishedLaunching</c> on iOS, or its <c>DidFinishLaunching</c> on macOS. It creates this
/// process's <see cref="OahuLoop"/> for the main thread. The loop lives as long as the process and is never disposed.
/// </para>
/// <para>
/// The loop posts its work to the main dispatch queue, and never runs it inside the call that posts it. The host
/// installs no <see cref="SynchronizationContext"/> of its own: the one .NET gives the main thread stays, so
/// the code after an <see langword="await"/> in a view model's method resumes on the main thread.
/// </para>
/// </remarks>
public static partial class OahuScreens
{
    // The main thread's only: Initialize checks the thread before it reads or writes them.
    private static AppleMainThreadHost? s_host;
    private static OahuLoop? s_loop;

    /// <summary>The host of the process's loop, once <see cref="Initialize()"/> has created it. For tests.</summary>
    internal static AppleMainThreadHost? Host => s_host;

    /// <summary>
    /// Creates this process's Oahu loop on the main thread, with failures and faults written to the unified log. Does
    /// nothing if the loop exists already.
    /// </summary>
    /// <remarks>
    /// A second call is a no-op whichever overload created the loop, so code that may run more than once, such as a
    /// scene's <c>WillConnect</c> on iOS, can call it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread, or the main thread already has an <see cref="OahuLoop"/> that this method
    /// did not create and that is not disposed.
    /// </exception>
    public static void Initialize() => Start(null);

    /// <summary>Creates this process's Oahu loop on the main thread, with the failure and fault handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the process. To make sure no earlier code created the loop with the defaults, call this first, in the
    /// app delegate's <c>FinishedLaunching</c> on iOS, or its <c>DidFinishLaunching</c> on macOS.
    /// </remarks>
    /// <param name="options">What the host does with failures and faults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the loop exists already, so the options would be ignored; or the main
    /// thread already has an <see cref="OahuLoop"/> that this class did not create and that is not disposed.
    /// </exception>
    public static void Initialize(OahuHostOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Start(options);
    }

    /// <summary>Shows a view model's screen in a view controller, for the app to present.</summary>
    /// <remarks>
    /// <para>
    /// Call on the main thread. It calls <see cref="Initialize()"/> first, so only an app that uses Oahu before its
    /// first screen calls that itself. It creates the exporter registered for <typeparamref name="TContract"/>, finds
    /// the contract's generated Swift screen provider by its Objective-C class name,
    /// <c>OAHU</c><i>Name</i><c>ScreenProvider</c> for the contract's native name, checks that both were generated from
    /// the same contract, and has the provider connect a screen to the view model.
    /// </para>
    /// <para>
    /// The contract is <typeparamref name="TContract"/>, so name it when the view model's type is a class:
    /// <c>CreateContainer&lt;IMyViewModel&gt;(viewModel)</c>.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <returns>
    /// The container, whose <see cref="OahuContainer.ViewController"/> the app presents. Dispose it to close the screen.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Swift package was not generated or not built into the app; or the
    /// provider was generated from another version of the contract.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(TContract viewModel)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        CheckMainThread();
        return Contain(viewModel, null);
    }

    /// <summary>
    /// Shows a view model's screen in a view controller, for the app to present, and disposes
    /// <paramref name="owned"/> once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="CreateContainer{TContract}(TContract)"/>. <paramref name="owned"/> is something that lives as
    /// long as the screen, such as the view model itself or its scope. Disposing the container disposes it last, after
    /// the native screen has closed and the exporter is disposed.
    /// </para>
    /// <para>
    /// If an argument is null or the caller is not on the main thread, this throws and leaves <paramref name="owned"/>
    /// as it was. From then on <paramref name="owned"/> is the host's, and a failure disposes it in one of two ways. If
    /// the screen is not created, because creating the loop or the exporter, the provider lookup, the hash check or the
    /// provider's <c>createScreenWithPort:</c> fails, the host disposes <paramref name="owned"/> before the exception
    /// reaches the caller. If disposing it throws, what it threw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>, or written to the unified log if creating the loop is what failed. If
    /// the screen was created and reading its view controller fails, the screen closes in teardown order and disposes
    /// <paramref name="owned"/> last. That close runs before the exception reaches the caller, unless this is called
    /// inside a call from the native side, such as a view model method that a screen called. Then it runs on a later
    /// main-thread pass, after the outermost such call has returned, so the caller can catch the exception while
    /// <paramref name="owned"/> is still live. What the close's steps throw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>. Either way, the creation's exception is the one thrown.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">
    /// Disposed after the screen closes, or after creating it fails, at the time the remarks give.
    /// </param>
    /// <returns>
    /// The container, whose <see cref="OahuContainer.ViewController"/> the app presents. Dispose it to close the screen.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> or <paramref name="owned"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Swift package was not generated or not built into the app; or the
    /// provider was generated from another version of the contract.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        CheckMainThread();
        return Contain(viewModel, owned);
    }

    /// <summary>
    /// Shows the screen of a view model that <paramref name="factory"/> builds with a scope, in a view controller for
    /// the app to present, and closes the scope once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="CreateContainer{TContract}(TContract, IDisposable)"/>, with the scope's owner as
    /// <c>owned</c>. After the argument and thread checks, this calls <see cref="Initialize()"/> and builds the view
    /// model with <see cref="OahuScopeOwner.Build{TViewModel}"/>, which runs <paramref name="factory"/> on the main
    /// thread with a new <see cref="OahuScope"/>, to which the view model adds its child mounts and other resources. If
    /// the factory throws or returns null, the scope closes before the exception leaves, and what the close throws is
    /// reported to <see cref="OahuHostOptions.OnFailure"/>. From then on the scope is closed as that overload closes
    /// <c>owned</c>. The close disposes the view model first, if it is <see cref="IDisposable"/>, and then each
    /// resource once, newest first, those added after the factory returned included.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="factory">Builds the view model with the scope that the screen closes.</param>
    /// <returns>
    /// The container, whose <see cref="OahuContainer.ViewController"/> the app presents. Dispose it to close the screen.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the factory returned null; the contract has no exporter registration; the
    /// app has no screen provider for the contract, as when its Swift package was not generated or not built into the
    /// app; or the provider was generated from another version of the contract. Another exception is one the factory
    /// threw.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        CheckMainThread();
        var (viewModel, owner) = Build(factory);
        return Contain(viewModel, owner);
    }

    /// <summary>
    /// Registers a view model's screen as a mount, which the app's SwiftUI hierarchy draws with
    /// <c>OahuMountView(id:)</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call on the main thread. It calls <see cref="Initialize()"/> first, creates the exporter registered for
    /// <typeparamref name="TContract"/>, finds the contract's generated Swift screen provider as
    /// <see cref="CreateContainer{TContract}(TContract)"/> does, and has it connect a screen to the view model. The
    /// SwiftUI library's registry, <c>OAHUMounts</c>, then issues the screen's ID, which the returned mount gives as
    /// <see cref="OahuMount.Id"/>. The ID is positive and is not issued again in this process. Do not keep it past the
    /// process: a later process issues its own IDs, so an old one names no screen or another screen. Register the
    /// screen again and use the new ID.
    /// </para>
    /// <para>
    /// Disposing the mount removes the ID from the registry, so that no new placement finds the screen, then closes
    /// the native screen and disposes the exporter. A view model that composes child screens can take this method as a
    /// <c>Func&lt;TChild, OahuMount&gt;</c>, and stay free of the platform's types.
    /// </para>
    /// <para>
    /// The registry cannot throw to .NET. A handle it refuses, as one that a hand-written provider returns that is not
    /// an <c>OahuScreen</c>, or that already has a mount or a container, or is closed, ends the process from Swift,
    /// with <c>abort()</c> and a message that names the rule. A generated provider never returns such a handle.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Swift package was not generated or not built into the app; or the
    /// provider was generated from another version of the contract; or the app has no mount registry, as when Oahu's
    /// SwiftUI library is not built into it.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        CheckMainThread();
        return Register(viewModel, null);
    }

    /// <summary>
    /// Registers a view model's screen as a mount, which the app's SwiftUI hierarchy draws with
    /// <c>OahuMountView(id:)</c>, and disposes <paramref name="owned"/> once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="Mount{TContract}(TContract)"/>. Disposing the mount disposes <paramref name="owned"/> last, after
    /// the ID is removed, the native screen has closed and the exporter is disposed.
    /// </para>
    /// <para>
    /// If an argument is null or the caller is not on the main thread, this throws and leaves <paramref name="owned"/>
    /// as it was. From then on <paramref name="owned"/> is the host's, and a failure disposes it in one of two ways. If
    /// the screen is not created, because creating the loop or the exporter, the provider lookup, the hash check or the
    /// provider's <c>createScreenWithPort:</c> fails, the host disposes <paramref name="owned"/> before the exception
    /// reaches the caller. If disposing it throws, what it threw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>, or written to the unified log if creating the loop is what failed. If
    /// the screen was created and the app has no mount registry, the screen closes in teardown order and disposes
    /// <paramref name="owned"/> last. That close runs before the exception reaches the caller, unless this is called
    /// inside a call from the native side, such as a view model method that a screen called. Then it runs on a later
    /// main-thread pass, after the outermost such call has returned, so the caller can catch the exception while
    /// <paramref name="owned"/> is still live. What the close's steps throw is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>. Either way, the creation's exception is the one thrown. A handle the
    /// registry refuses ends the process instead, as the remarks of <see cref="Mount{TContract}(TContract)"/> say.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">
    /// Disposed after the screen closes, or after creating or registering it fails, at the time the remarks give.
    /// </param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="viewModel"/> or <paramref name="owned"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Swift package was not generated or not built into the app; or the
    /// provider was generated from another version of the contract; or the app has no mount registry, as when Oahu's
    /// SwiftUI library is not built into it.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel, IDisposable owned)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        CheckMainThread();
        return Register(viewModel, owned);
    }

    /// <summary>
    /// Registers the screen of a view model that <paramref name="factory"/> builds with a scope, as a mount, which the
    /// app's SwiftUI hierarchy draws with <c>OahuMountView(id:)</c>, and closes the scope once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="Mount{TContract}(TContract, IDisposable)"/>, with the scope's owner as <c>owned</c>. After the
    /// argument and thread checks, this calls <see cref="Initialize()"/> and builds the view model with
    /// <see cref="OahuScopeOwner.Build{TViewModel}"/>, which runs <paramref name="factory"/> on the main thread with a
    /// new <see cref="OahuScope"/>, to which the view model adds its child mounts and other resources. If the factory
    /// throws or returns null, the scope closes before the exception leaves, and what the close throws is reported to
    /// <see cref="OahuHostOptions.OnFailure"/>. From then on the scope is closed as that overload closes <c>owned</c>.
    /// The close disposes the view model first, if it is <see cref="IDisposable"/>, and then each resource once, newest
    /// first, those added after the factory returned included.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="factory">Builds the view model with the scope that the screen closes.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the factory returned null; the contract has no exporter registration; the
    /// app has no screen provider for the contract, as when its Swift package was not generated or not built into the
    /// app; or the provider was generated from another version of the contract; or the app has no mount registry, as
    /// when Oahu's SwiftUI library is not built into it. Another exception is one the factory threw.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        CheckMainThread();
        var (viewModel, owner) = Build(factory);
        return Register(viewModel, owner);
    }

    // Initializes, then builds the view model with a new scope. If the factory throws or returns null, the scope closes
    // before the exception leaves.
    private static (TContract ViewModel, OahuScopeOwner Owner) Build<TContract>(Func<OahuScope, TContract> factory)
        where TContract : class
    {
        Initialize();
        var owner = new OahuScopeOwner();
        try
        {
            return (owner.Build(factory), owner);
        }
        catch
        {
            DisposeAfterFailure(owner, NativeName(typeof(TContract).Name));
            throw;
        }
    }

    private static OahuContainer Contain<TContract>(TContract viewModel, IDisposable? owned) where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<AppleScreen> screen;
        try
        {
            Initialize();
            screen = AppleScreen.Open(viewModel, owned, ref contractName);
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The owner has owned now. If the view controller cannot be read, the core closes the screen, which disposes
        // it: at once, or on a later pass if this runs inside a native call.
        var viewController = screen.CreateContainer(static screen => screen.ViewController, static _ => { });
        return new OahuContainer(screen, viewController);
    }

    private static OahuMount Register<TContract>(TContract viewModel, IDisposable? owned) where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<AppleScreen> screen;
        try
        {
            Initialize();
            screen = AppleScreen.Open(viewModel, owned, ref contractName);
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The owner has owned now. If the app has no registry, the core closes the screen, which disposes it: at once,
        // or on a later pass if this runs inside a native call.
        return screen.RegisterMount(static screen => screen.Register(), static id => AppleScreen.Unregister(id));
    }

    private static void DisposeAfterFailure(IDisposable? owned, string contractName)
    {
        try
        {
            owned?.Dispose();
        }
        catch (Exception failure)
        {
            // The creation's exception is the one that leaves. What owned threw is reported as the core reports what
            // an owner's resource throws as it closes: to the failure handler, or, when creating the loop is what
            // failed and there is none, to the unified log as the default handler would.
            var reported = new OahuFailure(failure, contractName, memberName: null);
            if (s_host is { } host)
                host.ReportCleanupFailure(reported);
            else
                AppleMainThreadHost.LogFailure(reported);
        }
    }

    // A generated exporter's name for the contract: the interface's name without a leading I that an upper-case
    // letter follows, as the contract model gives it. A handwritten exporter may give another.
    private static string NativeName(string interfaceName) =>
        interfaceName.Length > 1 && interfaceName[0] == 'I' && char.IsAsciiLetterUpper(interfaceName[1])
            ? interfaceName[1..]
            : interfaceName;

    private static void CheckMainThread([CallerMemberName] string caller = "")
    {
        if (!NSThread.IsMain)
            throw new InvalidOperationException($"OahuScreens.{caller} must be called on the {ApplePlatform.Name} main thread.");
    }

    private static void Start(OahuHostOptions? options)
    {
        if (!NSThread.IsMain)
        {
            throw new InvalidOperationException(
                $"OahuScreens.Initialize must be called on the {ApplePlatform.Name} main thread, as in the app delegate's {ApplePlatform.LaunchCallback}.");
        }

        if (s_loop is not null)
        {
            if (options is not null)
            {
                throw new InvalidOperationException(
                    "The Oahu loop exists already, so these options would be ignored. Call Initialize with options " +
                    $"once, before anything else initializes Oahu, as in the app delegate's {ApplePlatform.LaunchCallback}.");
            }

            return;
        }

        var host = new AppleMainThreadHost(options);
        // Throws if code on this thread created a loop of its own: a thread has at most one.
        s_loop = new OahuLoop(host, host, host) { OnTrace = options?.OnTrace };
        s_host = host;
    }
}
