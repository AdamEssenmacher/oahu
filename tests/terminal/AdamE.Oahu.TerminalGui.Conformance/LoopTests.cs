using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>When the loop's turns run in Terminal.Gui's main loop, and on which thread.</summary>
[Collection(HeadlessCollection.Name)]
public sealed class LoopTests
{
    [Fact]
    public void A_key_changes_the_state_at_once_and_the_view_hears_it_in_the_next_iteration()
    {
        var log = new List<string>();
        CounterWindow? window = null;
        Headless.Run(
            ui =>
            {
                var mount = OahuScreens.Mount<ICounterViewModel>(new Counter(Task.FromResult));
                return window = new CounterWindow(mount.Id, entry => log.Add($"{ui.Iteration} {entry}"));
            },
            ui =>
            {
                ui.WaitForScreen("Count: 0");
                ui.OnUi(log.Clear);

                // Enter activates the focused button, Add.
                var refreshes = ui.OnUi(() =>
                {
                    var before = window!.Refreshes;
                    ui.App.InjectKey(Key.Enter);
                    Assert.Equal(1, window.Model.Count.Current);
                    return window.Refreshes - before;
                });
                Assert.Equal(0, refreshes);
                ui.WaitForScreen("Count: 1");

                var entries = ui.OnUi(log.ToArray);
                Assert.Equal(2, entries.Length);
                var (pressed, press) = Split(entries[0]);
                var (refreshed, refresh) = Split(entries[1]);
                Assert.Equal("add: current 1, shown Count: 0", press);
                Assert.Equal("refresh: Count: 1", refresh);
                Assert.Equal(pressed + 1, refreshed);

                // Changes made in one callback are one delivery of the settled value.
                ui.OnUi(log.Clear);
                ui.OnUi(() =>
                {
                    var counter = (Counter)window!.Model;
                    counter.Add(2);
                    counter.Add(3);
                });
                ui.WaitForScreen("Count: 6");
                Assert.Equal(["refresh: Count: 6"], ui.OnUi(log.ToArray).Select(entry => Split(entry).Entry));
            });

        static (int Iteration, string Entry) Split(string entry)
        {
            var space = entry.IndexOf(' ', StringComparison.Ordinal);
            return (int.Parse(entry[..space], System.Globalization.CultureInfo.InvariantCulture), entry[(space + 1)..]);
        }
    }

    [Fact]
    public void A_post_from_a_worker_thread_reaches_an_idle_main_loop_in_order_on_the_ui_thread()
    {
        Headless.Run(
            ui =>
            {
                var mount = OahuScreens.Mount<ICounterViewModel>(new Counter(Task.FromResult));
                return new CounterWindow(mount.Id);
            },
            ui =>
            {
                ui.WaitForScreen("Count: 0");
                var context = ui.OnUi(() => SynchronizationContext.Current)!;
                Assert.Same(typeof(OahuScreens).Assembly, context.GetType().Assembly);

                // On the UI thread a post only queues.
                Assert.False(ui.OnUi(() =>
                {
                    var ran = false;
                    context.Post(_ => ran = true, null);
                    return ran;
                }));

                // Nothing is typed and nothing is drawn: each post finds the loop idle, and nothing wakes it.
                var slowest = TimeSpan.Zero;
                for (var i = 0; i < 20; i++)
                {
                    Thread.Sleep(60);
                    using var ran = new ManualResetEventSlim();
                    var thread = 0;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    context.Post(
                        _ =>
                        {
                            thread = Environment.CurrentManagedThreadId;
                            ran.Set();
                        },
                        null);
                    Assert.True(ran.Wait(Headless.Patience), "An idle main loop did not run a worker's post.");
                    if (clock.Elapsed > slowest)
                        slowest = clock.Elapsed;
                    Assert.Equal(ui.UiThread, thread);
                }

                // The loop finds a post at its next iteration. Two seconds is far more than the busiest machine needs.
                Assert.True(slowest < TimeSpan.FromSeconds(2), $"The slowest post took {slowest.TotalMilliseconds} ms.");

                // Several workers at once: each worker's posts run in the order it posted them.
                var order = new List<(int Worker, int Index)>();
                using var all = new CountdownEvent(4 * 50);
                var workers = Enumerable.Range(0, 4).Select(worker => new Thread(() =>
                {
                    for (var index = 0; index < 50; index++)
                    {
                        var entry = (worker, index);
                        context.Post(
                            _ =>
                            {
                                order.Add(entry);
                                all.Signal();
                            },
                            null);
                    }
                })).ToArray();
                foreach (var worker in workers)
                    worker.Start();
                Assert.True(all.Wait(Headless.Patience));
                var seen = ui.OnUi(order.ToArray);
                Assert.Equal(200, seen.Length);
                for (var worker = 0; worker < 4; worker++)
                    Assert.Equal(Enumerable.Range(0, 50), seen.Where(entry => entry.Worker == worker).Select(entry => entry.Index));
            });
    }

