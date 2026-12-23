using System.Runtime.InteropServices;
using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;
using Foundation;
using ObjCRuntime;

namespace AdamE.Oahu.iOS.Smoke;

// The test contracts. Each has a Swift screen provider in Fixture/SmokeScreens.swift, found by its Objective-C class
// name, except SmokeMissing, which has none, and SmokeNotProvider, whose class does not adopt the provider protocol.
// SmokeInherited's provider adopts it through its base class.
// The Swift file gives each contract's signature and hash. The first three are the Android smoke app's contracts.

[OahuContract]
internal interface ISmokeGreeting
{
    IOahuState<string> Greeting { get; }

    Task Hold(CancellationToken cancellation);
}

[OahuContract]
internal interface ISmokeMismatch
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeMissing
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeNotProvider
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeInherited
{
    IOahuState<int> Count { get; }
}

/// <summary>Checks of <see cref="OahuScreens.CreateContainer{TContract}(TContract, IDisposable)"/>, and what they share with the mount checks.</summary>
/// <remarks>
/// They use the process's loop, so they run after the checks that create it. Each view model and its <c>owned</c>
/// write what happens to them to one log, so its order is the order of the teardown.
/// </remarks>
internal static partial class ContainerChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task<bool> RunAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var passed = await HostLoopChecks.Check("CreateContainer refuses a null argument or a worker and leaves owned", VerifyArgumentsLeaveOwnedAsync);
        passed &= await HostLoopChecks.Check("CreateContainer with a factory refuses a null factory or a worker and runs nothing", VerifyFactoryArgumentsRunNothingAsync);
        passed &= await HostLoopChecks.Check("a container shows the provider's screen and closes it, the exporter and owned in order", () => VerifyContainerAsync(failures));
        passed &= await HostLoopChecks.Check("a container's parent built with a scope closes its child and resource last, newest first", VerifyScopeClosesLast);
        passed &= await HostLoopChecks.Check("a container's disposable parent built with a scope is disposed first in its scope, once", VerifyDisposableParentClosesFirst);
        passed &= await HostLoopChecks.Check("a provider that inherits its conformance is accepted", VerifyInheritedProvider);
        passed &= await HostLoopChecks.Check("a contract without a provider class names the class and disposes owned", VerifyMissingProvider);
        passed &= await HostLoopChecks.Check("a container that fails after its factory ran closes the scope", VerifyFailedContainerClosesScope);
        passed &= await HostLoopChecks.Check("a class that is not a provider is refused and owned disposed", VerifyNotProvider);
        passed &= await HostLoopChecks.Check("a provider of another contract version is never asked for a screen", VerifyHashMismatch);
        passed &= await HostLoopChecks.Check("what owned throws after a failure reaches OnFailure", () => VerifyThrowingOwnedIsReported(failures));
        return passed;
    }

    // A null argument or the wrong thread throws before anything is taken: owned stays the caller's, and no exporter
    // subscribed to the view model.
    private static async Task VerifyArgumentsLeaveOwnedAsync()
    {
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(null!, owned), "a null view model");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(viewModel, null!), "a null owned");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>((ISmokeGreeting)null!), "a null view model without owned");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(viewModel, owned)));
        if (offThread is not InvalidOperationException ||
            offThread.Message != $"OahuScreens.CreateContainer must be called on the {ApplePlatform.Name} main thread.")
            throw new InvalidOperationException("A call from a worker did not throw the main-thread exception.", offThread);
        var offThreadWithout = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(viewModel)));
        if (offThreadWithout is not InvalidOperationException)
            throw new InvalidOperationException("A call from a worker without owned did not throw.", offThreadWithout);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused call took something: " + string.Join('|', log));
    }

    // A null factory or the wrong thread throws before anything is created: the factory does not run.
    private static async Task VerifyFactoryArgumentsRunNothingAsync()
    {
        var ran = false;
        Func<OahuScope, ISmokeGreeting> factory = _ =>
        {
            ran = true;
            return new GreetingModel([], "Hello");
        };
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>((Func<OahuScope, ISmokeGreeting>)null!), "a null factory");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(factory)));
        if (offThread is not InvalidOperationException ||
            offThread.Message != $"OahuScreens.CreateContainer must be called on the {ApplePlatform.Name} main thread.")
            throw new InvalidOperationException("A call with a factory from a worker did not throw the main-thread exception.", offThread);
        if (ran)
            throw new InvalidOperationException("A refused call ran its factory.");
    }

    // A screen found by name returns its hosting controller, with the model connected through the exporter's port; a
    // member call reaches the view model; and disposing closes the native screen, releases the port and the handle,
    // disposes the exporter, then owned, once each. The host lets go of the provider once the screen is created.
    // Hold, run awaited, is still running at the close: the exporter's dispose, after the port released the sink,
    // cancels it, and its cancellation sets a last greeting, which must reach no sink, nor fault. No completion is sent
    // once the close has begun, so what returns the awaited call is the Swift connection's close, which the handle's
    // close runs before the host releases the port.
    private static async Task VerifyContainerAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        Screens.Reset();
        var failuresBefore = failures.Count;
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        OahuContainer container;
        // The pool takes back what the Swift calls returned autoreleased, so only the host's references are left.
        using (new NSAutoreleasePool())
            container = OahuScreens.CreateContainer<ISmokeGreeting>(viewModel, owned);
        try
        {
            var controllerClass = container.ViewController.Class.Name ?? "";
            if (!controllerClass.Contains(PlatformChecks.HostingController, StringComparison.Ordinal))
                throw new InvalidOperationException("The container's view controller is not the screen's hosting controller: " + controllerClass);
            if (!ReferenceEquals(container.ViewController, container.ViewController))
                throw new InvalidOperationException("The container returned another view controller on a second read.");
            if (Screens.Greeting() != "Hello")
                throw new InvalidOperationException("The seeded greeting did not reach the model: " + Screens.Greeting());
            if (Screens.ProviderCount() != 1)
                throw new InvalidOperationException("The host did not create one provider for the screen: " + Screens.ProviderCount());
            if (Screens.LastPort() is not AppleExporterPort)
                throw new InvalidOperationException("The provider was not given the exporter's port.");
            ExpectNoLiveProvider("once the screen was created");
            if (!Screens.HasHandle())
                throw new InvalidOperationException("The screen's handle did not outlive its creation.");

            // A later value arrives in a delivery turn the loop posts.
            viewModel.Source.Set("Changed");
            var deadline = DateTime.UtcNow + Timeout;
            while (Screens.Greeting() != "Changed" && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            if (Screens.Greeting() != "Changed")
                throw new InvalidOperationException("A later greeting did not reach the model.");

            // The awaited call runs Hold from a task, in a later turn.
            Screens.HoldAwaited();
            deadline = DateTime.UtcNow + Timeout;
            while (log.Count < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            ExpectLog(log, "subscribe|hold", "before the close");
            await Task.Delay(100);
            if (Screens.HoldReturnCount() != 0)
                throw new InvalidOperationException("The awaited Hold returned while its Task was running.");

            using (new NSAutoreleasePool())
                container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after the close");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("The native screen did not close once: " + Screens.CloseCount());
            if (Screens.LastPort() is not null)
                throw new InvalidOperationException("The port outlived the screen.");
            if (Screens.HasHandle())
                throw new InvalidOperationException("The host did not release the screen's handle.");

            // The cancellation's greeting is set; a later turn delivers nothing to the closed screen.
            if (viewModel.Source.Current != "Cancelled")
                throw new InvalidOperationException("Hold's cancellation did not set its greeting.");
            await Task.Delay(100);
            if (Screens.Greeting() != "Changed" || failures.Count != failuresBefore)
                throw new InvalidOperationException("Something reached the closed screen, or failed: " + Screens.Greeting());
            if (Screens.HoldReturnCount() != 1)
                throw new InvalidOperationException("The close did not return the awaited Hold once: " + Screens.HoldReturnCount());

            container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after a second dispose");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("A second dispose closed the native screen again.");
        }
        finally
        {
            container.Dispose();
            Screens.Reset();
        }
    }

    // A parent that a factory builds with a scope, and that is not IDisposable, adds a child mount and a plain resource.
    // Disposing the container closes the parent's own screen first, then the scope, newest first.
    private static void VerifyScopeClosesLast()
    {
        Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(scope =>
        {
            child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Child"), new Owned(log, name: "child")));
            scope.Add(new Owned(log, name: "plain"));
            return new GreetingModel(log, "Parent");
        });
        try
        {
            if (child?.State != OahuMountState.Open)
                throw new InvalidOperationException("The child is not open while its parent is.");
            ExpectLog(log, "subscribe", "while the parent is open");
            container.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|plain|child", "after the parent closed");
            if (child.State != OahuMountState.Closed || Screens.CloseCount() != 2)
                throw new InvalidOperationException($"The parent's close did not close its child: {child.State}, {Screens.CloseCount()}.");
        }
        finally
        {
            container.Dispose();
            child?.Dispose();
            Screens.Reset();
        }
    }

    // A disposable parent that a factory builds is disposed first by its scope's close, so disposing the container
    // disposes it once, after its own screen closes and before the child mount and the plain resource it added.
    private static void VerifyDisposableParentClosesFirst()
    {
        Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(scope =>
        {
            child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Child"), new Owned(log, name: "child")));
            scope.Add(new Owned(log, name: "plain"));
            return new DisposableModel(log, "Parent");
        });
        try
        {
            ExpectLog(log, "subscribe", "while the disposable parent is open");
            container.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|plain|child", "after the disposable parent closed");
            container.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|plain|child", "after a second dispose of the disposable parent");
            if (child?.State != OahuMountState.Closed)
                throw new InvalidOperationException($"The disposable parent's close did not close its child: {child?.State}.");
        }
        finally
        {
            container.Dispose();
            child?.Dispose();
            Screens.Reset();
        }
    }

    // A provider whose class inherits its conformance to OAHUScreenProvider from a base class, as Swift's cast to the
    // protocol's type allows, creates its screen; disposing releases the provider and the handle and disposes owned.
    private static void VerifyInheritedProvider()
    {
        Screens.Reset();
        var log = new List<string>();
        var owned = new Owned(log);
        OahuContainer container;
        using (new NSAutoreleasePool())
            container = OahuScreens.CreateContainer<ISmokeInherited>(new Counter(log), owned);
        if (Screens.InheritedOpenedCount() != 1)
            throw new InvalidOperationException("The inherited provider's screen did not open with the count.");
        ExpectNoLiveProvider("once the inherited provider's screen was created");
        using (new NSAutoreleasePool())
            container.Dispose();
        ExpectLog(log, "subscribe|unsubscribe|owned", "after the inherited provider's screen closed");
        if (Screens.HasHandle())
            throw new InvalidOperationException("The host did not release the inherited provider's handle.");
        Screens.Reset();
    }

    // A contract with no provider class in the app: the message names the contract, the class and the likely cause,
    // before anything native was created, and owned is disposed once.
    private static void VerifyMissingProvider()
    {
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            failure.Message != "Contract SmokeMissing has no screen provider in the app: the class OAHUSmokeMissingScreenProvider " +
            "was not found. The app's Swift package for its native screens was probably not generated, or not built into the app.")
            throw new InvalidOperationException("A missing provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "owned", "after the lookup of a missing provider");
        ExpectNoLiveProvider("after a missing provider");
    }

    // A contract that cannot be shown, after its factory ran: the lookup's exception leaves, and the scope is closed.
    private static void VerifyFailedContainerClosesScope()
    {
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(scope =>
        {
            scope.Add(new Owned(log, name: "plain"));
            return new Counter(log);
        }));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A container with a factory and a missing provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "plain", "after a container with a factory and a missing provider");
    }

    // A class of the provider's name that does not adopt the protocol is never created.
    private static void VerifyNotProvider()
    {
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeNotProvider>(new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            failure.Message != "Contract SmokeNotProvider has no usable screen provider: the class " +
            "OAHUSmokeNotProviderScreenProvider is not an OAHUScreenProvider.")
            throw new InvalidOperationException("A class that is not a provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "owned", "after a class that is not a provider");
        ExpectNoLiveProvider("after a class that is not a provider");
    }

    // A provider generated from another version of the contract: the core's exception, with both hashes, read through
    // the protocol's UInt64, and the provider is never asked for a screen.
    private static void VerifyHashMismatch()
    {
        Screens.Reset();
        var log = new List<string>();
        var owned = new Owned(log);
        Exception? failure;
        using (new NSAutoreleasePool())
            failure = Catch(() => OahuScreens.CreateContainer<ISmokeMismatch>(new Counter(log), owned));
        // The core's message starts with the hashes; what it then advises is the core's to word.
        if (failure is not InvalidOperationException ||
            !failure.Message.StartsWith(
                "Contract SmokeMismatch has exporter hash ba50b33fea9151de and screen provider hash 0123456789abcdef. ",
                StringComparison.Ordinal))
            throw new InvalidOperationException("A hash mismatch did not throw the core's exception.", failure);
        if (Screens.MismatchCreateCount() != 0 || Screens.LastPort() is not null)
            throw new InvalidOperationException("A provider whose hash differs was asked for a screen.");
        ExpectLog(log, "owned", "after a hash mismatch");
        ExpectNoLiveProvider("after a hash mismatch");
    }

    // What owned throws as the host disposes it after a failure goes to OnFailure; the caller gets the creation's
    // exception.
    private static void VerifyThrowingOwnedIsReported(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var before = failures.Count;
        var thrown = new InvalidOperationException("owned threw");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(new Counter(log), new Owned(log, thrown)));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing owned replaced the creation's exception.", failure);
        if (failures.Count != before + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What owned threw did not reach OnFailure once.");
        // The exporter was created, and the lookup after it failed: the failure names the contract that was asked for.
        if (failures[^1].Contract != "SmokeMissing")
            throw new InvalidOperationException($"What owned threw was reported for the contract {failures[^1].Contract ?? "null"}, not SmokeMissing.");
        ExpectLog(log, "owned", "after owned threw");
    }

    internal static void ExpectNoLiveProvider(string when)
    {
        if (Screens.LiveProviderCount() != 0)
            throw new InvalidOperationException($"The host kept {Screens.LiveProviderCount()} provider(s) {when}.");
    }

    internal static void ExpectLog(List<string> log, string expected, string when)
    {
        if (string.Join('|', log) != expected)
            throw new InvalidOperationException($"Expected {expected} {when}, saw {string.Join('|', log)}.");
    }

    internal static Exception? Catch(Action call)
    {
        try
        {
            call();
            return null;
        }
        catch (Exception failure)
        {
            return failure;
        }
    }

    internal static void Expect<TException>(Action call, string what)
        where TException : Exception
    {
        if (Catch(call) is not TException)
            throw new InvalidOperationException("The call did not throw " + typeof(TException).Name + " for " + what + ".");
    }

    internal sealed class GreetingModel : ISmokeGreeting
    {
        private readonly List<string> _log;

        internal GreetingModel(List<string> log, string greeting)
        {
            _log = log;
            Source = new StateSource<string>(greeting);
            Greeting = new LoggedState<string>(Source, log);
        }

        internal StateSource<string> Source { get; }

        public IOahuState<string> Greeting { get; }

        /// <summary>Runs inside Hold, so inside the native call that made it, if set. It must not throw.</summary>
        internal Action? OnHold { get; set; }

        public Task Hold(CancellationToken cancellation)
        {
            _log.Add("hold");
            OnHold?.Invoke();
            var held = new TaskCompletionSource();
            cancellation.Register(() =>
            {
                _log.Add("cancelled");
                Source.Set("Cancelled");
                held.SetCanceled(cancellation);
            });
            return held.Task;
        }
    }

    // A view model that logs its disposal, which its scope disposes first when a factory returns it. It keeps the scope
    // it is given, as a view model that adds resources later does, and adds itself to it if asked.
    internal sealed class DisposableModel : ISmokeGreeting, ISmokeMissing, IDisposable
    {
        private readonly List<string> _log;
        private readonly GreetingModel _model;

        public DisposableModel(List<string> log, string greeting, OahuScope? scope = null, bool addSelf = false)
        {
            _log = log;
            _model = new GreetingModel(log, greeting);
            Scope = scope;
            if (addSelf)
                scope!.Add(this);
        }

        public OahuScope? Scope { get; }

        public IOahuState<string> Greeting => _model.Greeting;

        public IOahuState<int> Count { get; } = new StateSource<int>(1);

        public Task Hold(CancellationToken cancellation) => _model.Hold(cancellation);

        public void Dispose() => _log.Add("view model");
    }

    internal sealed class Counter(List<string> log) : ISmokeMismatch, ISmokeMissing, ISmokeNotProvider, ISmokeInherited
    {
        public IOahuState<int> Count { get; } = new LoggedState<int>(new StateSource<int>(1), log);
    }

    // A state that logs when a subscription starts and ends.
    private sealed class LoggedState<T>(IOahuState<T> state, List<string> log) : IOahuState<T>
    {
        public T Current => state.Current;

        public IDisposable Subscribe(IObserver<T> observer)
        {
            log.Add("subscribe");
            var subscription = state.Subscribe(observer);
            return new Ending(() =>
            {
                subscription.Dispose();
                log.Add("unsubscribe");
            });
        }
    }

    private sealed class Ending(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    internal sealed class Owned(List<string> log, Exception? failure = null, string name = "owned") : IDisposable
    {
        public void Dispose()
        {
            log.Add(name);
            if (failure is not null)
                throw failure;
        }
    }

    /// <summary>The Swift class <c>OAHUSmokeScreens</c>, which records what the providers did.</summary>
    internal static partial class Screens
    {
        private const string ObjC = "/usr/lib/libobjc.dylib";

        private static readonly IntPtr ScreensClass = Class.GetHandle("OAHUSmokeScreens");

        internal static string? Greeting() => NSString.FromHandle(Send(ScreensClass, Selector.GetHandle("greeting")));

        internal static void Hold() => Send(ScreensClass, Selector.GetHandle("hold"));

        internal static void HoldAwaited() => Send(ScreensClass, Selector.GetHandle("holdAwaited"));

        internal static nint HoldReturnCount() => SendReturnInt(ScreensClass, Selector.GetHandle("holdReturnCount"));

        internal static nint CloseCount() => SendReturnInt(ScreensClass, Selector.GetHandle("closeCount"));

        internal static nint ProviderCount() => SendReturnInt(ScreensClass, Selector.GetHandle("providerCount"));

        internal static nint LiveProviderCount() => SendReturnInt(ScreensClass, Selector.GetHandle("liveProviderCount"));

        internal static nint InheritedOpenedCount() => SendReturnInt(ScreensClass, Selector.GetHandle("inheritedOpenedCount"));

        internal static bool HasHandle() => SendReturnBool(ScreensClass, Selector.GetHandle("hasHandle")) != 0;

        internal static nint MismatchCreateCount() => SendReturnInt(ScreensClass, Selector.GetHandle("mismatchCreateCount"));

        // Swift holds the port weakly; the pool drains the reference its read returned, so a later read sees a
        // released port as nil.
        internal static NSObject? LastPort()
        {
            using var pool = new NSAutoreleasePool();
            return Runtime.GetNSObject(Send(ScreensClass, Selector.GetHandle("lastPort")));
        }

        internal static void Reset() => Send(ScreensClass, Selector.GetHandle("reset"));

        internal static string? Shown() => NSString.FromHandle(Send(ScreensClass, Selector.GetHandle("shownGreeting")));

        internal static nint PlacementCount() => SendReturnInt(ScreensClass, Selector.GetHandle("placementCount"));

        internal static bool Resolves(long id) => SendInt64ReturnBool(ScreensClass, Selector.GetHandle("resolves:"), id) != 0;

        internal static bool Place(long id) => SendInt64ReturnBool(ScreensClass, Selector.GetHandle("place:"), id) != 0;

        internal static void Unplace() => Send(ScreensClass, Selector.GetHandle("unplace"));

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial IntPtr Send(IntPtr receiver, IntPtr selector);

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial nint SendReturnInt(IntPtr receiver, IntPtr selector);

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial byte SendReturnBool(IntPtr receiver, IntPtr selector);

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial byte SendInt64ReturnBool(IntPtr receiver, IntPtr selector, long value);
    }
}
