using AdamE.Oahu.Hosting;
using Android.App;
using static AdamE.Oahu.Android.Smoke.ContainerChecks;

namespace AdamE.Oahu.Android.Smoke;

/// <summary>Checks of <see cref="OahuScreens.Mount{TContract}(TContract, IDisposable)"/>.</summary>
/// <remarks>
/// They run after <see cref="ContainerChecks"/>, on the process's loop. A mount is drawn by a placement the smoke
/// screens' module composes, <c>OahuMount(id)</c> in a view added to the activity, whose greeting screen reports what
/// it composed.
/// </remarks>
internal static class MountChecks
{
    // The reason Mount has overloads rather than an optional parameter: a view model that composes children takes this
    // delegate and stays free of Android types. This must compile.
    private static readonly Func<ISmokeGreeting, OahuMount> s_mountChild = OahuScreens.Mount<ISmokeGreeting>;

    internal static async Task VerifyAsync(Activity activity)
    {
        var failures = HostLoopChecks.Failures.Count;
        await VerifyArgumentsLeaveOwnedAsync();
        await VerifyFactoryArgumentsRunNothingAsync();
        await VerifyMountAsync(activity);
        VerifyScopeClosesLast();
        VerifyDisposableParentClosesFirst();
        VerifyParentInItsScopeClosesOnce();
        var lastId = await VerifyDistinctMountsAsync(activity);
        VerifyFailuresLeaveNothingRegistered(lastId);
        VerifyFailingFactoryClosesScope();
        VerifyNestedScopesClose();
        VerifyFailedMountClosesScope();
        VerifyThrowingOwnedIsReported(failures);
        VerifyThrowingScopeResourceIsReported();
        VerifyViewFailureClosesAtOnce(activity);
        await VerifyFailuresInsideNativeCallDeferOwnedAsync(activity);
        await VerifyChildDisposedInsideNativeCallAsync();
        await VerifyFailingFactoryInsideNativeCallAsync();
    }