    [Fact]
    public void The_code_after_an_await_changes_the_state_on_the_ui_thread_and_the_screen_follows()
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Counter? counter = null;
        var faults = new List<Exception>();
        Headless.Run(
            ui =>
            {
                counter = new Counter(async _ => await Task.Run(async () => await gate.Task).ConfigureAwait(true));
                var mount = OahuScreens.Mount<ICounterViewModel>(counter);
                return new CounterWindow(mount.Id);
            },
            ui =>
            {
                ui.WaitForScreen("Ready");
                ui.Press(Key.L.WithAlt);
                ui.WaitForScreen("Loading");
                Assert.Null(ui.OnUi(() => counter!.ResumedOn));

                // The result arrives on a thread pool thread. The view model sets its states after the await.
                gate.SetResult(42);
                var screen = ui.WaitForScreen("Count: 42");
                Assert.Contains("Ready", screen, StringComparison.Ordinal);
                Assert.Equal(ui.UiThread, ui.OnUi(() => counter!.ResumedOn));
            },
            new OahuHostOptions { OnFault = faults.Add });
        Assert.Empty(faults);
    }

    [Fact]
    public void Terminal_Guis_own_context_runs_a_post_inline_which_is_why_the_host_installs_its_own()
    {
        // The library alone, as an app without Oahu runs it. If this changes, the host's reason for a queue of its
        // own has changed with it.
        (string? Context, bool PostInline, bool InvokeInline) library = default;
        SynchronizationContext? afterRun = null;
        var plain = new Thread(() =>
        {
            Environment.SetEnvironmentVariable("DisableRealDriverIO", "1");
            using var app = Application.Create();
            app.Init("ansi");
            using var window = new Window();
            app.AddTimeout(TimeSpan.Zero, () =>
            {
                var context = SynchronizationContext.Current;
                var posted = false;
                context?.Post(_ => posted = true, null);
                var invoked = false;
                app.Invoke(() => invoked = true);
                library = (context?.GetType().FullName, posted, invoked);
                app.RequestStop();
                return false;
            });
            app.Run(window);
            afterRun = SynchronizationContext.Current;
        });
        plain.Start();
        Assert.True(plain.Join(TimeSpan.FromSeconds(60)));
        Assert.StartsWith("Terminal.Gui.", library.Context, StringComparison.Ordinal);
        Assert.True(library.PostInline);
        Assert.True(library.InvokeInline);
        Assert.Null(afterRun);
    }

    [Fact]
    public void A_dialogs_session_keeps_the_hosts_context_and_the_loop_keeps_delivering_to_it()
    {
        var contexts = new List<string>();
        Label? shown = null;
        Counter? counter = null;
        Headless.Run(
            ui =>
            {
                counter = new Counter(Task.FromResult);
                var mount = OahuScreens.Mount<ICounterViewModel>(counter);
                var window = new CounterWindow(mount.Id);
                var open = new Button { Y = 5, Text = "_Open" };
                open.Accepting += (_, e) =>
                {
                    e.Handled = true;
                    Note("before the dialog");
                    using var dialog = new Window { Title = "Dialog", Width = 30, Height = 6 };
                    shown = new Label { Width = Dim.Fill() };
                    using var observations = OahuObservations.Attach(
                        () => shown.Text = $"In dialog: {counter.Count.Current}",
                        observe => observe.Observe(counter.Count));
                    var more = new Button { Y = 2, Text = "_More" };
                    more.Accepting += (_, inner) =>
                    {
                        inner.Handled = true;
                        Note("in the dialog");
                        counter.Increment();
                    };
                    var close = new Button { Y = 2, X = 10, Text = "_Close" };
                    close.Accepting += (_, inner) =>
                    {
                        inner.Handled = true;
                        ui.App.RequestStop(dialog);
                    };
                    dialog.Add(shown, more, close);

                    // A session inside a callback of the outer one. Terminal.Gui installs its own context for it.
                    ui.App.Run(dialog);
                    Note("after the dialog");
                };
                window.Add(open);
                return window;

                void Note(string when) =>
                    contexts.Add($"{when}: {SynchronizationContext.Current?.GetType().Assembly.GetName().Name}");
            },
            ui =>
            {
                ui.WaitForScreen("Count: 0");
                // The outer session's step does not return while the dialog runs, so it is not waited for.
                ui.App.Invoke(() => ui.App.InjectKey(Key.O.WithAlt));
                ui.WaitForScreen("In dialog: 0");
                ui.Press(Key.M.WithAlt);
                ui.WaitForScreen("In dialog: 1");

                // A worker's post is run by the dialog's iterations.
                var context = ui.OnUi(() => SynchronizationContext.Current)!;
                Assert.Same(typeof(OahuScreens).Assembly, context.GetType().Assembly);
                using var ran = new ManualResetEventSlim();
                context.Post(_ => ran.Set(), null);
                Assert.True(ran.Wait(Headless.Patience));

                ui.Press(Key.C.WithAlt);
                ui.WaitFor(() => contexts.Count == 3, "the dialog to close");
                ui.WaitForScreen("Count: 1");
                Assert.All(ui.OnUi(contexts.ToArray), entry => Assert.EndsWith(": AdamE.Oahu.TerminalGui", entry, StringComparison.Ordinal));
                Assert.Same(context, ui.OnUi(() => SynchronizationContext.Current));
            });
    }
}
