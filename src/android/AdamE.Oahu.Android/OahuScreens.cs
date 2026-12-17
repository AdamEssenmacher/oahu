using System.Runtime.CompilerServices;
using AdamE.Oahu.Android;
using AdamE.Oahu.Hosting;
using Android.Content;
using Android.OS;

namespace AdamE.Oahu;

/// <summary>The Android host's entry point: it runs the Oahu loop on the app's main thread.</summary>
/// <remarks>
/// <para>
/// Call <see cref="Initialize()"/> once on the main thread before any view model on that thread uses Oahu, typically
/// in <c>Application.OnCreate</c>. It creates this process's <see cref="OahuLoop"/> for the main thread. The loop lives
/// as long as the process and is never disposed.
/// </para>
/// <para>
/// The loop posts its work to the main looper through a <see cref="Handler"/>, and never runs it inside the call that
/// posts it. The host installs no <see cref="SynchronizationContext"/> of its own: the one the .NET Android runtime
/// gives the main thread stays, so the code after an <see langword="await"/> in a view model's method resumes on the
/// main thread.
/// </para>
/// </remarks>
public static partial class OahuScreens
{
    // The main thread's only: Initialize checks the thread before it reads or writes them.
    private static AndroidMainThreadHost? s_host;
    private static OahuLoop? s_loop;

    /// <summary>The host of the process's loop, once <see cref="Initialize()"/> has created it. For tests.</summary>
    internal static AndroidMainThreadHost? Host => s_host;

    /// <summary>
    /// Creates this process's Oahu loop on the main thread, with failures and faults written to logcat. Does nothing
    /// if the loop exists already.
    /// </summary>
    /// <remarks>
    /// A second call is a no-op whichever overload created the loop, so code that may run more than once, such as an
    /// activity's <c>OnCreate</c>, can call it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread, or the main thread already has an <see cref="OahuLoop"/> that this method
    /// did not create and that is not disposed.
    /// </exception>
    public static void Initialize() => Start(null);

    /// <summary>Creates this process's Oahu loop on the main thread, with the failure and fault handlers given.</summary>
    /// <remarks>
    /// Only one call may supply options, and it must be the one that creates the loop: the handlers are fixed for the
    /// life of the process. To make sure no earlier code created the loop with the defaults, call this first, in
    /// <c>Application.OnCreate</c>.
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

