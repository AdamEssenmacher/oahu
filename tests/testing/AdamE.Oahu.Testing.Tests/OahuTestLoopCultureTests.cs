using System.Globalization;
using System.Runtime.ExceptionServices;
using Xunit;

namespace AdamE.Oahu.Testing.Tests;

/// <summary>
/// The test's culture and UI culture are the test's own, and reading them can throw. What the test loop throws must
/// still be what it says it throws, and its message must still be readable under them. The runtime reads the UI
/// culture to look up the text of its own messages, and the culture to write a number or a date.
/// </summary>
/// <remarks>
/// Each test runs on a thread of its own, which it leaves with no test loop even when an assertion fails.
/// </remarks>
public sealed class OahuTestLoopCultureTests
{
    private const string UICulture = "UI culture";
    private const string Culture = "culture";

    [Theory]
    [InlineData("Run(Action)", "action")]
    [InlineData("Run(Func<Task>)", "asyncCode")]
    public void A_null_argument_to_Run_throws_ArgumentNullException_when_the_UI_culture_name_cannot_be_read(
        string run, string parameter) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            var thrown = Under(UICulture, () =>
            {
                if (run == "Run(Action)")
                    test.Run((Action)null!);
                else
                    test.Run((Func<Task>)null!);
            });

            // An argument exception adds its parameter's name to Message from the runtime's text as Message is read,
            // so Message is read here, with the test's UI culture restored.
            var refused = Assert.IsType<ArgumentNullException>(thrown);
            Assert.Equal(parameter, refused.ParamName);
            var runtimes = Assert.IsType<ArgumentNullException>(
                Record.Exception(() => ArgumentNullException.ThrowIfNull((object?)null, parameter)));
            Assert.Equal(runtimes.Message, refused.Message);