    // A null argument or the wrong thread throws before anything is taken: owned stays the caller's, and no exporter
    // subscribed to the view model.
    private static async Task VerifyArgumentsLeaveOwnedAsync()
    {
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        Expect<ArgumentNullException>(() => OahuScreens.Mount<ISmokeGreeting>(null!, owned), "a null view model");
        Expect<ArgumentNullException>(() => OahuScreens.Mount<ISmokeGreeting>(viewModel, null!), "a null owned");
        Expect<ArgumentNullException>(() => OahuScreens.Mount<ISmokeGreeting>((ISmokeGreeting)null!), "a null view model without owned");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.Mount<ISmokeGreeting>(viewModel, owned)));
        if (offThread is not InvalidOperationException || !offThread.Message.Contains("OahuScreens.Mount", StringComparison.Ordinal))
            throw new InvalidOperationException("A mount from a worker did not throw InvalidOperationException.", offThread);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused mount took something: " + string.Join('|', log));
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
        Expect<ArgumentNullException>(() => OahuScreens.Mount<ISmokeGreeting>((Func<OahuScope, ISmokeGreeting>)null!), "a null factory");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.Mount<ISmokeGreeting>(factory)));
        if (offThread is not InvalidOperationException || !offThread.Message.Contains("OahuScreens.Mount", StringComparison.Ordinal))
            throw new InvalidOperationException("A mount with a factory from a worker did not throw InvalidOperationException.", offThread);
        if (ran)
            throw new InvalidOperationException("A refused mount ran its factory.");
    }

    // A mount is registered under a positive ID that OahuMount(id) draws, with the model connected; a later value and a
    // member call arrive; disposing removes the ID, closes the native screen, disposes the exporter, then owned, once.
    private static async Task VerifyMountAsync(Activity activity)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        var mount = OahuScreens.Mount<ISmokeGreeting>(viewModel, owned);
        try
        {
            if (mount.Id <= 0 || mount.State != OahuMountState.Open)
                throw new InvalidOperationException($"The mount is not open under a positive ID: {mount.Id}, {mount.State}.");

            KotlinProbes.Screens.Place(activity, mount.Id);
            await WaitForAsync(() => KotlinProbes.Screens.Shown() == "Hello", "the placed mount to show the seeded greeting");

            viewModel.Source.Set("Changed");
            await WaitForAsync(() => KotlinProbes.Screens.Shown() == "Changed", "the placed mount to show a later greeting");

            KotlinProbes.Screens.Hold();
            ExpectLog(log, "subscribe|hold", "before the mount closed");

            KotlinProbes.Screens.Unplace();
            mount.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after the mount closed");
            if (KotlinProbes.Screens.Closes() != 1 || mount.State != OahuMountState.Closed)
                throw new InvalidOperationException($"The mount did not close its screen once: {KotlinProbes.Screens.Closes()}, {mount.State}.");

            // The ID no longer resolves: a new placement composes, and draws no screen.
            KotlinProbes.Screens.Place(activity, mount.Id);
            await WaitForAsync(() => KotlinProbes.Screens.PlacementsComposed() > 0, "a placement of a removed ID to compose");
            if (KotlinProbes.Screens.Shown() is { } shown)
                throw new InvalidOperationException("A removed mount ID still drew its screen: " + shown);

            mount.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after a second dispose");
            if (KotlinProbes.Screens.Closes() != 1)
                throw new InvalidOperationException("A second dispose closed the native screen again.");
        }
        finally
        {
            KotlinProbes.Screens.Unplace();
            mount.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A parent that a factory builds with a scope, and that is not IDisposable, adds two child mounts and a plain
    // resource. Disposing the parent's mount closes its own screen first, then the scope, newest first.
    private static void VerifyScopeClosesLast()
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        OahuMount? first = null;
        OahuMount? second = null;
        var parent = OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            first = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "First"), new Owned(log, name: "first")));
            second = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Second"), new Owned(log, name: "second")));
            scope.Add(new Owned(log, name: "plain"));
            return new GreetingModel(log, "Parent");
        });
        try
        {
            if (first?.State != OahuMountState.Open || second?.State != OahuMountState.Open)
                throw new InvalidOperationException("The children are not open while their parent is.");
            ExpectLog(log, "subscribe", "while the parent is open");
            parent.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|plain|second|first", "after the parent closed");
            if (first.State != OahuMountState.Closed || second.State != OahuMountState.Closed || KotlinProbes.Screens.Closes() != 3)
                throw new InvalidOperationException($"The parent's close did not close its children: {first.State}, {second.State}, {KotlinProbes.Screens.Closes()}.");
        }
        finally
        {
            parent.Dispose();
            first?.Dispose();
            second?.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A disposable parent that a factory builds keeps its scope and adds a resource after Mount has returned. Disposing
    // its mount closes its own screen, then disposes the view model once, then the later resource, then the plain
    // resource and the child mount it added while it was built, newest first.
    private static void VerifyDisposableParentClosesFirst()
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        DisposableModel? model = null;
        var parent = OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Child"), new Owned(log, name: "child")));
            scope.Add(new Owned(log, name: "plain"));
            return model = new DisposableModel(log, "Parent", scope);
        });
        try
        {
            model!.Scope!.Add(new Owned(log, name: "later"));
            ExpectLog(log, "subscribe", "while the disposable parent is open");
            parent.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|later|plain|child", "after the disposable parent closed");
            parent.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|later|plain|child", "after a second dispose of the disposable parent");
            if (child?.State != OahuMountState.Closed)
                throw new InvalidOperationException($"The disposable parent's close did not close its child: {child?.State}.");
        }
        finally
        {
            parent.Dispose();
            child?.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A disposable parent that is in its scope already, because its factory added it or it added itself, is disposed
    // once, and first: before a resource added after it, while it was built or after Mount returned.
    private static void VerifyParentInItsScopeClosesOnce()
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        DisposableModel? model = null;
        var parent = OahuScreens.Mount<ISmokeGreeting>(scope => model = scope.Add(new DisposableModel(log, "Parent", scope)));
        try
        {
            model!.Scope!.Add(new Owned(log, name: "later"));
            parent.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|later", "after a parent its factory added closed");
        }
        finally
        {
            parent.Dispose();
            KotlinProbes.Screens.Reset();
        }

        log.Clear();
        parent = OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            model = new DisposableModel(log, "Parent", scope, addSelf: true);
            scope.Add(new Owned(log, name: "plain"));
            return model;
        });
        try
        {
            model!.Scope!.Add(new Owned(log, name: "later"));
            parent.Dispose();
            ExpectLog(log, "subscribe|unsubscribe|view model|later|plain", "after a parent that added itself closed");
        }
        finally
        {
            parent.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // Two mounts of one contract, one of them made through the delegate a parent view model would hold, get distinct
    // positive IDs, and each ID draws its own screen. Returns the later ID.
    private static async Task<long> VerifyDistinctMountsAsync(Activity activity)
    {
        KotlinProbes.Screens.Reset();
        var firstLog = new List<string>();
        var secondLog = new List<string>();
        var first = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(firstLog, "First"));
        var second = s_mountChild(new GreetingModel(secondLog, "Second"));
        try
        {
            if (first.Id <= 0 || second.Id <= 0 || first.Id == second.Id)
                throw new InvalidOperationException($"Two mounts did not get distinct positive IDs: {first.Id}, {second.Id}.");

            KotlinProbes.Screens.Place(activity, first.Id);
            await WaitForAsync(() => KotlinProbes.Screens.Shown() == "First", "the first ID to draw the first screen");
            KotlinProbes.Screens.Place(activity, second.Id);
            await WaitForAsync(() => KotlinProbes.Screens.Shown() == "Second", "the second ID to draw the second screen");
            KotlinProbes.Screens.Unplace();

            first.Dispose();
            ExpectLog(firstLog, "subscribe|unsubscribe", "after the first mount closed");
            ExpectLog(secondLog, "subscribe", "while the second mount is open");
            second.Dispose();
            ExpectLog(secondLog, "subscribe|unsubscribe", "after the second mount closed");
            if (KotlinProbes.Screens.Closes() != 2)
                throw new InvalidOperationException("Two mounts did not close two screens: " + KotlinProbes.Screens.Closes());
            return second.Id;
        }
        finally
        {
            KotlinProbes.Screens.Unplace();
            first.Dispose();
            second.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A missing provider, a hash mismatch, a provider that throws and a screen the registry refuses each throw to the
    // caller and dispose owned once. The registry issues IDs in sequence, so the next mount's ID shows that none of
    // them was registered.
    private static void VerifyFailuresLeaveNothingRegistered(long lastId)
    {
        KotlinProbes.Screens.Reset();
        var missing = Fail<ISmokeMissing>();
        if (missing.Failure is not InvalidOperationException ||
            !missing.Failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal) ||
            missing.Failure.InnerException is not Java.Lang.ClassNotFoundException)
            throw new InvalidOperationException("A missing provider did not throw the lookup's exception.", missing.Failure);
        ExpectLog(missing.Log, "owned", "after a mount with a missing provider");

        var mismatch = Fail<ISmokeMismatch>();
        if (mismatch.Failure is not InvalidOperationException ||
            mismatch.Failure.Message != "Contract SmokeMismatch has exporter hash 0f1133c39567b073 and screen provider hash 0123456789abcdef. " +
            "The native code was generated from another version of the contract: rebuild the app so that the native code " +
            "is generated and built again.")
            throw new InvalidOperationException("A mount with a hash mismatch did not throw the core's exception.", mismatch.Failure);
        if (KotlinProbes.Screens.MismatchCreates() != 0)
            throw new InvalidOperationException("A provider whose hash differs was asked for a screen to mount.");
        ExpectLog(mismatch.Log, "owned", "after a mount with a hash mismatch");

        var throwing = Fail<ISmokeThrowing>();
        if (throwing.Failure is not Java.Lang.IllegalStateException || throwing.Failure.Message != "The smoke provider failed on purpose.")
            throw new InvalidOperationException("The provider's exception did not reach the mount's caller.", throwing.Failure);
        ExpectLog(throwing.Log, "subscribe|unsubscribe|owned", "after a provider threw for a mount");
        KotlinProbes.Screens.Reset();

        // The registry refuses a handle with no Compose content: the core closes the screen it created, then owned.
        var unmountable = Fail<ISmokeUnmountable>();
        if (unmountable.Failure is not Java.Lang.IllegalArgumentException ||
            unmountable.Failure.Message != "The screen has no Compose content to mount.")
            throw new InvalidOperationException("The registry's refusal did not reach the mount's caller.", unmountable.Failure);
        if (KotlinProbes.Screens.Closes() != 1)
            throw new InvalidOperationException("A screen the registry refused did not close once: " + KotlinProbes.Screens.Closes());
        ExpectLog(unmountable.Log, "owned", "after the registry refused a screen");

        var next = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Next"));
        try
        {
            if (next.Id != lastId + 1)
                throw new InvalidOperationException($"A failed mount took an ID: the next is {next.Id} after {lastId}.");
        }
        finally
        {
            next.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A factory that throws after adding a child mount and a plain resource, or that returns null, closes its scope
    // before the exception leaves: the child is closed and each resource disposed once.
    private static void VerifyFailingFactoryClosesScope()
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var thrown = new InvalidOperationException("The factory failed on purpose.");
        OahuMount? child = null;
        var failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Child"), new Owned(log, name: "child")));
            scope.Add(new Owned(log, name: "plain"));
            throw thrown;
        }));
        if (!ReferenceEquals(failure, thrown))
            throw new InvalidOperationException("The factory's exception did not leave the mount.", failure);
        if (child?.State != OahuMountState.Closed || KotlinProbes.Screens.Closes() != 1)
            throw new InvalidOperationException($"The child of a factory that threw did not close: {child?.State}, {KotlinProbes.Screens.Closes()}.");
        ExpectLog(log, "plain|child", "after the factory threw");

        var nullLog = new List<string>();
        var none = Catch(() => OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            scope.Add(new Owned(nullLog, name: "plain"));
            return null!;
        }));
        if (none is not InvalidOperationException || none.Message != "The factory returned no view model.")
            throw new InvalidOperationException("A factory that returned null did not throw the host's exception.", none);
        ExpectLog(nullLog, "plain", "after the factory returned null");
        KotlinProbes.Screens.Reset();
    }

    // A parent built by a factory mounts a child that a factory of its own builds, with a grandchild and a plain resource
    // in the child's scope. Closing the parent closes its own screen and resource, then the child's screen, then the
    // child's scope. A parent whose factory throws after mounting the child closes the child the same way before its
    // exception leaves, and nothing reaches OnFailure.
    private static void VerifyNestedScopesClose()
    {
        var failures = HostLoopChecks.Failures;
        var failuresBefore = failures.Count;
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        OahuMount? child = null;
        OahuMount? grandchild = null;
        void MountChild(OahuScope scope) => child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(inner =>
        {
            grandchild = inner.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Grandchild"), new Owned(log, name: "grandchild")));
            inner.Add(new Owned(log, name: "child plain"));
            return new GreetingModel(log, "Child");
        }));

        var parent = OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            MountChild(scope);
            scope.Add(new Owned(log, name: "parent plain"));
            return new GreetingModel(log, "Parent");
        });
        try
        {
            if (child?.State != OahuMountState.Open || grandchild?.State != OahuMountState.Open)
                throw new InvalidOperationException("The child and the grandchild are not open while the parent is.");
            ExpectLog(log, "subscribe|subscribe", "while the parent is open");
            parent.Dispose();
            ExpectLog(log, "subscribe|subscribe|unsubscribe|parent plain|unsubscribe|child plain|grandchild", "after the parent closed");
            if (child.State != OahuMountState.Closed || grandchild.State != OahuMountState.Closed || KotlinProbes.Screens.Closes() != 3)
                throw new InvalidOperationException($"The parent's close did not close its descendants: {child.State}, {grandchild.State}, {KotlinProbes.Screens.Closes()}.");
        }
        finally
        {
            parent.Dispose();
            child?.Dispose();
            grandchild?.Dispose();
            KotlinProbes.Screens.Reset();
        }

        log.Clear();
        child = null;
        grandchild = null;
        var thrown = new InvalidOperationException("The parent's factory failed on purpose.");
        var failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            MountChild(scope);
            throw thrown;
        }));
        if (!ReferenceEquals(failure, thrown))
            throw new InvalidOperationException("The parent's factory's exception did not leave the mount.", failure);
        ExpectLog(log, "subscribe|unsubscribe|child plain|grandchild", "after the parent's factory threw");
        if (child?.State != OahuMountState.Closed || grandchild?.State != OahuMountState.Closed || KotlinProbes.Screens.Closes() != 2)
            throw new InvalidOperationException($"A failed parent did not close its descendants: {child?.State}, {grandchild?.State}, {KotlinProbes.Screens.Closes()}.");
        if (failures.Count != failuresBefore)
            throw new InvalidOperationException("Closing nested scopes reached OnFailure: " + failures[^1].Failure);
        KotlinProbes.Screens.Reset();
    }

    // A contract that cannot be shown, after its factory ran: the lookup's exception leaves, and the scope is closed,
    // with the disposable view model the factory returned first.
    private static void VerifyFailedMountClosesScope()
    {
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.Mount<ISmokeMissing>(scope =>
        {
            scope.Add(new Owned(log, name: "plain"));
            return new DisposableModel(log, "Missing");
        }));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A mount with a factory and a missing provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "view model|plain", "after a mount with a factory and a missing provider");
    }

    // What owned throws as the host disposes it after a failure goes to OnFailure; the caller gets the creation's
    // exception.
    private static void VerifyThrowingOwnedIsReported(int failuresBefore)
    {
        var thrown = new InvalidOperationException("owned threw");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.Mount<ISmokeMissing>(new Counter(log), new Owned(log, thrown)));
        if (failure is not InvalidOperationException || !failure.Message.Contains("Contract SmokeMissing", StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing owned replaced the mount's exception.", failure);
        var failures = HostLoopChecks.Failures;
        if (failures.Count != failuresBefore + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What owned threw after a failed mount did not reach OnFailure once.");
        // The exporter was created, and the lookup after it failed: the failure names the contract that was asked for.
        if (failures[^1].Contract != "SmokeMissing")
            throw new InvalidOperationException($"What owned threw after a failed mount was reported for the contract {failures[^1].Contract ?? "null"}, not SmokeMissing.");
        ExpectLog(log, "owned", "after owned threw for a mount");
    }

    // What a scope resource throws as the scope closes after its factory failed goes to OnFailure; the caller gets the
    // factory's exception.
    private static void VerifyThrowingScopeResourceIsReported()
    {
        var failures = HostLoopChecks.Failures;
        var failuresBefore = failures.Count;
        var thrown = new InvalidOperationException("The scope resource threw.");
        var factoryFailure = new InvalidOperationException("The factory failed on purpose.");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(scope =>
        {
            scope.Add(new Owned(log, thrown, "plain"));
            throw factoryFailure;
        }));
        if (!ReferenceEquals(failure, factoryFailure))
            throw new InvalidOperationException("A throwing scope resource replaced the factory's exception.", failure);
        if (failures.Count != failuresBefore + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What a scope resource threw after a failed factory did not reach OnFailure once.");
        // No exporter was created: the failure names the contract that was asked for.
        if (failures[^1].Contract != "SmokeGreeting")
            throw new InvalidOperationException($"What a scope resource threw was reported for the contract {failures[^1].Contract ?? "null"}, not SmokeGreeting.");
        ExpectLog(log, "plain", "after a scope resource threw");
    }

    // A failure after the screen exists is the core's to clean up: reading a container's view that throws closes the
    // screen, and owned last, before the exception leaves when no native call is in progress.
    private static void VerifyViewFailureClosesAtOnce(Activity activity)
    {
        KotlinProbes.Screens.Reset();
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.CreateContainer<ISmokeUnmountable>(activity, new Counter(log), new Owned(log)));
        if (failure is not Java.Lang.IllegalStateException || failure.Message != "This smoke screen has no view.")
            throw new InvalidOperationException("A view that failed did not reach the container's caller.", failure);
        ExpectLog(log, "owned", "when the exception left a container whose view failed");
        if (KotlinProbes.Screens.Closes() != 1)
            throw new InvalidOperationException("A screen whose view failed did not close once: " + KotlinProbes.Screens.Closes());
        KotlinProbes.Screens.Reset();
    }

    // Inside a call from the native side, here a parent screen's member call, the same failures, a mount the registry
    // refuses and a container whose view fails, leave with owned still live and the screen open: the core defers the
    // close to a later pass, after the outermost native call. Then the screen closes once and owned is disposed.
    private static async Task VerifyFailuresInsideNativeCallDeferOwnedAsync(Activity activity)
    {
        KotlinProbes.Screens.Reset();
        var parentModel = new GreetingModel([], "Parent");
        var parent = OahuScreens.Mount<ISmokeGreeting>(parentModel);
        try
        {
            (string What, Func<List<string>, object> Create, Type Expected)[] cases =
            [
                ("a mount the registry refuses",
                    log => OahuScreens.Mount<ISmokeUnmountable>(new Counter(log), new Owned(log)),
                    typeof(Java.Lang.IllegalArgumentException)),
                ("a container whose view fails",
                    log => OahuScreens.CreateContainer<ISmokeUnmountable>(activity, new Counter(log), new Owned(log)),
                    typeof(Java.Lang.IllegalStateException)),
            ];
            foreach (var (what, create, expected) in cases)
            {
                var log = new List<string>();
                var closes = KotlinProbes.Screens.Closes();
                Exception? failure = null;
                string? during = null;
                // The parent's model is the last greeting model created, so Hold reaches the parent's view model.
                parentModel.OnHold = () =>
                {
                    failure = Catch(() => create(log));
                    during = $"{string.Join('|', log)};{KotlinProbes.Screens.Closes() - closes}";
                };
                KotlinProbes.Screens.Hold();
                parentModel.OnHold = null;
                if (failure?.GetType() != expected)
                    throw new InvalidOperationException($"Inside a native call, {what} did not throw {expected.Name}.", failure);
                if (during != ";0" || log.Count != 0)
                    throw new InvalidOperationException($"Inside a native call, {what} closed before a later pass: {during}, {string.Join('|', log)}.");

                await WaitForAsync(() => log.Count != 0, $"the deferred close after {what}");
                ExpectLog(log, "owned", $"after the deferred close of {what}");
                if (KotlinProbes.Screens.Closes() != closes + 1)
                    throw new InvalidOperationException($"The deferred close after {what} did not close the screen once.");
            }
        }
        finally
        {
            parent.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // A child mount disposed inside a native call, here its parent's member call, is removed from the registry at once,
    // by the host's unregister, while the rest of its close waits: the mount reads Closing, its ID no longer resolves,
    // and its native screen has not closed. The close then runs on a later pass, once, and disposes owned last.
    private static async Task VerifyChildDisposedInsideNativeCallAsync()
    {
        KotlinProbes.Screens.Reset();
        var childLog = new List<string>();
        var child = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(childLog, "Child"), new Owned(childLog));
        var parentModel = new GreetingModel([], "Parent");
        var parent = OahuScreens.Mount<ISmokeGreeting>(parentModel);
        try
        {
            if (!KotlinProbes.Screens.Resolves(child.Id))
                throw new InvalidOperationException("The registry does not resolve an open child mount.");
            string? during = null;
            parentModel.OnHold = () =>
            {
                child.Dispose();
                during = $"{child.State};{KotlinProbes.Screens.Resolves(child.Id)};{KotlinProbes.Screens.Closes()};{string.Join('|', childLog)}";
            };
            KotlinProbes.Screens.Hold();
            parentModel.OnHold = null;
            if (during != "Closing;False;0;subscribe")
                throw new InvalidOperationException("A child disposed inside a native call was not unregistered alone: " + during);

            await WaitForAsync(() => child.State == OahuMountState.Closed, "the child's deferred close");
            ExpectLog(childLog, "subscribe|unsubscribe|owned", "after the child's deferred close");
            if (KotlinProbes.Screens.Closes() != 1)
                throw new InvalidOperationException("The child's deferred close did not close its screen once.");
        }
        finally
        {
            parent.Dispose();
            child.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    // Inside a native call, here a parent screen's member call, a factory that throws after adding a child mount leaves
    // the child Closing, as a child disposed there is. The child's close runs on a later pass, once.
    private static async Task VerifyFailingFactoryInsideNativeCallAsync()
    {
        KotlinProbes.Screens.Reset();
        var parentModel = new GreetingModel([], "Parent");
        // The parent's model is the last greeting model created, so Hold reaches the parent's view model.
        var parent = OahuScreens.Mount<ISmokeGreeting>(parentModel);
        var childLog = new List<string>();
        OahuMount? child = null;
        try
        {
            var thrown = new InvalidOperationException("The factory failed on purpose.");
            Exception? failure = null;
            string? during = null;
            parentModel.OnHold = () =>
            {
                failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(scope =>
                {
                    child = scope.Add(OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(childLog, "Child"), new Owned(childLog)));
                    throw thrown;
                }));
                during = $"{child?.State};{string.Join('|', childLog)}";
            };
            KotlinProbes.Screens.Hold();
            parentModel.OnHold = null;
            if (!ReferenceEquals(failure, thrown))
                throw new InvalidOperationException("Inside a native call, the factory's exception did not leave the mount.", failure);
            if (during != "Closing;subscribe")
                throw new InvalidOperationException("Inside a native call, a failed factory's child was not left closing: " + during);

            await WaitForAsync(() => child?.State == OahuMountState.Closed, "the failed factory's child to close");
            ExpectLog(childLog, "subscribe|unsubscribe|owned", "after the failed factory's child closed");
        }
        finally
        {
            parent.Dispose();
            child?.Dispose();
            KotlinProbes.Screens.Reset();
        }
    }

    private static (Exception? Failure, List<string> Log) Fail<[OahuContractLookup] TContract>() where TContract : class
    {
        var log = new List<string>();
        var viewModel = (TContract)(object)new Counter(log);
        return (Catch(() => OahuScreens.Mount<TContract>(viewModel, new Owned(log))), log);
    }

    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new InvalidOperationException("Timed out waiting for " + what + ".");
            await Task.Delay(20);
        }
    }
}