    /// <summary>Shows a view model's screen in an Android view, for the app to place.</summary>
    /// <remarks>
    /// <para>
    /// Call on the main thread. It calls <see cref="Initialize()"/> first, so only an app that uses Oahu before its
    /// first screen calls that itself. It creates the exporter registered for <typeparamref name="TContract"/>, finds
    /// the contract's generated Kotlin screen provider by its class name,
    /// <c>com.adamessenmacher.oahu.screens.</c><i>Name</i><c>ScreenProvider</c> for the contract's native name, checks
    /// that both were generated from the same contract, and has the provider connect a screen to the view model.
    /// </para>
    /// <para>
    /// The contract is <typeparamref name="TContract"/>, so name it when the view model's type is a class:
    /// <c>CreateContainer&lt;IMyViewModel&gt;(activity, viewModel)</c>.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="context">The context the screen's view is built with, such as the activity that shows it.</param>
    /// <param name="viewModel">The view model.</param>
    /// <returns>The container, whose <see cref="OahuContainer.View"/> the app places. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Gradle module was not generated or not packaged; or the provider was
    /// generated from another version of the contract. Another exception is one the native provider threw.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(Context context, TContract viewModel)
        where TContract : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(viewModel);
        CheckMainThread();
        return Contain(context, viewModel, null);
    }

    /// <summary>
    /// Shows a view model's screen in an Android view, for the app to place, and disposes
    /// <paramref name="owned"/> once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="CreateContainer{TContract}(Context, TContract)"/>. <paramref name="owned"/> is something that
    /// lives as long as the screen, such as the view model itself or its scope. Disposing the container disposes it
    /// last, after the native screen has closed and the exporter is disposed.
    /// </para>
    /// <para>
    /// If an argument is null or the caller is not on the main thread, this throws and leaves <paramref name="owned"/>
    /// as it was. From then on <paramref name="owned"/> is the host's, and a failure disposes it in one of two ways. If
    /// the screen is not created, because creating the loop or the exporter, the provider lookup, the hash check or the
    /// provider's <c>createScreen</c> fails, the host disposes <paramref name="owned"/> before the exception reaches
    /// the caller. If disposing it throws, what it threw is reported to <see cref="OahuHostOptions.OnFailure"/>, or
    /// written to logcat if creating the loop is what failed. If the screen was created and reading its view fails, the
    /// screen closes in teardown order and disposes <paramref name="owned"/> last. That close runs before the exception
    /// reaches the caller, unless this is called inside a call from the native side, such as a view model method that a
    /// screen called. Then it runs on a later main-thread pass, after the outermost such call has returned, so the
    /// caller can catch the exception while <paramref name="owned"/> is still live. What the close's steps throw is
    /// reported to <see cref="OahuHostOptions.OnFailure"/>. Either way, the creation's exception is the one thrown.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="context">The context the screen's view is built with, such as the activity that shows it.</param>
    /// <param name="viewModel">The view model.</param>
    /// <param name="owned">
    /// Disposed after the screen closes, or after creating it fails, at the time the remarks give.
    /// </param>
    /// <returns>The container, whose <see cref="OahuContainer.View"/> the app places. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="context"/>, <paramref name="viewModel"/> or <paramref name="owned"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no screen
    /// provider for the contract, as when its Gradle module was not generated or not packaged; or the provider was
    /// generated from another version of the contract. Another exception is one the native provider threw.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(Context context, TContract viewModel,
        IDisposable owned) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(owned);
        CheckMainThread();
        return Contain(context, viewModel, owned);
    }

    /// <summary>
    /// Shows the screen of a view model that <paramref name="factory"/> builds with a scope, in an Android view for the
    /// app to place, and closes the scope once the screen has closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As <see cref="CreateContainer{TContract}(Context, TContract, IDisposable)"/>, with the scope's owner as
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
    /// <param name="context">The context the screen's view is built with, such as the activity that shows it.</param>
    /// <param name="factory">Builds the view model with the scope that the screen closes.</param>
    /// <returns>The container, whose <see cref="OahuContainer.View"/> the app places. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="factory"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the factory returned null; the contract has no exporter registration; the
    /// app has no screen provider for the contract, as when its Gradle module was not generated or not packaged; or the
    /// provider was generated from another version of the contract. Another exception is one the factory or the native
    /// provider threw.
    /// </exception>
    public static OahuContainer CreateContainer<[OahuContractLookup] TContract>(Context context,
        Func<OahuScope, TContract> factory) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(factory);
        CheckMainThread();
        var (viewModel, owner) = Build(factory);
        return Contain(context, viewModel, owner);
    }

    /// <summary>
    /// Registers a view model's screen as a mount, which the app's Compose hierarchy draws with
    /// <c>OahuMount(id)</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call on the main thread. It calls <see cref="Initialize()"/> first, creates the exporter registered for
    /// <typeparamref name="TContract"/>, finds the contract's generated Kotlin screen provider as
    /// <see cref="CreateContainer{TContract}(Context, TContract)"/> does, and has it connect a screen to the view model
    /// with the application context, since a mounted screen draws in its parent's composition and builds no view of its
    /// own. The Compose library's registry then issues the screen's ID, which the returned mount gives as
    /// <see cref="OahuMount.Id"/>. The ID is positive and is not issued again in this process. Do not keep it past the
    /// process: a later process issues its own IDs, so an old one names no screen or another screen. Register the
    /// screen again and use the new ID.
    /// </para>
    /// <para>
    /// Disposing the mount removes the ID from the registry, so that no new placement finds the screen, then closes
    /// the native screen and disposes the exporter. A view model that composes child screens can take this method as a
    /// <c>Func&lt;TChild, OahuMount&gt;</c>, and stay free of Android types.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContract">The contract interface to present.</typeparam>
    /// <param name="viewModel">The view model.</param>
    /// <returns>The mount. Dispose it to close the screen.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no usable screen
    /// provider for the contract, as when its Gradle module was not generated or not packaged; or the provider was
    /// generated from another version of the contract; or the registry returned an ID that is not positive. Another
    /// exception is one the native provider or registry threw.
    /// </exception>
    public static OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        CheckMainThread();
        return Register(viewModel, null);
    }

    /// <summary>
    /// Registers a view model's screen as a mount, which the app's Compose hierarchy draws with
    /// <c>OahuMount(id)</c>, and disposes <paramref name="owned"/> once the screen has closed.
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
    /// provider's <c>createScreen</c> fails, the host disposes <paramref name="owned"/> before the exception reaches
    /// the caller. If disposing it throws, what it threw is reported to <see cref="OahuHostOptions.OnFailure"/>, or
    /// written to logcat if creating the loop is what failed. If the registry rejects the created screen or returns an
    /// ID that is not positive, the screen closes in teardown order and disposes <paramref name="owned"/> last. That
    /// close runs before the exception reaches the caller, unless this is called inside a call from the native side,
    /// such as a view model method that a screen called. Then it runs on a later main-thread pass, after the outermost
    /// such call has returned, so the caller can catch the exception while <paramref name="owned"/> is still live. What
    /// the close's steps throw is reported to <see cref="OahuHostOptions.OnFailure"/>. Either way, the creation's
    /// exception is the one thrown.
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
    /// The caller is not on the main thread; the contract has no exporter registration; the app has no usable screen
    /// provider for the contract, as when its Gradle module was not generated or not packaged; or the provider was
    /// generated from another version of the contract; or the registry returned an ID that is not positive. Another
    /// exception is one the native provider or registry threw.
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
    /// app's Compose hierarchy draws with <c>OahuMount(id)</c>, and closes the scope once the screen has closed.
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
    /// app has no usable screen provider for the contract, as when its Gradle module was not generated or not packaged;
    /// or the provider was generated from another version of the contract; or the registry returned an ID that is not
    /// positive. Another exception is one the factory, the native provider or the registry threw.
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

    private static OahuContainer Contain<TContract>(Context context, TContract viewModel, IDisposable? owned)
        where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<AndroidScreen> screen;
        try
        {
            Initialize();
            screen = AndroidScreen.Open(context, viewModel, owned, ref contractName);
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The owner has owned now. If the view cannot be read, the core closes the screen, which disposes it: at once,
        // or on a later pass if this runs inside a native call.
        var view = screen.CreateContainer(static screen => screen.View, static _ => { });
        return new OahuContainer(screen, view);
    }

    private static OahuMount Register<TContract>(TContract viewModel, IDisposable? owned) where TContract : class
    {
        // The contract that was asked for, named as the generator names it until the exporter gives its own name.
        var contractName = NativeName(typeof(TContract).Name);
        OahuScreen<AndroidScreen> screen;
        try
        {
            Initialize();
            screen = AndroidScreen.Open(global::Android.App.Application.Context, viewModel, owned, ref contractName);
        }
        catch
        {
            DisposeAfterFailure(owned, contractName);
            throw;
        }

        // The owner has owned now. If the registry throws or issues no valid ID, the core closes the screen, which
        // disposes it: at once, or on a later pass if this runs inside a native call.
        return screen.RegisterMount(static screen => screen.Register(), static id => AndroidScreen.Unregister(id));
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
            // failed and there is none, to logcat as the default handler would.
            var reported = new OahuFailure(failure, contractName, memberName: null);
            if (s_host is { } host)
                host.ReportCleanupFailure(reported);
            else
                AndroidMainThreadHost.LogFailure(reported);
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
        // A JNI call, which is fine here: this is not a hot path, and the dispatcher's own check uses no JNI.
        if (Looper.MainLooper?.IsCurrentThread != true)
            throw new InvalidOperationException($"OahuScreens.{caller} must be called on the Android main thread.");
    }

    private static void Start(OahuHostOptions? options)
    {
        // A JNI call, which is fine here: this is not a hot path, and the dispatcher's own check uses no JNI.
        if (Looper.MainLooper?.IsCurrentThread != true)
        {
            throw new InvalidOperationException(
                "OahuScreens.Initialize must be called on the Android main thread, as in Application.OnCreate.");
        }

        if (s_loop is not null)
        {
            if (options is not null)
            {
                throw new InvalidOperationException(
                    "The Oahu loop exists already, so these options would be ignored. Call Initialize with options " +
                    "once, before anything else initializes Oahu, as in Application.OnCreate.");
            }

            return;
        }

        var host = new AndroidMainThreadHost(options);
        // Throws if code on this thread created a loop of its own: a thread has at most one.
        s_loop = new OahuLoop(host, host, host) { OnTrace = options?.OnTrace };
        s_host = host;
    }
}
