using AdamE.Oahu.Apple;
using AdamE.Oahu.Hosting;
using Foundation;
using static AdamE.Oahu.iOS.Smoke.ContainerChecks;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>Checks of <see cref="OahuScreens.Mount{TContract}(TContract, IDisposable)"/>.</summary>
/// <remarks>
/// They run after <see cref="ContainerChecks"/>, on the process's loop. A mount is drawn by a placement the fixture
/// builds, <c>OahuMountView(id:)</c> in a window of its own on the app's scene, whose greeting screen reports what it
/// drew. The registry's broken rules end the process, so no check here breaks one; <see cref="RegisterForeignHandle"/>,
/// a launch of its own, does.
/// </remarks>
internal static class MountChecks
{
    // The reason Mount has overloads rather than an optional parameter: a view model that composes children takes this
    // delegate and stays free of iOS types. This must compile.
    private static readonly Func<ISmokeGreeting, OahuMount> s_mountChild = OahuScreens.Mount<ISmokeGreeting>;

    internal static async Task<bool> RunAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var passed = await HostLoopChecks.Check("Mount refuses a null argument or a worker and leaves owned", VerifyArgumentsLeaveOwnedAsync);
        passed &= await HostLoopChecks.Check("Mount with a factory refuses a null factory or a worker and runs nothing", VerifyFactoryArgumentsRunNothingAsync);
        passed &= await HostLoopChecks.Check("a mount's ID draws its screen in the window, and disposing unregisters it and closes in order", VerifyMountAsync);
        passed &= await HostLoopChecks.Check("a parent built with a scope closes its children and resources last, newest first", VerifyScopeClosesLast);
        passed &= await HostLoopChecks.Check("a disposable parent built with a scope is disposed first in its scope, once, before a resource added later", VerifyDisposableParentClosesFirst);
        passed &= await HostLoopChecks.Check("a parent that its factory or it added to its scope is disposed once, first", VerifyParentInItsScopeClosesOnce);
        long lastId = 0;
        passed &= await HostLoopChecks.Check("two mounts get distinct IDs that draw their own screens", async () => lastId = await VerifyDistinctMountsAsync());
        passed &= await HostLoopChecks.Check("a mount that fails registers nothing and disposes owned", () => VerifyFailuresLeaveNothingRegistered(lastId));
        passed &= await HostLoopChecks.Check("a factory that throws or returns null closes its scope before the exception leaves", VerifyFailingFactoryClosesScope);
        passed &= await HostLoopChecks.Check("nested scopes close parent first, also when the parent's factory throws, and report nothing", () => VerifyNestedScopesClose(failures));
        passed &= await HostLoopChecks.Check("a mount that fails after its factory ran closes the scope with its disposable view model", VerifyFailedMountClosesScope);
        passed &= await HostLoopChecks.Check("what owned throws after a failed mount reaches OnFailure", () => VerifyThrowingOwnedIsReported(failures));
        passed &= await HostLoopChecks.Check("what a scope resource throws after a factory failed reaches OnFailure", () => VerifyThrowingScopeResourceIsReported(failures));
        passed &= await HostLoopChecks.Check("an app without the registry gets an exception, and the created screen closes", () => VerifyMissingRegistryClosesScreenAsync(failures));
        passed &= await HostLoopChecks.Check("a child mount disposed inside a native call is unregistered at once and closes later", VerifyChildDisposedInsideNativeCallAsync);
        passed &= await HostLoopChecks.Check("a factory that fails inside a native call leaves its child closing until a later pass", VerifyFailingFactoryInsideNativeCallAsync);
        return passed;
    }

    /// <summary>
    /// A separate launch: the mount registry is given an object that is not a screen, a rule that only Swift checks and
    /// that no host handler hears of, so Swift's own stop must end the process with its message. The runner requires
    /// that message, not a PASS.
    /// </summary>
    internal static void RegisterForeignHandle()
    {
        using var plain = new NSObject();
        Console.WriteLine("Registering an object that is not a screen.");
        ObjectiveC.SendPointerReturnInt64(
            ObjectiveC.Class(AppleScreen.MountsClassName), ObjectiveC.Selector("registerScreen:"), plain.Handle);
        Console.WriteLine("FAIL the registry took an object that is not a screen");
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
        if (offThread is not InvalidOperationException || offThread.Message != $"OahuScreens.Mount must be called on the {ApplePlatform.Name} main thread.")
            throw new InvalidOperationException("A mount from a worker did not throw the main-thread exception.", offThread);
        var offThreadWithout = await Task.Run(() => Catch(() => OahuScreens.Mount<ISmokeGreeting>(viewModel)));
        if (offThreadWithout is not InvalidOperationException)
            throw new InvalidOperationException("A mount from a worker without owned did not throw.", offThreadWithout);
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
        if (offThread is not InvalidOperationException || offThread.Message != $"OahuScreens.Mount must be called on the {ApplePlatform.Name} main thread.")
            throw new InvalidOperationException("A mount with a factory from a worker did not throw the main-thread exception.", offThread);
        if (ran)
            throw new InvalidOperationException("A refused mount ran its factory.");
    }

    // A mount is registered under a positive ID that OahuMountView(id:) draws, with the model connected; a later value
    // and a member call arrive; disposing removes the ID, closes the native screen, releases the port and the handle,
    // disposes the exporter, then owned, once each. The host lets go of the provider once the screen is created.
    private static async Task VerifyMountAsync()
    {
        Screens.Reset();
        var log = new List<string>();
        var viewModel = new GreetingModel(log, "Hello");
        var owned = new Owned(log);
        OahuMount mount;
        // The pool takes back what the Swift calls returned autoreleased, so only the host's references are left.
        using (new NSAutoreleasePool())
            mount = OahuScreens.Mount<ISmokeGreeting>(viewModel, owned);
        try
        {
            if (mount.Id <= 0 || mount.State != OahuMountState.Open)
                throw new InvalidOperationException($"The mount is not open under a positive ID: {mount.Id}, {mount.State}.");
            if (!Screens.Resolves(mount.Id))
                throw new InvalidOperationException("The registry does not resolve an open mount's ID.");
            if (Screens.LastPort() is not AppleExporterPort)
                throw new InvalidOperationException("The provider was not given the exporter's port.");
            ExpectNoLiveProvider("once the mounted screen was created");

            await PlaceAsync(mount.Id);
            await WaitForAsync(() => Screens.Shown() == "Hello", "the placed mount to draw the seeded greeting");

            viewModel.Source.Set("Changed");
            await WaitForAsync(() => Screens.Shown() == "Changed", "the placed mount to draw a later greeting");

            Screens.Hold();
            ExpectLog(log, "subscribe|hold", "before the mount closed");

            using (new NSAutoreleasePool())
            {
                Screens.Unplace();
                mount.Dispose();
            }

            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after the mount closed");
            if (Screens.CloseCount() != 1 || mount.State != OahuMountState.Closed)
                throw new InvalidOperationException($"The mount did not close its screen once: {Screens.CloseCount()}, {mount.State}.");
            if (Screens.Resolves(mount.Id))
                throw new InvalidOperationException("The registry still resolves a disposed mount's ID.");
            if (Screens.LastPort() is not null)
                throw new InvalidOperationException("The port outlived the mounted screen.");
            // The placement's window lets go of the handle once its hierarchy is torn down, on a later pass.
            await WaitForAsync(() => !Screens.HasHandle(), "the mounted screen's handle to be released");

            // The ID no longer resolves: a new placement appears, and draws no screen.
            await PlaceAsync(mount.Id);
            await WaitForAsync(() => Screens.PlacementCount() > 0, "a placement of a removed ID to appear");
            await Task.Delay(100);
            if (Screens.Shown() is { } shown)
                throw new InvalidOperationException("A removed mount ID still drew its screen: " + shown);

            mount.Dispose();
            ExpectLog(log, "subscribe|hold|unsubscribe|cancelled|owned", "after a second dispose");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("A second dispose closed the native screen again.");
        }
        finally
        {
            Screens.Unplace();
            mount.Dispose();
            Screens.Reset();
        }
    }

    // A parent that a factory builds with a scope, and that is not IDisposable, adds two child mounts and a plain
    // resource. Disposing the parent's mount closes its own screen first, then the scope, newest first.
    private static void VerifyScopeClosesLast()
    {
        Screens.Reset();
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
            if (first.State != OahuMountState.Closed || second.State != OahuMountState.Closed || Screens.CloseCount() != 3)
                throw new InvalidOperationException($"The parent's close did not close its children: {first.State}, {second.State}, {Screens.CloseCount()}.");
        }
        finally
        {
            parent.Dispose();
            first?.Dispose();
            second?.Dispose();
            Screens.Reset();
        }
    }

    // A disposable parent that a factory builds keeps its scope and adds a resource after Mount has returned. Disposing
    // its mount closes its own screen, then disposes the view model once, then the later resource, then the plain
    // resource and the child mount it added while it was built, newest first.
    private static void VerifyDisposableParentClosesFirst()
    {
        Screens.Reset();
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
            Screens.Reset();
        }
    }

    // A disposable parent that is in its scope already, because its factory added it or it added itself, is disposed
    // once, and first: before a resource added after it, while it was built or after Mount returned.
    private static void VerifyParentInItsScopeClosesOnce()
    {
        Screens.Reset();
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
            Screens.Reset();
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
            Screens.Reset();
        }
    }

    // Two mounts of one contract, one of them made through the delegate a parent view model would hold, get distinct
    // positive IDs, and each ID draws its own screen. Returns the later ID.
    private static async Task<long> VerifyDistinctMountsAsync()
    {
        Screens.Reset();
        var firstLog = new List<string>();
        var secondLog = new List<string>();
        var first = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(firstLog, "First"));
        var second = s_mountChild(new GreetingModel(secondLog, "Second"));
        try
        {
            if (first.Id <= 0 || second.Id <= 0 || first.Id == second.Id)
                throw new InvalidOperationException($"Two mounts did not get distinct positive IDs: {first.Id}, {second.Id}.");

            await PlaceAsync(first.Id);
            await WaitForAsync(() => Screens.Shown() == "First", "the first ID to draw the first screen");
            await PlaceAsync(second.Id);
            await WaitForAsync(() => Screens.Shown() == "Second", "the second ID to draw the second screen");
            Screens.Unplace();

            first.Dispose();
            ExpectLog(firstLog, "subscribe|unsubscribe", "after the first mount closed");
            ExpectLog(secondLog, "subscribe", "while the second mount is open");
            if (Screens.Resolves(first.Id) || !Screens.Resolves(second.Id))
                throw new InvalidOperationException("Disposing one mount did not unregister it alone.");
            second.Dispose();
            ExpectLog(secondLog, "subscribe|unsubscribe", "after the second mount closed");
            if (Screens.CloseCount() != 2)
                throw new InvalidOperationException("Two mounts did not close two screens: " + Screens.CloseCount());
            return second.Id;
        }
        finally
        {
            Screens.Unplace();
            first.Dispose();
            second.Dispose();
            Screens.Reset();
        }
    }

    // A missing provider, a class that is not a provider and a hash mismatch each throw to the caller and dispose owned
    // once, and the host lets go of the provider. The registry issues IDs in sequence, so the next mount's ID shows
    // that none of them was registered.
    private static void VerifyFailuresLeaveNothingRegistered(long lastId)
    {
        if (lastId <= 0)
            throw new InvalidOperationException("The distinct-mounts check gave no ID to count from.");
        Screens.Reset();
        var missing = Fail<ISmokeMissing>();
        if (missing.Failure is not InvalidOperationException ||
            !missing.Failure.Message.Contains("OAHUSmokeMissingScreenProvider", StringComparison.Ordinal))
            throw new InvalidOperationException("A missing provider did not throw the lookup's exception.", missing.Failure);
        ExpectLog(missing.Log, "owned", "after a mount with a missing provider");

        var notProvider = Fail<ISmokeNotProvider>();
        if (notProvider.Failure is not InvalidOperationException ||
            !notProvider.Failure.Message.Contains("OAHUSmokeNotProviderScreenProvider", StringComparison.Ordinal))
            throw new InvalidOperationException("A class that is not a provider was not refused.", notProvider.Failure);
        ExpectLog(notProvider.Log, "owned", "after a mount with a class that is not a provider");

        var mismatch = Fail<ISmokeMismatch>();
        if (mismatch.Failure is not InvalidOperationException ||
            !mismatch.Failure.Message.StartsWith(
                "Contract SmokeMismatch has exporter hash ba50b33fea9151de and screen provider hash 0123456789abcdef. ",
                StringComparison.Ordinal))
            throw new InvalidOperationException("A mount with a hash mismatch did not throw the core's exception.", mismatch.Failure);
        if (Screens.MismatchCreateCount() != 0)
            throw new InvalidOperationException("A provider whose hash differs was asked for a screen to mount.");
        ExpectLog(mismatch.Log, "owned", "after a mount with a hash mismatch");
        ExpectNoLiveProvider("after the failed mounts");

        var next = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Next"));
        try
        {
            if (next.Id != lastId + 1)
                throw new InvalidOperationException($"A failed mount took an ID: the next is {next.Id} after {lastId}.");
        }
        finally
        {
            next.Dispose();
            Screens.Reset();
        }
    }

    // What owned throws as the host disposes it after a failure goes to OnFailure; the caller gets the creation's
    // exception.
    private static void VerifyThrowingOwnedIsReported(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var failuresBefore = failures.Count;
        var thrown = new InvalidOperationException("owned threw");
        var log = new List<string>();
        var failure = Catch(() => OahuScreens.Mount<ISmokeMissing>(new Counter(log), new Owned(log, thrown)));
        if (failure is not InvalidOperationException || !failure.Message.Contains("OAHUSmokeMissingScreenProvider", StringComparison.Ordinal))
            throw new InvalidOperationException("A throwing owned replaced the mount's exception.", failure);
        if (failures.Count != failuresBefore + 1 || !ReferenceEquals(failures[^1].Failure, thrown) || !failures[^1].OnMain)
            throw new InvalidOperationException("What owned threw after a failed mount did not reach OnFailure once.");
        // The exporter was created, and the lookup after it failed: the failure names the contract that was asked for.
        if (failures[^1].Contract != "SmokeMissing")
            throw new InvalidOperationException($"What owned threw after a failed mount was reported for the contract {failures[^1].Contract ?? "null"}, not SmokeMissing.");
        ExpectLog(log, "owned", "after owned threw for a mount");
    }

    // A factory that throws after adding a child mount and a plain resource, or that returns null, closes its scope
    // before the exception leaves: the child is closed and each resource disposed once.
    private static void VerifyFailingFactoryClosesScope()
    {
        Screens.Reset();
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
        if (child?.State != OahuMountState.Closed || Screens.CloseCount() != 1)
            throw new InvalidOperationException($"The child of a factory that threw did not close: {child?.State}, {Screens.CloseCount()}.");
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
        Screens.Reset();
    }

    // A parent built by a factory mounts a child that a factory of its own builds, with a grandchild and a plain resource
    // in the child's scope. Closing the parent closes its own screen and resource, then the child's screen, then the
    // child's scope. A parent whose factory throws after mounting the child closes the child the same way before its
    // exception leaves, and nothing reaches OnFailure.
    private static void VerifyNestedScopesClose(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var failuresBefore = failures.Count;
        Screens.Reset();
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
            if (child.State != OahuMountState.Closed || grandchild.State != OahuMountState.Closed || Screens.CloseCount() != 3)
                throw new InvalidOperationException($"The parent's close did not close its descendants: {child.State}, {grandchild.State}, {Screens.CloseCount()}.");
        }
        finally
        {
            parent.Dispose();
            child?.Dispose();
            grandchild?.Dispose();
            Screens.Reset();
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
        if (child?.State != OahuMountState.Closed || grandchild?.State != OahuMountState.Closed || Screens.CloseCount() != 2)
            throw new InvalidOperationException($"A failed parent did not close its descendants: {child?.State}, {grandchild?.State}, {Screens.CloseCount()}.");
        if (failures.Count != failuresBefore)
            throw new InvalidOperationException("Closing nested scopes reached OnFailure: " + failures[^1].Failure);
        Screens.Reset();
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
        if (failure is not InvalidOperationException || !failure.Message.Contains("OAHUSmokeMissingScreenProvider", StringComparison.Ordinal))
            throw new InvalidOperationException("A mount with a factory and a missing provider did not throw the lookup's exception.", failure);
        ExpectLog(log, "view model|plain", "after a mount with a factory and a missing provider");
    }

    // What a scope resource throws as the scope closes after its factory failed goes to OnFailure; the caller gets the
    // factory's exception.
    private static void VerifyThrowingScopeResourceIsReported(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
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

    // In an app without OAHUMounts, the one failure after the screen exists, the core closes the created screen in
    // teardown order before the exception leaves: the screen closes once, the port and the handle are released, and
    // owned is disposed last. The host keeps no provider, and once the registry is back a mount works.
    private static async Task VerifyMissingRegistryClosesScreenAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        Screens.Reset();
        var failuresBefore = failures.Count;
        var log = new List<string>();
        Exception? failure;
        AppleScreen.MountsClassName = "OAHUSmokeNoMounts";
        try
        {
            using (new NSAutoreleasePool())
                failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(log, "Unmounted"), new Owned(log)));
        }
        finally
        {
            AppleScreen.MountsClassName = "OAHUMounts";
        }

        try
        {
            if (failure is not InvalidOperationException ||
                failure.Message != "The app has no OAHUMounts class, so it cannot mount a screen. Oahu's SwiftUI library " +
                "may not be built into the app.")
                throw new InvalidOperationException("A mount without the registry did not throw the host's exception.", failure);
            ExpectLog(log, "subscribe|unsubscribe|owned", "after a mount without the registry");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("The screen created for a mount without the registry did not close once: " + Screens.CloseCount());
            if (Screens.LastPort() is not null)
                throw new InvalidOperationException("The port outlived a mount without the registry.");
            await WaitForAsync(() => !Screens.HasHandle(), "the handle of a mount without the registry to be released");
            ExpectNoLiveProvider("after a mount without the registry");
            if (failures.Count != failuresBefore)
                throw new InvalidOperationException("The close after a mount without the registry reported a failure: " + failures[^1].Failure);

            var next = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel([], "Next"));
            try
            {
                if (next.Id <= 0 || !Screens.Resolves(next.Id))
                    throw new InvalidOperationException("A mount after the registry was restored is not registered: " + next.Id);
            }
            finally
            {
                next.Dispose();
            }
        }
        finally
        {
            Screens.Reset();
        }
    }

    // A child mount disposed inside a native call, here its parent's member call, is removed from the registry at once,
    // by the host's unregister, while the rest of its close waits: the mount reads Closing, its ID no longer resolves,
    // and its native screen has not closed. The close then runs on a later pass, once, and disposes owned last.
    private static async Task VerifyChildDisposedInsideNativeCallAsync()
    {
        Screens.Reset();
        var childLog = new List<string>();
        var child = OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(childLog, "Child"), new Owned(childLog));
        var parentModel = new GreetingModel([], "Parent");
        // The parent's model is the last greeting model created, so Hold reaches the parent's view model.
        var parent = OahuScreens.Mount<ISmokeGreeting>(parentModel);
        try
        {
            if (!Screens.Resolves(child.Id))
                throw new InvalidOperationException("The registry does not resolve an open child mount.");
            string? during = null;
            parentModel.OnHold = () =>
            {
                child.Dispose();
                during = $"{child.State};{Screens.Resolves(child.Id)};{Screens.CloseCount()};{string.Join('|', childLog)}";
            };
            Screens.Hold();
            parentModel.OnHold = null;
            if (during != "Closing;False;0;subscribe")
                throw new InvalidOperationException("A child disposed inside a native call was not unregistered alone: " + during);

            await WaitForAsync(() => child.State == OahuMountState.Closed, "the child's deferred close");
            ExpectLog(childLog, "subscribe|unsubscribe|owned", "after the child's deferred close");
            if (Screens.CloseCount() != 1)
                throw new InvalidOperationException("The child's deferred close did not close its screen once.");
            if (!Screens.Resolves(parent.Id))
                throw new InvalidOperationException("The child's close unregistered its parent.");
        }
        finally
        {
            parent.Dispose();
            child.Dispose();
            Screens.Reset();
        }
    }

    // Inside a native call, here a parent screen's member call, a factory that throws after adding a child mount leaves
    // the child Closing, as a child disposed there is. The child's close runs on a later pass, once.
    private static async Task VerifyFailingFactoryInsideNativeCallAsync()
    {
        Screens.Reset();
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
            Screens.Hold();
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
            Screens.Reset();
        }
    }

    private static (Exception? Failure, List<string> Log) Fail<[OahuContractLookup] TContract>() where TContract : class
    {
        var log = new List<string>();
        var viewModel = (TContract)(object)new Counter(log);
        // The pool takes back what the Swift calls returned autoreleased, so a provider left alive is the host's.
        using (new NSAutoreleasePool())
            return (Catch(() => OahuScreens.Mount<TContract>(viewModel, new Owned(log))), log);
    }

    // The scene connects after the app starts, so the first placement may wait for it.
    private static Task PlaceAsync(long id) => WaitForAsync(() => Screens.Place(id), "the app's window scene");

    internal static async Task WaitForAsync(Func<bool> condition, string what)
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
