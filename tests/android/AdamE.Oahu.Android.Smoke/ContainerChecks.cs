using AdamE.Oahu.Hosting;
using Android.Content;
using Java.Interop;

namespace AdamE.Oahu.Android.Smoke;

// The test contracts. Each has a Kotlin screen provider in src/android/oahu-smoke-screens, found by its native name,
// except SmokeMissing, which has none. The Kotlin file gives each contract's signature and hash.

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
internal interface ISmokeThrowing
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeMissing
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeUnconstructed
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeConstructorThrows
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeUnmountable
{
    IOahuState<int> Count { get; }
}

[OahuContract]
internal interface ISmokeStaticInitFails
{
    IOahuState<int> Count { get; }
}

/// <summary>Checks of <see cref="OahuScreens.CreateContainer{TContract}(Context, TContract, IDisposable)"/>.</summary>
/// <remarks>
/// They use the process's loop, so they run after <see cref="HostLoopChecks.VerifyProcessLoopAsync"/>. Each view model
/// and its <c>owned</c> write what happens to them to one log, so its order is the order of the teardown.
/// </remarks>
internal static class ContainerChecks
{
    internal static async Task VerifyAsync(Context context)
    {
        var failures = HostLoopChecks.Failures.Count;
        await VerifyArgumentsLeaveOwnedAsync(context);
        await VerifyFactoryArgumentsRunNothingAsync(context);
        await VerifyContainerAsync(context);
        VerifyScopeClosesLast(context);
        VerifyDisposableParentClosesFirst(context);
        VerifyMissingProvider(context);
        VerifyFailedContainerClosesScope(context);
        VerifyHashMismatch(context);
        VerifyUnconstructedProvider(context);
        VerifyConstructorThrows(context);
        VerifyStaticInitFails(context);
        VerifyThrowingProvider(context);
        VerifyThrowingOwnedIsReported(context, failures);
    }

