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
        await VerifyMountAsync(activity);
        var lastId = await VerifyDistinctMountsAsync(activity);
        VerifyFailuresLeaveNothingRegistered(lastId);
        VerifyThrowingOwnedIsReported(failures);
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
        if (offThread is not InvalidOperationException || !offThread.Message.Contains("OahuScreens.Mount", StringComparison.Ordinal))
            throw new InvalidOperationException("A mount from a worker did not throw InvalidOperationException.", offThread);
        if (log.Count != 0)
            throw new InvalidOperationException("A refused mount took something: " + string.Join('|', log));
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
            mismatch.Failure.Message != "Contract SmokeMismatch has exporter hash 5cf7426d4513cefa and screen provider hash 0123456789abcdef.")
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
        ExpectLog(log, "owned", "after owned threw for a mount");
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
