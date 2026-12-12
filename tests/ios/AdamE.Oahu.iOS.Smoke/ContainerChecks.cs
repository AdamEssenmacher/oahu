using System.Runtime.InteropServices;
using AdamE.Oahu.Hosting;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace AdamE.Oahu.iOS.Smoke;

// The test contracts. Each has a Swift screen provider in Fixture/SmokeScreens.swift, found by its Objective-C class
// name, except SmokeMissing, which has none, and SmokeNotProvider, whose class does not adopt the provider protocol.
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

/// <summary>Checks of <see cref="OahuScreens.CreateContainer{TContract}(TContract, IDisposable)"/>.</summary>
/// <remarks>
/// They use the process's loop, so they run after the checks that create it. Each view model and its <c>owned</c>
/// write what happens to them to one log, so its order is the order of the teardown.
/// </remarks>
internal static partial class ContainerChecks
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    internal static async Task<bool> RunAsync(List<(Exception Failure, bool OnMain)> failures)
    {
        var passed = await HostLoopChecks.Check("CreateContainer refuses a null argument or a worker and leaves owned", VerifyArgumentsLeaveOwnedAsync);
        passed &= await HostLoopChecks.Check("a container shows the provider's screen and closes it, the exporter and owned in order", VerifyContainerAsync);
        passed &= await HostLoopChecks.Check("a contract without a provider class names the class and disposes owned", VerifyMissingProvider);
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
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(null!), "a null view model without owned");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(viewModel, owned)));
        if (offThread is not InvalidOperationException ||
            offThread.Message != "OahuScreens.CreateContainer must be called on the iOS main thread.")
            throw new InvalidOperationException("A call from a worker did not throw the main-thread exception.", offThread);
        var offThreadWithout = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(viewModel)));
        if (offThreadWithout is not InvalidOperationException)
            throw new InvalidOperationException("A call from a worker without owned did not throw.", offThreadWithout);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused call took something: " + string.Join('|', log));
    }

    // A screen found by name returns its hosting controller, with the model connected through the exporter's port; a
    // member call reaches the view model; and disposing closes the native screen, releases the port, disposes the
    // exporter, then owned, once each.
    private static async Task VerifyContainerAsync()
    {
        Screens.Reset();
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(viewModel, owned);
        try
        {
            var controllerClass = container.ViewController.Class.Name ?? "";
            if (!controllerClass.Contains("UIHostingController", StringComparison.Ordinal))
                throw new InvalidOperationException("The container's view controller is not the screen's hosting controller: " + controllerClass);
            if (!ReferenceEquals(container.ViewController, container.ViewController))
                throw new InvalidOperationException("The container returned another view controller on a second read.");
            if (Screens.Greeting() != "Hello")
                throw new InvalidOperationException("The seeded greeting did not reach the model: " + Screens.Greeting());
            if (Screens.ProviderCount() != 1)
                throw new InvalidOperationException("The host did not create one provider for the screen: " + Screens.ProviderCount());
            if (Screens.LastPort() is not IosExporterPort)
                throw new InvalidOperationException("The provider was not given the exporter's port.");

            // A later value arrives in a delivery turn the loop posts.
            viewModel.Source.Set("Changed");
            var deadline = DateTime.UtcNow + Timeout;
            while (Screens.Greeting() != "Changed" && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            if (Screens.Greeting() != "Changed")
                throw new InvalidOperationException("A later greeting did not reach the model.");

            Screens.Hold();
            ExpectLog(log, "subscribe|hold", "before the close");

            container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after the close");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("The native screen did not close once: " + Screens.CloseCount());
            if (Screens.LastPort() is not null)
                throw new InvalidOperationException("The port outlived the screen.");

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
    }

    // A provider generated from another version of the contract: the core's exception, with both hashes, read through
    // the protocol's UInt64, and the provider is never asked for a screen.
    private static void VerifyHashMismatch()
    {
        Screens.Reset();
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMismatch>(new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            failure.Message != "Contract SmokeMismatch has exporter hash 5cf7426d4513cefa and screen provider hash 0123456789abcdef.")
            throw new InvalidOperationException("A hash mismatch did not throw the core's exception.", failure);
        if (Screens.MismatchCreateCount() != 0 || Screens.LastPort() is not null)
            throw new InvalidOperationException("A provider whose hash differs was asked for a screen.");
        ExpectLog(log, "owned", "after a hash mismatch");
    }

    // What owned throws as the host disposes it after a failure goes to OnFailure; the caller gets the creation's
    // exception.
    private static void VerifyThrowingOwnedIsReported(List<(Exception Failure, bool OnMain)> failures)
    {
        var before = failures.Count;
        var thrown = new InvalidOperationException("owned threw");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(new Counter(log), new Owned(log, thrown)));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing owned replaced the creation's exception.", failure);
        if (failures.Count != before + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What owned threw did not reach OnFailure once.");
        ExpectLog(log, "owned", "after owned threw");
    }

    private static void ExpectLog(List<string> log, string expected, string when)
    {
        if (string.Join('|', log) != expected)
            throw new InvalidOperationException($"Expected {expected} {when}, saw {string.Join('|', log)}.");
    }

    private static Exception? Catch(Action call)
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

    private static void Expect<TException>(Action call, string what)
        where TException : Exception
    {
        if (Catch(call) is not TException)
            throw new InvalidOperationException("The call did not throw " + typeof(TException).Name + " for " + what + ".");
    }

    private sealed class GreetingModel : ISmokeGreeting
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

        public Task Hold(CancellationToken cancellation)
        {
            _log.Add("hold");
            var held = new TaskCompletionSource();
            cancellation.Register(() =>
            {
                _log.Add("cancelled");
                held.SetCanceled(cancellation);
            });
            return held.Task;
        }
    }

    private sealed class Counter(List<string> log) : ISmokeMismatch, ISmokeMissing, ISmokeNotProvider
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

    private sealed class Owned(List<string> log, Exception? failure = null) : IDisposable
    {
        public void Dispose()
        {
            log.Add("owned");
            if (failure is not null)
                throw failure;
        }
    }

    /// <summary>The Swift class <c>OAHUSmokeScreens</c>, which records what the providers did.</summary>
    private static partial class Screens
    {
        private const string ObjC = "/usr/lib/libobjc.dylib";

        private static readonly IntPtr ScreensClass = Class.GetHandle("OAHUSmokeScreens");

        internal static string? Greeting() => NSString.FromHandle(Send(ScreensClass, Selector.GetHandle("greeting")));

        internal static void Hold() => Send(ScreensClass, Selector.GetHandle("hold"));

        internal static nint CloseCount() => SendReturnInt(ScreensClass, Selector.GetHandle("closeCount"));

        internal static nint ProviderCount() => SendReturnInt(ScreensClass, Selector.GetHandle("providerCount"));

        internal static nint MismatchCreateCount() => SendReturnInt(ScreensClass, Selector.GetHandle("mismatchCreateCount"));

        // Swift holds the port weakly; the pool drains the reference its read returned, so a later read sees a
        // released port as nil.
        internal static NSObject? LastPort()
        {
            using var pool = new NSAutoreleasePool();
            return Runtime.GetNSObject(Send(ScreensClass, Selector.GetHandle("lastPort")));
        }

        internal static void Reset() => Send(ScreensClass, Selector.GetHandle("reset"));

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial IntPtr Send(IntPtr receiver, IntPtr selector);

        [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
        private static partial nint SendReturnInt(IntPtr receiver, IntPtr selector);
    }
}