    // A null argument or the wrong thread throws before anything is taken: owned stays the caller's, and no exporter
    // subscribed to the view model.
    private static async Task VerifyArgumentsLeaveOwnedAsync(Context context)
    {
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(null!, viewModel, owned), "a null context");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, null!, owned), "a null view model");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, viewModel, null!), "a null owned");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(null!, viewModel), "a null context without owned");
        Expect<ArgumentNullException>(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, (ISmokeGreeting)null!), "a null view model without owned");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, viewModel, owned)));
        if (offThread is not InvalidOperationException || !offThread.Message.Contains("main thread", StringComparison.Ordinal))
            throw new InvalidOperationException("A call from a worker did not throw InvalidOperationException.", offThread);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused call took something: " + string.Join('|', log));
    }

    // A null argument or the wrong thread throws before anything is created: the factory does not run.
    private static async Task VerifyFactoryArgumentsRunNothingAsync(Context context)
    {
        var ran = false;
        Func<OahuScope, ISmokeGreeting> factory = _ =>
        {
            ran = true;
            return new GreetingModel([], "Hello");
        };
        if (Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(null!, factory)) is not ArgumentNullException { ParamName: "context" })
            throw new InvalidOperationException("A null context with a factory did not throw for the context.");
        if (Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, (Func<OahuScope, ISmokeGreeting>)null!)) is not ArgumentNullException { ParamName: "factory" })
            throw new InvalidOperationException("A null factory did not throw for the factory.");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.CreateContainer<ISmokeGreeting>(context, factory)));
        if (offThread is not InvalidOperationException || !offThread.Message.Contains("main thread", StringComparison.Ordinal))
            throw new InvalidOperationException("A call with a factory from a worker did not throw InvalidOperationException.", offThread);
        if (ran)
            throw new InvalidOperationException("A refused call ran its factory.");
    }

    // A screen found by name returns its view, with the model connected; a member call reaches the view model; and
    // disposing closes the native screen, releases the port, disposes the exporter, then owned, once each.
    private static async Task VerifyContainerAsync(Context context)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(context, viewModel, owned);
        var port = KotlinProbes.Screens.Port();
        try
        {
            if (container.View?.Class.Name != "androidx.compose.ui.platform.ComposeView")
                throw new InvalidOperationException("The container's view is not the screen's ComposeView: " + container.View?.Class.Name);
            if (KotlinProbes.Screens.Greeting() != "Hello")
                throw new InvalidOperationException("The seeded greeting did not reach the model: " + KotlinProbes.Screens.Greeting());
            if (!port.IsValid || JniEnvironment.Runtime.ValueManager.PeekPeer(port) is not AndroidExporterPort)
                throw new InvalidOperationException("The provider was not given the exporter's port.");

            // A later value arrives in a delivery turn the loop posts.
            viewModel.Source.Set("Changed");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (KotlinProbes.Screens.Greeting() != "Changed" && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            if (KotlinProbes.Screens.Greeting() != "Changed")
                throw new InvalidOperationException("A later greeting did not reach the model.");

            KotlinProbes.Screens.Hold();
            ExpectLog(log, "subscribe|hold", "before the close");

            container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after the close");
            if (KotlinProbes.Screens.Closes() != 1)
                throw new InvalidOperationException("The native screen did not close once: " + KotlinProbes.Screens.Closes());
            if (JniEnvironment.Runtime.ValueManager.PeekPeer(port) is not null)
                throw new InvalidOperationException("The port's managed peer outlived the screen.");

            container.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after a second dispose");
            if (KotlinProbes.Screens.Closes() != 1)
                throw new InvalidOperationException("A second dispose closed the native screen again.");
        }
        finally
        {
            JniObjectReference.Dispose(ref port);
            KotlinProbes.Screens.Reset();
        }
    }

    // A parent that a factory builds with a scope, and that is not IDisposable, adds a child mount and a plain resource.
    // Disposing the container closes the parent's own screen first, then the scope, newest first.
    private static void VerifyScopeClosesLast(Context context)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(context, scope =>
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
            if (child.State != OahuMountState.Closed || KotlinProbes.Screens.Closes() != 2)
                throw new InvalidOperationException($"The parent's close did not close its child: {child.State}, {KotlinProbes.Screens.Closes()}.");
        }
        finally
        {
            container.Dispose();
            child?.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A disposable parent that a factory builds is disposed first by its scope's close, so disposing the container
    // disposes it once, after its own screen closes and before the child mount and the plain resource it added.
    private static void VerifyDisposableParentClosesFirst(Context context)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        var container = OahuScreens.CreateContainer<ISmokeGreeting>(context, scope =>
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
            KotlinProbes.Screens.Reset();
        }
    }

    // A contract with no provider class in the app: the message names the contract, the class and the likely cause,
    // before anything native was created, and owned is disposed once. A missing class is not kept, since an on-demand
    // feature module can add it later, so the second lookup looks again and carries a new ClassNotFoundException.
    private static void VerifyMissingProvider(Context context)
    {
        Exception? previous = null;
        foreach (var attempt in new[] { "first", "second" })
        {
            var log = new List<string>();
            var owned = new Owned(log);
            var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(context, new Counter(log), owned));
            const string className = "com.adamessenmacher.oahu.screens.SmokeMissingScreenProvider";
            if (failure is not InvalidOperationException ||
                !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal) ||
                !failure.Message.Contains(className, StringComparison.Ordinal) ||
                !failure.Message.Contains("Gradle module", StringComparison.Ordinal) ||
                failure.InnerException is not Java.Lang.ClassNotFoundException)
                throw new InvalidOperationException($"The {attempt} lookup of a missing provider did not throw the lookup's exception.", failure);
            if (previous is not null && ReferenceEquals(failure.InnerException, previous.InnerException))
                throw new InvalidOperationException("A missing provider's failure was kept, not looked up again.", failure);
            ExpectLog(log, "owned", $"after the {attempt} lookup of a missing provider");
            previous = failure;
        }
    }

    // A contract that cannot be shown, after its factory ran: the lookup's exception leaves, and the scope is closed.
    private static void VerifyFailedContainerClosesScope(Context context)
    {
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(context, scope =>
        {
            scope.Add(new Owned(log, name: "plain"));
            return new Counter(log);
        }));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A container with a factory and a missing provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "plain", "after a container with a factory and a missing provider");
    }

    // A provider generated from another version of the contract: the core's exception, with both hashes, and the
    // provider is never asked for a screen. The Kotlin provider's hash, read through a Java long, must not be the
    // exporter's.
    private static void VerifyHashMismatch(Context context)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMismatch>(context, new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            failure.Message != "Contract SmokeMismatch has exporter hash 0f1133c39567b073 and screen provider hash 0123456789abcdef. " +
            "The native code was generated from another version of the contract: rebuild the app so that the native code " +
            "is generated and built again.")
            throw new InvalidOperationException("A hash mismatch did not throw the core's exception.", failure);
        var port = KotlinProbes.Screens.Port();
        try
        {
            if (KotlinProbes.Screens.MismatchCreates() != 0 || port.IsValid)
                throw new InvalidOperationException("A provider whose hash differs was asked for a screen.");
        }
        finally
        {
            JniObjectReference.Dispose(ref port);
        }
        ExpectLog(log, "owned", "after a hash mismatch");
    }

    // A class of the provider's name that cannot be created: the lookup's exception names the contract and the class,
    // with the Java error inside, and owned is disposed once.
    private static void VerifyUnconstructedProvider(Context context)
    {
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeUnconstructed>(context, new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            !failure.Message.Contains("Contract SmokeUnconstructed", StringComparison.Ordinal) ||
            !failure.Message.Contains("com.adamessenmacher.oahu.screens.SmokeUnconstructedScreenProvider", StringComparison.Ordinal) ||
            !failure.Message.Contains("has no public no-argument constructor", StringComparison.Ordinal) ||
            failure.InnerException is not Java.Lang.NoSuchMethodException)
            throw new InvalidOperationException("A provider that cannot be created did not throw the lookup's exception.", failure);
        ExpectLog(log, "owned", "after a provider that cannot be created");
    }

    // A provider whose constructor throws: the lookup's exception says so, with what the constructor threw inside
    // rather than the reflection wrapper, and owned is disposed once.
    private static void VerifyConstructorThrows(Context context)
    {
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeConstructorThrows>(context, new Counter(log), owned));
        if (failure is not InvalidOperationException ||
            !failure.Message.Contains("Contract SmokeConstructorThrows", StringComparison.Ordinal) ||
            !failure.Message.Contains("com.adamessenmacher.oahu.screens.SmokeConstructorThrowsScreenProvider", StringComparison.Ordinal) ||
            !failure.Message.Contains("threw from its constructor", StringComparison.Ordinal) ||
            failure.InnerException is not Java.Lang.IllegalStateException ||
            failure.InnerException.Message != "The smoke provider's constructor failed on purpose.")
            throw new InvalidOperationException("A provider whose constructor threw did not throw the lookup's exception.", failure);
        ExpectLog(log, "owned", "after a provider whose constructor threw");
    }

    // A provider whose static initialization throws: the JVM reports the cause only the first time, so the host keeps
    // the first failure's message and cause. Two lookups in a row each say so, with that same cause inside, in an
    // exception of their own, and dispose their owned once.
    private static void VerifyStaticInitFails(Context context)
    {
        Exception? previous = null;
        foreach (var attempt in new[] { "first", "second" })
        {
            var log = new List<string>();
            var owned = new Owned(log);
            var failure = Catch(() => OahuScreens.CreateContainer<ISmokeStaticInitFails>(context, new Counter(log), owned));
            if (failure is not InvalidOperationException ||
                !failure.Message.Contains("Contract SmokeStaticInitFails", StringComparison.Ordinal) ||
                !failure.Message.Contains("com.adamessenmacher.oahu.screens.SmokeStaticInitFailsScreenProvider", StringComparison.Ordinal) ||
                !failure.Message.Contains("failed in its static initialization", StringComparison.Ordinal) ||
                failure.InnerException is not Java.Lang.IllegalStateException ||
                failure.InnerException.Message != "The smoke provider's static initialization failed on purpose." ||
                ReferenceEquals(failure, previous) ||
                (previous is not null && !ReferenceEquals(failure.InnerException, previous.InnerException)))
                throw new InvalidOperationException($"The {attempt} lookup of a provider whose class failed to initialize did not report its cause.", failure);
            ExpectLog(log, "owned", $"after the {attempt} lookup of a provider whose class failed to initialize");
            previous = failure;
        }
    }

    // A provider that throws reaches the caller as a managed exception. It left its stream open, so only the host's
    // disposal of the exporter ends it, before owned is disposed; and the port's peer is released.
    private static void VerifyThrowingProvider(Context context)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var owned = new Owned(log);
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeThrowing>(context, new Counter(log), owned));
        var port = KotlinProbes.Screens.Port();
        try
        {
            if (failure is not Java.Lang.IllegalStateException || failure.Message != "The smoke provider failed on purpose.")
                throw new InvalidOperationException("The provider's exception did not reach the caller.", failure);
            ExpectLog(log, "subscribe|unsubscribe|owned", "after a provider threw");
            if (!port.IsValid || JniEnvironment.Runtime.ValueManager.PeekPeer(port) is not null)
                throw new InvalidOperationException("The port's managed peer outlived a provider that threw.");
        }
        finally
        {
            JniObjectReference.Dispose(ref port);
            KotlinProbes.Screens.Reset();
        }
    }

    // What owned throws as the host disposes it after a failure goes to OnFailure; the caller gets the creation's
    // exception.
    private static void VerifyThrowingOwnedIsReported(Context context, int failuresBefore)
    {
        var thrown = new InvalidOperationException("owned threw");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeMissing>(context, new Counter(log), new Owned(log, thrown)));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing owned replaced the creation's exception.", failure);
        var failures = HostLoopChecks.Failures;
        if (failures.Count != failuresBefore + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What owned threw did not reach OnFailure once.");
        // The exporter was created, and the lookup after it failed: the failure names the contract that was asked for.
        if (failures[^1].Contract != "SmokeMissing")
            throw new InvalidOperationException($"What owned threw was reported for the contract {failures[^1].Contract ?? "null"}, not SmokeMissing.");
        ExpectLog(log, "owned", "after owned threw");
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

    internal sealed class Counter(List<string> log) : ISmokeMismatch, ISmokeThrowing, ISmokeMissing, ISmokeUnconstructed,
        ISmokeConstructorThrows, ISmokeStaticInitFails, ISmokeUnmountable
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
}
