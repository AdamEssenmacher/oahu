using AdamE.Oahu.Hosting;
using Terminal.Gui.App;
using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>A run from its first screen to the end: what closes, in which order, and what a run refuses.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class ScreenTests
{
    [Fact]
    public void The_end_of_a_run_disposes_the_view_then_closes_the_screen_then_what_the_mount_owns()
    {
        var log = new List<string>();
        OahuMount? mount = null;
        SynchronizationContext? during = null;
        IReadOnlyList<OahuOpenScreen>? open = null;
        (SynchronizationContext? Context, int Open, Exception? Mount, Exception? Post) after = default;
        Headless.Run(
            ui =>
            {
                mount = OahuScreens.Mount<ICounterViewModel>(scope =>
                {
                    scope.Add(new Cleanup(() => log.Add("resource closed")));
                    return new Counter(Task.FromResult);
                });
                return new CounterWindow(mount.Id, log.Add);
            },
            ui =>
            {
                ui.WaitForScreen("Count: 0");
                during = ui.OnUi(() => SynchronizationContext.Current);
                open = ui.OnUi(() => OahuScreens.OpenScreens);
            },
            new OahuHostOptions { OnTrace = e => log.Add(e.Kind.ToString()) },
            afterRun: () => after = (
                SynchronizationContext.Current,
                OahuScreens.OpenScreens.Count,
                Record.Exception(() => OahuScreens.Mount<ICounterViewModel>(new Counter(Task.FromResult))),
                Record.Exception(() => during!.Post(_ => log.Add("ran after the run"), null))));

        Assert.Equal(
            [
                "ScreenOpening", "ScreenOpened", "refresh: Count: 0",
                "view disposing", "ScreenCloseRequested", "resource closed", "ScreenClosed",
            ],
            log);
        var screen = Assert.Single(open!);
        Assert.Equal(mount!.Id, screen.MountId);
        Assert.Equal("CounterViewModel", screen.ContractName);
        Assert.Equal(OahuMountState.Closed, mount.State);

        // The thread is as it was before the run, and a late continuation is dropped without an exception.
        Assert.Null(after.Context);
        Assert.Equal(0, after.Open);
        Assert.IsType<InvalidOperationException>(after.Mount);
        Assert.Null(after.Post);
    }

    [Fact]
    public void A_run_needs_an_initialized_application_on_its_own_thread_and_a_thread_runs_one_at_a_time()
    {
        Exception? notInitialized = null;
        Exception? nested = null;
        Exception? offThread = null;
        var runs = 0;
        Assert.Throws<ArgumentNullException>(() => OahuScreens.Run(null!, () => new Window()));
        Assert.Empty(OahuScreens.OpenScreens);
        Assert.Null(OahuScreens.Resolve<ICounterViewModel>(1));
        Headless.Run(
            ui =>
            {
                using (var other = Application.Create())
                {
                    notInitialized = Record.Exception(() => OahuScreens.Run(other, () => new Window()));
                }

                Assert.Throws<ArgumentNullException>(() => OahuScreens.Run(ui.App, null!));
                nested = Record.Exception(() => OahuScreens.Run(ui.App, () => new Window()));
                runs++;
                return new Window();
            },
            ui =>
            {
                var worker = new Thread(() => offThread = Record.Exception(() => OahuScreens.Run(ui.App, () => new Window())));
                worker.Start();
                Assert.True(worker.Join(Headless.Patience));
                Assert.Empty(ui.OnUi(() => OahuScreens.OpenScreens));
            });
        Assert.IsType<InvalidOperationException>(notInitialized);
        Assert.IsType<InvalidOperationException>(nested);
        Assert.IsType<InvalidOperationException>(offThread);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void An_exception_from_the_apps_own_view_code_leaves_the_run_after_it_has_closed_the_screens()
    {
        var log = new List<string>();
        var error = new FormatException("the view's own");
        var thrown = Record.Exception(() => Headless.Run(
            ui =>
            {
                var mount = OahuScreens.Mount<ICounterViewModel>(
                    new Counter(Task.FromResult), new Cleanup(() => log.Add("resource closed")));
                return new CounterWindow(mount.Id, log.Add);
            },
            ui =>
            {
                ui.WaitForScreen("Count: 0");
                // Not a fault: no delivery and no posted callback of the host's threw. Terminal.Gui ends the session.
                ui.App.AddTimeout(TimeSpan.Zero, () => throw error);
                Thread.Sleep(500);
            },
            afterRun: () => log.Add($"context after: {SynchronizationContext.Current?.GetType().Name ?? "none"}")));

        Assert.Same(error, thrown);
        Assert.Equal(["refresh: Count: 0", "view disposing", "resource closed", "context after: none"], log);
    }

    [Fact]
    public void A_thread_can_run_again_after_a_run_has_ended()
    {
        var counts = new List<int>();
        var thread = new Thread(() =>
        {
            Environment.SetEnvironmentVariable("DisableRealDriverIO", "1");
            for (var run = 0; run < 2; run++)
            {
                using var app = Application.Create();
                app.Init("ansi");
                OahuScreens.Run(app, () =>
                {
                    OahuScreens.Mount<ICounterViewModel>(new Counter(Task.FromResult));
                    counts.Add(OahuScreens.OpenScreens.Count);
                    SynchronizationContext.Current!.Post(_ => app.RequestStop(), null);
                    return new Window();
                });
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Equal([1, 1], counts);
    }
}
