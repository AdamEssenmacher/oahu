using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Xunit;

namespace AdamE.Oahu.TerminalGui.Conformance;

/// <summary>
/// The tests in this collection each run a Terminal.Gui application, and run one at a time: the library keeps some
/// state for the process, and the tests measure how long the main loop takes to reach a post.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeadlessCollection
{
    public const string Name = "Terminal.Gui application";
}

/// <summary>
/// A Terminal.Gui application without a terminal. The thread that calls <see cref="Run"/> is not used: the
/// application runs on a UI thread of its own, through <see cref="OahuScreens.Run"/> as an app runs it, while the
/// test's script runs on another thread and reaches the UI thread the way a user or a worker does.
/// </summary>
internal sealed class Headless
{
    // How long a step or a wait may take. The main loop iterates about forty times a second.
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly IApplication _app;

    static Headless() =>
        // The ansi driver then reads no terminal and writes to none. It still lays out and draws to its buffer.
        Environment.SetEnvironmentVariable("DisableRealDriverIO", "1");

    private Headless(IApplication app) => _app = app;

    internal IApplication App => _app;

    /// <summary>The main loop's iterations so far. It is counted before the host runs its pass. UI thread only.</summary>
    internal int Iteration { get; private set; }

    /// <summary>The UI thread's ID.</summary>
    internal int UiThread { get; private set; }

    /// <summary>Runs the root until the script has finished, and rethrows what either of them threw.</summary>
    /// <param name="createRoot">Builds the root on the UI thread, inside the run.</param>
    /// <param name="script">The test, on a thread of its own. The run is stopped when it returns or throws.</param>
    /// <param name="options">The host's options.</param>
    /// <param name="afterRun">Runs on the UI thread when <see cref="OahuScreens.Run"/> has returned.</param>
    internal static void Run(
        Func<Headless, IRunnable> createRoot,
        Action<Headless> script,
        OahuHostOptions? options = null,
        Action? afterRun = null)
    {
        ExceptionDispatchInfo? uiFailure = null;
        ExceptionDispatchInfo? scriptFailure = null;
        var ui = new Thread(() =>
        {
            try
            {
                using var app = Application.Create();
                app.Init("ansi");
                app.Driver!.SetScreenSize(40, 12);
                var headless = new Headless(app) { UiThread = Environment.CurrentManagedThreadId };
                // Subscribed before the host subscribes, so the count is the iteration the host's pass runs in.
                app.Iteration += (_, _) => headless.Iteration++;
                var scriptThread = new Thread(() =>
                {
                    try
                    {
                        script(headless);
                    }
                    catch (Exception error)
                    {
                        scriptFailure = ExceptionDispatchInfo.Capture(error);
                    }
                    finally
                    {
                        try
                        {
                            app.Invoke(() => app.RequestStop());
                        }
                        catch (Exception)
                        {
                            // The run has ended already, for a reason the test reads from what Run threw.
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "Test script",
                };

                try
                {
                    OahuScreens.Run(
                        app,
                        () =>
                        {
                            var root = createRoot(headless);
                            scriptThread.Start();
                            return root;
                        },
                        options);
                }
                finally
                {
                    afterRun?.Invoke();
                }

                if (scriptThread.IsAlive && !scriptThread.Join(Patience))
                    throw new TimeoutException("The test's script did not finish after the run ended.");
            }
            catch (Exception error)
            {
                uiFailure = ExceptionDispatchInfo.Capture(error);
            }
        })
        {
            IsBackground = true,
            Name = "Test UI",
        };
        ui.Start();
        if (!ui.Join(TimeSpan.FromSeconds(90)))
            throw new TimeoutException("The application did not end within 90 seconds.");
        scriptFailure?.Throw();
        uiFailure?.Throw();
    }

    /// <summary>Runs the function on the UI thread, in the main loop's own queue, and waits for its result.</summary>
    internal T OnUi<T>(Func<T> read)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _app.Invoke(() =>
        {
            try
            {
                done.SetResult(read());
            }
            catch (Exception error)
            {
                done.SetException(error);
            }
        });
        if (!done.Task.Wait(Patience))
            throw new TimeoutException("The UI thread did not run a step within " + Patience.TotalSeconds + " seconds.");
        return done.Task.GetAwaiter().GetResult();
    }

    internal void OnUi(Action act) => OnUi(() =>
    {
        act();
        return true;
    });

    /// <summary>Presses a key as the terminal delivers one: on the UI thread, to the focused view.</summary>
    internal void Press(Key key) => OnUi(() => _app.InjectKey(key));

    internal void Type(string text)
    {
        foreach (var c in text)
            Press(new Key(c));
    }

    /// <summary>The screen as text, one line for each row, as the driver last drew it.</summary>
    internal string Screen() => OnUi(() => _app.Driver!.ToString()!);

    /// <summary>Waits until the condition, read on the UI thread, holds.</summary>
    internal void WaitFor(Func<bool> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!OnUi(condition))
        {
            if (clock.Elapsed > Patience)
                Assert.Fail($"Waited {Patience.TotalSeconds} seconds for {what}. The screen:\n{Screen()}");
            Thread.Sleep(5);
        }
    }

    /// <summary>Waits until the screen shows the text, and returns the screen.</summary>
    internal string WaitForScreen(string text)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var screen = Screen();
            if (screen.Contains(text, StringComparison.Ordinal))
                return screen;
            if (clock.Elapsed > Patience)
                Assert.Fail($"Waited {Patience.TotalSeconds} seconds for the screen to show '{text}'. The screen:\n{screen}");
            Thread.Sleep(5);
        }
    }
}

internal sealed class Observer<T>(Action<T> receive) : IObserver<T>
{
    public void OnNext(T value) => receive(value);
    public void OnCompleted() { }
    public void OnError(Exception error) => throw error;
}

internal sealed class Cleanup(Action close) : IDisposable
{
    public void Dispose() => close();
}