            // The refusal ended nothing.
            var ran = false;
            test.Run(() => ran = true);
            Assert.True(ran);
            test.Finish();
        });

    [Fact]
    public void A_RunTimeout_of_zero_throws_ArgumentOutOfRangeException_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            var thrown = Under(UICulture, () => test.RunTimeout = TimeSpan.Zero);

            var refused = Assert.IsType<ArgumentOutOfRangeException>(thrown);
            Assert.Equal("value", refused.ParamName);
            Assert.Equal(TimeSpan.Zero, refused.ActualValue);
            var runtimes = Assert.IsType<ArgumentOutOfRangeException>(Record.Exception(() =>
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(TimeSpan.Zero, TimeSpan.Zero, "value")));
            Assert.Equal(runtimes.Message, refused.Message);
            Assert.Equal(TimeSpan.FromSeconds(10), test.RunTimeout);
            test.Finish();
        });

    // The issue's case is a second Finish. A run checks the end the same way.
    [Theory]
    [InlineData("Finish")]
    [InlineData("RunPosted")]
    [InlineData("RunAsNativeCall")]
    [InlineData("Mount")]
    public void A_finished_test_loop_says_it_is_over_in_a_message_that_reads_under_an_unreadable_UI_culture(
        string call) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop();
            test.Finish();

            string? message = null;
            var thrown = Under(UICulture, () =>
            {
                try
                {
                    switch (call)
                    {
                        case "Finish":
                            test.Finish();
                            break;
                        case "RunPosted":
                            test.RunPosted();
                            break;
                        case "RunAsNativeCall":
                            test.RunAsNativeCall(() => { });
                            break;
                        default:
                            test.Mount<IChild>(new Child());
                            break;
                    }
                }
                catch (ObjectDisposedException over)
                {
                    message = over.Message;
                    throw;
                }
            });

            Assert.IsType<ObjectDisposedException>(thrown);
            Assert.Equal(
                "The test loop is over. Posted work threw, a run timed out, a run threw this loop's first-fault " +
                "diagnostic, or the loop was finished or disposed.",
                message);
        });

    [Theory]
    [InlineData("RunAsNativeCall", "action")]
    [InlineData("Mount", "viewModel")]
    public void A_null_argument_to_a_native_call_or_a_mount_throws_ArgumentNullException_when_the_UI_culture_name_cannot_be_read(
        string call, string parameter) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            var thrown = Under(UICulture, () =>
            {
                if (call == "RunAsNativeCall")
                    test.RunAsNativeCall((Action)null!);
                else
                    test.Mount<IChild>((IChild)null!);
            });

            var refused = Assert.IsType<ArgumentNullException>(thrown);
            Assert.Equal(parameter, refused.ParamName);
            var runtimes = Assert.IsType<ArgumentNullException>(
                Record.Exception(() => ArgumentNullException.ThrowIfNull((object?)null, parameter)));
            Assert.Equal(runtimes.Message, refused.Message);
            test.Finish();
        });

    // The refusal is the test loop's own, made before anything reaches the core.
    [Theory]
    [InlineData("RunAsNativeCall", "A native call")]
    [InlineData("Mount", "Mount")]
    public void A_native_call_or_a_mount_on_another_thread_is_refused_in_a_message_that_reads_under_an_unreadable_UI_culture(
        string call, string what) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            string? message = null;
            Exception? thrown = null;
            OnItsOwnThread(() => thrown = Under(UICulture, () =>
            {
                try
                {
                    if (call == "RunAsNativeCall")
                        test.RunAsNativeCall(() => { });
                    else
                        test.Mount<IChild>(new Child());
                }
                catch (InvalidOperationException refused)
                {
                    message = refused.Message;
                    throw;
                }
            }));

            Assert.IsType<InvalidOperationException>(thrown);
            Assert.Equal(what + " must be called on the thread that created the test loop.", message);
            test.Finish();
        });

    // The core's refusal names the class, and the test loop adds its own sentence.
    [Fact]
    public void Mount_of_a_class_with_no_registration_says_to_pass_the_interface_in_a_message_that_reads_under_an_unreadable_UI_culture() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();

            string? message = null;
            var thrown = Under(UICulture, () =>
            {
                try
                {
                    test.Mount(new UnregisteredChild());
                }
                catch (InvalidOperationException refused)
                {
                    message = refused.Message;
                    throw;
                }
            });

            Assert.IsType<InvalidOperationException>(thrown);
            Assert.Equal(
                $"No exporter is registered for contract '{typeof(UnregisteredChild)}'. If Mount inferred the view " +
                "model's class, pass the contract interface as the type argument, as in Mount<IContract>(viewModel).",
                message);
            test.Finish();
        });

    // Loop disposed directly, then replaced by another test loop, by a bare loop, or by none.
    [Theory]
    [InlineData("RunAsNativeCall", "test loop")]
    [InlineData("Mount", "test loop")]
    [InlineData("RunAsNativeCall", "bare loop")]
    [InlineData("Mount", "bare loop")]
    [InlineData("RunAsNativeCall", "none")]
    [InlineData("Mount", "none")]
    public void A_test_loop_whose_loop_is_no_longer_the_threads_refuses_in_a_message_that_reads_under_an_unreadable_UI_culture(
        string call, string replacement) =>
        OnItsOwnThread(() =>
        {
            using var first = new OahuTestLoop();
            first.Loop.Dispose();
            using var second = replacement == "test loop" ? new OahuTestLoop() : null;
            var host = new BareHost();
            using var bare = replacement == "bare loop" ? new AdamE.Oahu.Hosting.OahuLoop(host, host, host) : null;

            string? message = null;
            var thrown = Under(UICulture, () =>
            {
                try
                {
                    if (call == "RunAsNativeCall")
                        first.RunAsNativeCall(() => { });
                    else
                        first.Mount<IChild>(new Child());
                }
                catch (ObjectDisposedException superseded)
                {
                    message = superseded.Message;
                    throw;
                }
            });

            Assert.IsType<ObjectDisposedException>(thrown);
            Assert.Equal(
                "The test loop's loop was disposed directly. Mount, Open and RunAsNativeCall are refused, as they " +
                "would reach the thread's other loop, if it has one.",
                message);
            second?.Finish();
        });

    private sealed class BareHost : AdamE.Oahu.Hosting.IOahuDispatcher, AdamE.Oahu.Hosting.IOahuFaultSink,
        AdamE.Oahu.Hosting.IOahuFailureSink
    {
        private readonly Thread _thread = Thread.CurrentThread;

        public bool IsOnThread => ReferenceEquals(Thread.CurrentThread, _thread);

        public bool TryPost(Action action) => throw new InvalidOperationException("Nothing is posted.");

        public void HandleFatalFault(Exception cause) => throw new InvalidOperationException("No fault is raised.", cause);

        public void ReportFailure(AdamE.Oahu.Hosting.OahuFailure failure) =>
            throw new InvalidOperationException("No failure is reported.", failure.Exception);
    }

    // The count of open mounts is written with no culture.
    [Theory]
    [InlineData(UICulture)]
    [InlineData(Culture)]
    public void Finish_names_the_mounts_still_open_in_a_message_that_reads_under_an_unreadable_culture(string culture) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var mounts = new[] { test.Mount<IChild>(new Child()), test.Mount<IChild>(new Child()) };

            string? message = null;
            var thrown = Under(culture, () =>
            {
                try
                {
                    test.Finish();
                }
                catch (InvalidOperationException open)
                {
                    message = open.Message;
                    throw;
                }
            });

            Assert.IsType<InvalidOperationException>(thrown);
            Assert.Equal(
                "The test loop finished with 2 mount(s) still open, of contract(s) ChildViewModel, ChildViewModel: " +
                "nothing requested their close. A view model closes the child mounts it holds.",
                message);
            Array.ForEach(mounts, mount => mount.Dispose());
        });

    // The runtime makes the exception for a task cancelled without one, with a message from its own text.
    [Theory]
    [InlineData(nameof(FormatException))]
    [InlineData(nameof(InvalidOperationException))]
    public void A_task_cancelled_without_an_exception_throws_TaskCanceledException_when_the_UI_culture_name_throws(
        string kind) =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var reads = new List<Exception>();
            var culture = new UnreadableUICulture(() =>
            {
                Exception read = kind == nameof(FormatException)
                    ? new FormatException("The UI culture's name was read.")
                    : new InvalidOperationException("The UI culture's name was read.");
                reads.Add(read);
                return read;
            });

            string? message = null;
            var thrown = Under(culture, () =>
            {
                try
                {
                    test.Run(() => Task.FromCanceled(new CancellationToken(canceled: true)));
                }
                catch (TaskCanceledException cancelled)
                {
                    message = cancelled.Message;
                    throw;
                }
            });

            var cancelled = Assert.IsType<TaskCanceledException>(thrown);
            Assert.Equal("A task was canceled.", message);
            Assert.Same(Assert.Single(reads), cancelled.InnerException);
            Assert.Null(cancelled.Task);
            Assert.Equal(CancellationToken.None, cancelled.CancellationToken);
            test.Finish();
        });

    // The documented limit: a cancellation the culture throws cannot be told from the task's own, and is thrown as it
    // is.
    [Fact]
    public void A_cancellation_the_UI_culture_throws_for_a_task_cancelled_without_an_exception_is_thrown_as_it_is() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var reads = new List<Exception>();
            var culture = new UnreadableUICulture(() =>
            {
                var read = new OperationCanceledException("The UI culture's name was read.");
                reads.Add(read);
                return read;
            });

            var thrown = Under(culture, () => test.Run(() => Task.FromCanceled(new CancellationToken(canceled: true))));

            Assert.Same(Assert.Single(reads), thrown);
            test.Finish();
        });

    // The task's own cancellation leaves the run as a plain await throws it: its frames, then the run's.
    [Fact]
    public void A_task_cancelled_by_an_exception_throws_it_with_the_stack_trace_of_a_plain_await() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var plain = Assert.IsType<OperationCanceledException>(
                Record.Exception(() => CancelledByItsOwnException().GetAwaiter().GetResult()));
            // Up to the method that threw: what follows is where each was awaited.
            var plainLines = Lines(plain.StackTrace);
            var expected = plainLines[..(Array.FindIndex(plainLines,
                line => line.Contains(nameof(CancelledByItsOwnException), StringComparison.Ordinal)) + 1)];
            Assert.NotEmpty(expected);

            var thrown = Assert.IsType<OperationCanceledException>(
                Record.Exception(() => test.Run(CancelledByItsOwnException)));

            var lines = Lines(thrown.StackTrace);
            Assert.Equal(expected, lines[..expected.Length]);
            Assert.Contains("OahuTestLoop.<>c__DisplayClass", lines[expected.Length], StringComparison.Ordinal);
            Assert.Contains("<Run>b__", lines[expected.Length], StringComparison.Ordinal);
            Assert.Contains("OahuTestLoop.InRun(", lines[expected.Length + 1], StringComparison.Ordinal);
            test.Finish();
        });

    // As on main: the runtime's own exception, which names the task and its token.
    [Fact]
    public void A_task_cancelled_without_an_exception_throws_the_runtimes_TaskCanceledException_under_a_readable_culture() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            using var source = new CancellationTokenSource();
            source.Cancel();
            var canceled = Task.FromCanceled(source.Token);

            var thrown = Record.Exception(() => test.Run(() => canceled));

            var cancelled = Assert.IsType<TaskCanceledException>(thrown);
            Assert.Same(canceled, cancelled.Task);
            Assert.Equal(source.Token, cancelled.CancellationToken);
            Assert.Null(cancelled.InnerException);
            test.Finish();
        });

    [Fact]
    public void A_task_cancelled_by_an_exception_throws_that_exception_when_the_UI_culture_name_cannot_be_read() =>
        OnItsOwnThread(() =>
        {
            using var test = new OahuTestLoop();
            var cancellation = new OperationCanceledException("Load was cancelled.");

            var thrown = Under(UICulture, () => test.Run(async () =>
            {
                await Task.Yield();
                throw cancellation;
            }));

            Assert.Same(cancellation, thrown);
            test.Finish();
        });

    // A time span is written with no culture.
    [Theory]
    [InlineData(UICulture)]
    [InlineData(Culture)]
    public void A_run_that_times_out_names_its_RunTimeout_when_the_culture_cannot_be_read(string culture) =>
        OnItsOwnThread(() =>
        {
            var test = new OahuTestLoop { RunTimeout = TimeSpan.FromMilliseconds(50) };
            var pending = new TaskCompletionSource();

            string? message = null;
            var thrown = Under(culture, () =>
            {
                try
                {
                    test.Run(() => pending.Task);
                }
                catch (TimeoutException timedOut)
                {
                    message = timedOut.Message;
                    throw;
                }
            });

            Assert.IsType<TimeoutException>(thrown);
            Assert.Equal("The test loop's run lasted longer than its RunTimeout of 00:00:00.0500000.", message);
            test.Dispose();
            pending.SetResult();
        });

    private static async Task CancelledByItsOwnException()
    {
        await Task.CompletedTask;
        new CancellationToken(canceled: true).ThrowIfCancellationRequested();
    }

    private static string[] Lines(string? stackTrace) =>
        (stackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Runs action with the culture or UI culture made unreadable, and returns what it threw, unread.
    private static Exception? Under(string culture, Action action) =>
        culture == UICulture ? Under(new UnreadableUICulture(), action) : Under(new UnreadableCulture(), action);

    // Runs action with an unreadable UI culture or culture installed, and returns what it threw, unread.
    private static Exception? Under(CultureInfo culture, Action action)
    {
        var previousUICulture = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        if (culture is UnreadableUICulture)
            CultureInfo.CurrentUICulture = culture;
        else
            CultureInfo.CurrentCulture = culture;
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    private static void OnItsOwnThread(Action body)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        thread.Start();
        thread.Join();
        if (thrown is not null)
            ExceptionDispatchInfo.Throw(thrown);
    }
}
