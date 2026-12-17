using AdamE.Oahu.Hosting;
using Foundation;
using static AdamE.Oahu.iOS.Smoke.ContainerChecks;

namespace AdamE.Oahu.iOS.Smoke;

/// <summary>Checks of <see cref="OahuScreens.Mount{TContract}(TContract, IDisposable)"/>.</summary>
/// <remarks>
/// They run after <see cref="ContainerChecks"/>, on the process's loop. A mount is drawn by a placement the fixture
/// builds, <c>OahuMountView(id:)</c> in a window of its own on the app's scene, whose greeting screen reports what it
/// drew. The registry's broken rules end the process with Swift's <c>fatalError</c>, so no check here breaks one.
/// </remarks>
internal static class MountChecks
{
    // The reason Mount has overloads rather than an optional parameter: a view model that composes children takes this
    // delegate and stays free of iOS types. This must compile.
    private static readonly Func<ISmokeGreeting, OahuMount> s_mountChild = OahuScreens.Mount<ISmokeGreeting>;

    internal static async Task<bool> RunAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        var passed = await HostLoopChecks.Check("Mount refuses a null argument or a worker and leaves owned", VerifyArgumentsLeaveOwnedAsync);
        passed &= await HostLoopChecks.Check("a mount's ID draws its screen in the window, and disposing unregisters it and closes in order", VerifyMountAsync);
        long lastId = 0;
        passed &= await HostLoopChecks.Check("two mounts get distinct IDs that draw their own screens", async () => lastId = await VerifyDistinctMountsAsync());
        passed &= await HostLoopChecks.Check("a mount that fails registers nothing and disposes owned", () => VerifyFailuresLeaveNothingRegistered(lastId));
        passed &= await HostLoopChecks.Check("what owned throws after a failed mount reaches OnFailure", () => VerifyThrowingOwnedIsReported(failures));
        passed &= await HostLoopChecks.Check("an app without the registry gets an exception, and the created screen closes", () => VerifyMissingRegistryClosesScreenAsync(failures));
        passed &= await HostLoopChecks.Check("a child mount disposed inside a native call is unregistered at once and closes later", VerifyChildDisposedInsideNativeCallAsync);
        return passed;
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
        Expect<ArgumentNullException>(() => OahuScreens.Mount<ISmokeGreeting>(null!), "a null view model without owned");
        var offThread = await Task.Run(() => Catch(() => OahuScreens.Mount<ISmokeGreeting>(viewModel, owned)));
        if (offThread is not InvalidOperationException || offThread.Message != "OahuScreens.Mount must be called on the iOS main thread.")
            throw new InvalidOperationException("A mount from a worker did not throw the main-thread exception.", offThread);
        var offThreadWithout = await Task.Run(() => Catch(() => OahuScreens.Mount<ISmokeGreeting>(viewModel)));
        if (offThreadWithout is not InvalidOperationException)
            throw new InvalidOperationException("A mount from a worker without owned did not throw.", offThreadWithout);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused mount took something: " + string.Join('|', log));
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
            if (Screens.LastPort() is not IosExporterPort)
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
                "Contract SmokeMismatch has exporter hash 0f1133c39567b073 and screen provider hash 0123456789abcdef. ",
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

    // In an app without OAHUMounts, the one failure after the screen exists, the core closes the created screen in
    // teardown order before the exception leaves: the screen closes once, the port and the handle are released, and
    // owned is disposed last. The host keeps no provider, and once the registry is back a mount works.
    private static async Task VerifyMissingRegistryClosesScreenAsync(List<(Exception Failure, string? Contract, bool OnMain)> failures)
    {
        Screens.Reset();
        var failuresBefore = failures.Count;
        var log = new List<string>();
        Exception? failure;
        IosScreen.MountsClassName = "OAHUSmokeNoMounts";
        try
        {
            using (new NSAutoreleasePool())
                failure = Catch(() => OahuScreens.Mount<ISmokeGreeting>(new GreetingModel(log, "Unmounted"), new Owned(log)));
        }
        finally
        {
            IosScreen.MountsClassName = "OAHUMounts";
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
